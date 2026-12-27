using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using ProjectBunny.Core.GameBanana;
using ProjectBunny.Core.Models;
using ProjectBunny.Core.Services;
using Xunit;

namespace ProjectBunny.Core.Tests;

public sealed class ParallelHttpDownloaderTests
{
    [Fact]
    public void AppSettings_DefaultDownloadThreadCount_IsEightAndClamped()
    {
        var defaults = new AppSettings();
        Assert.Equal(8, defaults.DownloadThreadCount);
        Assert.Equal(8, defaults.ResolvedDownloadThreadCount);

        Assert.Equal(8, ParallelHttpDownloader.NormalizeThreadCount(0));
        Assert.Equal(8, ParallelHttpDownloader.NormalizeThreadCount(-3));
        Assert.Equal(1, ParallelHttpDownloader.NormalizeThreadCount(1));
        Assert.Equal(16, ParallelHttpDownloader.NormalizeThreadCount(64));
    }

    [Fact]
    public async Task DownloadToFileAsync_UsesEightThreadsAndMatchesBytes_WhenServerSupportsRange()
    {
        var payload = CreateDeterministicPayload(512 * 1024 + 137); // ~512 KiB non-aligned size
        var tempFile = Path.Combine(Path.GetTempPath(), $"pbmm-par-ok-{Guid.NewGuid():N}.bin");
        try
        {
            using var handler = new RangeAwareStubHandler(payload);
            using var client = new HttpClient(handler);

            var progressEvents = new List<ParallelDownloadProgress>();
            var progress = new SyncProgress<ParallelDownloadProgress>(p =>
            {
                lock (progressEvents) progressEvents.Add(p);
            });

            var result = await ParallelHttpDownloader.DownloadToFileAsync(
                client,
                "https://cdn.example.test/mod.zip",
                tempFile,
                threadCount: 8,
                progress: progress,
                minParallelSizeBytes: 32 * 1024,
                minChunkSizeBytes: 16 * 1024);

            Assert.True(result.UsedMultiThreading);
            Assert.Equal(8, result.ThreadCountUsed);
            Assert.Equal(payload.Length, result.BytesWritten);
            Assert.True(handler.RangeRequestCount > 8, $"Expected probe + >=8 chunk requests, got {handler.RangeRequestCount}");

            var actual = await File.ReadAllBytesAsync(tempFile);
            Assert.Equal(payload, actual);

            Assert.NotEmpty(progressEvents);
            Assert.Equal(payload.Length, progressEvents[^1].BytesReceived);
            Assert.Contains(progressEvents, p => p.IsMultiThreaded);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task DownloadToFileAsync_FallsBackZeroWaste_WhenServerIgnoresRangeAndReturns200()
    {
        var payload = CreateDeterministicPayload(128 * 1024);
        var tempFile = Path.Combine(Path.GetTempPath(), $"pbmm-par-200-{Guid.NewGuid():N}.bin");
        try
        {
            using var handler = new RangeAwareStubHandler(payload, ignoreRangeHeader: true);
            using var client = new HttpClient(handler);

            var result = await ParallelHttpDownloader.DownloadToFileAsync(
                client,
                "https://cdn.example.test/no-range.zip",
                tempFile,
                threadCount: 8,
                minParallelSizeBytes: 16 * 1024,
                minChunkSizeBytes: 8 * 1024);

            Assert.False(result.UsedMultiThreading);
            Assert.Equal(1, result.ThreadCountUsed);
            Assert.Equal(1, handler.TotalRequestCount);
            Assert.Equal(payload, await File.ReadAllBytesAsync(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task DownloadToFileAsync_FallsBackToPlainGet_WhenRangeProbeReturns405()
    {
        var payload = CreateDeterministicPayload(64 * 1024);
        var tempFile = Path.Combine(Path.GetTempPath(), $"pbmm-par-405-{Guid.NewGuid():N}.bin");
        try
        {
            using var handler = new RangeAwareStubHandler(payload, rejectRangeStatus: HttpStatusCode.MethodNotAllowed);
            using var client = new HttpClient(handler);

            var result = await ParallelHttpDownloader.DownloadToFileAsync(
                client,
                "https://cdn.example.test/reject-range.zip",
                tempFile,
                threadCount: 8,
                minParallelSizeBytes: 16 * 1024,
                minChunkSizeBytes: 8 * 1024);

            Assert.False(result.UsedMultiThreading);
            Assert.Equal(2, handler.TotalRequestCount); // 1 rejected probe + 1 plain GET
            Assert.Equal(payload, await File.ReadAllBytesAsync(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task DownloadToFileAsync_UsesSingleStream_WhenFileBelowParallelThreshold()
    {
        var payload = CreateDeterministicPayload(16 * 1024);
        var tempFile = Path.Combine(Path.GetTempPath(), $"pbmm-par-small-{Guid.NewGuid():N}.bin");
        try
        {
            using var handler = new RangeAwareStubHandler(payload);
            using var client = new HttpClient(handler);

            var result = await ParallelHttpDownloader.DownloadToFileAsync(
                client,
                "https://cdn.example.test/tiny.zip",
                tempFile,
                threadCount: 8,
                minParallelSizeBytes: 1024 * 1024);

            Assert.False(result.UsedMultiThreading);
            Assert.Equal(1, result.ThreadCountUsed);
            Assert.Equal(payload, await File.ReadAllBytesAsync(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task DownloadToFileAsync_RetriesTransientChunkFailureAndCompletesIntact()
    {
        var payload = CreateDeterministicPayload(256 * 1024 + 53);
        var tempFile = Path.Combine(Path.GetTempPath(), $"pbmm-par-retry-{Guid.NewGuid():N}.bin");
        try
        {
            using var handler = new RangeAwareStubHandler(payload, failFirstNonProbeChunkOnce: true);
            using var client = new HttpClient(handler);

            var result = await ParallelHttpDownloader.DownloadToFileAsync(
                client,
                "https://cdn.example.test/flaky.zip",
                tempFile,
                threadCount: 8,
                minParallelSizeBytes: 32 * 1024,
                minChunkSizeBytes: 16 * 1024);

            Assert.True(result.UsedMultiThreading);
            Assert.Equal(payload.Length, result.BytesWritten);
            Assert.Equal(payload, await File.ReadAllBytesAsync(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task DownloadToFileAsync_CleansUpPartialFile_WhenCancelled()
    {
        var payload = CreateDeterministicPayload(256 * 1024);
        var tempFile = Path.Combine(Path.GetTempPath(), $"pbmm-par-cancel-{Guid.NewGuid():N}.bin");
        try
        {
            using var cts = new CancellationTokenSource();
            using var handler = new RangeAwareStubHandler(payload, delayNonProbeMs: 250, onNonProbeRequest: () => cts.Cancel());
            using var client = new HttpClient(handler);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ParallelHttpDownloader.DownloadToFileAsync(
                    client,
                    "https://cdn.example.test/cancel.zip",
                    tempFile,
                    threadCount: 8,
                    ct: cts.Token,
                    minParallelSizeBytes: 32 * 1024,
                    minChunkSizeBytes: 16 * 1024));

            Assert.False(File.Exists(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task GameBananaApiClient_DownloadModFileAsync_SupportsParallelRangeAndVerifiesMd5()
    {
        var payload = CreateDeterministicPayload(2 * 1024 * 1024 + 777); // > 1 MiB default threshold
        var md5 = Convert.ToHexString(MD5.HashData(payload)).ToLowerInvariant();
        var tempPending = Path.Combine(Path.GetTempPath(), "pbmm-gb-par-" + Guid.NewGuid().ToString("N"));

        try
        {
            using var handler = new RangeAwareStubHandler(payload);
            using var client = new GameBananaApiClient(customHandler: handler);

            var detail = new GbModDetail(
                754071,
                "Parallel Test Mod",
                "https://gamebanana.com/mods/754071",
                "desc",
                "body",
                "Tester",
                null,
                "Character Skins",
                "Ellen Joe",
                "1.0",
                1796906931,
                1796906931,
                10,
                100,
                5,
                false,
                false,
                "show",
                [],
                []);

            var file = new GbModFile(
                1928004,
                "parallel_mod.zip",
                payload.Length,
                "https://gamebanana.com/dl/1928004",
                md5,
                null,
                1796906931,
                5,
                "ok",
                "clean",
                false);

            var res = await client.DownloadModFileAsync(detail, file, tempPending, threadCount: 8);
            Assert.True(res.Md5Verified);
            Assert.Equal(payload.Length, res.FileSize);
            Assert.Equal(payload, await File.ReadAllBytesAsync(res.ArchivePath));
            Assert.True(handler.RangeRequestCount >= 3, $"Expected multi-threaded range requests, got {handler.RangeRequestCount}");
        }
        finally
        {
            if (Directory.Exists(tempPending)) Directory.Delete(tempPending, recursive: true);
        }
    }

    private static byte[] CreateDeterministicPayload(int length)
    {
        var data = new byte[length];
        new Random(42).NextBytes(data);
        return data;
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class RangeAwareStubHandler(
        byte[] payload,
        bool ignoreRangeHeader = false,
        HttpStatusCode? rejectRangeStatus = null,
        bool failFirstNonProbeChunkOnce = false,
        int delayNonProbeMs = 0,
        Action? onNonProbeRequest = null) : HttpMessageHandler
    {
        private int _totalRequests;
        private int _rangeRequests;
        private int _failedOnce;

        public int TotalRequestCount => Volatile.Read(ref _totalRequests);
        public int RangeRequestCount => Volatile.Read(ref _rangeRequests);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _totalRequests);
            var range = request.Headers.Range?.Ranges.FirstOrDefault();

            if (range is not null)
            {
                Interlocked.Increment(ref _rangeRequests);

                if (rejectRangeStatus.HasValue)
                {
                    return new HttpResponseMessage(rejectRangeStatus.Value) { RequestMessage = request };
                }

                if (!ignoreRangeHeader)
                {
                    var from = range.From ?? 0;
                    var to = Math.Min(range.To ?? (payload.Length - 1), payload.Length - 1);
                    var isProbe = from == 0 && to == 0;

                    if (!isProbe)
                    {
                        onNonProbeRequest?.Invoke();
                        if (delayNonProbeMs > 0)
                        {
                            await Task.Delay(delayNonProbeMs, cancellationToken).ConfigureAwait(false);
                        }

                        if (failFirstNonProbeChunkOnce && Interlocked.Exchange(ref _failedOnce, 1) == 0)
                        {
                            throw new HttpRequestException("Simulated transient chunk failure");
                        }
                    }

                    var len = (int)(to - from + 1);
                    var slice = new byte[len];
                    Buffer.BlockCopy(payload, (int)from, slice, 0, len);

                    var partial = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        RequestMessage = request,
                        Content = new ByteArrayContent(slice)
                    };
                    partial.Content.Headers.ContentLength = len;
                    partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, payload.Length);
                    return partial;
                }
            }

            var full = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(payload)
            };
            full.Content.Headers.ContentLength = payload.Length;
            return full;
        }
    }
}
