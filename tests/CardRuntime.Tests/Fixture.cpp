// No game, trainer, GPU or installed OptiScaler needed. Exercise the actual mailbox
// and menu adapter with a simulated per-frame backend rebuild.
#include <windows.h>
#include <string>
#include <vector>
#include <map>
#include <optional>

enum API { DX11, DX12, Vulkan };
struct Feature
{
    unsigned Id = 1;
    Feature* Handle() { return this; }
    unsigned major = 3;
    bool IsInited() const { return true; }
    bool IsFrozen() const { return false; }
    std::string Name() const { return "fixture"; }
    Feature Version() const { return *this; }
};
struct State
{
    static State& Instance() { static State s; return s; }
    API api = DX12;
    std::map<int, bool> changeBackend { {1, false} };
    Feature feature;
    Feature* currentFeature = &feature;
    std::string newBackend;
    std::vector<const char*> ffxUpscalerVersionNames { "4.1.1", "3.1.5" };
    std::optional<int> NVNGX_DLSS_Path;
    struct { int VendorId = 0; } currentD3D11AdepterDesc;
};
template<class T> struct Setting
{
    T value {};
    T value_or_default() { return value; }
    void operator=(T v) { value = v; }
};
struct Config
{
    static Config* Instance() { static Config c; return &c; }
    Setting<int> FfxUpscalerIndex;
    Setting<bool> DLSSEnabled;
    Setting<std::string> Dx12Upscaler {"xess"}, Dx11Upscaler, VulkanUpscaler;
    std::optional<unsigned> Fsr4Preset, DisableReactiveMask, DlssReactiveMaskBias;
};
#define MARK_ALL_BACKENDS_CHANGED() State::Instance().changeBackend[1] = true
#include "../../tools/OptiScalerLive/GameLockerUpscaler.h"

int WINAPI WinMain(HINSTANCE instance, HINSTANCE, LPSTR args, int)
{
    const auto title = L"CardFixture-" + std::to_wstring(GetCurrentProcessId());
    auto window = CreateWindowExW(WS_EX_APPWINDOW, L"STATIC", title.c_str(), WS_POPUP,
                                  -10000, -10000, 10, 10, nullptr, nullptr, instance, nullptr);
    if (lstrcmpA(args, "desktop") == 0 || lstrcmpA(args, "paused") == 0)
    {
        ShowWindow(window, SW_SHOWNA);
        if (lstrcmpA(args, "paused") == 0) Sleep(10000);
        MSG msg;
        while (GetMessageW(&msg, nullptr, 0, 0) > 0) DispatchMessageW(&msg);
        return 0;
    }
    auto field = [&](const wchar_t* type, const wchar_t* text, int x, int y, DWORD flags = 0) {
        return CreateWindowExW(0, type, text, WS_VISIBLE | WS_CHILD | flags, x, y, 90, 20, window, nullptr, instance, nullptr);
    };
    field(L"STATIC", L"Ctrl+Num 3", 0, 45);
    field(L"EDIT", L"1.5", 100, 45);
    field(L"STATIC", L"Num 3", 0, 15);
    field(L"EDIT", L"120", 100, 15);
    field(L"EDIT", L"not a number", 100, 90);
    field(L"EDIT", L"88", 100, 120, ES_READONLY);
    field(L"EDIT", L"99", 100, 150, ES_PASSWORD);
    Sleep(120);
    ShowWindow(window, SW_SHOWNA);
    ShowWindow(window, SW_SHOWNA);
    auto& state = State::Instance();
    auto config = Config::Instance();
    int index = -1;
    for (int frame = 0; frame < 2000; ++frame)
    {
        if (frame == 90) ShowWindow(window, SW_SHOWNA);
        if (frame == 160) config->Dx12Upscaler = "fsr22"; // independent game-side change
        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&msg);
        GameLockerUpscaler::Poll(index);
        if (state.changeBackend[1])
        {
            config->Dx12Upscaler = state.newBackend;
            state.feature.major = config->FfxUpscalerIndex.value ? 3 : 4;
            state.changeBackend[1] = false;
        }
        Sleep(10);
    }
    return 0;
}
