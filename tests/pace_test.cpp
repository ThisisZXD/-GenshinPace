#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>
#include <cstdio>

static LRESULT CALLBACK WndProc(HWND h, UINT m, WPARAM w, LPARAM l) { return DefWindowProcW(h, m, w, l); }

static void DirOf(wchar_t* path) {
    wchar_t* slash = wcsrchr(path, L'\\');
    if (slash) *slash = 0;
}

int main() {
    wchar_t dir[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, dir, MAX_PATH);
    DirOf(dir);
    wchar_t dllPath[MAX_PATH];
    swprintf(dllPath, MAX_PATH, L"%ls\\GenshinPace.dll", dir);
    HMODULE plug = LoadLibraryW(dllPath);
    if (!plug) { swprintf(dllPath, MAX_PATH, L"LoadLibrary failed: %ls", dllPath); fputws(dllPath, stdout); return 3; }
    Sleep(3000); // dxgi/d3d11 are statically imported, so plugin can install hooks now
    HINSTANCE hInst = GetModuleHandleW(nullptr);
    WNDCLASSEXW wc = { sizeof(wc) };
    wc.lpfnWndProc = WndProc; wc.hInstance = hInst; wc.lpszClassName = L"PaceTestWnd";
    RegisterClassExW(&wc);
    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, L"PaceTest", WS_OVERLAPPEDWINDOW, 50, 50, 320, 240, nullptr, nullptr, hInst, nullptr);
    ShowWindow(hwnd, SW_SHOW);
    DXGI_SWAP_CHAIN_DESC sd = {};
    sd.BufferCount = 2; sd.BufferDesc.Width = 320; sd.BufferDesc.Height = 240; sd.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT; sd.OutputWindow = hwnd; sd.SampleDesc.Count = 1; sd.Windowed = TRUE; sd.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
    IDXGISwapChain* sc = nullptr; ID3D11Device* dev = nullptr; ID3D11DeviceContext* ctx = nullptr;
    HRESULT hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &sd, &sc, &dev, nullptr, &ctx);
    if (FAILED(hr)) return 2;
    DWORD t0 = GetTickCount();
    int frames = 0;
    while (frames < 1000) {
        sc->Present(0, 0);
        frames++;
        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&msg); DispatchMessageW(&msg); }
    }
    DWORD dt = GetTickCount() - t0;
    wchar_t outPath[MAX_PATH];
    swprintf(outPath, MAX_PATH, L"%ls\\test_result.txt", dir);
    FILE* f = _wfopen(outPath, L"w");
    if (f) { fwprintf(f, L"frames=%d ms=%lu fps=%.2f\n", frames, dt, frames * 1000.0 / dt); fclose(f); }
    Sleep(1500);
    if (ctx) ctx->Release(); if (dev) dev->Release(); if (sc) sc->Release();
    DestroyWindow(hwnd);
    return 0;
}
