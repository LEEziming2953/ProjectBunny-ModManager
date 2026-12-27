#define INITGUID
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <evntrace.h>
#include <evntcons.h>
#include <dbghelp.h>
#include <cstdio>
#include <cstdint>
#include <cstring>
#include <cstdlib>
#include <string>
#include <vector>
#include <unordered_map>
#include <algorithm>
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "dbghelp.lib")

static const GUID kPerfInfoGuid = {0xce1dbfb4, 0x137e, 0x4da6, {0x87, 0xb0, 0x3f, 0x59, 0xaa, 0x10, 0x2c, 0xbc}};
static uint64_t gD3d12Base = 0, gD3d12Size = 0;
static uint32_t gHotTid = 0;
static uint64_t gHotTidTotal = 0;
static std::unordered_map<uint64_t, uint64_t> gIpCounts;

static void WINAPI OnEvent(PEVENT_RECORD ev) {
    if (!IsEqualGUID(ev->EventHeader.ProviderId, kPerfInfoGuid) || ev->EventHeader.EventDescriptor.Opcode != 46) return;
    if (ev->UserDataLength < 12) return;
    const uint8_t *d = (const uint8_t*)ev->UserData;
    uint64_t ip=0; uint32_t tid=0;
    memcpy(&ip, d, 8); memcpy(&tid, d+8, 4);
    if (tid != gHotTid) return;
    gHotTidTotal++;
    if (ip >= gD3d12Base && ip < gD3d12Base + gD3d12Size) gIpCounts[ip]++;
}

int wmain(int argc, wchar_t **argv) {
    if (argc < 5) return 1;
    gHotTid = (uint32_t)_wtoi(argv[2]);
    gD3d12Base = wcstoull(argv[3], nullptr, 16);
    gD3d12Size = wcstoull(argv[4], nullptr, 16);

    EVENT_TRACE_LOGFILEW log{};
    log.LogFileName = argv[1];
    log.ProcessTraceMode = PROCESS_TRACE_MODE_EVENT_RECORD;
    log.EventRecordCallback = OnEvent;
    TRACEHANDLE h = OpenTraceW(&log);
    ProcessTrace(&h, 1, nullptr, nullptr);
    CloseTrace(h);

    HANDLE hSym = (HANDLE)0x1234;
    SymSetOptions(SYMOPT_UNDNAME | SYMOPT_DEFERRED_LOADS);
    SymInitializeW(hSym, L"D:\\ProjectBunny-preskin-pr\\build\\release-fast-u\\src\\DirectX12", FALSE);
    SymLoadModuleExW(hSym, nullptr, L"D:\\ProjectBunny-preskin-pr\\build\\release-fast-u\\src\\DirectX12\\d3d12.dll", L"d3d12", gD3d12Base, (DWORD)gD3d12Size, nullptr, 0);

    struct Bucket { uint64_t cnt = 0; uint64_t minDisp = UINT64_MAX; uint64_t maxDisp = 0; uint64_t symAddr = 0; };
    std::unordered_map<std::string, Bucket> agg;
    uint64_t pbTotal = 0;
    for (auto &[ip, cnt] : gIpCounts) {
        pbTotal += cnt;
        alignas(SYMBOL_INFO) char buf[sizeof(SYMBOL_INFO)+512]{};
        auto *s = (SYMBOL_INFO*)buf; s->SizeOfStruct = sizeof(SYMBOL_INFO); s->MaxNameLen = 500;
        DWORD64 disp = 0;
        std::string name = SymFromAddr(hSym, ip, &disp, s) ? s->Name : "???";
        auto &b = agg[name];
        b.cnt += cnt;
        b.symAddr = s->Address;
        if (disp < b.minDisp) b.minDisp = disp;
        if (disp > b.maxDisp) b.maxDisp = disp;
    }
    std::vector<std::pair<std::string, Bucket>> v(agg.begin(), agg.end());
    std::sort(v.begin(), v.end(), [](auto &a, auto &b){ return a.second.cnt > b.second.cnt; });
    printf("=== Top 40 d3d12.dll Symbols with Displacement Range (TID=%u, pb=%llu / total=%llu = %.2f%%) ===\n",
        gHotTid, (unsigned long long)pbTotal, (unsigned long long)gHotTidTotal,
        gHotTidTotal ? 100.0 * pbTotal / gHotTidTotal : 0.0);
    for (size_t i = 0; i < v.size() && i < 40; ++i) {
        auto &[name, b] = v[i];
        printf("%5llu (%5.2f%%)  [+0x%04llx..+0x%04llx] RVA=0x%06llx  %s\n",
            (unsigned long long)b.cnt, gHotTidTotal ? 100.0*b.cnt/gHotTidTotal : 0.0,
            (unsigned long long)b.minDisp, (unsigned long long)b.maxDisp,
            (unsigned long long)(b.symAddr - gD3d12Base),
            name.substr(0, 76).c_str());
    }
    SymCleanup(hSym);
    return 0;
}
