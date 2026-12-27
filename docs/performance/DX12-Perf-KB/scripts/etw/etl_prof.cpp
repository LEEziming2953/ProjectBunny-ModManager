#define INITGUID
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <evntrace.h>
#include <evntcons.h>
#include <dbghelp.h>
#include <cstdio>
#include <cstdint>
#include <cstring>
#include <string>
#include <vector>
#include <unordered_map>
#include <unordered_set>
#include <algorithm>

#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "dbghelp.lib")

// Classic Kernel ETW GUIDs
// PerfInfoGuid: {ce1dbfb4-137e-4da6-87b0-3f59aa102cbc}
static const GUID kPerfInfoGuid = {0xce1dbfb4, 0x137e, 0x4da6, {0x87, 0xb0, 0x3f, 0x59, 0xaa, 0x10, 0x2c, 0xbc}};
// ImageLoadGuid: {2cb15d1d-5fc1-11d2-abe1-00a0c911f518}
static const GUID kImageLoadGuid = {0x2cb15d1d, 0x5fc1, 0x11d2, {0xab, 0xe1, 0x00, 0xa0, 0xc9, 0x11, 0xf5, 0x18}};
// ThreadGuid: {3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c}
static const GUID kThreadGuid = {0x3d6fa8d1, 0xfe05, 0x11d0, {0x9d, 0xda, 0x00, 0xc0, 0x4f, 0xd7, 0xba, 0x7c}};
// StackWalkGuid: {def2fe46-7bd6-4b80-bd94-117fe203f5b1}
static const GUID kStackWalkGuid = {0xdef2fe46, 0x7bd6, 0x4b80, {0xbd, 0x94, 0x11, 0x7f, 0xe2, 0x03, 0xf5, 0xb1}};

struct ImageInfo {
    uint64_t base = 0;
    uint64_t size = 0;
    std::wstring path;
    std::string shortName;
    bool isTargetD3D12 = false;
};

static uint32_t gTargetPid = 0;
static std::unordered_set<uint32_t> gTargetTids;
static std::vector<ImageInfo> gImages;
static std::unordered_map<uint32_t, uint64_t> gThreadSamples;
static std::unordered_map<std::string, uint64_t> gModSamplesAll;
static std::unordered_map<uint32_t, std::unordered_map<std::string, uint64_t>> gModSamplesByTid;
static std::unordered_map<uint64_t, uint64_t> gD3d12LeafAll;
static std::unordered_map<uint32_t, std::unordered_map<uint64_t, uint64_t>> gD3d12LeafByTid;
static std::unordered_map<uint64_t, uint64_t> gD3d12StackAll;
static std::unordered_map<uint32_t, std::unordered_map<uint64_t, uint64_t>> gD3d12StackByTid;
static uint64_t gTotalTargetSamples = 0;
static uint64_t gTotalTargetStacks = 0;
static uint64_t gD3d12Base = 0;
static uint64_t gD3d12Size = 0;

static std::string NarrowBaseName(const std::wstring &w) {
    size_t pos = w.find_last_of(L"\\/");
    std::wstring sub = (pos == std::wstring::npos) ? w : w.substr(pos + 1);
    std::string out;
    out.reserve(sub.size());
    for (wchar_t c : sub) out.push_back((c < 128) ? static_cast<char>(c) : '?');
    return out;
}

static bool IsTargetD3D12Path(const std::wstring &p) {
    std::wstring low = p;
    for (auto &c : low) if (c >= L'A' && c <= L'Z') c += (L'a' - L'A');
    return low.find(L"zenlesszonezero game\\d3d12.dll") != std::wstring::npos;
}

static const ImageInfo* FindImage(uint64_t ip) {
    for (const auto &img : gImages) {
        if (ip >= img.base && ip < img.base + img.size)
            return &img;
    }
    return nullptr;
}

static int gPass = 1;

static void WINAPI OnEvent(PEVENT_RECORD ev) {
    const GUID &g = ev->EventHeader.ProviderId;
    const UCHAR op = ev->EventHeader.EventDescriptor.Opcode;
    const uint32_t pid = ev->EventHeader.ProcessId;
    const uint32_t tid = ev->EventHeader.ThreadId;

    if (gPass == 1) {
        if (IsEqualGUID(g, kThreadGuid) && (op == 1 || op == 2 || op == 3 || op == 4)) {
            if (ev->UserDataLength >= 8) {
                const uint8_t *d = static_cast<const uint8_t*>(ev->UserData);
                uint32_t tPid = 0, tTid = 0;
                memcpy(&tPid, d + 0, 4);
                memcpy(&tTid, d + 4, 4);
                if (tPid == gTargetPid) gTargetTids.insert(tTid);
            }
            return;
        }
        if (IsEqualGUID(g, kImageLoadGuid)) {
            if (op != 10 && op != 3 && op != 4) return;
            const uint8_t *d = static_cast<const uint8_t*>(ev->UserData);
            const size_t len = ev->UserDataLength;
            if (len < 32) return;
            uint64_t base = 0, size = 0;
            uint32_t imgPid = 0;
            memcpy(&base, d + 0, 8);
            memcpy(&size, d + 8, 8);
            memcpy(&imgPid, d + 16, 4);
            if (imgPid != gTargetPid && imgPid != 0 && pid != gTargetPid) return;
            if (base == 0 || size == 0) return;
            std::wstring path;
            for (size_t off = 44; off + 4 <= len; off += 2) {
                wchar_t ch0 = 0, ch1 = 0;
                memcpy(&ch0, d + off, 2);
                memcpy(&ch1, d + off + 2, 2);
                if ((ch0 == L'\\' && (ch1 == L'D' || ch1 == L'?' || ch1 == L'S' || ch1 == L'W')) ||
                    ((ch0 >= L'A' && ch0 <= L'Z') && ch1 == L':')) {
                    const wchar_t *ws = reinterpret_cast<const wchar_t*>(d + off);
                    size_t maxChars = (len - off) / 2;
                    size_t n = 0;
                    while (n < maxChars && ws[n] != 0) ++n;
                    path.assign(ws, n);
                    break;
                }
            }
            if (path.empty()) return;
            for (auto &ex : gImages) {
                if (ex.base == base) {
                    ex.size = size;
                    ex.path = path;
                    ex.shortName = NarrowBaseName(path);
                    ex.isTargetD3D12 = IsTargetD3D12Path(path);
                    if (ex.isTargetD3D12) { gD3d12Base = base; gD3d12Size = size; }
                    return;
                }
            }
            ImageInfo info;
            info.base = base;
            info.size = size;
            info.path = path;
            info.shortName = NarrowBaseName(path);
            info.isTargetD3D12 = IsTargetD3D12Path(path);
            if (info.isTargetD3D12) { gD3d12Base = base; gD3d12Size = size; }
            gImages.push_back(std::move(info));
        }
        return;
    }

    if (IsEqualGUID(g, kPerfInfoGuid) && op == 46) {
        // SampledProfile: 64-bit layout: InstructionPointer (u64), ThreadId (u32), Count (u16), ...
        if (ev->UserDataLength < 12) return;
        const uint8_t *d = static_cast<const uint8_t*>(ev->UserData);
        uint64_t ip = 0;
        uint32_t sampleTid = 0;
        memcpy(&ip, d + 0, 8);
        memcpy(&sampleTid, d + 8, 4);
        if (pid != gTargetPid && gTargetTids.find(sampleTid) == gTargetTids.end()) return;
        gTotalTargetSamples++;
        gThreadSamples[sampleTid]++;
        const ImageInfo *img = FindImage(ip);
        std::string modName = img ? img->shortName : ((ip >= 0xFFFF000000000000ull) ? "<kernel>" : "<unknown>");
        if (img && img->isTargetD3D12) modName = "d3d12.dll(PB)";
        gModSamplesAll[modName]++;
        gModSamplesByTid[sampleTid][modName]++;
        if (gD3d12Base && ip >= gD3d12Base && ip < gD3d12Base + gD3d12Size) {
            gD3d12LeafAll[ip]++;
            gD3d12LeafByTid[sampleTid][ip]++;
        }
        return;
    }

    if (IsEqualGUID(g, kStackWalkGuid) && op == 32) {
        // StackWalk_Event (64-bit): EventTimeStamp (u64), StackProcess (u32), StackThread (u32), Stack1..N (u64[])
        if (ev->UserDataLength < 24) return;
        const uint8_t *d = static_cast<const uint8_t*>(ev->UserData);
        uint32_t stackPid = 0, stackTid = 0;
        memcpy(&stackPid, d + 8, 4);
        memcpy(&stackTid, d + 12, 4);
        if (stackPid != gTargetPid) return;
        gTotalTargetStacks++;
        if (!gD3d12Base) return;
        const size_t nFrames = (ev->UserDataLength - 16) / 8;
        std::unordered_set<uint64_t> seen;
        for (size_t i = 0; i < nFrames; ++i) {
            uint64_t addr = 0;
            memcpy(&addr, d + 16 + i * 8, 8);
            if (addr >= gD3d12Base && addr < gD3d12Base + gD3d12Size) {
                if (seen.insert(addr).second) {
                    gD3d12StackAll[addr]++;
                    gD3d12StackByTid[stackTid][addr]++;
                }
            }
        }
    }
}

struct SymResult {
    std::string name;
    std::string fileLine;
};

static SymResult ResolveAddr(HANDLE hProc, uint64_t addr) {
    SymResult res;
    alignas(SYMBOL_INFO) char buf[sizeof(SYMBOL_INFO) + 1024]{};
    auto *sym = reinterpret_cast<SYMBOL_INFO*>(buf);
    sym->SizeOfStruct = sizeof(SYMBOL_INFO);
    sym->MaxNameLen = 1000;
    DWORD64 disp = 0;
    if (SymFromAddr(hProc, addr, &disp, sym)) {
        res.name = sym->Name;
    } else {
        char tmp[64];
        snprintf(tmp, sizeof(tmp), "d3d12+0x%llx", (unsigned long long)(addr - gD3d12Base));
        res.name = tmp;
    }
    IMAGEHLP_LINE64 line{};
    line.SizeOfStruct = sizeof(line);
    DWORD lineDisp = 0;
    if (SymGetLineFromAddr64(hProc, addr, &lineDisp, &line) && line.FileName) {
        std::string f = line.FileName;
        size_t pos = f.find_last_of("\\/");
        if (pos != std::string::npos) f = f.substr(pos + 1);
        res.fileLine = f + ":" + std::to_string(line.LineNumber);
    }
    return res;
}

static void PrintTopSymbols(const char *title, HANDLE hProc,
    const std::unordered_map<uint64_t, uint64_t> &rawCounts, uint64_t denom, int topN)
{
    std::unordered_map<std::string, uint64_t> byFn;
    std::unordered_map<std::string, std::string> fnLoc;
    for (const auto &[addr, cnt] : rawCounts) {
        auto sr = ResolveAddr(hProc, addr);
        byFn[sr.name] += cnt;
        if (!sr.fileLine.empty() && fnLoc.find(sr.name) == fnLoc.end())
            fnLoc[sr.name] = sr.fileLine;
    }
    std::vector<std::pair<std::string, uint64_t>> vec(byFn.begin(), byFn.end());
    std::sort(vec.begin(), vec.end(), [](const auto &a, const auto &b) { return a.second > b.second; });
    printf("\n=== %s (denom=%llu) ===\n", title, (unsigned long long)denom);
    int printed = 0;
    for (const auto &[name, cnt] : vec) {
        if (++printed > topN) break;
        double pct = denom ? (100.0 * cnt / denom) : 0.0;
        printf("%6llu (%5.2f%%)  %-64s  %s\n",
            (unsigned long long)cnt, pct, name.c_str(), fnLoc[name].c_str());
    }
}

int wmain(int argc, wchar_t **argv) {
    if (argc < 4) {
        fwprintf(stderr, L"Usage: etl_prof.exe <etl_path> <pid> <pdb_dir_and_dll>\n");
        return 1;
    }
    const wchar_t *etlPath = argv[1];
    gTargetPid = static_cast<uint32_t>(_wtoi(argv[2]));
    const wchar_t *dllPath = argv[3];

    for (gPass = 1; gPass <= 2; ++gPass) {
        EVENT_TRACE_LOGFILEW log{};
        log.LogFileName = const_cast<LPWSTR>(etlPath);
        log.ProcessTraceMode = PROCESS_TRACE_MODE_EVENT_RECORD;
        log.EventRecordCallback = OnEvent;

        TRACEHANDLE h = OpenTraceW(&log);
        if (h == INVALID_PROCESSTRACE_HANDLE) {
            fwprintf(stderr, L"OpenTraceW failed: %lu\n", GetLastError());
            return 2;
        }
        ULONG st = ProcessTrace(&h, 1, nullptr, nullptr);
        CloseTrace(h);
        if (st != ERROR_SUCCESS) {
            fwprintf(stderr, L"ProcessTrace failed: %lu\n", st);
            return 3;
        }
    }

    printf("PID=%u totalSamples=%llu totalStacks=%llu images=%zu pbD3d12Base=0x%llx size=0x%llx\n",
        gTargetPid, (unsigned long long)gTotalTargetSamples, (unsigned long long)gTotalTargetStacks,
        gImages.size(), (unsigned long long)gD3d12Base, (unsigned long long)gD3d12Size);

    // Top threads
    std::vector<std::pair<uint32_t, uint64_t>> tids(gThreadSamples.begin(), gThreadSamples.end());
    std::sort(tids.begin(), tids.end(), [](const auto &a, const auto &b) { return a.second > b.second; });
    printf("\n=== Top 12 Threads (PID=%u) ===\n", gTargetPid);
    uint32_t hotTid = tids.empty() ? 0 : tids[0].first;
    uint64_t hotTidTotal = tids.empty() ? 0 : tids[0].second;
    for (size_t i = 0; i < tids.size() && i < 12; ++i) {
        auto &m = gModSamplesByTid[tids[i].first];
        uint64_t pb = m.count("d3d12.dll(PB)") ? m["d3d12.dll(PB)"] : 0;
        printf("  TID=%6u  samples=%5llu (%5.2f%% of proc)  pb_d3d12=%5llu (%5.1f%% of thread)\n",
            tids[i].first, (unsigned long long)tids[i].second,
            gTotalTargetSamples ? 100.0 * tids[i].second / gTotalTargetSamples : 0.0,
            (unsigned long long)pb,
            tids[i].second ? 100.0 * pb / tids[i].second : 0.0);
    }

    // Top modules across proc & hot thread
    auto printMods = [](const char *hdr, const std::unordered_map<std::string, uint64_t> &m, uint64_t denom) {
        std::vector<std::pair<std::string, uint64_t>> v(m.begin(), m.end());
        std::sort(v.begin(), v.end(), [](const auto &a, const auto &b) { return a.second > b.second; });
        printf("\n=== %s (total=%llu) ===\n", hdr, (unsigned long long)denom);
        for (size_t i = 0; i < v.size() && i < 15; ++i) {
            printf("  %6llu (%5.2f%%)  %s\n", (unsigned long long)v[i].second,
                denom ? 100.0 * v[i].second / denom : 0.0, v[i].first.c_str());
        }
    };
    printMods("Top Modules (All Threads)", gModSamplesAll, gTotalTargetSamples);
    if (hotTid) {
        char hdr[128];
        snprintf(hdr, sizeof(hdr), "Top Modules (Hottest Thread TID=%u)", hotTid);
        printMods(hdr, gModSamplesByTid[hotTid], hotTidTotal);
    }

    if (!gD3d12Base) {
        printf("ERROR: ProjectBunny d3d12.dll base address not found in ImageLoad events!\n");
        return 0;
    }

    HANDLE hSym = reinterpret_cast<HANDLE>(static_cast<uintptr_t>(0x1234));
    SymSetOptions(SYMOPT_UNDNAME | SYMOPT_DEFERRED_LOADS | SYMOPT_LOAD_LINES);
    std::wstring pdbDir(dllPath);
    size_t slash = pdbDir.find_last_of(L"\\/");
    if (slash != std::wstring::npos) pdbDir = pdbDir.substr(0, slash);
    SymInitializeW(hSym, pdbDir.c_str(), FALSE);
    DWORD64 loaded = SymLoadModuleExW(hSym, nullptr, dllPath, L"d3d12", gD3d12Base, static_cast<DWORD>(gD3d12Size), nullptr, 0);
    if (!loaded) {
        printf("SymLoadModuleExW failed: %lu\n", GetLastError());
    }

    uint64_t pbTotalAll = gModSamplesAll["d3d12.dll(PB)"];
    PrintTopSymbols("d3d12.dll(PB) EXCLUSIVE (Leaf IP, All Threads)", hSym, gD3d12LeafAll, gTotalTargetSamples, 35);
    if (hotTid) {
        char hdr[128];
        snprintf(hdr, sizeof(hdr), "d3d12.dll(PB) EXCLUSIVE (Leaf IP, Hottest Thread TID=%u)", hotTid);
        PrintTopSymbols(hdr, hSym, gD3d12LeafByTid[hotTid], hotTidTotal, 25);
        snprintf(hdr, sizeof(hdr), "d3d12.dll(PB) INCLUSIVE (StackWalk, Hottest Thread TID=%u)", hotTid);
        PrintTopSymbols(hdr, hSym, gD3d12StackByTid[hotTid], hotTidTotal, 30);
    }
    PrintTopSymbols("d3d12.dll(PB) INCLUSIVE (StackWalk, All Threads)", hSym, gD3d12StackAll, gTotalTargetSamples, 30);

    SymCleanup(hSym);
    return 0;
}
