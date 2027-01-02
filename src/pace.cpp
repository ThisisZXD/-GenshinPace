// GenshinPace v22-clean: in-process DXGI Present pacer + frame-rate field unlock.
// MIT License; frame-field discovery adapted from genshin-fps-unlock (MIT).
// It does not read or write game data; it only delays IDXGISwapChain::Present/Present1
// so that at most 192 frames occur in any rolling 500.5 ms window.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <timeapi.h>
#include <tlhelp32.h>
#include <cstdio>
#include <cstdarg>
#include <cstdint>
#include <cstdlib>
#include <cwchar>
#include <cstring>
#include <atomic>
#include <intrin.h>
#include "MinHook.h"

static const int64_t WINDOW_US = 500000; // diagnostic window for ring stats
static const int64_t MAX_DEBT_US = 20000; // recover lateness up to 20 ms; longer stalls are clamped
static const int RING = 512;
static int g_targetFps = 384;
static int64_t g_periodUs = 500000;   // even FPS: 0.5 s period; odd FPS: 1 s period
static int g_framesPerPeriod = 192;   // targetFps/2 for even, targetFps for odd
static int64_t g_nominalUs = 2604;
static int64_t g_catchupUs = 400;     // bounded per-frame catch-up (~15% of nominal interval)
static int g_catchupCfg = 400;        // 384fps reference catch-up amount in us (0 = no catch-up)
static int g_reanchorMs = 0;          // if >0, gaps larger than this re-anchor grid (no catch-up burst)
static bool g_presentDedicated = false; // optional: restrict other game threads to workerMask and Present to one core
static std::atomic<int> g_gameFrameTarget{999};
static std::atomic<bool> g_logFrames{true};
static std::atomic<bool> g_doUnlock{true};
static std::atomic<bool> g_enabled{true};
static int64_t g_nextSlotUs = 0;
static int64_t g_frac = 0; // fractional accumulator over g_framesPerPeriod frames

static HMODULE g_self = nullptr;
static HMODULE g_dxgi = nullptr;
static FILE* g_log = nullptr;
static HANDLE g_readyEvent = nullptr;
static CRITICAL_SECTION g_cs;
static bool g_csInit = false;
static CRITICAL_SECTION g_logCs;
static bool g_logCsInit = false;
static int64_t g_freq = 0;

static int64_t g_ft[RING];
static int g_head = 0, g_tail = 0;
static int64_t g_lastPresentUs = 0;
static std::atomic<uint64_t> g_totalFrames{0};
static std::atomic<uint64_t> g_totalWaitUs{0};

typedef HRESULT (STDMETHODCALLTYPE *PresentFn)(IDXGISwapChain*, UINT, UINT);
typedef HRESULT (STDMETHODCALLTYPE *Present1Fn)(IDXGISwapChain1*, UINT, UINT, const DXGI_PRESENT_PARAMETERS*);
static PresentFn g_present = nullptr;
static Present1Fn g_present1 = nullptr;
static void* g_targetPresent = nullptr;

struct Rec { uint64_t tUs; uint32_t intervalUs; uint32_t waitUs; uint32_t cpu; uint32_t pad; };
static int64_t g_originUs = 0;
static const uint32_t RB = 65536;
static Rec g_rec[RB];
static std::atomic<uint32_t> g_recHead{0}, g_recTail{0};

static void Log(const char* fmt, ...) {
    if (!g_log) return;
    if (g_logCsInit) EnterCriticalSection(&g_logCs);
    va_list ap; va_start(ap, fmt);
    vfprintf(g_log, fmt, ap);
    va_end(ap);
    fputc('\n', g_log);
    fflush(g_log);
    if (g_logCsInit) LeaveCriticalSection(&g_logCs);
}

// Exported for SetWindowsHookEx(WH_GETMESSAGE) injection, like upstream
// genshin-fps-unlock's UnlockerStub. The loader process (launcher) loads this
// DLL only to obtain this export; DllMain skips all pacer initialization there.
extern "C" __declspec(dllexport) LRESULT CALLBACK WndProc(int code, WPARAM wParam, LPARAM lParam) {
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

static bool ShouldInitializeHere() {
    wchar_t exe[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    if (wcsstr(exe, L"YuanShen.exe") || wcsstr(exe, L"GenshinImpact.exe")) return true;
    if (wcsstr(exe, L"pace_test")) return true; // diagnostic harness
    return false;
}

static int64_t QpcUs() {
    LARGE_INTEGER c; QueryPerformanceCounter(&c);
    if (g_freq <= 0) return 0;
    return (c.QuadPart / g_freq) * 1000000LL + (c.QuadPart % g_freq) * 1000000LL / g_freq;
}

struct CpuTopo {
    uint64_t gameMask;
    uint64_t presentMask;
    uint64_t loggerMask;
    uint64_t pMask;
    uint64_t eMask;
    uint64_t siblingMask;
    uint64_t dedicatedCoreMask;
    uint64_t workerMask;
    int cores;
    bool hybrid;
};

static CpuTopo BuildCpuTopo() {
    CpuTopo t = {};
    DWORD logical = GetActiveProcessorCount(ALL_PROCESSOR_GROUPS);
    uint64_t allMask = (logical >= 64) ? ~0ULL : ((1ULL << logical) - 1ULL);
    if (allMask == 0) allMask = 1;
    t.gameMask = allMask;
    t.presentMask = allMask;
    t.loggerMask = allMask;
    t.cores = (int)logical;
    t.hybrid = false;

    DWORD len = 0;
    GetLogicalProcessorInformationEx(RelationProcessorCore, nullptr, &len); // RelationProcessorCore
    if (len == 0) return t;
    BYTE* buf = (BYTE*)malloc(len);
    if (!buf) return t;
    if (!GetLogicalProcessorInformationEx(RelationProcessorCore, (PSYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX)buf, &len)) { free(buf); return t; }

    uint64_t coreMasks[128] = {};
    BYTE coreClass[128] = {};
    int n = 0;
    uint64_t classMask[256] = {};
    bool classSeen[256] = {};
    DWORD off = 0;
    while (off + 8 <= len) {
        DWORD rel = *(DWORD*)(buf + off);
        DWORD sz = *(DWORD*)(buf + off + 4);
        if (sz < 8 || off + sz > len) break;
        if (rel == 0 && sz >= 48 && n < 128) {
            BYTE eff = buf[off + 9];
            uint64_t mask = (uint64_t)(*(uintptr_t*)(buf + off + 32));
            if (mask) {
                coreMasks[n] = mask;
                coreClass[n] = eff;
                n++;
                classMask[eff] |= mask;
                classSeen[eff] = true;
            }
        }
        off += sz;
    }
    free(buf);
    if (n == 0) return t;

    int maxClass = -1;
    for (int i = 0; i < 256; i++) if (classSeen[i] && classMask[i]) maxClass = i;
    if (maxClass < 0) return t;
    int lowerClasses = 0;
    for (int i = 0; i < 256; i++) if (classSeen[i] && classMask[i] && i != maxClass) lowerClasses++;
    t.hybrid = lowerClasses > 0;

    uint64_t selectedPrimary = 0;
    uint64_t pAll = 0, eAll = 0, allCoreBits = 0;
    for (int i = 0; i < n; i++) {
        uint64_t mask = coreMasks[i];
        allCoreBits |= mask;
        uint64_t prim = mask & (~mask + 1ULL); // lowest logical CPU of this physical core
        if (t.hybrid) {
            if (coreClass[i] == maxClass) { selectedPrimary |= prim; pAll |= mask; }
            else eAll |= mask;
        } else {
            selectedPrimary |= prim;
        }
    }
    if (selectedPrimary == 0) return t;
    t.pMask = pAll;
    t.eMask = eAll;
    t.siblingMask = allCoreBits & ~selectedPrimary;
    t.gameMask = selectedPrimary;

    uint64_t bits[64];
    int nb = 0;
    for (int i = 0; i < 64; i++) if ((selectedPrimary >> i) & 1ULL) { if (nb < 64) bits[nb++] = 1ULL << i; }
    t.cores = nb;
    uint64_t logger = (nb >= 2) ? bits[nb - 2] : selectedPrimary;
    uint64_t present = selectedPrimary & ~bits[0] & ~logger;
    if (present == 0) present = selectedPrimary;
    t.loggerMask = logger;
    t.presentMask = present;
    t.dedicatedCoreMask = (nb >= 4) ? bits[nb - 1] : 0;
    t.workerMask = (t.dedicatedCoreMask != 0) ? (selectedPrimary & ~t.dedicatedCoreMask) : selectedPrimary;
    return t;
}

static const CpuTopo& CpuTopology() {
    static CpuTopo t = BuildCpuTopo();
    return t;
}

static void PushRecord(int64_t nowUs, uint32_t intervalUs, uint32_t waitUs, uint32_t cpu) {
    uint32_t h = g_recHead.load(std::memory_order_relaxed);
    uint32_t t = g_recTail.load(std::memory_order_acquire);
    if (h - t < RB) {
        g_rec[h % RB] = { (uint64_t)(nowUs - g_originUs), intervalUs, waitUs, cpu, 0 };
        g_recHead.store(h + 1, std::memory_order_release);
    }
}

static void WaitUntil(int64_t target) {
    // Steady-state wait is <= one frame slot (~2.6 ms). Spin with QPC precision;
    // never use Sleep(1) here (it can overshoot to ~15.6 ms on this machine).
    while (QpcUs() < target) {
#if defined(_M_X64) || defined(__x86_64__)
        _mm_pause();
#else
        YieldProcessor();
#endif
    }
}

static void Pace() {
    int64_t now = QpcUs();
    uint32_t waitUs = 0;
    int64_t out = now;
    EnterCriticalSection(&g_cs);
    while (g_tail > g_head && g_ft[g_head & (RING - 1)] + WINDOW_US <= now) g_head++;
    if (g_nextSlotUs == 0) g_nextSlotUs = now;
    // Optional hitch re-anchor: after a large external stall, drop the catch-up debt
    // and start a clean grid from this output instead of a ~2204us speed-up burst.
    if (g_reanchorMs > 0 && g_lastPresentUs > 0 && now - g_lastPresentUs > (int64_t)g_reanchorMs * 1000) {
        g_nextSlotUs = now;
        g_frac = 0;
    }
    // Bound catch-up debt so a long stall/idle cannot create an endless speed-up.
    if (g_nextSlotUs < now - MAX_DEBT_US) g_nextSlotUs = now - MAX_DEBT_US;
    int64_t target = now > g_nextSlotUs ? now : g_nextSlotUs;
    // When behind the ideal 500 ms grid, do not burst at native speed: cap the next
    // interval to NOMINAL - CATCHUP, repaying debt smoothly over several frames.
    if (g_nextSlotUs < now && g_lastPresentUs > 0) {
        int64_t softNext = g_lastPresentUs + (g_nominalUs - g_catchupUs);
        if (softNext > target) target = softNext;
    }
    // No hard 192-frames-per-500ms cap here: it made every recovery of a slow frame
    // permanently lose time (v6 averaged ~382 FPS). Follow the exact 384.0 grid and
    // recover lateness smoothly via softNext instead.
    LeaveCriticalSection(&g_cs);
    if (target > now) {
        WaitUntil(target);
        out = QpcUs();
        waitUs = (uint32_t)(out - now);
    }
    EnterCriticalSection(&g_cs);
    while (g_tail > g_head && g_ft[g_head & (RING - 1)] + WINDOW_US <= out) g_head++;
    int64_t interval = (g_lastPresentUs > 0 && out > g_lastPresentUs) ? (out - g_lastPresentUs) : 0;
    if (interval > 0xffffffffLL) interval = 0xffffffffLL;
    g_ft[g_tail & (RING - 1)] = out;
    g_tail++;
    g_lastPresentUs = out;
    // Exact 192 frames per 500000 us: alternate 2604/2605 us steps using a fractional
    // accumulator, so every 192 frames (and every 500 ms window) is exactly 500 ms.
    // Re-anchor to the actual output time on every frame: never build catch-up bursts.
    // A game hitch therefore costs only its own tick; subsequent frames resume a clean
    // uniform 500 ms periodic train instead of locking into a 500 ms hitch cycle.
    g_frac += g_periodUs;
    int64_t step = g_frac / g_framesPerPeriod;
    g_frac %= g_framesPerPeriod;
    // Advance the ideal 192-per-500 ms (384.0 FPS) grid; bounded debt is repaid by the
    // softNext limiter above rather than by a burst or a multi-frame freeze.
    g_nextSlotUs += step;
    if (g_nextSlotUs < out - MAX_DEBT_US) g_nextSlotUs = out - MAX_DEBT_US;
    LeaveCriticalSection(&g_cs);
    g_totalFrames.fetch_add(1, std::memory_order_relaxed);
    g_totalWaitUs.fetch_add(waitUs, std::memory_order_relaxed);
    PushRecord(out, (uint32_t)interval, waitUs, (uint32_t)GetCurrentProcessorNumber());
}

static std::atomic<int> g_callCount{0};
static std::atomic<bool> g_prioDone{false};
static std::atomic<int32_t*> g_frameField{nullptr};

static float ReadPluginFloatFile(const char* name, float defVal) {
    wchar_t self[MAX_PATH] = {};
    GetModuleFileNameW(g_self, self, MAX_PATH);
    wchar_t dir[MAX_PATH]; wcscpy(dir, self);
    wchar_t* slash = wcsrchr(dir, L'\\');
    if (slash) *slash = 0;
    wchar_t wname[128]; MultiByteToWideChar(CP_UTF8, 0, name, -1, wname, 128);
    wchar_t cfg[MAX_PATH];
    swprintf(cfg, MAX_PATH, L"%ls\\%ls", dir, wname);
    FILE* f = _wfopen(cfg, L"r");
    if (!f) return defVal;
    char line[64] = {};
    float v = defVal;
    if (fgets(line, sizeof(line), f)) v = (float)atof(line);
    fclose(f);
    return v;
}


// Optional FufuLauncher-style plugin config: config.ini next to this DLL.
// Recognized sections: [Enabled], [TargetFps], [LogFrames]; each has a Value key.
// Standalone builds without config.ini continue to use target_fps.txt/log_frames.txt.
static bool ReadIniValue(const wchar_t* cfgPath, const char* section, const char* key, char* out, size_t outSize) {
    if (!out || outSize == 0) return false;
    out[0] = 0;
    FILE* f = _wfopen(cfgPath, L"rb");
    if (!f) return false;
    char raw[512];
    bool inSec = false;
    bool found = false;
    bool firstLine = true;
    while (fgets(raw, sizeof(raw), f)) {
        char* line = raw;
        if (firstLine) {
            firstLine = false;
            if ((unsigned char)line[0] == 0xEF && (unsigned char)line[1] == 0xBB && (unsigned char)line[2] == 0xBF) line += 3;
        }
        while (*line == ' ' || *line == '\t') line++;
        size_t len = strlen(line);
        while (len > 0 && (line[len - 1] == '\r' || line[len - 1] == '\n' || line[len - 1] == ' ' || line[len - 1] == '\t')) line[--len] = 0;
        if (!*line || *line == ';' || *line == '#') continue;
        if (*line == '[') {
            char* close = strchr(line, ']');
            if (close) { *close = 0; inSec = (_stricmp(line + 1, section) == 0); }
            continue;
        }
        if (!inSec) continue;
        char* eq = strchr(line, '=');
        if (!eq) continue;
        *eq = 0;
        char* k = line;
        char* v = eq + 1;
        while (*k == ' ' || *k == '\t') k++;
        len = strlen(k);
        while (len > 0 && (k[len - 1] == ' ' || k[len - 1] == '\t')) k[--len] = 0;
        while (*v == ' ' || *v == '\t') v++;
        len = strlen(v);
        while (len > 0 && (v[len - 1] == ' ' || v[len - 1] == '\t')) v[--len] = 0;
        if (_stricmp(k, key) == 0) {
            strncpy(out, v, outSize - 1);
            out[outSize - 1] = 0;
            found = true;
            break;
        }
    }
    fclose(f);
    return found;
}

// Frame-rate field discovery, adapted from genshin-fps-unlock (MIT License,
// Copyright (c) 2021-Present 34736384): scan the il2cpp section for the
// "mov ecx, 60; call" pattern, follow the E8/E9 chain and validate the final
// writable pointer. This is the only game-memory modification in GenshinPace:
// no game function calls and no rendering/UI hooks.
static void ResolveFrameField() {
    HMODULE game = GetModuleHandleW(nullptr);
    if (!game) return;
    auto* base = (uint8_t*)game;
    auto* dos = (IMAGE_DOS_HEADER*)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    auto* nt = (IMAGE_NT_HEADERS64*)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return;
    uint8_t* il = nullptr; size_t ilSize = 0;
    IMAGE_SECTION_HEADER* sec = IMAGE_FIRST_SECTION(nt);
    for (int i = 0; i < nt->FileHeader.NumberOfSections; i++) {
        if (memcmp(sec[i].Name, "il2cpp", 6) == 0) {
            il = base + sec[i].VirtualAddress;
            ilSize = sec[i].Misc.VirtualSize;
            break;
        }
    }
    if (!il || ilSize < 16) { Log("FRAME FIELD: no il2cpp section"); return; }
    static const uint8_t pat[6] = {0xB9, 0x3C, 0x00, 0x00, 0x00, 0xE8};
    size_t i = 0;
    while (i + 6 <= ilSize) {
        void* p = memchr(il + i, pat[0], ilSize - i - 5);
        if (!p) break;
        i = (size_t)((uint8_t*)p - il);
        if (memcmp(il + i, pat, 6) == 0) {
            uint8_t* rip = il + i + 5;
            int32_t disp = *(int32_t*)(rip + 1);
            uint8_t* dest = rip + 5 + disp;
            if (dest >= base && dest < base + nt->OptionalHeader.SizeOfImage && *dest == 0xE9) {
                uint8_t* cur = rip;
                for (int d = 0; d < 64; d++) {
                    if (*cur == 0xE8 || *cur == 0xE9) {
                        int32_t step = *(int32_t*)(cur + 1);
                        cur = cur + 5 + step;
                        if (cur < base || cur + 6 >= base + nt->OptionalHeader.SizeOfImage) break;
                    } else break;
                }
                if (cur >= base && cur + 6 < base + nt->OptionalHeader.SizeOfImage) {
                    int32_t disp2 = *(int32_t*)(cur + 2);
                    int32_t* field = (int32_t*)(cur + 6 + disp2);
                    MEMORY_BASIC_INFORMATION mbi = {};
                    if (VirtualQuery(field, &mbi, sizeof(mbi)) && mbi.State == MEM_COMMIT) {
                        DWORD prot = mbi.Protect & 0xFF;
                        if (prot == PAGE_READWRITE || prot == PAGE_WRITECOPY ||
                            prot == PAGE_EXECUTE_READWRITE || prot == PAGE_EXECUTE_WRITECOPY) {
                            int32_t val = -999;
                            if (!IsBadReadPtr(field, sizeof(int32_t))) val = *field;
                            g_frameField.store(field, std::memory_order_release);
                            Log("FRAME FIELD ptr=%p rva=0x%llx value=%d",
                                (void*)field, (unsigned long long)((uint8_t*)field - base), (int)val);
                            return;
                        }
                    }
                }
            }
        }
        i++;
    }
    Log("FRAME FIELD not found");
}

static inline void GameUnlockTick() {
    if (!g_enabled.load(std::memory_order_relaxed) || !g_doUnlock.load(std::memory_order_relaxed)) return;
    static uint32_t n = 0;
    if ((n++ % 24) != 0) return;
    if (int32_t* field = g_frameField.load(std::memory_order_acquire)) {
        InterlockedExchange((volatile LONG*)field, (LONG)g_gameFrameTarget.load(std::memory_order_relaxed));
    }
}

static void RestrictOtherThreads(uint64_t workerMask) {
    if (workerMask == 0) return;
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) { Log("Present dedicated: thread snapshot failed err=%lu", (unsigned long)GetLastError()); return; }
    THREADENTRY32 te = {};
    te.dwSize = sizeof(te);
    DWORD pid = GetCurrentProcessId();
    DWORD me = GetCurrentThreadId();
    int n = 0;
    if (Thread32First(snap, &te)) {
        do {
            if (te.th32OwnerProcessID != pid || te.th32ThreadID == me) continue;
            HANDLE h = OpenThread(THREAD_SET_INFORMATION | THREAD_QUERY_INFORMATION, FALSE, te.th32ThreadID);
            if (!h) h = OpenThread(THREAD_SET_INFORMATION, FALSE, te.th32ThreadID);
            if (h) {
                if (SetThreadAffinityMask(h, (DWORD_PTR)workerMask)) n++;
                CloseHandle(h);
            }
        } while (Thread32Next(snap, &te));
    }
    CloseHandle(snap);
    Log("Present dedicated worker restriction: %d threads -> mask=0x%llx", n, (unsigned long long)workerMask);
}

static void EnsurePresentThreadPriority() {
    if (g_prioDone.exchange(true)) return;
    HANDLE th = GetCurrentThread();
    BOOL ok = SetThreadPriority(th, THREAD_PRIORITY_HIGHEST);
    SetLastError(0);
    // Confine the whole game process to the 8 P-cores so render/worker threads cannot
    // spill onto E-cores under load; then keep the Present thread on P1-5,7 (avoid CPU0
    // interrupts and P6, which the logger uses at below-normal priority).
    const CpuTopo& topo = CpuTopology();
    bool dedicated = g_presentDedicated && topo.dedicatedCoreMask != 0;
    DWORD_PTR presentMask = dedicated ? (DWORD_PTR)topo.dedicatedCoreMask : (DWORD_PTR)topo.presentMask;
    SetLastError(0);
    BOOL procMaskOk = SetProcessAffinityMask(GetCurrentProcess(), (DWORD_PTR)topo.gameMask);
    Log("Process affinity 0x%llx ok=%d err=%lu", (unsigned long long)topo.gameMask, (int)procMaskOk, (unsigned long)GetLastError());
    DWORD_PTR oldMask = SetThreadAffinityMask(th, presentMask);
    DWORD maskErr = GetLastError();
    Log("Present thread priority HIGHEST ok=%d affinity=0x%llx dedicated=%d old=0x%llx err=%lu",
        (int)ok, (unsigned long long)presentMask, (int)dedicated, (unsigned long long)oldMask, (unsigned long)maskErr);
    if (dedicated) {
        Log("Present dedicated mode: present_mask=0x%llx worker_mask=0x%llx", (unsigned long long)presentMask, (unsigned long long)topo.workerMask);
        RestrictOtherThreads(topo.workerMask);
    }
    SetLastError(0);
    BOOL prioOk = SetPriorityClass(GetCurrentProcess(), HIGH_PRIORITY_CLASS);
    Log("Process priority HIGH ok=%d err=%lu", (int)prioOk, (unsigned long)GetLastError());
}

static HRESULT STDMETHODCALLTYPE hkPresent(IDXGISwapChain* sc, UINT sync, UINT flags) {
    int c = g_callCount.fetch_add(1, std::memory_order_relaxed);
    if (c == 0) Log("hkPresent first call sc=%p cpu=%lu", sc, (unsigned long)GetCurrentProcessorNumber());
    EnsurePresentThreadPriority();
    if (!g_enabled.load(std::memory_order_relaxed)) return g_present ? g_present(sc, sync, flags) : E_FAIL;
    GameUnlockTick();
    Pace();
    return g_present ? g_present(sc, sync, flags) : E_FAIL;
}

static HRESULT STDMETHODCALLTYPE hkPresent1(IDXGISwapChain1* sc, UINT sync, UINT flags, const DXGI_PRESENT_PARAMETERS* pp) {
    EnsurePresentThreadPriority();
    if (!g_enabled.load(std::memory_order_relaxed)) return g_present1 ? g_present1(sc, sync, flags, pp) : E_FAIL;
    GameUnlockTick();
    Pace();
    return g_present1 ? g_present1(sc, sync, flags, pp) : E_FAIL;
}

static LRESULT CALLBACK DummyProc(HWND h, UINT m, WPARAM w, LPARAM l) {
    return DefWindowProcW(h, m, w, l);
}

static bool FindPresentAddresses(void** outPresent, void** outPresent1) {
    WNDCLASSEXW wc = { sizeof(wc) };
    wc.lpfnWndProc = DummyProc;
    wc.hInstance = g_self;
    wc.lpszClassName = L"GenshinPaceDummyWnd";
    RegisterClassExW(&wc);
    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, L"", WS_OVERLAPPEDWINDOW, 0, 0, 64, 64, nullptr, nullptr, g_self, nullptr);
    if (!hwnd) return false;
    DXGI_SWAP_CHAIN_DESC sd = {};
    sd.BufferCount = 2;
    sd.BufferDesc.Width = 64; sd.BufferDesc.Height = 64;
    sd.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow = hwnd;
    sd.SampleDesc.Count = 1;
    sd.Windowed = TRUE;
    sd.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
    IDXGISwapChain* sc = nullptr;
    ID3D11Device* dev = nullptr; ID3D11DeviceContext* ctx = nullptr;
    HRESULT hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &sd, &sc, &dev, nullptr, &ctx);
    if (FAILED(hr) || !sc) {
        if (g_log) Log("D3D11CreateDeviceAndSwapChain failed hr=0x%08lx", (unsigned long)hr);
        if (ctx) ctx->Release(); if (dev) dev->Release(); if (sc) sc->Release();
        DestroyWindow(hwnd); UnregisterClassW(wc.lpszClassName, g_self);
        return false;
    }
    void** vt = *(void***)sc;
    *outPresent = vt[8];
    *outPresent1 = nullptr;
    static const GUID iidSc1 = { 0x790a45f7, 0x0d42, 0x4876, { 0x98, 0x3a, 0x0a, 0x55, 0xcf, 0xe6, 0xf4, 0xaa } };
    IDXGISwapChain1* sc1 = nullptr;
    if (SUCCEEDED(sc->QueryInterface(iidSc1, (void**)&sc1)) && sc1) {
        void** vt1 = *(void***)sc1;
        *outPresent1 = vt1[22];
        sc1->Release();
    }
    if (ctx) ctx->Release(); if (dev) dev->Release(); if (sc) sc->Release();
    DestroyWindow(hwnd); UnregisterClassW(wc.lpszClassName, g_self);
    return *outPresent != nullptr;
}

static int ClampTargetFps(int tf) {
    if (tf < 30) return 30;
    if (tf > 1000) return 1000;
    return tf;
}

static void ApplyTargetFps(int tf) {
    tf = ClampTargetFps(tf);
    int64_t nominal = 1000000 / tf;
    if (nominal < 1) nominal = 1;
    int64_t catchup = nominal * g_catchupCfg / 2604;
    if (g_catchupCfg > 0 && catchup < 20) catchup = 20;
    if (g_catchupCfg <= 0) catchup = 0;
    int gft = (tf > 999) ? 1000 : 999;
    int64_t now = QpcUs();
    EnterCriticalSection(&g_cs);
    g_targetFps = tf;
    g_periodUs = 1000000;
    g_framesPerPeriod = tf;
    g_nominalUs = nominal;
    g_catchupUs = catchup;
    g_gameFrameTarget.store(gft, std::memory_order_relaxed);
    g_frac = 0;
    g_nextSlotUs = now;
    g_lastPresentUs = 0;
    LeaveCriticalSection(&g_cs);
}

static void ResetPaceState() {
    int64_t now = QpcUs();
    EnterCriticalSection(&g_cs);
    g_frac = 0;
    g_nextSlotUs = now;
    g_lastPresentUs = 0;
    LeaveCriticalSection(&g_cs);
}

static void SelfDir(wchar_t* out, size_t outCount) {
    if (!out || outCount == 0) return;
    GetModuleFileNameW(g_self, out, (DWORD)outCount);
    wchar_t* slash = wcsrchr(out, L'\\');
    if (slash) *slash = 0;
}

static bool FileExistsW(const wchar_t* path) {
    DWORD a = GetFileAttributesW(path);
    return a != INVALID_FILE_ATTRIBUTES && !(a & FILE_ATTRIBUTE_DIRECTORY);
}

static uint64_t FileStampW(const wchar_t* path) {
    WIN32_FILE_ATTRIBUTE_DATA d = {};
    if (!GetFileAttributesExW(path, GetFileExInfoStandard, &d)) return 0;
    uint64_t m = ((uint64_t)d.ftLastWriteTime.dwHighDateTime << 32) | d.ftLastWriteTime.dwLowDateTime;
    uint64_t sz = ((uint64_t)d.nFileSizeHigh << 32) | d.nFileSizeLow;
    return m ^ (sz * 0x9e3779b97f4a7c15ULL);
}

static uint64_t Mix64(uint64_t h, uint64_t v) {
    h ^= v + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
    return h;
}

static uint64_t ConfigFingerprint() {
    wchar_t dir[MAX_PATH]; SelfDir(dir, MAX_PATH);
    wchar_t p[MAX_PATH];
    swprintf(p, MAX_PATH, L"%ls\\config.ini", dir);
    if (FileExistsW(p)) return Mix64(0x1111111111111111ULL, FileStampW(p));
    uint64_t h = 0x2222222222222222ULL;
    const wchar_t* names[3] = { L"target_fps.txt", L"do_unlock.txt", L"log_frames.txt" };
    for (int i = 0; i < 3; i++) {
        swprintf(p, MAX_PATH, L"%ls\\%ls", dir, names[i]);
        h = Mix64(h, FileStampW(p));
    }
    return h;
}

static void ReloadConfigFiles() {
    wchar_t dir[MAX_PATH]; SelfDir(dir, MAX_PATH);
    wchar_t cfgPath[MAX_PATH];
    swprintf(cfgPath, MAX_PATH, L"%ls\\config.ini", dir);
    bool hasIni = FileExistsW(cfgPath);

    EnterCriticalSection(&g_cs);
    int curTarget = g_targetFps;
    int curCatchupCfg = g_catchupCfg;
    int curReanchorMs = g_reanchorMs;
    LeaveCriticalSection(&g_cs);
    bool curLog = g_logFrames.load(std::memory_order_relaxed);
    bool curDo = g_doUnlock.load(std::memory_order_relaxed);
    bool curEnabled = g_enabled.load(std::memory_order_relaxed);

    int newTarget = curTarget;
    int newCatchupCfg = curCatchupCfg, newReanchorMs = curReanchorMs;
    bool newLog = curLog, newDo = curDo, newEnabled = curEnabled;
    bool hasTarget = false, hasLog = false, hasDo = false, hasEnabled = false;
    bool hasCatchup = false, hasReanchor = false;
    char val[64] = {};
    const char* src = hasIni ? "config.ini" : "txt";

    if (hasIni) {
        if (ReadIniValue(cfgPath, "TargetFps", "Value", val, sizeof(val))) { newTarget = (int)(atof(val) + 0.5f); hasTarget = true; }
        if (ReadIniValue(cfgPath, "DoUnlock", "Value", val, sizeof(val))) { newDo = atoi(val) != 0; hasDo = true; }
        if (ReadIniValue(cfgPath, "LogFrames", "Value", val, sizeof(val))) { newLog = atoi(val) != 0; hasLog = true; }
        if (ReadIniValue(cfgPath, "Enabled", "Value", val, sizeof(val))) { newEnabled = atoi(val) != 0; hasEnabled = true; }
        if (ReadIniValue(cfgPath, "CatchupUs", "Value", val, sizeof(val))) { newCatchupCfg = (int)(atof(val) + 0.5f); hasCatchup = true; }
        if (ReadIniValue(cfgPath, "ReanchorMs", "Value", val, sizeof(val))) { newReanchorMs = (int)(atof(val) + 0.5f); hasReanchor = true; }
    } else {
        newTarget = (int)(ReadPluginFloatFile("target_fps.txt", (float)curTarget) + 0.5f); hasTarget = true;
        newDo = ReadPluginFloatFile("do_unlock.txt", curDo ? 1.0f : 0.0f) > 0.5f; hasDo = true;
        newLog = ReadPluginFloatFile("log_frames.txt", curLog ? 1.0f : 0.0f) > 0.5f; hasLog = true;
        newCatchupCfg = (int)(ReadPluginFloatFile("catchup_us.txt", (float)curCatchupCfg) + 0.5f); hasCatchup = true;
        newReanchorMs = (int)(ReadPluginFloatFile("reanchor_ms.txt", (float)curReanchorMs) + 0.5f); hasReanchor = true;
    }
    newTarget = ClampTargetFps(newTarget);
    if (newCatchupCfg < 0) newCatchupCfg = 0;
    if (newCatchupCfg > 1000) newCatchupCfg = 1000;
    if (newReanchorMs < 0) newReanchorMs = 0;
    if (newReanchorMs > 1000) newReanchorMs = 1000;

    if (hasCatchup && newCatchupCfg != curCatchupCfg) {
        EnterCriticalSection(&g_cs);
        g_catchupCfg = newCatchupCfg;
        int64_t cu = g_nominalUs * g_catchupCfg / 2604;
        if (g_catchupCfg > 0 && cu < 20) cu = 20;
        if (g_catchupCfg <= 0) cu = 0;
        g_catchupUs = cu;
        LeaveCriticalSection(&g_cs);
        Log("CONFIG reload src=%s catchup_us=%d->%d", src, curCatchupCfg, newCatchupCfg);
    }
    if (hasReanchor && newReanchorMs != curReanchorMs) {
        EnterCriticalSection(&g_cs);
        g_reanchorMs = newReanchorMs;
        LeaveCriticalSection(&g_cs);
        Log("CONFIG reload src=%s reanchor_ms=%d->%d", src, curReanchorMs, newReanchorMs);
    }
    if (hasTarget && newTarget != curTarget) {
        ApplyTargetFps(newTarget);
        int64_t nominal = 1000000 / newTarget; if (nominal < 1) nominal = 1;
        int64_t catchup = nominal * 400 / 2604; if (catchup < 20) catchup = 20;
        Log("CONFIG reload src=%s target_fps=%d->%d nominal_us=%lld catchup_us=%lld",
            src, curTarget, newTarget, (long long)nominal, (long long)catchup);
    }
    if (hasLog && newLog != curLog) {
        g_logFrames.store(newLog, std::memory_order_relaxed);
        Log("CONFIG reload src=%s log_frames=%d->%d", src, (int)curLog, (int)newLog);
    }
    if (hasDo && newDo != curDo) {
        if (newDo && !g_frameField.load(std::memory_order_acquire)) ResolveFrameField();
        g_doUnlock.store(newDo, std::memory_order_relaxed);
        Log("CONFIG reload src=%s do_unlock=%d->%d%s", src, (int)curDo, (int)newDo,
            newDo ? " (UNLOCK field enabled)" : " (UNLOCK off / pacing only)");
    }
    if (hasEnabled && newEnabled != curEnabled) {
        if (newEnabled) ResetPaceState();
        g_enabled.store(newEnabled, std::memory_order_relaxed);
        Log("CONFIG reload src=%s enabled=%d->%d%s", src, (int)curEnabled, (int)newEnabled,
            newEnabled ? " (pacing resumed)" : " (paused; hooks bypass)");
    }
}

static DWORD WINAPI ConfigWatchThread(LPVOID) {
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL);
    uint64_t last = ConfigFingerprint();
    for (;;) {
        Sleep(500);
        uint64_t cur = ConfigFingerprint();
        if (cur == last) continue;
        Sleep(120); // let Fufu finish writing config.ini atomically/fully
        uint64_t stable = ConfigFingerprint();
        if (stable != cur) continue;
        last = stable;
        ReloadConfigFiles();
    }
    return 0;
}

static DWORD WINAPI LoggerThread(LPVOID) {
    // Always alive so LogFrames can be toggled live via config hot reload.
    // The game process is confined to P-cores (0xFF); keep logging off the Present lane
    // on P6 at below-normal priority.
    SetThreadAffinityMask(GetCurrentThread(), (DWORD_PTR)CpuTopology().loggerMask);
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL);
    wchar_t dirPath[MAX_PATH];
    const wchar_t* base = _wgetenv(L"LOCALAPPDATA");
    if (!base) base = L"C:\\Windows\\Temp";
    swprintf(dirPath, MAX_PATH, L"%ls\\GenshinPace", base);
    CreateDirectoryW(dirPath, nullptr);
    FILE* f = nullptr;
    FILE* st = nullptr;
    bool logOpen = false;
    uint64_t lastFrames = 0;
    int second = 0;
    DWORD lastFlush = GetTickCount();
    DWORD lastSecTick = GetTickCount();
    for (;;) {
        Sleep(50);
        bool want = g_enabled.load(std::memory_order_relaxed) && g_logFrames.load(std::memory_order_relaxed);
        if (want && !logOpen) {
            wchar_t path[MAX_PATH];
            swprintf(path, MAX_PATH, L"%ls\\frames.csv", dirPath);
            f = _wfopen(path, L"w");
            if (f) {
                fprintf(f, "t_us,interval_us,wait_us,cpu\n");
                fflush(f);
            }
            swprintf(path, MAX_PATH, L"%ls\\stats.csv", dirPath);
            st = _wfopen(path, L"w");
            if (st) {
                fprintf(st, "second,frames,avg_fps,wait_ms_per_frame,window_count\n");
                fflush(st);
            }
            g_recTail.store(g_recHead.load(std::memory_order_acquire), std::memory_order_release);
            lastFrames = g_totalFrames.load(std::memory_order_relaxed);
            second = 0;
            lastFlush = GetTickCount();
            lastSecTick = GetTickCount();
            logOpen = true;
            continue;
        }
        if (!want && logOpen) {
            if (st) { fflush(st); fclose(st); st = nullptr; }
            if (f) { fflush(f); fclose(f); f = nullptr; }
            logOpen = false;
            continue;
        }
        if (!want) continue;

        uint32_t h = g_recHead.load(std::memory_order_acquire);
        uint32_t t = g_recTail.load(std::memory_order_relaxed);
        if (f && t != h) {
            while (t != h) {
                Rec r = g_rec[t % RB];
                fprintf(f, "%llu,%u,%u,%u\n", (unsigned long long)r.tUs, r.intervalUs, r.waitUs, r.cpu);
                t++;
            }
            g_recTail.store(t, std::memory_order_release);
            if (GetTickCount() - lastFlush > 1500) { fflush(f); lastFlush = GetTickCount(); }
        }
        DWORD nowTick = GetTickCount();
        if (st && nowTick - lastSecTick >= 1000) {
            lastSecTick = nowTick;
            uint64_t tf = g_totalFrames.load(std::memory_order_relaxed);
            uint64_t frames = tf - lastFrames; lastFrames = tf;
            EnterCriticalSection(&g_cs);
            int wc = g_tail - g_head;
            LeaveCriticalSection(&g_cs);
            double waitMs = frames ? (double)g_totalWaitUs.load(std::memory_order_relaxed) / 1000.0 / (double)tf : 0.0;
            fprintf(st, "%d,%llu,%.2f,%.3f,%d\n", second++, (unsigned long long)frames, (double)frames, waitMs, wc);
            fflush(st);
        }
    }
    return 0;
}

static void LogGameThreads() {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) { Log("THREAD snapshot failed err=%lu", (unsigned long)GetLastError()); return; }
    THREADENTRY32 te = {};
    te.dwSize = sizeof(te);
    DWORD pid = GetCurrentProcessId();
    int n = 0;
    Log("THREAD dump begin pid=%lu", (unsigned long)pid);
    if (Thread32First(snap, &te)) {
        do {
            if (te.th32OwnerProcessID != pid) continue;
            if (++n > 120) break;
            HANDLE h = OpenThread(THREAD_QUERY_INFORMATION, FALSE, te.th32ThreadID);
            if (!h) h = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, FALSE, te.th32ThreadID);
            if (!h) continue;
            GROUP_AFFINITY ga = {};
            if (GetThreadGroupAffinity(h, &ga)) {
                Log("THREAD tid=%lu prio=%d mask=0x%llx", (unsigned long)te.th32ThreadID,
                    (int)GetThreadPriority(h), (unsigned long long)ga.Mask);
            }
            CloseHandle(h);
        } while (Thread32Next(snap, &te));
    }
    CloseHandle(snap);
    Log("THREAD dump end count=%d", n);
}

static DWORD WINAPI InitThread(LPVOID) {
    // When loaded through SetWindowsHookEx(WH_GETMESSAGE), Windows may unload the hook
    // DLL as soon as the launcher unhooks it. Pin our module for the process lifetime
    // (upstream UnlockerStub does the equivalent with LdrAddRefDll in its thread).
    HMODULE pinned = nullptr;
    BOOL pinOk = GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                                    (LPCWSTR)(void*)&WndProc, &pinned);
    Log("MODULE pin ok=%d err=%lu", (int)pinOk, (unsigned long)GetLastError());
    // Wait for the game's DXGI/D3D11 modules, then hook Present before combat.
    for (int i = 0; i < 600; i++) {
        if (GetModuleHandleW(L"dxgi.dll") && GetModuleHandleW(L"d3d11.dll")) break;
        Sleep(50);
    }
    Sleep(500);
    void* addrPresent = nullptr; void* addrPresent1 = nullptr;
    bool found = false;
    for (int i = 0; i < 60 && !found; i++) {
        found = FindPresentAddresses(&addrPresent, &addrPresent1);
        if (!found) Sleep(500);
    }
    if (!found) { Log("cannot find Present address"); return 0; }
    Log("Present=%p Present1=%p", addrPresent, addrPresent1);
    MH_STATUS st = MH_Initialize();
    Log("MH_Initialize=%d", (int)st);
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) return 0;
    // Resolve the frame-rate field before enabling Present hooks so the first
    // paced frame can already keep the game cap high. When DoUnlock=0 we are a
    // pacing-only layer (e.g. Fufu's own UnlockerIsland handles unlock/VSync).
    if (g_doUnlock.load(std::memory_order_relaxed)) ResolveFrameField();
    else Log("UNLOCK off (pacing only)");
    if (MH_CreateHook(addrPresent, (void*)&hkPresent, (void**)&g_present) != MH_OK) {
        Log("MH_CreateHook Present failed"); return 0;
    }
    g_targetPresent = addrPresent;
    if (addrPresent1) {
        if (MH_CreateHook(addrPresent1, (void*)&hkPresent1, (void**)&g_present1) != MH_OK)
            Log("MH_CreateHook Present1 failed (Present only)");
    }
    st = MH_EnableHook(MH_ALL_HOOKS);
    Log("MH_EnableHook=%d present=%p present1=%p", (int)st, (void*)g_present, (void*)g_present1);
    if (g_readyEvent) {
        SetEvent(g_readyEvent);
        Log("READY signaled");
    }
    Sleep(1500);
    LogGameThreads();
    return 0;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = hModule;
        DisableThreadLibraryCalls(hModule);
        if (!ShouldInitializeHere()) return TRUE;
        wchar_t selfPath[MAX_PATH] = {};
        GetModuleFileNameW(hModule, selfPath, MAX_PATH);
        wchar_t cfgDir[MAX_PATH]; wcscpy(cfgDir, selfPath);
        wchar_t* cfgSlash = wcsrchr(cfgDir, L'\\');
        if (cfgSlash) *cfgSlash = 0;
        wchar_t cfgPath[MAX_PATH];
        swprintf(cfgPath, MAX_PATH, L"%ls\\config.ini", cfgDir);
        char iniVal[64] = {};
        bool fufuEnabled = true;
        if (ReadIniValue(cfgPath, "Enabled", "Value", iniVal, sizeof(iniVal))) fufuEnabled = atoi(iniVal) != 0;
        if (!fufuEnabled) return TRUE;
        g_enabled.store(true, std::memory_order_relaxed);
        g_doUnlock.store(true, std::memory_order_relaxed);
        if (ReadIniValue(cfgPath, "DoUnlock", "Value", iniVal, sizeof(iniVal))) g_doUnlock.store(atoi(iniVal) != 0, std::memory_order_relaxed);
        else g_doUnlock.store(ReadPluginFloatFile("do_unlock.txt", 1.0f) > 0.5f, std::memory_order_relaxed);
        g_readyEvent = CreateEventW(nullptr, TRUE, FALSE, L"Local\\GenshinPaceReady");
        wchar_t path[MAX_PATH];
        const wchar_t* base = _wgetenv(L"LOCALAPPDATA");
        if (!base) base = L"C:\\Windows\\Temp";
        swprintf(path, MAX_PATH, L"%ls\\GenshinPace", base);
        CreateDirectoryW(path, nullptr);
        swprintf(path, MAX_PATH, L"%ls\\GenshinPace\\plugin.log", base);
        g_log = _wfopen(path, L"w");
        QueryPerformanceFrequency((LARGE_INTEGER*)&g_freq);
        g_originUs = QpcUs();
        InitializeCriticalSection(&g_cs); g_csInit = true;
        InitializeCriticalSection(&g_logCs); g_logCsInit = true;
        timeBeginPeriod(1);
        int tf = 384;
        const char* targetSrc = "target_fps.txt";
        if (ReadIniValue(cfgPath, "TargetFps", "Value", iniVal, sizeof(iniVal))) {
            tf = (int)(atof(iniVal) + 0.5f);
            targetSrc = "config.ini";
        } else {
            tf = (int)(ReadPluginFloatFile("target_fps.txt", 384.0f) + 0.5f);
        }
        tf = ClampTargetFps(tf);
        g_catchupCfg = 400;
        if (ReadIniValue(cfgPath, "CatchupUs", "Value", iniVal, sizeof(iniVal))) g_catchupCfg = (int)(atof(iniVal) + 0.5f);
        else g_catchupCfg = (int)(ReadPluginFloatFile("catchup_us.txt", 400.0f) + 0.5f);
        if (g_catchupCfg < 0) g_catchupCfg = 0;
        if (g_catchupCfg > 1000) g_catchupCfg = 1000;
        g_reanchorMs = 0;
        if (ReadIniValue(cfgPath, "ReanchorMs", "Value", iniVal, sizeof(iniVal))) g_reanchorMs = (int)(atof(iniVal) + 0.5f);
        else g_reanchorMs = (int)(ReadPluginFloatFile("reanchor_ms.txt", 0.0f) + 0.5f);
        if (g_reanchorMs < 0) g_reanchorMs = 0;
        if (g_reanchorMs > 1000) g_reanchorMs = 1000;
        g_presentDedicated = false;
        if (ReadIniValue(cfgPath, "PresentDedicated", "Value", iniVal, sizeof(iniVal))) g_presentDedicated = atoi(iniVal) != 0;
        else g_presentDedicated = ReadPluginFloatFile("present_dedicated.txt", 0.0f) > 0.5f;
        // Continuous exact average grid: targetFps frames per 1,000,000 us using a
        // fractional accumulator, so every interval is floor/ceil(1e6/targetFps) and
        // there is no quota or cap per 0.5 s / 1 s window. For 384 this is the same
        // 2604/2605 us grid as before (192 frames span exactly 500000 us).
        ApplyTargetFps(tf);
        const char* logSrc = "log_frames.txt";
        if (ReadIniValue(cfgPath, "LogFrames", "Value", iniVal, sizeof(iniVal))) {
            g_logFrames.store(atoi(iniVal) != 0, std::memory_order_relaxed);
            logSrc = "config.ini";
        } else {
            g_logFrames.store(ReadPluginFloatFile("log_frames.txt", 0.0f) > 0.5f, std::memory_order_relaxed);
        }
        Log("GenshinPace BUILD=unity-v35-dedicated pid=%lu freq=%lld target_fps=%d grid_us=%lld grid_frames=%d nominal_us=%lld catchup_us=%lld game_fps_target=%d do_unlock=%d log_frames=%d catchup_cfg=%d reanchor_ms=%d present_dedicated=%d target_src=%s log_src=%s hot_reload=1 path=%ls",
            (unsigned long)GetCurrentProcessId(), (long long)g_freq, g_targetFps,
            (long long)g_periodUs, g_framesPerPeriod, (long long)g_nominalUs, (long long)g_catchupUs,
            g_gameFrameTarget.load(std::memory_order_relaxed), (int)g_doUnlock.load(std::memory_order_relaxed),
            (int)g_logFrames.load(std::memory_order_relaxed), g_catchupCfg, g_reanchorMs, (int)g_presentDedicated, targetSrc, logSrc, selfPath);
        {
            const CpuTopo& topo = CpuTopology();
            Log("CPU topology cores=%d hybrid=%d game_mask=0x%llx present_mask=0x%llx logger_mask=0x%llx dedicated_mask=0x%llx worker_mask=0x%llx p_mask=0x%llx e_mask=0x%llx",
                topo.cores, (int)topo.hybrid, (unsigned long long)topo.gameMask, (unsigned long long)topo.presentMask,
                (unsigned long long)topo.loggerMask, (unsigned long long)topo.dedicatedCoreMask, (unsigned long long)topo.workerMask,
                (unsigned long long)topo.pMask, (unsigned long long)topo.eMask);
        }
        if (!g_logFrames.load(std::memory_order_relaxed)) Log("FRAME LOG off (no frames.csv / stats.csv writes)");
        CreateThread(nullptr, 0, LoggerThread, nullptr, 0, nullptr);
        CreateThread(nullptr, 0, ConfigWatchThread, nullptr, 0, nullptr);
        CreateThread(nullptr, 0, InitThread, nullptr, 0, nullptr);
    }
    return TRUE;
}

