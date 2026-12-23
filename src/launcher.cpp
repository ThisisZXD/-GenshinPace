#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <tlhelp32.h>
#include <shellapi.h>
#include <cstdio>
#include <cstdarg>
#include <string>
#include <vector>

static FILE* g_log = nullptr;
static void Log(const char* fmt, ...) {
    if (!g_log) return;
    va_list ap; va_start(ap, fmt); vfprintf(g_log, fmt, ap); va_end(ap);
    fputc('\n', g_log); fflush(g_log);
}

static bool IsAdmin() {
    BOOL isAdmin = FALSE;
    SID_IDENTIFIER_AUTHORITY nt = { SECURITY_NT_AUTHORITY };
    PSID sid = nullptr;
    if (AllocateAndInitializeSid(&nt, 2, SECURITY_BUILTIN_DOMAIN_RID, DOMAIN_ALIAS_RID_ADMINS, 0, 0, 0, 0, 0, 0, &sid)) {
        CheckTokenMembership(nullptr, sid, &isAdmin);
        FreeSid(sid);
    }
    return isAdmin != FALSE;
}

static std::wstring DirOf(const wchar_t* path) {
    std::wstring s(path);
    auto pos = s.find_last_of(L"\\/");
    return pos == std::wstring::npos ? L"." : s.substr(0, pos);
}

static HWND FindUnityWindow(DWORD pid) {
    struct Ctx { DWORD pid; HWND wnd; } ctx = { pid, nullptr };
    EnumWindows([](HWND h, LPARAM lp) -> BOOL {
        Ctx* c = (Ctx*)lp;
        DWORD wpid = 0;
        GetWindowThreadProcessId(h, &wpid);
        if (wpid == c->pid) {
            wchar_t cls[64] = {};
            if (GetClassNameW(h, cls, 64) && wcscmp(cls, L"UnityWndClass") == 0) {
                c->wnd = h;
                return FALSE;
            }
        }
        return TRUE;
    }, (LPARAM)&ctx);
    return ctx.wnd;
}

// Upstream genshin-fps-unlock style user-mode attach: SetWindowsHookEx(WH_GETMESSAGE)
// loads our DLL into the already-running game's Unity window thread. The launcher's
// own LoadLibrary sees GenshinPaceLauncher.exe and only borrows the WndProc export.
static bool AttachViaWindowHook(HWND wnd, const std::wstring& dllPath) {
    HANDLE ready = CreateEventW(nullptr, TRUE, FALSE, L"Local\\GenshinPaceReady");
    if (ready && WaitForSingleObject(ready, 0) == WAIT_OBJECT_0) {
        Log("attach: GenshinPace already ready in game; no action");
        CloseHandle(ready);
        return true;
    }
    DWORD tid = GetWindowThreadProcessId(wnd, nullptr);
    if (!tid) { Log("attach: no window thread"); if (ready) CloseHandle(ready); return false; }
    HMODULE mod = LoadLibraryW(dllPath.c_str());
    if (!mod) {
        Log("attach: LoadLibraryW(%ls) failed err=%lu", dllPath.c_str(), (unsigned long)GetLastError());
        if (ready) CloseHandle(ready);
        return false;
    }
    FARPROC proc = GetProcAddress(mod, "WndProc");
    if (!proc) {
        Log("attach: GetProcAddress(WndProc) failed err=%lu", (unsigned long)GetLastError());
        FreeLibrary(mod);
        if (ready) CloseHandle(ready);
        return false;
    }
    HHOOK hook = SetWindowsHookExW(WH_GETMESSAGE, (HOOKPROC)proc, mod, tid);
    if (!hook) {
        Log("attach: SetWindowsHookExW failed err=%lu", (unsigned long)GetLastError());
        FreeLibrary(mod);
        if (ready) CloseHandle(ready);
        return false;
    }
    PostThreadMessageW(tid, WM_NULL, 0, 0);
    DWORD wr = ready ? WaitForSingleObject(ready, 12000) : WAIT_FAILED;
    Log("attach: hook installed tid=%lu wnd=%p ready_wait=%lu", (unsigned long)tid, (void*)wnd, (unsigned long)wr);
    UnhookWindowsHookEx(hook);
    FreeLibrary(mod);
    if (ready) CloseHandle(ready);
    if (wr == WAIT_OBJECT_0) {
        Log("attach: window-hook injection success, pacer active");
        return true;
    }
    Log("attach: timeout waiting for plugin READY (game keeps running, plugin not active)");
    return false;
}

static DWORD FindGamePid() {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return 0;
    PROCESSENTRY32W pe = {}; pe.dwSize = sizeof(pe);
    DWORD best = 0;
    if (Process32FirstW(snap, &pe)) {
        do {
            if (_wcsicmp(pe.szExeFile, L"YuanShen.exe") == 0) {
                if (pe.th32ProcessID != GetCurrentProcessId()) best = pe.th32ProcessID;
            }
        } while (Process32NextW(snap, &pe));
    }
    CloseHandle(snap);
    return best;
}

static bool InjectDll(DWORD pid, const std::wstring& dllPath) {
    Log("InjectDll pid=%lu dll=%ls", (unsigned long)pid, dllPath.c_str());
    HANDLE h = OpenProcess(PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION |
                           PROCESS_VM_WRITE | PROCESS_VM_READ | SYNCHRONIZE, FALSE, pid);
    if (!h) {
        Log("OpenProcess failed err=%lu (need admin/anti-cheat may block)", (unsigned long)GetLastError());
        return false;
    }
    size_t bytes = (dllPath.size() + 1) * sizeof(wchar_t);
    void* mem = VirtualAllocEx(h, nullptr, bytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!mem) { Log("VirtualAllocEx failed err=%lu", (unsigned long)GetLastError()); CloseHandle(h); return false; }
    if (!WriteProcessMemory(h, mem, dllPath.c_str(), bytes, nullptr)) {
        Log("WriteProcessMemory failed err=%lu", (unsigned long)GetLastError());
        VirtualFreeEx(h, mem, 0, MEM_RELEASE); CloseHandle(h); return false;
    }
    HMODULE k32 = GetModuleHandleW(L"kernel32.dll");
    FARPROC load = GetProcAddress(k32, "LoadLibraryW");
    HANDLE th = CreateRemoteThread(h, nullptr, 0, (LPTHREAD_START_ROUTINE)load, mem, 0, nullptr);
    if (!th) {
        Log("CreateRemoteThread failed err=%lu", (unsigned long)GetLastError());
        VirtualFreeEx(h, mem, 0, MEM_RELEASE); CloseHandle(h); return false;
    }
    WaitForSingleObject(th, 8000);
    DWORD code = 0; GetExitCodeThread(th, &code);
    CloseHandle(th);
    VirtualFreeEx(h, mem, 0, MEM_RELEASE);
    CloseHandle(h);
    Log("LoadLibraryW remote exit code=0x%lx", (unsigned long)code);
    return code != 0;
}

int wmain(int argc, wchar_t** argv) {
    wchar_t selfPath[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, selfPath, MAX_PATH);
    std::wstring exeDir = DirOf(selfPath);

    wchar_t logDir[MAX_PATH];
    const wchar_t* base = _wgetenv(L"LOCALAPPDATA");
    if (!base) base = L"C:\\Windows\\Temp";
    swprintf(logDir, MAX_PATH, L"%ls\\GenshinPace", base);
    CreateDirectoryW(logDir, nullptr);
    swprintf(logDir, MAX_PATH, L"%ls\\GenshinPace\\launcher.log", base);
    g_log = _wfopen(logDir, L"w");

    bool noElevate = false, paceOnly = false;
    std::wstring targetExe;
    for (int i = 1; i < argc; i++) {
        if (wcscmp(argv[i], L"--no-elevate") == 0) noElevate = true;
        if (wcscmp(argv[i], L"--pace-only") == 0) paceOnly = true;
        if (wcscmp(argv[i], L"--exe") == 0 && i + 1 < argc) targetExe = argv[++i];
    }
    if (!IsAdmin() && !noElevate) {
        Log("Not admin; re-launching elevated");
        if (g_log) fclose(g_log);
        std::wstring params;
        for (int i = 1; i < argc; i++) {
            if (i > 1) params += L' ';
            params += L'"'; params += argv[i]; params += L'"';
        }
        HINSTANCE r = ShellExecuteW(nullptr, L"runas", selfPath, params.empty() ? nullptr : params.c_str(), nullptr, SW_SHOWNORMAL);
        return ((INT_PTR)r > 32) ? 0 : 2;
    }

    Log("Launcher start argc=%d admin=%d noElevate=%d paceOnly=%d", argc, (int)IsAdmin(), (int)noElevate, (int)paceOnly);
    bool forceAttach = false, forceLaunch = false;
    for (int i = 1; i < argc; i++) {
        if (wcscmp(argv[i], L"--attach") == 0) forceAttach = true;
        if (wcscmp(argv[i], L"--launch") == 0) forceLaunch = true;
    }
    std::wstring paceDll = exeDir + L"\\GenshinPace.dll";

    DWORD pid = 0;
    HANDLE hProcess = nullptr, hThread = nullptr;
    if (targetExe.empty()) {
        DWORD running = FindGamePid();
        if (running != 0) {
            if (forceAttach) {
                Log("Window-hook attach to running YuanShen pid=%lu", (unsigned long)running);
                HWND wnd = nullptr;
                for (int i = 0; i < 200 && !wnd; i++) {
                    wnd = FindUnityWindow(running);
                    if (!wnd) Sleep(100);
                }
                if (!wnd) {
                    Log("attach: UnityWndClass window not found for pid=%lu", (unsigned long)running);
                    if (g_log) fclose(g_log);
                    return 6;
                }
                bool ok = AttachViaWindowHook(wnd, paceDll);
                Log("Attach result=%d", (int)ok);
                if (g_log) fclose(g_log);
                return ok ? 0 : 7;
            } else {
                Log("YuanShen is already running pid=%lu. Close it completely, then run this launcher again.", (unsigned long)running);
                _putws(L"YuanShen is already running. Close it completely, then run this launcher again.");
                if (g_log) fclose(g_log);
                return 3;
            }
        } else if (forceAttach) {
            Log("YuanShen not running (--attach)");
            if (g_log) fclose(g_log);
            return 3;
        }
    }

    if (pid == 0) {
        wchar_t gameExe[MAX_PATH] = L"D:\\miHoYo Launcher\\games\\Genshin Impact Game\\YuanShen.exe";
        if (!targetExe.empty()) wcscpy(gameExe, targetExe.c_str());
        std::wstring gameDir = DirOf(gameExe);
        std::wstring cmd = L"\""; cmd += gameExe; cmd += L"\"";
        STARTUPINFOW si = { sizeof(si) };
        PROCESS_INFORMATION pi = {};
        Log("Starting suspended: %ls", cmd.c_str());
        if (!CreateProcessW(gameExe, &cmd[0], nullptr, nullptr, FALSE, CREATE_SUSPENDED, nullptr, gameDir.c_str(), &si, &pi)) {
            Log("CreateProcess failed err=%lu", (unsigned long)GetLastError());
            if (g_log) fclose(g_log);
            return 4;
        }
        pid = pi.dwProcessId;
        hProcess = pi.hProcess;
        hThread = pi.hThread;
        Log("Created suspended pid=%lu", (unsigned long)pid);
    }

    // Inject only our pacer. Unlocking is done inside the plugin via the
    // upstream-style frame-rate field write; VSync must be off in-game.
    bool injected = InjectDll(pid, paceDll);
    if (hThread) ResumeThread(hThread);
    if (hThread) CloseHandle(hThread);
    if (hProcess) CloseHandle(hProcess);

    // Keep the input macro process on the E-cores at High priority so it never competes
    // with the game's P-core Present/main thread and does not time out.
    std::wstring macroExe = exeDir + L"\\MacroBoost.exe";
    if (GetFileAttributesW(macroExe.c_str()) != INVALID_FILE_ATTRIBUTES) {
        STARTUPINFOW msi = { sizeof(msi) };
        msi.dwFlags = STARTF_USESHOWWINDOW;
        msi.wShowWindow = SW_HIDE;
        PROCESS_INFORMATION mpi = {};
        std::wstring mcmd = L"\""; mcmd += macroExe; mcmd += L"\"";
        if (CreateProcessW(macroExe.c_str(), &mcmd[0], nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
                           nullptr, exeDir.c_str(), &msi, &mpi)) {
            CloseHandle(mpi.hThread);
            CloseHandle(mpi.hProcess);
            Log("MacroBoost daemon launched");
        } else {
            Log("MacroBoost launch failed err=%lu", (unsigned long)GetLastError());
        }
    }
    Log("Result pace=%d", (int)injected);
    if (g_log) fclose(g_log);
    return injected ? 0 : 5;
}

