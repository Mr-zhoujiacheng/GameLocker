#pragma once

#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <windows.h>
#include <algorithm>
#include <cstdint>
#include <string>

namespace frayxel_host {

using Microsoft::WRL::ComPtr;

class OverlayPresenter {
public:
    static constexpr const wchar_t* WindowClassName = L"GameLockerFrayxelOverlay";

    ~OverlayPresenter() { Shutdown(); }

    static bool IsMonitorHdrEnabled(HMONITOR monitor, IDXGIFactory4* factory) {
        if (!monitor || !factory) return false;
        ComPtr<IDXGIAdapter1> adapter;
        for (UINT a = 0; factory->EnumAdapters1(a, &adapter) != DXGI_ERROR_NOT_FOUND; ++a, adapter.Reset()) {
            ComPtr<IDXGIOutput> output;
            for (UINT o = 0; adapter->EnumOutputs(o, &output) != DXGI_ERROR_NOT_FOUND; ++o, output.Reset()) {
                ComPtr<IDXGIOutput6> output6;
                if (FAILED(output.As(&output6))) continue;
                DXGI_OUTPUT_DESC1 desc{};
                if (SUCCEEDED(output6->GetDesc1(&desc)) && desc.Monitor == monitor) {
                    return desc.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020;
                }
            }
        }
        return false;
    }

    static double GetMonitorRefreshHz(HMONITOR monitor) {
        if (!monitor) return 60.0;
        MONITORINFOEXW mi{};
        mi.cbSize = sizeof(mi);
        if (!GetMonitorInfoW(monitor, &mi)) return 60.0;
        DEVMODEW dm{};
        dm.dmSize = sizeof(dm);
        if (EnumDisplaySettingsW(mi.szDevice, ENUM_CURRENT_SETTINGS, &dm) && dm.dmDisplayFrequency > 1) {
            return static_cast<double>(dm.dmDisplayFrequency);
        }
        return 60.0;
    }

    bool Initialize(HINSTANCE hInstance, ID3D11Device* device, ID3D11DeviceContext* context,
                    IDXGIFactory4* factory, const RECT& initialRect, bool hdrScrgb,
                    bool allowTearing, std::wstring& outError) {
        Shutdown();
        _hInstance = hInstance;
        _device = device;
        _context = context;
        _hdrScrgb = hdrScrgb;

        ComPtr<IDXGIFactory5> factory5;
        BOOL tearingSupported = FALSE;
        if (allowTearing && SUCCEEDED(factory->QueryInterface(IID_PPV_ARGS(&factory5)))) {
            if (SUCCEEDED(factory5->CheckFeatureSupport(DXGI_FEATURE_PRESENT_ALLOW_TEARING,
                                                        &tearingSupported, sizeof(tearingSupported)))) {
                _allowTearing = (tearingSupported == TRUE);
            }
        }

        if (!CreateOverlayWindow(initialRect, outError)) return false;
        if (!CreateShaders(outError)) return false;

        const uint32_t w = static_cast<uint32_t>(std::max<LONG>(16, initialRect.right - initialRect.left));
        const uint32_t h = static_cast<uint32_t>(std::max<LONG>(16, initialRect.bottom - initialRect.top));
        if (!CreateSwapChain(factory, w, h, outError)) return false;

        return true;
    }

    void Shutdown() {
        _rtv.Reset();
        _backBuffer.Reset();
        _swapChain.Reset();
        _sampler.Reset();
        _ps.Reset();
        _vs.Reset();
        _context.Reset();
        _device.Reset();
        if (_hwnd) {
            DestroyWindow(_hwnd);
            _hwnd = nullptr;
        }
        _visible = false;
        _width = 0;
        _height = 0;
    }

    HWND Hwnd() const { return _hwnd; }
    bool IsVisible() const { return _visible; }
    bool IsHdrScrgb() const { return _hdrScrgb; }
    bool IsTearingActive() const { return _allowTearing; }

    void UpdateBounds(const RECT& rect, bool visible) {
        if (!_hwnd) return;
        const int x = rect.left;
        const int y = rect.top;
        const int w = std::max<int>(16, rect.right - rect.left);
        const int h = std::max<int>(16, rect.bottom - rect.top);

        if (!visible) {
            if (_visible) {
                ShowWindow(_hwnd, SW_HIDE);
                _visible = false;
            }
            return;
        }

        const bool rectChanged = (rect.left != _rect.left || rect.top != _rect.top ||
                                  rect.right != _rect.right || rect.bottom != _rect.bottom);
        if (rectChanged || !_visible) {
            SetWindowPos(_hwnd, HWND_TOPMOST, x, y, w, h,
                         SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOSENDCHANGING);
            _rect = rect;
            _visible = true;
        }

        if (static_cast<uint32_t>(w) != _width || static_cast<uint32_t>(h) != _height) {
            ResizeSwapChain(static_cast<uint32_t>(w), static_cast<uint32_t>(h));
        }
    }

    // Periodically verify our overlay hasn't slipped behind a borderless fullscreen game.
    void EnsureAbove(HWND targetHwnd) {
        if (!_hwnd || !_visible || !targetHwnd) return;
        if (!IsWindowVisible(_hwnd)) {
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                         SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            return;
        }
        HWND cur = GetWindow(_hwnd, GW_HWNDPREV);
        while (cur) {
            if (cur == targetHwnd) {
                SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                             SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                return;
            }
            cur = GetWindow(cur, GW_HWNDPREV);
        }
    }

    HRESULT PresentTexture(ID3D11Texture2D* srcTex, ID3D11ShaderResourceView* srcSrv) {
        if (!_swapChain || !_backBuffer || !_rtv || !srcSrv || !_visible) return S_OK;

        // Fast path: direct GPU CopyResource when dimensions and DXGI format match the backbuffer
        // (zero shader/sampler/rasterizer overhead — all SDR generated frames and ALL HDR frames).
        bool copiedDirect = false;
        if (srcTex) {
            D3D11_TEXTURE2D_DESC sd{};
            srcTex->GetDesc(&sd);
            if (sd.Width == _width && sd.Height == _height && sd.Format == _swapFormat && sd.SampleDesc.Count == 1) {
                _context->CopyResource(_backBuffer.Get(), srcTex);
                copiedDirect = true;
            }
        }

        if (!copiedDirect) {
            D3D11_VIEWPORT vp{};
            vp.Width = static_cast<float>(_width);
            vp.Height = static_cast<float>(_height);
            vp.MinDepth = 0.0f;
            vp.MaxDepth = 1.0f;

            ID3D11RenderTargetView* rtvs[] = {_rtv.Get()};
            _context->OMSetRenderTargets(1, rtvs, nullptr);
            _context->RSSetViewports(1, &vp);
            _context->IASetInputLayout(nullptr);
            _context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            _context->VSSetShader(_vs.Get(), nullptr, 0);
            _context->PSSetShader(_ps.Get(), nullptr, 0);

            ID3D11ShaderResourceView* srvs[] = {srcSrv};
            ID3D11SamplerState* samplers[] = {_sampler.Get()};
            _context->PSSetShaderResources(0, 1, srvs);
            _context->PSSetSamplers(0, 1, samplers);

            _context->Draw(3, 0);

            ID3D11ShaderResourceView* nullSrv[] = {nullptr};
            _context->PSSetShaderResources(0, 1, nullSrv);
        }

        // syncInterval = 0 because our high-resolution pacer schedules each frame.
        // Never block on a latency-1 waitable handle between generated & real frames:
        // that previously stalled every 2nd Present for a full DWM VSync (16ms).
        HRESULT hr = _allowTearing
            ? _swapChain->Present(0u, DXGI_PRESENT_ALLOW_TEARING)
            : _swapChain->Present(0u, 0u);
        if (hr == DXGI_ERROR_INVALID_CALL && _allowTearing) {
            _allowTearing = false;
            hr = _swapChain->Present(0u, 0u);
        }
        return hr;
    }

    void PumpMessages() {
        MSG msg{};
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

private:
    static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
        switch (msg) {
            case WM_NCHITTEST:
                return HTTRANSPARENT;
            case WM_MOUSEACTIVATE:
                return MA_NOACTIVATE;
            case WM_ERASEBKGND:
                return 1;
            default:
                return DefWindowProcW(hwnd, msg, wp, lp);
        }
    }

    bool CreateOverlayWindow(const RECT& r, std::wstring& outError) {
        WNDCLASSEXW wc{};
        wc.cbSize = sizeof(wc);
        wc.lpfnWndProc = WndProc;
        wc.hInstance = _hInstance;
        wc.lpszClassName = WindowClassName;
        RegisterClassExW(&wc);

        const int w = std::max<int>(16, r.right - r.left);
        const int h = std::max<int>(16, r.bottom - r.top);
        // WS_EX_NOREDIRECTIONBITMAP eliminates GDI redirection bitmap copy;
        // WS_EX_LAYERED (LWA_ALPHA=255) + WS_EX_TRANSPARENT gives true cross-process click-through
        // while staying DirectFlip-eligible on Windows 10/11.
        const DWORD exStyle = WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_LAYERED |
                              WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_NOREDIRECTIONBITMAP;
        _hwnd = CreateWindowExW(exStyle, WindowClassName, L"GameLocker Frayxel Overlay",
                                WS_POPUP, r.left, r.top, w, h,
                                nullptr, nullptr, _hInstance, nullptr);
        if (!_hwnd) {
            outError = L"Failed to create overlay window.";
            return false;
        }
        SetLayeredWindowAttributes(_hwnd, 0, 255, LWA_ALPHA);
        SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
        _rect = r;
        _visible = false;
        return true;
    }

    bool CreateShaders(std::wstring& outError) {
        static constexpr const char* kVsSrc = R"(
struct VsOut {
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};
VsOut main(uint id : SV_VertexID) {
    VsOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.uv = uv;
    o.pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return o;
}
)";
        static constexpr const char* kPsSrc = R"(
Texture2D srcTex : register(t0);
SamplerState linSamp : register(s0);
float4 main(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target {
    float3 c = srcTex.Sample(linSamp, uv).rgb;
    return float4(c, 1.0);
}
)";
        ComPtr<ID3DBlob> vsBlob, psBlob, errBlob;
        HRESULT hr = D3DCompile(kVsSrc, strlen(kVsSrc), "blit_vs", nullptr, nullptr,
                                "main", "vs_5_0", D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &vsBlob, &errBlob);
        if (FAILED(hr)) {
            outError = L"Failed to compile blit vertex shader.";
            return false;
        }
        hr = D3DCompile(kPsSrc, strlen(kPsSrc), "blit_ps", nullptr, nullptr,
                        "main", "ps_5_0", D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &psBlob, &errBlob);
        if (FAILED(hr)) {
            outError = L"Failed to compile blit pixel shader.";
            return false;
        }
        if (FAILED(_device->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, &_vs)) ||
            FAILED(_device->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, &_ps))) {
            outError = L"Failed to create blit shaders.";
            return false;
        }

        D3D11_SAMPLER_DESC sd{};
        sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        if (FAILED(_device->CreateSamplerState(&sd, &_sampler))) {
            outError = L"Failed to create blit sampler.";
            return false;
        }
        return true;
    }

    bool CreateSwapChain(IDXGIFactory4* factory, uint32_t width, uint32_t height, std::wstring& outError) {
        _width = width;
        _height = height;
        _swapFormat = _hdrScrgb ? DXGI_FORMAT_R16G16B16A16_FLOAT : DXGI_FORMAT_R8G8B8A8_UNORM;
        _swapFlags = _allowTearing ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0u;

        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width = width;
        desc.Height = height;
        desc.Format = _swapFormat;
        desc.SampleDesc.Count = 1;
        desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount = 3;
        desc.Scaling = DXGI_SCALING_STRETCH;
        desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        desc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        desc.Flags = _swapFlags;

        ComPtr<IDXGISwapChain1> sc1;
        HRESULT hr = factory->CreateSwapChainForHwnd(_device.Get(), _hwnd, &desc, nullptr, nullptr, &sc1);
        if (FAILED(hr) && _allowTearing) {
            _allowTearing = false;
            _swapFlags = 0u;
            desc.Flags = 0u;
            hr = factory->CreateSwapChainForHwnd(_device.Get(), _hwnd, &desc, nullptr, nullptr, &sc1);
        }
        if (FAILED(hr)) {
            outError = L"CreateSwapChainForHwnd failed.";
            return false;
        }
        factory->MakeWindowAssociation(_hwnd, DXGI_MWA_NO_ALT_ENTER | DXGI_MWA_NO_WINDOW_CHANGES);

        if (FAILED(sc1.As(&_swapChain))) {
            outError = L"QueryInterface IDXGISwapChain3 failed.";
            return false;
        }

        const DXGI_COLOR_SPACE_TYPE cs = _hdrScrgb
            ? DXGI_COLOR_SPACE_RGB_FULL_G10_NONE_P709
            : DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709;
        UINT support = 0;
        if (SUCCEEDED(_swapChain->CheckColorSpaceSupport(cs, &support)) &&
            (support & DXGI_SWAP_CHAIN_COLOR_SPACE_SUPPORT_FLAG_PRESENT) != 0) {
            _swapChain->SetColorSpace1(cs);
        }

        return CreateBackBufferViews(outError);
    }

    bool ResizeSwapChain(uint32_t width, uint32_t height) {
        if (!_swapChain || width < 16 || height < 16) return false;
        _context->OMSetRenderTargets(0, nullptr, nullptr);
        _rtv.Reset();
        _backBuffer.Reset();
        const HRESULT hr = _swapChain->ResizeBuffers(0, width, height, _swapFormat, _swapFlags);
        if (FAILED(hr)) return false;
        _width = width;
        _height = height;
        std::wstring ignored;
        return CreateBackBufferViews(ignored);
    }

    bool CreateBackBufferViews(std::wstring& outError) {
        _rtv.Reset();
        _backBuffer.Reset();
        if (FAILED(_swapChain->GetBuffer(0, IID_PPV_ARGS(&_backBuffer)))) {
            outError = L"SwapChain GetBuffer failed.";
            return false;
        }
        if (FAILED(_device->CreateRenderTargetView(_backBuffer.Get(), nullptr, &_rtv))) {
            outError = L"CreateRenderTargetView failed.";
            return false;
        }
        return true;
    }

    HINSTANCE _hInstance = nullptr;
    HWND _hwnd = nullptr;
    RECT _rect{};
    bool _visible = false;
    bool _hdrScrgb = false;
    bool _allowTearing = false;
    UINT _swapFlags = 0;
    DXGI_FORMAT _swapFormat = DXGI_FORMAT_R8G8B8A8_UNORM;
    uint32_t _width = 0;
    uint32_t _height = 0;

    ComPtr<ID3D11Device> _device;
    ComPtr<ID3D11DeviceContext> _context;
    ComPtr<IDXGISwapChain3> _swapChain;
    ComPtr<ID3D11Texture2D> _backBuffer;
    ComPtr<ID3D11RenderTargetView> _rtv;
    ComPtr<ID3D11VertexShader> _vs;
    ComPtr<ID3D11PixelShader> _ps;
    ComPtr<ID3D11SamplerState> _sampler;
};

} // namespace frayxel_host
