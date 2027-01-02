#pragma once

#include <d3d11.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <algorithm>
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

        _caps = FxRtCaps11{};
        _caps.structSize = sizeof(_caps);
        if (_api.getCaps(_device.Get(), &_caps) != FXRT_OK || !(_caps.flags & FXRT_CAP_FLOW)) {
            outError = L"GPU does not support Frayxel D3D11 optical flow.";
            return false;
        }

        if (!(_caps.flags & FXRT_CAP_PREPARE)) _prepare = nullptr;
        if (!(_caps.flags & FXRT_CAP_PHASES)) _submitPhases = nullptr;

        _hdrActive = wantHdrScrgb && ((_caps.flags & FXRT_CAP_SCRGB) != 0);
        _activePerfMode = (_quality == QualityPreset::Performance);
        if (!CreateStream(_activePerfMode, outError)) {
            if (_hdrActive) {
                _hdrActive = false;
                if (!CreateStream(_activePerfMode, outError)) return false;
            } else {
                return false;
            }
        }

        if (!VerifyFormats(outError)) {
            if (_hdrActive) {
                _hdrActive = false;
                DestroyStream();
                if (!CreateStream(_activePerfMode, outError) || !VerifyFormats(outError)) return false;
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
        _hdrActive = false;
        _activePerfMode = false;
        _activeVariantLabel = "unknown";
        _width = 0;
        _height = 0;
    }

    bool IsHdrActive() const { return _hdrActive; }
    bool SupportsPhases() const { return _submitPhases != nullptr; }
    const std::string& ActiveVariantLabel() const { return _activeVariantLabel; }
    DXGI_FORMAT InputFormat() const { return _inputFormat; }
    DXGI_FORMAT OutputFormat() const { return _outputFormat; }
    std::string VersionString() const {
        if (_versionMajor == 0 && _versionMinor == 0 && _versionPatch == 0) return "0.9.x";
        return std::to_string(_versionMajor) + "." + std::to_string(_versionMinor) + "." + std::to_string(_versionPatch);
    }

    bool EnsureSize(uint32_t width, uint32_t height, uint32_t requiredOutputs, std::wstring& outError) {
        if (width < 32 || height < 32) return false;
        requiredOutputs = std::clamp<uint32_t>(requiredOutputs, 1u, static_cast<uint32_t>(FX_MAX_OUTPUTS));

        // Per upstream native/realtime_d3d11.cpp, compact UNORM8 luma only activates on:
        //   1) FXRT_BALANCED (full-res flow, 8 candidates)
        //   2) FXRT_PERFORMANCE + FXRT_HALF_FLOW (half-res flow, 4 candidates, ~2x faster on handheld iGPUs)
        // Above 1080p (>2.2M px, e.g. 2560x1600 handhelds), Balanced automatically switches to
        // FXRT_PERFORMANCE + FXRT_HALF_FLOW so compact UNORM8 luma stays active while cutting flow cost in half.
        const uint64_t pixels = static_cast<uint64_t>(width) * static_cast<uint64_t>(height);
        const bool desiredPerf = (_quality == QualityPreset::Performance) ||
                                 (_quality == QualityPreset::Balanced && pixels > 2200000ull);
        if (desiredPerf != _activePerfMode) {
            if (CreateStream(desiredPerf, outError) && VerifyFormats(outError)) {
                _activePerfMode = desiredPerf;
            }
        }

        if (width == _width && height == _height && _outputCount >= requiredOutputs && _outputSrv[0] != nullptr) {
            return true;
        }

        ReleaseOutputs();
        _width = width;
        _height = height;
        _outputCount = requiredOutputs;

        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = width;
        desc.Height = height;
        desc.MipLevels = 1;
        desc.ArraySize = 1;
        desc.Format = _outputFormat;
        desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_DEFAULT;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS;

        for (uint32_t i = 0; i < _outputCount; ++i) {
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
    }

    // Update history only (zero outputs, zero optical flow dispatch) — used during overload bypass.
    int32_t SubmitHistoryOnly(ID3D11ShaderResourceView* currentSrv, uint64_t frameId, bool resetBefore) {
        if (!_stream) return FXRT_FAILED;
        FxRtInput11 in{};
        in.structSize = sizeof(in);
        in.flags = resetBefore ? FXRT_RESET_BEFORE : 0u;
        in.multiplier = 2;
        in.outputMask = 0;
        in.frameId = frameId;
        in.timestampNs = 0; // Explicit reset only; avoids spurious WGC timestamp warmups
        in.current = currentSrv;

        FxRtResult11 res{};
        res.structSize = sizeof(res);
        return _api.submit(_stream, &in, &res);
    }

    // Single-call batch fixed-multiplier submission (paired symmetric fusion per upstream cache090 benchmark).
    int32_t SubmitFixedBatch(ID3D11ShaderResourceView* currentSrv, uint64_t frameId,
                             uint32_t multiplier, bool resetBefore, uint32_t& outValidMask) {
        outValidMask = 0;
        if (!_stream) return FXRT_FAILED;
        const uint32_t count = (multiplier >= 2 && multiplier <= FX_MAX_FLOW_MULTIPLIER) ? (multiplier - 1) : 1;
        if (count > _outputCount) return FXRT_INVALID;

        FxRtInput11 in{};
        in.structSize = sizeof(in);
        in.flags = resetBefore ? FXRT_RESET_BEFORE : 0u;
        in.multiplier = count + 1;
        in.outputMask = (1u << count) - 1u;
        in.frameId = frameId;
        in.timestampNs = 0;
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

    // Single-call arbitrary-phase submission (adaptive mode; uses paired symmetric fusion when applicable).
    int32_t SubmitPhasesBatch(ID3D11ShaderResourceView* currentSrv, uint64_t frameId,
                              const std::vector<float>& phaseTimes, bool resetBefore, uint32_t& outValidMask) {
        outValidMask = 0;
        if (!_stream) return FXRT_FAILED;
        if (phaseTimes.empty()) {
            return SubmitHistoryOnly(currentSrv, frameId, resetBefore);
        }
        if (!_submitPhases) {
            const uint32_t mult = std::clamp<uint32_t>(static_cast<uint32_t>(phaseTimes.size()) + 1u, 2u, FX_MAX_FLOW_MULTIPLIER);
            return SubmitFixedBatch(currentSrv, frameId, mult, resetBefore, outValidMask);
        }

        const uint32_t count = std::min<uint32_t>(static_cast<uint32_t>(phaseTimes.size()), _outputCount);
        FxRtInput11 in{};
        in.structSize = sizeof(in);
        in.flags = resetBefore ? FXRT_RESET_BEFORE : 0u;
        in.multiplier = 0;
        in.outputMask = 0;
        in.frameId = frameId;
        in.timestampNs = 0;
        in.current = currentSrv;

        FxRtPhases phases{};
        phases.count = count;
        for (uint32_t i = 0; i < count; ++i) {
            phases.times[i] = phaseTimes[i];
            in.outputs[i] = _outputUav[i].Get();
        }

        FxRtResult11 res{};
        res.structSize = sizeof(res);
        const int32_t rc = _submitPhases(_stream, &in, &phases, &res);
        if (_collectTiming) PollTimings();
        if (rc == FXRT_OK) outValidMask = res.validMask;
        return rc;
    }

    ID3D11Texture2D* OutputTex(uint32_t slot) const {
        return slot < _outputCount ? _outputTex[slot].Get() : nullptr;
    }

    ID3D11ShaderResourceView* OutputSrv(uint32_t slot) const {
        return slot < _outputCount ? _outputSrv[slot].Get() : nullptr;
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
    bool CreateStream(bool usePerfHalfFlow, std::wstring& outError) {
        DestroyStream();
        FxRtConfig11 cfg{};
        cfg.structSize = sizeof(cfg);
        cfg.algorithm = FXRT_FLOW;
        cfg.lumaMode = 0;

        if (usePerfHalfFlow) {
            cfg.shaderVariant = FXRT_PERFORMANCE;
            cfg.options |= FXRT_HALF_FLOW;
            _activeVariantLabel = "performance+half_flow+compact_luma";
        } else if (_quality == QualityPreset::Balanced) {
            if ((_caps.flags & FXRT_CAP_BALANCED) != 0 && !_hdrActive) {
                cfg.shaderVariant = FXRT_BALANCED;
                _activeVariantLabel = "balanced+compact_luma";
            } else {
                cfg.shaderVariant = FXRT_STANDARD;
                _activeVariantLabel = "standard(balanced_fallback)";
            }
        } else {
            cfg.shaderVariant = FXRT_STANDARD;
            _activeVariantLabel = "standard";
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
            _activeVariantLabel = "standard(create_fallback)";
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
    }

    void ReleaseOutputs() {
        for (uint32_t i = 0; i < FX_MAX_OUTPUTS; ++i) {
            _outputSrv[i].Reset();
            _outputUav[i].Reset();
            _outputTex[i].Reset();
        }
        _outputCount = 0;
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

    QualityPreset _quality = QualityPreset::Balanced;
    bool _collectTiming = false;
    bool _hdrActive = false;
    bool _activePerfMode = false;
    std::string _activeVariantLabel = "unknown";
    DXGI_FORMAT _inputFormat = DXGI_FORMAT_B8G8R8A8_UNORM;
    DXGI_FORMAT _outputFormat = DXGI_FORMAT_R8G8B8A8_UNORM;
    uint32_t _width = 0;
    uint32_t _height = 0;
    uint32_t _outputCount = 0;
    uint32_t _versionMajor = 0, _versionMinor = 0, _versionPatch = 0;

    ComPtr<ID3D11Texture2D> _outputTex[FX_MAX_OUTPUTS];
    ComPtr<ID3D11UnorderedAccessView> _outputUav[FX_MAX_OUTPUTS];
    ComPtr<ID3D11ShaderResourceView> _outputSrv[FX_MAX_OUTPUTS];

    FrayxelStats _stats{};
};

} // namespace frayxel_host
