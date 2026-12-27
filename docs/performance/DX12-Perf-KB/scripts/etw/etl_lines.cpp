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
static uint64_t gD3d12Base = 0x7ffdb1680000ull, gD3d12Size = 0xd51000ull;
static uint32_t gHotTid = 41408;
static std::unordered_map<uint64_t, uint64_t> gIpCounts;

static void WINAPI OnEvent(PEVENT_RECORD ev) {
    if (!IsEqualGUID(ev->EventHeader.ProviderId, kPerfInfoGuid) || ev->EventHeader.EventDescriptor.Opcode != 46) return;
    if (ev->UserDataLength < 12) return;
    const uint8_t *d = (const uint8_t*)ev->UserData;
    uint64_t ip=0; uint32_t tid=0;
    memcpy(&ip, d, 8); memcpy(&tid, d+8, 4);
    if (tid != gHotTid) return;
    if (ip >= gD3d12Base && ip < gD3d12Base + gD3d12Size) gIpCounts[ip]++;
}

int wmain(int argc, wchar_t **argv) {
    EVENT_TRACE_LOGFILEW log{};
    log.LogFileName = argv[1];
    log.ProcessTraceMode = PROCESS_TRACE_MODE_EVENT_RECORD;
    log.EventRecordCallback = OnEvent;
    TRACEHANDLE h = OpenTraceW(&log);
    ProcessTrace(&h, 1, nullptr, nullptr);
    CloseTrace(h);

    HANDLE hSym = (HANDLE)0x1234;
    SymSetOptions(SYMOPT_UNDNAME | SYMOPT_DEFERRED_LOADS | SYMOPT_LOAD_LINES);
    SymInitializeW(hSym, L"D:\\ProjectBunny-preskin-pr\\build\\release-fast-u\\src\\DirectX12", FALSE);
    SymLoadModuleExW(hSym, nullptr, L"D:\\ProjectBunny-preskin-pr\\build\\release-fast-u\\src\\DirectX12\\d3d12.dll", L"d3d12", gD3d12Base, (DWORD)gD3d12Size, nullptr, 0);

    // Group by (outerSymbol, file:line)
    struct Agg { uint64_t cnt = 0; uint64_t sampleIp = 0; std::string loc; std::string inlines; };
    std::unordered_map<std::string, Agg> byKey;
    for (auto &[ip, cnt] : gIpCounts) {
        alignas(SYMBOL_INFO) char buf[sizeof(SYMBOL_INFO)+512]{};
        auto *s = (SYMBOL_INFO*)buf; s->SizeOfStruct = sizeof(SYMBOL_INFO); s->MaxNameLen = 500;
        DWORD64 disp = 0;
        std::string name = SymFromAddr(hSym, ip, &disp, s) ? s->Name : "???";
        IMAGEHLP_LINE64 line{}; line.SizeOfStruct = sizeof(line); DWORD ldisp=0;
        std::string loc;
        if (SymGetLineFromAddr64(hSym, ip, &ldisp, &line) && line.FileName) {
            std::string f = line.FileName;
            auto p = f.find_last_of("\\/");
            if (p != std::string::npos) f = f.substr(p+1);
            loc = f + ":" + std::to_string(line.LineNumber);
        }
        DWORD inlineFrames = SymAddrIncludeInlineTrace(hSym, ip);
        std::string inl;
        if (inlineFrames > 0) {
            DWORD ctx = 0, fi = 0;
            if (SymQueryInlineTrace(hSym, ip, 0, ip, ip, &ctx, &fi)) {
                for (DWORD k = 0; k < inlineFrames && k < 4; ++k) {
                    alignas(SYMBOL_INFO) char ibuf[sizeof(SYMBOL_INFO)+512]{};
                    auto *isym = (SYMBOL_INFO*)ibuf; isym->SizeOfStruct = sizeof(SYMBOL_INFO); isym->MaxNameLen = 500;
                    DWORD64 idisp=0;
                    if (SymFromInlineContext(hSym, ip, ctx + k, &idisp, isym)) {
                        if (!inl.empty()) inl += " <- ";
                        inl += isym->Name;
                    }
                    IMAGEHLP_LINE64 iline{}; iline.SizeOfStruct = sizeof(iline); DWORD ildisp=0;
                    if (SymGetLineFromInlineContext(hSym, ip, ctx + k, 0, &ildisp, &iline) && iline.FileName) {
                        std::string f = iline.FileName;
                        auto p = f.find_last_of("\\/");
                        if (p != std::string::npos) f = f.substr(p+1);
                        inl += "(" + f + ":" + std::to_string(iline.LineNumber) + ")";
                    }
                }
            }
        }
        std::string key = name + " @ " + loc + (inl.empty() ? "" : " | INL: " + inl);
        auto &a = byKey[key];
        a.cnt += cnt;
        if (!a.sampleIp) a.sampleIp = ip;
    }
    std::vector<std::pair<std::string, uint64_t>> v;
    for (auto &[k, a] : byKey) v.push_back({k, a.cnt});
    std::sort(v.begin(), v.end(), [](auto &a, auto &b){ return a.second > b.second; });
    printf("=== Top 45 Exact File:Line + Inline Callers (TID=41408, denom=25773) ===\n");
    for (size_t i = 0; i < v.size() && i < 45; ++i) {
        printf("%5llu (%5.2f%%)  %s\n", (unsigned long long)v[i].second, 100.0*v[i].second/25773.0, v[i].first.c_str());
    }
    SymCleanup(hSym);
    return 0;
}
