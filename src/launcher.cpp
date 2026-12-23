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

static bool FileExistsW(const std::wstring& p) {
    DWORD a = GetFileAttributesW(p.c_str());
    return a != INVALID_FILE_ATTRIBUTES && !(a & FILE_ATTRIBUTE_DIRECTORY);
}

static void TrimPath(std::wstring& s) {
    while (!s.empty() && (s.front() == L' ' || s.front() == L'\t' || s.front() == L'"' || s.front() == L'\r' || s.front() == L'\n')) s.erase(s.begin());
    while (!s.empty() && (s.back() == L' ' || s.back() == L'\t' || s.back() == L'"' || s.back() == L'\r' || s.back() == L'\n')) s.pop_back();
}

static bool TryGameAt(const std::wstring& rootIn, std::wstring& out, const wchar_t* source) {
    std::wstring root = rootIn;
    TrimPath(root);
    if (root.empty()) return false;
    if (FileExistsW(root)) {
        std::wstring low = root;
        for (auto& c : low) c = towlower(c);
        if (low.size() >= 4 && (low.substr(low.size() - 4) == L".exe")) {
            out = root;
            Log("Game exe found via %ls: %ls", source, out.c_str());
            return true;
        }
    }
    while (!root.empty() && (root.back() == L'\\' || root.back() == L'/')) root.pop_back();
    if (root.empty()) return false;
    static const wchar_t* rels[] = {
        L"\\games\\Genshin Impact Game\\YuanShen.exe",
        L"\\games\\Genshin Impact Game\\GenshinImpact.exe",
        L"\\Genshin Impact Game\\YuanShen.exe",
        L"\\Genshin Impact Game\\GenshinImpact.exe",
        L"\\YuanShen.exe",
        L"\\GenshinImpact.exe"
    };
    for (const wchar_t* rel : rels) {
        std::wstring p = root + rel;
        if (FileExistsW(p)) {
            out = p;
            Log("Game exe found via %ls: %ls", source, out.c_str());
            return true;
        }
    }
    return false;
}

static bool ReadGamePathFile(const std::wstring& exeDir, std::wstring& out) {
    std::wstring cfg = exeDir + L"\\game_path.txt";
    FILE* f = _wfopen(cfg.c_str(), L"rb");
    if (!f) return false;
    char buf[2048] = {};
    size_t n = fread(buf, 1, sizeof(buf) - 1, f);
    fclose(f);
    if (n == 0) return false;
    size_t off = 0;
    if (n >= 3 && (unsigned char)buf[0] == 0xEF && (unsigned char)buf[1] == 0xBB && (unsigned char)buf[2] == 0xBF) off = 3;
    size_t end = off;
    while (end < n && buf[end] != '\r' && buf[end] != '\n' && buf[end] != 0) end++;
    if (end <= off) return false;
    wchar_t wbuf[1024] = {};
    int wlen = MultiByteToWideChar(CP_UTF8, 0, buf + off, (int)(end - off), wbuf, 1023);
    if (wlen <= 0) wlen = MultiByteToWideChar(CP_ACP, 0, buf + off, (int)(end - off), wbuf, 1023);
    if (wlen <= 0) return false;
    wbuf[wlen] = 0;
    std::wstring p = wbuf;
    TrimPath(p);
    if (TryGameAt(p, out, L"game_path.txt")) return true;
    if (!p.empty()) Log("game_path.txt path not found: %ls", p.c_str());
    return false;
}

static bool GetRegStr(HKEY h, const wchar_t* value, std::wstring& out) {
    DWORD type = 0, bytes = 0;
    if (RegQueryValueExW(h, value, nullptr, &type, nullptr, &bytes) != ERROR_SUCCESS) return false;
    if (type != REG_SZ && type != REG_EXPAND_SZ) return false;
    std::vector<wchar_t> buf(bytes / sizeof(wchar_t) + 2);
    DWORD sz = bytes;
    if (RegQueryValueExW(h, value, nullptr, &type, (LPBYTE)buf.data(), &sz) != ERROR_SUCCESS) return false;
    out.assign(buf.data());
    if (type == REG_EXPAND_SZ) {
        wchar_t exp[MAX_PATH * 2] = {};
        DWORD n = ExpandEnvironmentStringsW(out.c_str(), exp, MAX_PATH * 2);
        if (n > 0 && n < MAX_PATH * 2) out = exp;
    }
    return true;
}

static bool ProbeUninstallKey(HKEY parent, const wchar_t* basePath, const wchar_t* subName, std::wstring& out) {
    std::wstring full = (basePath && *basePath) ? (std::wstring(basePath) + L"\\" + subName) : std::wstring(subName);
    HKEY k = nullptr;
    if (RegOpenKeyExW(parent, full.c_str(), 0, KEY_READ, &k) != ERROR_SUCCESS) return false;
    std::wstring name;
    bool hit = false;
    if (GetRegStr(k, L"DisplayName", name) &&
        (name.find(L"原神") != std::wstring::npos || name.find(L"Genshin Impact") != std::wstring::npos)) {
        std::wstring v;
        if (GetRegStr(k, L"InstallLocation", v) && TryGameAt(v, out, L"registry InstallLocation")) hit = true;
        if (!hit && GetRegStr(k, L"DisplayIcon", v)) {
            v = v.substr(0, v.find(L','));
            std::wstring dir = DirOf(v.c_str());
            for (int up = 0; up < 4 && !hit && !dir.empty() && dir != L"."; up++) {
                if (TryGameAt(dir, out, L"registry DisplayIcon")) { hit = true; break; }
                dir = DirOf(dir.c_str());
            }
        }
        if (!hit && GetRegStr(k, L"UninstallString", v)) {
            v = v.substr(0, v.find(L" --"));
            TrimPath(v);
            std::wstring dir = DirOf(v.c_str());
            if (TryGameAt(dir, out, L"registry UninstallString")) hit = true;
        }
    }
    RegCloseKey(k);
    return hit;
}

static bool ProbeRegistry(std::wstring& out) {
    struct Root { HKEY h; const wchar_t* path; };
    static const Root roots[] = {
        { HKEY_LOCAL_MACHINE, L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall" },
        { HKEY_LOCAL_MACHINE, L"SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall" },
        { HKEY_CURRENT_USER, L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall" }
    };
    for (const auto& r : roots) {
        HKEY key = nullptr;
        if (RegOpenKeyExW(r.h, r.path, 0, KEY_READ, &key) != ERROR_SUCCESS) continue;
        DWORD idx = 0;
        wchar_t sub[256];
        for (;;) {
            DWORD len = 255;
            LONG st = RegEnumKeyExW(key, idx++, sub, &len, nullptr, nullptr, nullptr, nullptr);
            if (st != ERROR_SUCCESS) break;
            sub[len] = 0;
            if (ProbeUninstallKey(key, nullptr, sub, out)) {
                RegCloseKey(key);
                return true;
            }
        }
        RegCloseKey(key);
    }
    return false;
}

static bool FindGameExe(const std::wstring& exeDir, std::wstring& out) {
    if (ReadGamePathFile(exeDir, out)) return true;
    if (ProbeRegistry(out)) return true;
    std::wstring root = exeDir;
    std::wstring p = DirOf(root.c_str());
    for (int up = 0; up < 3 && !p.empty() && p != L"."; up++) {
        if (TryGameAt(p, out, L"launcher directory")) return true;
        p = DirOf(p.c_str());
    }
    for (wchar_t d = L'C'; d <= L'Z'; d++) {
        wchar_t drv[4] = { d, L':', L'\\', 0 };
        if (GetDriveTypeW(drv) != DRIVE_FIXED) continue;
        std::wstring r = drv;
        static const wchar_t* common[] = {
            L"miHoYo Launcher",
            L"Program Files\\miHoYo Launcher",
            L"Program Files (x86)\\miHoYo Launcher",
            L"Games"
        };
        for (const wchar_t* c : common) {
            if (TryGameAt(r + c, out, L"common path")) return true;
        }
        if (TryGameAt(r + L"Genshin Impact Game", out, L"common path")) return true;
    }
    Log("Game exe not found. Put the full YuanShen.exe path in game_path.txt or pass --exe <path>.");
    return false;
}

static DWORD FindGamePid() {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return 0;
    PROCESSENTRY32W pe = {}; pe.dwSize = sizeof(pe);
    DWORD best = 0;
    if (Process32FirstW(snap, &pe)) {
        do {
            if (_wcsicmp(pe.szExeFile, L"YuanShen.exe") == 0 || _wcsicmp(pe.szExeFile, L"GenshinImpact.exe") == 0) {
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
        std::wstring gameExe;
        if (!targetExe.empty()) {
            gameExe = targetExe;
            if (!FileExistsW(gameExe)) Log("--exe path not found: %ls", gameExe.c_str());
        } else if (!FindGameExe(exeDir, gameExe)) {
            Log("Game exe not found; create game_path.txt or pass --exe <path to YuanShen.exe>.");
            if (g_log) fclose(g_log);
            return 4;
        }
        std::wstring gameDir = DirOf(gameExe.c_str());
        std::wstring cmd = L"\""; cmd += gameExe; cmd += L"\"";
        STARTUPINFOW si = { sizeof(si) };
        PROCESS_INFORMATION pi = {};
        Log("Starting suspended: %ls", cmd.c_str());
        if (!CreateProcessW(gameExe.c_str(), &cmd[0], nullptr, nullptr, FALSE, CREATE_SUSPENDED, nullptr, gameDir.c_str(), &si, &pi)) {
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

