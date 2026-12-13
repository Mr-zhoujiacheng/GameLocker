// GameLocker changes to OptiScaler v0.9.5, GPL-3.0. Included by menu_common.cpp.
#pragma once

namespace GameLockerUpscaler
{
// One local mailbox per game. Only the render thread touches OptiScaler state.
// Low byte = engine + FSR4 preset, upper bits = request id. Newest selection wins while paused.
struct Mailbox
{
    volatile LONG* words = nullptr;
    HANDLE file = nullptr;
    Mailbox()
    {
        wchar_t name[80];
        swprintf_s(name, L"Local\\GameLocker.Opti.v2.%lu", GetCurrentProcessId());
        file = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, 12, name);
        if (!file)
            return;
        if (GetLastError() != ERROR_ALREADY_EXISTS)
            words = static_cast<volatile LONG*>(MapViewOfFile(file, FILE_MAP_WRITE, 0, 0, 12));
    }
    ~Mailbox()
    {
        if (words)
            UnmapViewOfFile(const_cast<LONG*>(words));
        if (file) CloseHandle(file);
    }
};

inline int FsrIndex(int major)
{
    const auto& names = State::Instance().ffxUpscalerVersionNames;
    for (size_t i = 0; i < names.size(); ++i)
    {
        const char* version = names[i];
        if (!version) continue;
        version += strcspn(version, "0123456789");
        if (version[0] == '0' + major && version[1] == '.')
            return static_cast<int>(i);
    }
    return -1;
}

inline void Poll(int& menuIndex)
{
    static Mailbox box;
    if (!box.words) return;
    static LONG pending = 0;
    const LONG incoming = box.words[0];
    const LONG request = incoming ? incoming : pending;
    // Also report changes made by OptiScaler itself without opening the overlay.
    static ULONGLONG nextSample = 0;
    auto now = GetTickCount64();
    if (!request && now < nextSample) return;
    nextSample = now + 150;
    auto& state = State::Instance();
    auto config = Config::Instance();
    const auto feature = state.currentFeature;
    // Old handles can remain marked after a scene change. Only wait for the active one.
    if (!feature && pending) return;
    if (feature && feature->Handle())
    {
        const auto it = state.changeBackend.find(feature->Handle()->Id);
        if (it != state.changeBackend.end() && it->second) return;
    }
    const bool activeFeature = feature && feature->IsInited() && !feature->IsFrozen() &&
        feature->Name() != "DLSSD" && (state.api == DX11 || state.api == DX12 || state.api == Vulkan);
    const auto current = state.api == DX12 ? config->Dx12Upscaler.value_or_default()
                       : state.api == DX11 ? config->Dx11Upscaler.value_or_default()
                                           : config->VulkanUpscaler.value_or_default();
    LONG actual = 0;
    if (activeFeature)
    {
        if (current == "dlss") actual = 2;
        else if (current == "fsr31" || current == "fsr31_12")
        {
            actual = feature->Version().major >= 4 ? 4 : 3;
            if (actual == 4 && config->Fsr4Preset.has_value() && config->Fsr4Preset.value() <= 5)
                actual |= (config->Fsr4Preset.value() + 1) << 4;
        }
        else if (current == "xess" || current == "xess_12") actual = 5;
        else if (current == "fsr21" || current == "fsr21_12") actual = 6;
        else if (current == "fsr22" || current == "fsr22_12") actual = 7;
        else actual = 8;
    }
    InterlockedExchange(box.words + 2, actual);
    if (!request) return;
    if (incoming && InterlockedCompareExchange(box.words, 0, request) != request) return;
    const bool verifying = !incoming;
    pending = 0;
    auto reply = [&](int status) { InterlockedExchange(box.words + 1, (request & ~255L) | status); };
    const int engine = request & 15;
    const int preset = ((request >> 4) & 15) - 1;
    if (engine < 1 || engine > 5 || preset > 5) return reply(3);
    if (!activeFeature || state.changeBackend.empty()) return reply(2);

    std::string target;
    switch (engine)
    {
    case 1: target = state.api == DX12 ? "xess" : "fsr22"; break;
    case 2:
        if (!config->DLSSEnabled.value_or_default() || !state.NVNGX_DLSS_Path.has_value()) return reply(3);
        target = "dlss";
        break;
    case 3: target = "fsr31"; break;
    case 4: target = state.api == DX12 ? "fsr31" : "fsr31_12"; break;
    case 5:
        target = state.api == DX11 && state.currentD3D11AdepterDesc.VendorId != 0x8086 ? "xess_12" : "xess";
        break;
    default: return;
    }
    if (verifying && current != target) return reply(3);
    if (engine == 3 || engine == 4)
    {
        const int major = engine == 4 ? 4 : 3;
        const bool active = current == target && feature->Version().major == major;
        int index = active ? config->FfxUpscalerIndex.value_or_default() : FsrIndex(major);
        if (active && (engine != 4 || preset == static_cast<int>(config->Fsr4Preset.value_or(UINT_MAX))))
            return reply(1);
        if (!active && current == target && (index < 0 || index == config->FfxUpscalerIndex.value_or_default()))
            return reply(3);
        if (engine == 4)
        {
            if (preset < 0) config->Fsr4Preset.reset();
            else config->Fsr4Preset = static_cast<uint32_t>(preset);
        }
        // FFX only publishes its version list on first use.
        config->FfxUpscalerIndex = index < 0 ? 0 : index;
        menuIndex = -1;
    }
    else if (target == current) return reply(1);
    if (target == "xess")
    {
        config->DisableReactiveMask.reset();
        config->DlssReactiveMaskBias.reset();
    }
    state.newBackend = target;
    MARK_ALL_BACKENDS_CHANGED();
    pending = request; // Check the actual backend after OptiScaler finishes rebuilding.
}
}
