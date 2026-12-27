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
#include <algorithm>
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "dbghelp.lib")

static const GUID kPerfInfoGuid = {0xce1dbfb4, 0x137e, 0x4da6, {0x87, 0xb0, 0x3f, 0x59, 0xaa, 0x10, 0x2c, 0xbc}};
static const GUID kImageLoadGuid = {0x2cb15d1d, 0x5fc1, 0x11d2, {0xab, 0xe1, 0x00, 0xa0, 0xc9, 0x11, 0xf5, 0x18}};
static uint64_t gNtBase = 0, gNtSize = 0;
static uint32_t gHotTid = 0;
static uint64_t gHotTidTotal = 0;
static int gPass = 1;
static std::unordered_map<uint64_t, uint64_t> gNtIps;

static void WINAPI OnEvent(PEVENT_RECORD ev) {
    const GUID &g = ev->EventHeader.ProviderId;
    const UCHAR op = ev->EventHeader.EventDescriptor.Opcode;
    if (gPass == 1) {
        if (IsEqualGUID(g, kImageLoadGuid) && (op == 10 || op == 3 || op == 4) && ev->UserDataLength >= 60) {
            const uint8_t *d = (const uint8_t*)ev->UserData;
            uint64_t base=0, sz=0; memcpy(&base, d, 8); memcpy(&sz, d+8, 8);
            for (size_t off = 44; off + 18 <= ev->UserDataLength; off += 2) {
                const wchar_t *ws = (const wchar_t*)(d + off);
                if (wcsstr(ws, L"ntdll.dll")) { gNtBase = base; gNtSize = sz; break; }
            }
        }
        return;
    }
    if (IsEqualGUID(g, kPerfInfoGuid) && op == 46 && ev->UserDataLength >= 12) {
        const uint8_t *d = (const uint8_t*)ev->UserData;
        uint64_t ip=0; uint32_t tid=0;
        memcpy(&ip, d, 8); memcpy(&tid, d+8, 4);
        if (tid == gHotTid) {
            gHotTidTotal++;
            if (gNtBase && ip >= gNtBase && ip < gNtBase + gNtSize) gNtIps[ip]++;
        }
    }
}

int wmain(int argc, wchar_t **argv) {
    if (argc < 3) return 1;
    gHotTid = (uint32_t)_wtoi(argv[2]);
    for (gPass=1; gPass<=2; ++gPass) {
        EVENT_TRACE_LOGFILEW log{}; log.LogFileName = argv[1];
        log.ProcessTraceMode = PROCESS_TRACE_MODE_EVENT_RECORD;
        log.EventRecordCallback = OnEvent;
        TRACEHANDLE h = OpenTraceW(&log); ProcessTrace(&h, 1, nullptr, nullptr); CloseTrace(h);
    }
    HANDLE hSym = (HANDLE)0x1234;
    SymSetOptions(SYMOPT_UNDNAME | SYMOPT_DEFERRED_LOADS);
    SymInitializeW(hSym, L"C:\\Windows\\System32", FALSE);
    SymLoadModuleExW(hSym, nullptr, L"C:\\Windows\\System32\\ntdll.dll", L"ntdll", gNtBase, (DWORD)gNtSize, nullptr, 0);
    std::unordered_map<std::string, uint64_t> agg;
    uint64_t ntTotal = 0;
    for (auto &[ip, cnt] : gNtIps) {
        ntTotal += cnt;
        alignas(SYMBOL_INFO) char buf[sizeof(SYMBOL_INFO)+512]{};
        auto *s = (SYMBOL_INFO*)buf; s->SizeOfStruct = sizeof(SYMBOL_INFO); s->MaxNameLen = 500;
        DWORD64 disp = 0;
        std::string name = SymFromAddr(hSym, ip, &disp, s) ? s->Name : "???";
        agg[name] += cnt;
    }
    std::vector<std::pair<std::string, uint64_t>> v(agg.begin(), agg.end());
    std::sort(v.begin(), v.end(), [](auto &a, auto &b){ return a.second > b.second; });
    printf("=== ntdll.dll Top 25 (TID=%u, ntdll=%llu / total=%llu = %.2f%%) ===\n",
        gHotTid, (unsigned long long)ntTotal, (unsigned long long)gHotTidTotal,
        gHotTidTotal ? 100.0 * ntTotal / gHotTidTotal : 0.0);
    for (size_t i = 0; i < v.size() && i < 25; ++i) {
        printf("  %5llu (%5.2f%% of tid)  %s\n", (unsigned long long)v[i].second,
            gHotTidTotal ? 100.0 * v[i].second / gHotTidTotal : 0.0, v[i].first.c_str());
    }
    SymCleanup(hSym);
    return 0;
}
