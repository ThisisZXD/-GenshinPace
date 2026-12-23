#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <tlhelp32.h>
#include <shellapi.h>
#include <cstdio>
#include <cstdarg>
#include <cwchar>
#include <string>

static FILE* g_log = nullptr;
static void Log(const char* fmt, ...) {
    if (!g_log) return;
    SYSTEMTIME st; GetLocalTime(&st);
    fprintf(g_log, "[%02d:%02d:%02d] ", st.wHour, st.wMinute, st.wSecond);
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

static bool ContainsNoCase(const wchar_t* hay, const wchar_t* needle) {
    size_t nl = wcslen(needle);
    for (const wchar_t* p = hay; *p; p++) {
        if (_wcsnicmp(p, needle, nl) == 0) return true;
    }
    return false;
}

static bool IsMacroName(const wchar_t* name) {
    return ContainsNoCase(name, L"九重") || ContainsNoCase(name, L"偷2A") || ContainsNoCase(name, L"T3");
}

static void ApplyToMacros() {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return;
    PROCESSENTRY32W pe = {}; pe.dwSize = sizeof(pe);
    if (Process32FirstW(snap, &pe)) {
        do {
            if (pe.th32ProcessID == GetCurrentProcessId()) continue;
            if (!IsMacroName(pe.szExeFile)) continue;
            HANDLE h = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pe.th32ProcessID);
            if (!h) continue;
            DWORD oldClass = GetPriorityClass(h);
            ULONG_PTR procMask = 0, sysMask = 0;
            if (GetProcessAffinityMask(h, &procMask, &sysMask)) {
                bool changed = false;
                if (oldClass != HIGH_PRIORITY_CLASS && SetPriorityClass(h, HIGH_PRIORITY_CLASS)) changed = true;
                if (procMask != 0xFF00 && SetProcessAffinityMask(h, 0xFF00)) changed = true;
                if (changed) {
                    DWORD newClass = GetPriorityClass(h);
                    ULONG_PTR newMask = 0, sys2 = 0;
                    GetProcessAffinityMask(h, &newMask, &sys2);
                    Log("MACRO pid=%lu name=%ls old=%lu/0x%llx new=%lu/0x%llx",
                        (unsigned long)pe.th32ProcessID, pe.szExeFile,
                        (unsigned long)oldClass, (unsigned long long)procMask,
                        (unsigned long)newClass, (unsigned long long)newMask);
                }
            }
            CloseHandle(h);
        } while (Process32NextW(snap, &pe));
    }
    CloseHandle(snap);
}

int wmain(int argc, wchar_t** argv) {
    HANDLE mutex = CreateMutexW(nullptr, TRUE, L"GenshinPaceMacroBoostMutex");
    if (mutex && GetLastError() == ERROR_ALREADY_EXISTS) return 0;
    if (!IsAdmin()) {
        wchar_t self[MAX_PATH] = {};
        GetModuleFileNameW(nullptr, self, MAX_PATH);
        ShellExecuteW(nullptr, L"runas", self, nullptr, nullptr, SW_HIDE);
        return 0;
    }
    wchar_t logPath[MAX_PATH];
    const wchar_t* base = _wgetenv(L"LOCALAPPDATA");
    if (!base) base = L"C:\\Windows\\Temp";
    swprintf(logPath, MAX_PATH, L"%ls\\GenshinPace", base);
    CreateDirectoryW(logPath, nullptr);
    swprintf(logPath, MAX_PATH, L"%ls\\GenshinPace\\macro_boost.log", base);
    g_log = _wfopen(logPath, L"a");
    Log("MacroBoost daemon started");
    for (;;) {
        ApplyToMacros();
        Sleep(1000);
    }
}

