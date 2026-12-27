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
#include <vector>
#include <map>
#include <algorithm>
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "dbghelp.lib")
static const GUID kPerfInfoGuid = {0xce1dbfb4, 0x137e, 0x4da6, {0x87, 0xb0, 0x3f, 0x59, 0xaa, 0x10, 0x2c, 0xbc}};
static uint64_t gBase = 0, gSize = 0;
static uint32_t gTid = 0;
static std::map<uint64_t, uint64_t> gRvaPage;
static void WINAPI OnEv(PEVENT_RECORD ev) {
    if (!IsEqualGUID(ev->EventHeader.ProviderId, kPerfInfoGuid) || ev->EventHeader.EventDescriptor.Opcode != 46 || ev->UserDataLength < 12) return;
    const uint8_t *d = (const uint8_t*)ev->UserData;
    uint64_t ip=0; uint32_t tid=0; memcpy(&ip, d, 8); memcpy(&tid, d+8, 4);
    if (tid == gTid && ip >= gBase && ip < gBase + gSize) gRvaPage[(ip - gBase) & ~0xFFull]++;
}
int wmain(int argc, wchar_t **argv) {
    gTid = (uint32_t)_wtoi(argv[2]); gBase = wcstoull(argv[3], nullptr, 16); gSize = wcstoull(argv[4], nullptr, 16);
    EVENT_TRACE_LOGFILEW log{}; log.LogFileName = argv[1]; log.ProcessTraceMode = PROCESS_TRACE_MODE_EVENT_RECORD; log.EventRecordCallback = OnEv;
    TRACEHANDLE h = OpenTraceW(&log); ProcessTrace(&h, 1, nullptr, nullptr); CloseTrace(h);
    HANDLE hSym = (HANDLE)0x1234;
    SymSetOptions(SYMOPT_UNDNAME | SYMOPT_DEFERRED_LOADS);
    SymInitializeW(hSym, L"D:\\ProjectBunny-preskin-pr\\build\\release-fast-u\\src\\DirectX12", FALSE);
    SymLoadModuleExW(hSym, nullptr, L"D:\\ProjectBunny-preskin-pr\\build\\release-fast-u\\src\\DirectX12\\d3d12.dll", L"d3d12", gBase, (DWORD)gSize, nullptr, 0);
    std::vector<std::pair<uint64_t, uint64_t>> v(gRvaPage.begin(), gRvaPage.end());
    std::sort(v.begin(), v.end(), [](auto &a, auto &b){ return a.second > b.second; });
    printf("=== Wave 9 Top 30 Hot 256B RVA Clusters (TID=%u) ===\n", gTid);
    for (size_t i = 0; i < v.size() && i < 30; ++i) {
        alignas(SYMBOL_INFO) char buf[sizeof(SYMBOL_INFO)+512]{};
        auto *s = (SYMBOL_INFO*)buf; s->SizeOfStruct = sizeof(SYMBOL_INFO); s->MaxNameLen = 500;
        DWORD64 disp = 0;
        const char *name = SymFromAddr(hSym, gBase + v[i].first, &disp, s) ? s->Name : "???";
        printf("  %4llu  RVA=0x%06llx  (%s + 0x%llx)\n", (unsigned long long)v[i].second, (unsigned long long)v[i].first, name, (unsigned long long)disp);
    }
    SymCleanup(hSym);
    return 0;
}
