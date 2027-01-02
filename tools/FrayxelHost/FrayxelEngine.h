#pragma once

#include <d3d11.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <cstdint>
#include <filesystem>
#include <string>
#include <vector>

#include "include/frayxel_rt_d3d11.h"

namespace frayxel_host {

using Microsoft::WRL::ComPtr;

enum class QualityPreset {
    Standard = 0,
    Balanced = 1,
    Performance = 2
};

struct FrayxelStats {
    double lastFlowMs = 0.0;
    double lastFusionMs = 0.0;
};

class FrayxelEngine {
public:
    ~FrayxelEngine() { Shutdown(); }

    static bool ProbeDll(const std::wstring& dllPath, std::string& outVersion, std::wstring& outError) {
        outVersion.clear();
        if (dllPath.empty()) {
            outError = L"Empty SDK DLL path.";
            return false;
        }
        HMODULE dll = LoadLibraryExW(dllPath.c_str(), nullptr,
                                     LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!dll) {
            outError = L"Failed to load SDK DLL: " + dllPath;
            return false;
        }
        bool ok = false;
        auto getApi = reinterpret_cast<FxRtGetApi11Fn>(GetProcAddress(dll, "fxGetRealtimeApiD3D11"));
        if (!getApi) {
            outError = L"SDK DLL missing fxGetRealtimeApiD3D11 export.";
        } else {
            FxRtApi11 api{};
            api.structSize = sizeof(api);
            const int32_t rc = getApi(FXRT_ABI_V2, &api);
            if (rc != FXRT_OK || api.abiVersion != FXRT_ABI_V2 || api.structSize < sizeof(api) ||
                !api.getCaps || !api.create || !api.destroy || !api.queryFormat ||
                !api.submit || !api.reset || !api.lastError) {
                outError = L"SDK DLL ABI V2 mismatch or incomplete API table.";
            } else {
                if (auto getVer = reinterpret_cast<FxGetVersionFn>(GetProcAddress(dll, "fxGetVersion"))) {
                    const uint32_t v = getVer();
                    outVersion = std::to_string((v >> 24) & 0xFFu) + "." +
                                 std::to_string((v >> 16) & 0xFFu) + "." +
                                 std::to_string(v & 0xFFFFu);
                }
                ok = true;
            }
        }
        FreeLibrary(dll);
        return ok;
    }

    bool Initialize(ID3D11Device* device, QualityPreset quality, bool wantHdrScrgb,
                    const std::wstring& customDllPath, bool collectTiming, std::wstring& outError) {
        Shutdown();
        _device = device;
        _quality = quality;
        _collectTiming = collectTiming;

        std::filesystem::path dllPath;
        if (!customDllPath.empty()) {
            dllPath = customDllPath;
        } else {
            wchar_t exePath[32768]{};
            const DWORD len = GetModuleFileNameW(nullptr, exePath, static_cast<DWORD>(std::size(exePath)));
            if (len == 0 || len >= std::size(exePath)) {
                outError = L"Cannot locate FrayxelHost executable path.";
                return false;
            }
            dllPath = std::filesystem::path(exePath).parent_path() / L"frayxel_gpu.dll";
        }
        _dll = LoadLibraryExW(dllPath.c_str(), nullptr,
                              LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!_dll) {
            outError = L"Failed to load frayxel_gpu.dll from " + dllPath.wstring();
            return false;
        }

        auto getApi = reinterpret_cast<FxRtGetApi11Fn>(GetProcAddress(_dll, "fxGetRealtimeApiD3D11"));
        if (!getApi) {
            outError = L"frayxel_gpu.dll missing fxGetRealtimeApiD3D11 export.";
            return false;
        }

        _api = FxRtApi11{};
        _api.structSize = sizeof(_api);
        const int32_t rc = getApi(FXRT_ABI_V2, &_api);
        if (rc != FXRT_OK || _api.abiVersion != FXRT_ABI_V2 || _api.structSize < sizeof(_api) ||
            !_api.getCaps || !_api.create || !_api.destroy || !_api.queryFormat ||
            !_api.submit || !_api.reset || !_api.lastError) {
            outError = L"frayxel_gpu.dll ABI V2 mismatch or incomplete API table.";
            return false;
        }

        if (auto getVer = reinterpret_cast<FxGetVersionFn>(GetProcAddress(_dll, "fxGetVersion"))) {
            const uint32_t v = getVer();
            _versionMajor = (v >> 24) & 0xFFu;
            _versionMinor = (v >> 16) & 0xFFu;
            _versionPatch = v & 0xFFFFu;
        }

        _prepare = reinterpret_cast<FxRtPrepare11Fn>(GetProcAddress(_dll, "fxPrepareD3D11"));
        _submitPhases = reinterpret_cast<FxRtSubmitPhases11Fn>(GetProcAddress(_dll, "fxSubmitPhasesD3D11"));
        _submitFlow = reinterpret_cast<FxRtSubmitFlow11Fn>(GetProcAddress(_dll, "fxSubmitFlowD3D11"));
        _submitCompose = reinterpret_cast<FxRtSubmitCompose11Fn>(GetProcAddress(_dll, "fxSubmitComposeD3D11"));

        _caps = FxRtCaps11{};
        _caps.structSize = sizeof(_caps);
        if (_api.getCaps(_device.Get(), &_caps) != FXRT_OK || !(_caps.flags & FXRT_CAP_FLOW)) {
            outError = L"GPU does not support Frayxel D3D11 optical flow.";
            return false;
        }

        if (!(_caps.flags & FXRT_CAP_PREPARE)) _prepare = nullptr;
        if (!(_caps.flags & FXRT_CAP_PHASES)) _submitPhases = nullptr;
        if (!(_caps.flags & FXRT_CAP_CACHED_FLOW)) {
            _submitFlow = nullptr;
            _submitCompose = nullptr;
        }

        _hdrActive = wantHdrScrgb && ((_caps.flags & FXRT_CAP_SCRGB) != 0);
        _activeHalfFlow = (_quality == QualityPreset::Performance);
        if (!CreateStream(_activeHalfFlow, outError)) {
            if (_hdrActive) {
                _hdrActive = false;
                if (!CreateStream(_activeHalfFlow, outError)) return false;
            } else {
                return false;
            }
        }

        if (!VerifyFormats(outError)) {
            if (_hdrActive) {
                _hdrActive = false;
                DestroyStream();
                if (!CreateStream(_activeHalfFlow, outError) || !VerifyFormats(outError)) return false;
            } else {
                return false;
            }
        }

        return true;
    }

    void Shutdown() {
        ReleaseOutputs();
        DestroyStream();
        _device.Reset();
        if (_dll) {
            FreeLibrary(_dll);
            _dll = nullptr;
        }
        _api = {};
        _caps = {};
        _prepare = nullptr;
        _submitPhases = nullptr;
        _submitFlow = nullptr;
        _submitCompose = nullptr;
        _hdrActive = false;
        _activeHalfFlow = false;
        _width = 0;
        _height = 0;
    }

    bool IsHdrActive() const { return _hdrActive; }
    bool IsHalfFlowActive() const { return _activeHalfFlow; }
    bool SupportsCachedFlow() const { return _submitFlow != nullptr && _submitCompose != nullptr; }
    bool SupportsPhases() const { return _submitPhases != nullptr; }
    DXGI_FORMAT InputFormat() const { return _inputFormat; }
    DXGI_FORMAT OutputFormat() const { return _outputFormat; }
    std::string VersionString() const {
        if (_versionMajor == 0 && _versionMinor == 0 && _versionPatch == 0) return "0.9.x";
        return std::to_string(_versionMajor) + "." + std::to_string(_versionMinor) + "." + std::to_string(_versionPatch);
    }

    bool EnsureSize(uint32_t width, uint32_t height, std::wstring& outError) {
        if (width < 32 || height < 32) return false;

        // Above 1080p (>2.1M px, e.g. 1440p / 2560x1600 handhelds / 4K), Balanced automatically
        // uses half-resolution flow (keeping crisp full-res output) so GPU load stays light.
        const uint64_t pixels = static_cast<uint64_t>(width) * static_cast<uint64_t>(height);
        const bool desiredHalf = (_quality == QualityPreset::Performance) ||
                                 (_quality == QualityPreset::Balanced && pixels > 2100000ull);
        if (desiredHalf != _activeHalfFlow) {
            if (CreateStream(desiredHalf, outError) && VerifyFormats(outError)) {
                _activeHalfFlow = desiredHalf;
            }
        }

        if (width == _width && height == _height && _outputSrv[0] != nullptr) return true;

        ReleaseOutputs();
        _width = width;
        _height = height;

        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = width;
        desc.Height = height;
        desc.MipLevels = 1;
        desc.ArraySize = 1;
        desc.Format = _outputFormat;
        desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_DEFAULT;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS;

        // Cached-flow only needs 1 output slot; batch fallback uses up to FX_MAX_OUTPUTS
        const uint32_t slotCount = SupportsCachedFlow() ? 1u : static_cast<uint32_t>(FX_MAX_OUTPUTS);
        for (uint32_t i = 0; i < slotCount; ++i) {
            HRESULT hr = _device->CreateTexture2D(&desc, nullptr, &_outputTex[i]);
            if (FAILED(hr)) {
                outError = L"Failed to create Frayxel output texture.";
                ReleaseOutputs();
                return false;
            }
            hr = _device->CreateUnorderedAccessView(_outputTex[i].Get(), nullptr, &_outputUav[i]);
            if (FAILED(hr)) {
                outError = L"Failed to create Frayxel output UAV.";
                ReleaseOutputs();
                return false;
            }
            hr = _device->CreateShaderResourceView(_outputTex[i].Get(), nullptr, &_outputSrv[i]);
            if (FAILED(hr)) {
                outError = L"Failed to create Frayxel output SRV.";
                ReleaseOutputs();
                return false;
            }
        }

        if (_stream && _prepare) {
            _prepare(_stream, width, height, static_cast<uint32_t>(_inputFormat));
        }
        return true;
    }

    void Reset() {
        if (_stream && _api.reset) {
            _api.reset(_stream);
        }
        _cachedFrameId = 0;
        _hasCachedPair = false;
    }

    int32_t SubmitFlow(ID3D11ShaderResourceView* currentSrv, uint64_t frameId, uint64_t timestampNs, bool resetBefore) {
        if (!_stream || !_submitFlow) return FXRT_UNSUPPORTED;

        FxRtInput11 in{};
        in.structSize = sizeof(in);
        in.flags = resetBefore ? FXRT_RESET_BEFORE : 0u;
        in.frameId = frameId;
        in.timestampNs = timestampNs;
        in.current = currentSrv;

        FxRtResult11 res{};
        res.structSize = sizeof(res);
        const int32_t rc = _submitFlow(_stream, &in, &res);
        if (rc == FXRT_OK) {
            _cachedFrameId = frameId;
            _hasCachedPair = true;
        } else {
            _hasCachedPair = false;
        }
        if (_collectTiming) PollTimings();
        return rc;
    }

    int32_t ComposeSingle(uint64_t frameId, float phase, ID3D11ShaderResourceView** outSrv) {
        if (outSrv) *outSrv = nullptr;
        if (!_stream || !_submitCompose || !_hasCachedPair || frameId != _cachedFrameId) return FXRT_NOT_READY;
        if (phase <= 0.001f || phase >= 0.999f) return FXRT_INVALID;

        FxRtInput11 in{};
        in.structSize = sizeof(in);
        in.frameId = frameId;
        in.outputs[0] = _outputUav[0].Get();

        FxRtPhases phases{};
        phases.count = 1;
        phases.times[0] = phase;

        FxRtResult11 res{};
        res.structSize = sizeof(res);
        const int32_t rc = _submitCompose(_stream, &in, &phases, &res);
        if (_collectTiming) PollTimings();
        if (rc == FXRT_OK && (res.validMask & 1u) != 0) {
            if (outSrv) *outSrv = _outputSrv[0].Get();
            return FXRT_OK;
        }
        return rc;
    }

    int32_t SubmitFixedBatch(ID3D11ShaderResourceView* currentSrv, uint64_t frameId, uint64_t timestampNs,
                             uint32_t multiplier, bool resetBefore, uint32_t& outValidMask) {
        outValidMask = 0;
        if (!_stream) return FXRT_FAILED;
        const uint32_t count = (multiplier >= 2 && multiplier <= FX_MAX_FLOW_MULTIPLIER) ? (multiplier - 1) : 1;

        FxRtInput11 in{};
        in.structSize = sizeof(in);
        in.flags = resetBefore ? FXRT_RESET_BEFORE : 0u;
        in.multiplier = count + 1;
        in.outputMask = (1u << count) - 1u;
        in.frameId = frameId;
        in.timestampNs = timestampNs;
        in.current = currentSrv;
        for (uint32_t i = 0; i < count; ++i) {
            in.outputs[i] = _outputUav[i].Get();
        }

        FxRtResult11 res{};
        res.structSize = sizeof(res);
        const int32_t rc = _api.submit(_stream, &in, &res);
        if (_collectTiming) PollTimings();
        if (rc == FXRT_OK) outValidMask = res.validMask;
        return rc;
    }

    ID3D11ShaderResourceView* OutputSrv(uint32_t slot) const {
        return slot < FX_MAX_OUTPUTS ? _outputSrv[slot].Get() : nullptr;
    }

    const FrayxelStats& Stats() const { return _stats; }

    std::wstring LastErrorWide() const {
        if (!_api.lastError) return L"";
        const char* s = _api.lastError();
        if (!s || !*s) return L"";
        const int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, nullptr, 0);
        if (n <= 1) return L"";
        std::wstring w(static_cast<size_t>(n - 1), L'\0');
        MultiByteToWideChar(CP_UTF8, 0, s, -1, w.data(), n);
        return w;
    }

private:
    bool CreateStream(bool useHalfFlow, std::wstring& outError) {
        DestroyStream();
        FxRtConfig11 cfg{};
        cfg.structSize = sizeof(cfg);
        cfg.algorithm = FXRT_FLOW;
        cfg.lumaMode = 0;

        if (_quality == QualityPreset::Performance) {
            cfg.shaderVariant = FXRT_PERFORMANCE;
            cfg.options |= FXRT_HALF_FLOW;
        } else if (_quality == QualityPreset::Balanced) {
            if (useHalfFlow) {
                cfg.shaderVariant = FXRT_STANDARD;
                cfg.options |= FXRT_HALF_FLOW;
            } else {
                cfg.shaderVariant = ((_caps.flags & FXRT_CAP_BALANCED) != 0 && !_hdrActive)
                                        ? FXRT_BALANCED
                                        : FXRT_STANDARD;
            }
        } else {
            cfg.shaderVariant = FXRT_STANDARD;
        }

        if (_hdrActive) {
            cfg.options |= FXRT_SCRGB;
        }
        if (_collectTiming && (_caps.flags & FXRT_CAP_TIMING) != 0) {
            cfg.options |= FXRT_TIMING;
        }

        int32_t rc = _api.create(_device.Get(), &cfg, &_stream);
        if (rc != FXRT_OK && cfg.shaderVariant == FXRT_BALANCED) {
            cfg.shaderVariant = FXRT_STANDARD;
            rc = _api.create(_device.Get(), &cfg, &_stream);
        }
        if (rc != FXRT_OK || !_stream) {
            outError = L"Frayxel stream creation failed: " + LastErrorWide();
            return false;
        }
        return true;
    }

    bool VerifyFormats(std::wstring& outError) {
        if (_hdrActive) {
            _inputFormat = DXGI_FORMAT_R16G16B16A16_FLOAT;
            _outputFormat = DXGI_FORMAT_R16G16B16A16_FLOAT;
            uint32_t flags = 0;
            if (_api.queryFormat(_stream, static_cast<uint32_t>(_inputFormat), &flags) != FXRT_OK ||
                (flags & (FX_FORMAT_INPUT | FX_FORMAT_OUTPUT)) != (FX_FORMAT_INPUT | FX_FORMAT_OUTPUT)) {
                outError = L"GPU does not support scRGB RGBA16F input/output for Frayxel.";
                return false;
            }
            return true;
        }

        _inputFormat = DXGI_FORMAT_B8G8R8A8_UNORM;
        _outputFormat = DXGI_FORMAT_R8G8B8A8_UNORM;
        uint32_t inFlags = 0, outFlags = 0;
        const bool bgraOk = _api.queryFormat(_stream, static_cast<uint32_t>(_inputFormat), &inFlags) == FXRT_OK &&
                            (inFlags & FX_FORMAT_INPUT) != 0;
        const bool rgbaOutOk = _api.queryFormat(_stream, static_cast<uint32_t>(_outputFormat), &outFlags) == FXRT_OK &&
                               (outFlags & FX_FORMAT_OUTPUT) != 0;
        if (!bgraOk || !rgbaOutOk) {
            outError = L"GPU does not support SDR BGRA8/RGBA8 formats for Frayxel.";
            return false;
        }
        return true;
    }

    void DestroyStream() {
        if (_stream && _api.destroy) {
            _api.destroy(_stream);
        }
        _stream = nullptr;
        _hasCachedPair = false;
        _cachedFrameId = 0;
    }

    void ReleaseOutputs() {
        for (uint32_t i = 0; i < FX_MAX_OUTPUTS; ++i) {
            _outputSrv[i].Reset();
            _outputUav[i].Reset();
            _outputTex[i].Reset();
        }
    }

    void PollTimings() {
        if (!_stream || !_api.pollTiming) return;
        FxRtTiming11 t{};
        t.structSize = sizeof(t);
        while (_api.pollTiming(_stream, &t) == FXRT_OK) {
            if (t.flowMs > 0.0) _stats.lastFlowMs = t.flowMs;
            if (t.fusionMs > 0.0) _stats.lastFusionMs = t.fusionMs;
            t = FxRtTiming11{};
            t.structSize = sizeof(t);
        }
    }

    HMODULE _dll = nullptr;
    ComPtr<ID3D11Device> _device;
    FxRtApi11 _api{};
    FxRtCaps11 _caps{};
    FxRtStream11* _stream = nullptr;
    FxRtPrepare11Fn _prepare = nullptr;
    FxRtSubmitPhases11Fn _submitPhases = nullptr;
    FxRtSubmitFlow11Fn _submitFlow = nullptr;
    FxRtSubmitCompose11Fn _submitCompose = nullptr;

    QualityPreset _quality = QualityPreset::Balanced;
    bool _collectTiming = false;
    bool _hdrActive = false;
    bool _activeHalfFlow = false;
    DXGI_FORMAT _inputFormat = DXGI_FORMAT_B8G8R8A8_UNORM;
    DXGI_FORMAT _outputFormat = DXGI_FORMAT_R8G8B8A8_UNORM;
    uint32_t _width = 0;
    uint32_t _height = 0;
    uint32_t _versionMajor = 0, _versionMinor = 0, _versionPatch = 0;

    ComPtr<ID3D11Texture2D> _outputTex[FX_MAX_OUTPUTS];
    ComPtr<ID3D11UnorderedAccessView> _outputUav[FX_MAX_OUTPUTS];
    ComPtr<ID3D11ShaderResourceView> _outputSrv[FX_MAX_OUTPUTS];

    uint64_t _cachedFrameId = 0;
    bool _hasCachedPair = false;
    FrayxelStats _stats{};
};

} // namespace frayxel_host
