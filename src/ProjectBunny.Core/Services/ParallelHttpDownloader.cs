using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace ProjectBunny.Core.Services;

public sealed record ParallelDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double BytesPerSecond,
    int ActiveThreads,
    bool IsMultiThreaded);

public sealed record ParallelDownloadResult(
    long BytesWritten,
    bool UsedMultiThreading,
    int ThreadCountUsed,
    Uri FinalUri);

/// <summary>
/// High-throughput HTTP file downloader supporting multi-threaded HTTP Range requests
/// with dynamic chunk work-stealing, per-chunk retry/resume, pre-allocated direct RandomAccess writes,
/// and zero-waste fallback to single-stream download when the server does not support Range.
/// </summary>
public static class ParallelHttpDownloader
{
    public const int DefaultThreadCount = 8;
    public const int MinThreadCount = 1;
    public const int MaxThreadCount = 16;

    /// <summary>
    /// Files smaller than this threshold are downloaded on a single stream to avoid multi-connection overhead.
    /// </summary>
    public const long DefaultMinParallelSizeBytes = 1024 * 1024; // 1 MiB

    /// <summary>
    /// Minimum byte size per work-stealing chunk.
    /// </summary>
    public const long DefaultMinChunkSizeBytes = 1024 * 1024; // 1 MiB

    private const int ReadBufferSize = 131072; // 128 KiB
    private const int MaxChunkRetries = 3;

    public static int NormalizeThreadCount(int value)
    {
        if (value <= 0)
        {
            return DefaultThreadCount;
        }
        return Math.Clamp(value, MinThreadCount, MaxThreadCount);
    }

    public static async Task<ParallelDownloadResult> DownloadToFileAsync(
        HttpClient client,
        string url,
        string destinationPath,
        int threadCount = DefaultThreadCount,
        long? knownTotalBytes = null,
        IProgress<ParallelDownloadProgress>? progress = null,
        CancellationToken ct = default,
        long minParallelSizeBytes = DefaultMinParallelSizeBytes,
        long minChunkSizeBytes = DefaultMinChunkSizeBytes)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Download URL cannot be empty.", nameof(url));
        }

        var normalizedThreads = NormalizeThreadCount(threadCount);
        var originalUri = new Uri(url, UriKind.Absolute);

        var parentDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        // Single-threaded mode: skip Range probe altogether.
        if (normalizedThreads <= 1)
        {
            using var resp = await SendGetAsync(client, originalUri, rangeFrom: null, rangeTo: null, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var finalUri = resp.RequestMessage?.RequestUri ?? originalUri;
            var total = resp.Content.Headers.ContentLength ?? (knownTotalBytes is > 0 ? knownTotalBytes : null);
            var written = await StreamSingleResponseAsync(resp, destinationPath, total, progress, ct).ConfigureAwait(false);
            return new ParallelDownloadResult(written, UsedMultiThreading: false, ThreadCountUsed: 1, finalUri);
        }

        // Probe Range support with GET Range: bytes=0-0.
        // - If server returns 206 Partial Content: we learn exact totalBytes + final redirected CDN URI.
        // - If server ignores Range and returns 200 OK: stream this already-open response directly (zero waste).
        // - If server rejects Range (400/405/416/501): fall back to a plain GET without Range.
        HttpResponseMessage? probeResponse = null;
        try
        {
            probeResponse = await SendGetAsync(client, originalUri, rangeFrom: 0, rangeTo: 0, ct).ConfigureAwait(false);

            if (probeResponse.StatusCode == HttpStatusCode.OK)
            {
                var finalUri = probeResponse.RequestMessage?.RequestUri ?? originalUri;
                var total = probeResponse.Content.Headers.ContentLength ?? (knownTotalBytes is > 0 ? knownTotalBytes : null);
                var written = await StreamSingleResponseAsync(probeResponse, destinationPath, total, progress, ct).ConfigureAwait(false);
                return new ParallelDownloadResult(written, UsedMultiThreading: false, ThreadCountUsed: 1, finalUri);
            }

            if (probeResponse.StatusCode == HttpStatusCode.PartialContent)
            {
                var resolvedUri = probeResponse.RequestMessage?.RequestUri ?? originalUri;
                var totalBytes = probeResponse.Content.Headers.ContentRange?.Length
                    ?? (knownTotalBytes is > 0 ? knownTotalBytes : null);

                // Dispose the 1-byte probe response before launching workers.
                probeResponse.Dispose();
                probeResponse = null;

                if (totalBytes is > 0 && totalBytes.Value >= Math.Max(2, minParallelSizeBytes))
                {
                    var effectiveChunkMin = Math.Max(1, minChunkSizeBytes);
                    var maxChunksBySize = (int)Math.Min(int.MaxValue, Math.Ceiling((double)totalBytes.Value / effectiveChunkMin));
                    var effectiveThreads = Math.Clamp(Math.Min(normalizedThreads, maxChunksBySize), 1, MaxThreadCount);

                    if (effectiveThreads > 1)
                    {
                        var written = await DownloadInParallelAsync(
                            client,
                            originalUri,
                            resolvedUri,
                            destinationPath,
                            totalBytes.Value,
                            effectiveThreads,
                            effectiveChunkMin,
                            progress,
                            ct).ConfigureAwait(false);
                        return new ParallelDownloadResult(written, UsedMultiThreading: true, ThreadCountUsed: effectiveThreads, resolvedUri);
                    }
                }

                // Small file (below parallel threshold) or unknown total size: download via single stream from resolvedUri.
                using var singleResp = await SendGetAsync(client, resolvedUri, rangeFrom: null, rangeTo: null, ct).ConfigureAwait(false);
                singleResp.EnsureSuccessStatusCode();
                var finalSingleUri = singleResp.RequestMessage?.RequestUri ?? resolvedUri;
                var singleTotal = singleResp.Content.Headers.ContentLength ?? totalBytes;
                var singleWritten = await StreamSingleResponseAsync(singleResp, destinationPath, singleTotal, progress, ct).ConfigureAwait(false);
                return new ParallelDownloadResult(singleWritten, UsedMultiThreading: false, ThreadCountUsed: 1, finalSingleUri);
            }

            if (probeResponse.StatusCode is HttpStatusCode.RequestedRangeNotSatisfiable
                or HttpStatusCode.MethodNotAllowed
                or HttpStatusCode.BadRequest
                or HttpStatusCode.NotImplemented)
            {
                probeResponse.Dispose();
                probeResponse = null;

                using var fallbackResp = await SendGetAsync(client, originalUri, rangeFrom: null, rangeTo: null, ct).ConfigureAwait(false);
                fallbackResp.EnsureSuccessStatusCode();
                var fallbackUri = fallbackResp.RequestMessage?.RequestUri ?? originalUri;
                var fallbackTotal = fallbackResp.Content.Headers.ContentLength ?? (knownTotalBytes is > 0 ? knownTotalBytes : null);
                var fallbackWritten = await StreamSingleResponseAsync(fallbackResp, destinationPath, fallbackTotal, progress, ct).ConfigureAwait(false);
                return new ParallelDownloadResult(fallbackWritten, UsedMultiThreading: false, ThreadCountUsed: 1, fallbackUri);
            }

            // Propagate real HTTP failures (404, 403, 500, etc.).
            probeResponse.EnsureSuccessStatusCode();
            throw new HttpRequestException($"Unexpected HTTP status {(int)probeResponse.StatusCode} during download probe.");
        }
        finally
        {
            probeResponse?.Dispose();
        }
    }

    private static async Task<long> DownloadInParallelAsync(
        HttpClient client,
        Uri originalUri,
        Uri resolvedUri,
        string destinationPath,
        long totalBytes,
        int threadCount,
        long minChunkSizeBytes,
        IProgress<ParallelDownloadProgress>? progress,
        CancellationToken ct)
    {
        // Build dynamic work-stealing chunks (up to 3x threadCount chunks, bounded by minChunkSizeBytes)
        // so fast connections pick up remaining chunks and eliminate slow-tail stalls while reusing keep-alive sockets.
        var targetChunkCount = Math.Clamp(threadCount * 3, threadCount, 48);
        var chunkSize = Math.Max(minChunkSizeBytes, (totalBytes + targetChunkCount - 1) / targetChunkCount);

        var queue = new ConcurrentQueue<(long Start, long End)>();
        for (long offset = 0; offset < totalBytes; offset += chunkSize)
        {
            var end = Math.Min(offset + chunkSize - 1, totalBytes - 1);
            queue.Enqueue((offset, end));
        }

        var actualWorkers = Math.Min(threadCount, queue.Count);
        long totalReceived = 0;
        var activeWorkers = actualWorkers;

        var sw = Stopwatch.StartNew();
        var progressGate = new object();
        var lastReportMs = 0L;
        var lastSpeedSampleMs = 0L;
        var lastSpeedSampleBytes = 0L;
        var smoothedSpeed = 0.0;

        void ReportProgress(bool force = false)
        {
            if (progress is null) return;
            var nowMs = sw.ElapsedMilliseconds;
            var received = Volatile.Read(ref totalReceived);

            double speedToReport;
            int activeSnapshot;
            lock (progressGate)
            {
                if (!force && nowMs - lastReportMs < 120 && received < totalBytes)
                {
                    return;
                }

                lastReportMs = nowMs;
                var deltaMs = nowMs - lastSpeedSampleMs;
                if (deltaMs >= 250 || (force && deltaMs > 0))
                {
                    var deltaBytes = received - lastSpeedSampleBytes;
                    var instantSpeed = deltaBytes / (deltaMs / 1000.0);
                    smoothedSpeed = smoothedSpeed <= 0
                        ? instantSpeed
                        : smoothedSpeed * 0.65 + instantSpeed * 0.35;
                    lastSpeedSampleMs = nowMs;
                    lastSpeedSampleBytes = received;
                }
                else if (smoothedSpeed <= 0 && nowMs > 0)
                {
                    smoothedSpeed = received / (nowMs / 1000.0);
                }

                speedToReport = smoothedSpeed;
                activeSnapshot = Math.Max(1, Volatile.Read(ref activeWorkers));
            }

            progress.Report(new ParallelDownloadProgress(
                BytesReceived: received,
                TotalBytes: totalBytes,
                BytesPerSecond: speedToReport,
                ActiveThreads: activeSnapshot,
                IsMultiThreaded: true));
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var workerCt = linkedCts.Token;

        try
        {
            using var fileHandle = File.OpenHandle(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                FileOptions.Asynchronous,
                preallocationSize: totalBytes);

            ReportProgress(force: true);

            var workerTasks = new Task[actualWorkers];
            for (var i = 0; i < actualWorkers; i++)
            {
                workerTasks[i] = Task.Run(async () =>
                {
                    var buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
                    try
                    {
                        while (queue.TryDequeue(out var chunk))
                        {
                            workerCt.ThrowIfCancellationRequested();
                            await DownloadChunkWithRetryAsync(
                                client,
                                originalUri,
                                resolvedUri,
                                fileHandle,
                                chunk.Start,
                                chunk.End,
                                buffer,
                                bytesDelta =>
                                {
                                    Interlocked.Add(ref totalReceived, bytesDelta);
                                    ReportProgress();
                                },
                                workerCt).ConfigureAwait(false);
                        }
                    }
                    catch
                    {
                        // Cancel sibling workers promptly on any fatal chunk failure.
                        try { linkedCts.Cancel(); } catch { }
                        throw;
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                        Interlocked.Decrement(ref activeWorkers);
                    }
                }, workerCt);
            }

            await Task.WhenAll(workerTasks).ConfigureAwait(false);
            ReportProgress(force: true);

            var finalBytes = Volatile.Read(ref totalReceived);
            if (finalBytes != totalBytes)
            {
                throw new IOException($"多线程下载字节数不完整（期望 {totalBytes}，实际 {finalBytes}）。");
            }

            return finalBytes;
        }
        catch
        {
            TryDeleteFile(destinationPath);
            throw;
        }
    }

    private static async Task DownloadChunkWithRetryAsync(
        HttpClient client,
        Uri originalUri,
        Uri resolvedUri,
        Microsoft.Win32.SafeHandles.SafeFileHandle fileHandle,
        long chunkStart,
        long chunkEnd,
        byte[] buffer,
        Action<long> onBytesWritten,
        CancellationToken ct)
    {
        var currentOffset = chunkStart;
        var currentUri = resolvedUri;

        for (var attempt = 1; attempt <= MaxChunkRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var resp = await SendGetAsync(client, currentUri, rangeFrom: currentOffset, rangeTo: chunkEnd, ct).ConfigureAwait(false);

                // If a redirected signed CDN URL expired or rejected the worker, retry via originalUri.
                if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Gone or HttpStatusCode.NotFound
                    && currentUri != originalUri)
                {
                    currentUri = originalUri;
                    continue;
                }

                if (resp.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new HttpRequestException(
                        $"Expected HTTP 206 Partial Content for range {currentOffset}-{chunkEnd}, got HTTP {(int)resp.StatusCode}.");
                }

                var expectedRemaining = chunkEnd - currentOffset + 1;
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

                while (currentOffset <= chunkEnd)
                {
                    var maxToRead = (int)Math.Min(buffer.Length, chunkEnd - currentOffset + 1);
                    var read = await stream.ReadAsync(buffer.AsMemory(0, maxToRead), ct).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, read), currentOffset, ct).ConfigureAwait(false);
                    currentOffset += read;
                    onBytesWritten(read);
                }

                if (currentOffset > chunkEnd)
                {
                    return;
                }

                if (attempt == MaxChunkRetries)
                {
                    throw new IOException(
                        $"分片下载提前结束（区间 {chunkStart}-{chunkEnd}，尚缺 {chunkEnd - currentOffset + 1} 字节 / 期望 {expectedRemaining}）。");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception) when (attempt < MaxChunkRetries)
            {
                var delayMs = attempt switch
                {
                    1 => 300,
                    2 => 1000,
                    _ => 2000
                };
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<long> StreamSingleResponseAsync(
        HttpResponseMessage response,
        string destinationPath,
        long? totalBytes,
        IProgress<ParallelDownloadProgress>? progress,
        CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
        long received = 0;
        var sw = Stopwatch.StartNew();
        var lastReportMs = 0L;
        var lastSpeedSampleMs = 0L;
        var lastSpeedSampleBytes = 0L;
        var smoothedSpeed = 0.0;

        try
        {
            await using var remoteStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var localStream = new FileStream(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                ReadBufferSize,
                useAsync: true);

            int read;
            while ((read = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                await localStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;

                if (progress is not null)
                {
                    var nowMs = sw.ElapsedMilliseconds;
                    if (nowMs - lastReportMs >= 120 || (totalBytes is > 0 && received >= totalBytes.Value))
                    {
                        lastReportMs = nowMs;
                        var deltaMs = nowMs - lastSpeedSampleMs;
                        if (deltaMs >= 250)
                        {
                            var instantSpeed = (received - lastSpeedSampleBytes) / (deltaMs / 1000.0);
                            smoothedSpeed = smoothedSpeed <= 0
                                ? instantSpeed
                                : smoothedSpeed * 0.65 + instantSpeed * 0.35;
                            lastSpeedSampleMs = nowMs;
                            lastSpeedSampleBytes = received;
                        }
                        else if (smoothedSpeed <= 0 && nowMs > 0)
                        {
                            smoothedSpeed = received / (nowMs / 1000.0);
                        }

                        progress.Report(new ParallelDownloadProgress(
                            BytesReceived: received,
                            TotalBytes: totalBytes,
                            BytesPerSecond: smoothedSpeed,
                            ActiveThreads: 1,
                            IsMultiThreaded: false));
                    }
                }
            }

            if (progress is not null)
            {
                var finalSpeed = smoothedSpeed > 0
                    ? smoothedSpeed
                    : (sw.ElapsedMilliseconds > 0 ? received / (sw.ElapsedMilliseconds / 1000.0) : 0);
                progress.Report(new ParallelDownloadProgress(
                    BytesReceived: received,
                    TotalBytes: totalBytes ?? received,
                    BytesPerSecond: finalSpeed,
                    ActiveThreads: 1,
                    IsMultiThreaded: false));
            }

            return received;
        }
        catch
        {
            TryDeleteFile(destinationPath);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<HttpResponseMessage> SendGetAsync(
        HttpClient client,
        Uri uri,
        long? rangeFrom,
        long? rangeTo,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (rangeFrom.HasValue)
        {
            request.Headers.Range = new RangeHeaderValue(rangeFrom.Value, rangeTo);
            // Request identity encoding for byte-range transfers so offsets always match raw file bytes 1:1.
            request.Headers.AcceptEncoding.ParseAdd("identity");
        }
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}
