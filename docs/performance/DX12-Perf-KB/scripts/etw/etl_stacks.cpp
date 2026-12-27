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

static const GUID kPerfInfoGuid = {0xce1dbfb4, 0x137e, 0x4da6, {0x87, 0xb0, 0x3f, 0x59, 0xaa, 0x10, 0x2c, 0xbc}};
static const GUID kImageLoadGuid = {0x2cb15d1d, 0x5fc1, 0x11d2, {0xab, 0xe1, 0x00, 0xa0, 0xc9, 0x11, 0xf5, 0xb1}};
static const GUID kImageLoadGuid2 = {0x2cb15d1d, 0x5fc1, 0x11d2, {0xab, 0xe1, 0x00, 0xa0, 0xc9, 0x11, 0xf5, 0x18}};
static const GUID kThreadGuid = {0x3d6fa8d1, 0xfe05, 0x11d0, {0x9d, 0xda, 0x00, 0xc0, 0x4f, 0xd7, 0xba, 0x7c}};
static const GUID kStackWalkGuid = {0xdef2fe46, 0x7bd6, 0x4b80, {0xbd, 0x94, 0x11, 0x7f, 0xe2, 0x03, 0xf5, 0xb1}};

static uint32_t gTargetPid = 26280;
static uint32_t gHotTid = 41408;
static uint64_t gD3d12Base = 0x7ffdb1680000ull, gD3d12Size = 0xd51000ull;
static uint64_t gNtdllBase = 0, gNtdllSize = 0;
static uint64_t gStackTotal = 0, gStackMatch = 0;
static int gPass = 1;
static std::unordered_map<uint64_t, uint64_t> gPopcountCallers;
static std::unordered_map<uint64_t, uint64_t> gTowlowerCallers;
static std::unordered_map<uint64_t, uint64_t> gNtdllCallers;
static std::unordered_map<uint64_t, uint64_t> gAllInclusive;
static std::unordered_map<uint64_t, uint64_t> gRootSigCallers;

static void WINAPI OnEvent(PEVENT_RECORD ev) {
    const GUID &g = ev->EventHeader.ProviderId;
    const UCHAR op = ev->EventHeader.EventDescriptor.Opcode;
    if (gPass == 1) {
        if (IsEqualGUID(g, kImageLoadGuid2) && (op == 10 || op == 3 || op == 4) && ev->UserDataLength >= 60) {
            const uint8_t *d = (const uint8_t*)ev->UserData;
            uint64_t base=0, sz=0; memcpy(&base, d, 8); memcpy(&sz, d+8, 8);
            for (size_t off = 44; off + 10 <= ev->UserDataLength; off += 2) {
                const wchar_t *ws = (const wchar_t*)(d + off);
                if (wcsstr(ws, L"ntdll.dll")) { gNtdllBase = base; gNtdllSize = sz; break; }
            }
        }
        return;
    }
    if (IsEqualGUID(g, kStackWalkGuid) && op == 32 && ev->UserDataLength >= 24) {
        gStackTotal++;
        const uint8_t *d = (const uint8_t*)ev->UserData;
        uint32_t spid=0, stid=0;
        memcpy(&spid, d+8, 4); memcpy(&stid, d+12, 4);
        if (stid != gHotTid) return;
        gStackMatch++;
        size_t n = (ev->UserDataLength - 16) / 8;
        if (n == 0) return;
        uint64_t frames[128];
        if (n > 128) n = 128;
        memcpy(frames, d + 16, n * 8);
        std::unordered_set<uint64_t> seen;
        bool inNtdll = (gNtdllBase && frames[0] >= gNtdllBase && frames[0] < gNtdllBase + gNtdllSize);
        bool firstPbRecordedForNtdll = false;
        for (size_t i = 0; i < n; ++i) {
            uint64_t a = frames[i];
            if (a >= gD3d12Base && a < gD3d12Base + gD3d12Size) {
                if (seen.insert(a).second) gAllInclusive[a]++;
                if (inNtdll && !firstPbRecordedForNtdll) {
                    gNtdllCallers[a]++;
                    firstPbRecordedForNtdll = true;
                }
            }
        }
        // Record direct caller (frame 1 or 2) if frame 0 is in d3d12
        if (frames[0] >= gD3d12Base && frames[0] < gD3d12Base + gD3d12Size && n >= 2) {
            // We'll match by caller symbol below
            gPopcountCallers[frames[0]]++;
            if (frames[1] >= gD3d12Base && frames[1] < gD3d12Base + gD3d12Size)
                gTowlowerCallers[(frames[0] << 1) ^ frames[1]]++; // placeholder
        }
    }
}

static std::string SymName(HANDLE h, uint64_t addr) {
    alignas(SYMBOL_INFO) char buf[sizeof(SYMBOL_INFO)+512]{};
    auto *s = (SYMBOL_INFO*)buf; s->SizeOfStruct = sizeof(SYMBOL_INFO); s->MaxNameLen = 500;
    DWORD64 disp=0;
    if (SymFromAddr(h, addr, &disp, s)) return s->Name;
    char tmp[64]; snprintf(tmp, sizeof(tmp), "0x%llx", (unsigned long long)(addr - gD3d12Base));
    return tmp;
}

static void DumpMap(const char *t, HANDLE h, const std::unordered_map<uint64_t,uint64_t> &m, uint64_t denom, int topN) {
    std::unordered_map<std::string, uint64_t> agg;
    for (auto &[a, c] : m) agg[SymName(h, a)] += c;
    std::vector<std::pair<std::string,uint64_t>> v(agg.begin(), agg.end());
    std::sort(v.begin(), v.end(), [](auto &a, auto &b){ return a.second > b.second; });
    printf("\n=== %s (denom=%llu) ===\n", t, (unsigned long long)denom);
    for (size_t i=0; i<v.size() && i<(size_t)topN; ++i)
        printf("%6llu (%5.2f%%)  %s\n", (unsigned long long)v[i].second, denom ? 100.0*v[i].second/denom : 0.0, v[i].first.c_str());
}

int wmain(int argc, wchar_t **argv) {
    for (gPass=1; gPass<=2; ++gPass) {
        EVENT_TRACE_LOGFILEW log{};
        log.LogFileName = argv[1];
        log.ProcessTraceMode = PROCESS_TRACE_MODE_EVENT_RECORD;
        log.EventRecordCallback = OnEvent;
        TRACEHANDLE h = OpenTraceW(&log);
        ProcessTrace(&h, 1, nullptr, nullptr);
        CloseTrace(h);
    }
    printf("StackTotal=%llu HotTidStackMatch=%llu ntdllBase=0x%llx\n",
        (unsigned long long)gStackTotal, (unsigned long long)gStackMatch, (unsigned long long)gNtdllBase);
    HANDLE hSym = (HANDLE)0x1234;
    SymSetOptions(SYMOPT_UNDNAME | SYMOPT_DEFERRED_LOADS);
    SymInitializeW(hSym, L"D:\\ProjectBunny-preskin-pr\\build\\release-fast-u\\src\\DirectX12", FALSE);
    SymLoadModuleExW(hSym, nullptr, L"D:\\ProjectBunny-preskin-pr\\build\\release-fast-u\\src\\DirectX12\\d3d12.dll", L"d3d12", gD3d12Base, (DWORD)gD3d12Size, nullptr, 0);
    DumpMap("INCLUSIVE d3d12.dll(PB) on TID=41408 (StackWalk)", hSym, gAllInclusive, gStackMatch, 40);
    DumpMap("d3d12.dll(PB) CALLERS OF ntdll.dll on TID=41408", hSym, gNtdllCallers, gStackMatch, 25);
    SymCleanup(hSym);
    return 0;
}
