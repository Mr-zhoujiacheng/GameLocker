#define NOMINMAX
#include <windows.h>
#include <dwmapi.h>
#include <timeapi.h>
#include <d3d11_4.h>
#include <dxgi1_6.h>
#include <wrl/client.h>

#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <deque>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

#include "FrayxelEngine.h"
#include "OverlayPresenter.h"

using Microsoft::WRL::ComPtr;
namespace wgc = winrt::Windows::Graphics::Capture;
namespace wgdx = winrt::Windows::Graphics::DirectX;
namespace wgd3d = winrt::Windows::Graphics::DirectX::Direct3D11;

namespace {

struct HostOptions {
    HWND targetHwnd = nullptr;
    DWORD parentPid = 0;
    frayxel_host::QualityPreset quality = frayxel_host::QualityPreset::Balanced;
    bool adaptive = false;
    uint32_t multiplier = 2;
    uint32_t targetFps = 120;
    bool wantHdr = false;
    bool allowTearing = true;
    bool captureCursor = true;
    bool requireForeground = true;
    bool collectTiming = false;
    std::wstring statusPath;
    std::wstring logPath;
    std::wstring stopEventName;
    std::wstring sdkDllPath;
    std::wstring probeDllPath;
};

struct CapturedFrameSlot {
    wgc::Direct3D11CaptureFrame frame{nullptr};
    int64_t arriveQpc = 0;
    uint64_t wgcTimestampNs = 0;
};

std::wstring DefaultSidecarPath(const wchar_t* fileName) {
    wchar_t exe[32768]{};
    const DWORD n = GetModuleFileNameW(nullptr, exe, static_cast<DWORD>(std::size(exe)));
    if (n == 0 || n >= std::size(exe)) return fileName;
    return (std::filesystem::path(exe).parent_path() / fileName).wstring();
}

std::string WideToUtf8(const std::wstring& w) {
    if (w.empty()) return {};
    const int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), nullptr, 0, nullptr, nullptr);
    if (n <= 0) return {};
    std::string s(static_cast<size_t>(n), '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), s.data(), n, nullptr, nullptr);
    return s;
}

std::string EscapeJson(const std::string& s) {
    std::string out;
    out.reserve(s.size() + 8);
    for (char c : s) {
        switch (c) {
            case '\\': out += "\\\\"; break;
            case '"': out += "\\\""; break;
            case '\r': out += "\\r"; break;
            case '\n': out += "\\n"; break;
            case '\t': out += "\\t"; break;
            default:
                if (static_cast<unsigned char>(c) >= 0x20) out += c;
                break;
        }
    }
    return out;
}

class HostLogger {
public:
    void Open(const std::wstring& path) {
        if (path.empty()) return;
        _file.open(path, std::ios::out | std::ios::trunc);
    }

    void Log(const std::string& msg) {
        if (!_file.is_open()) return;
        _file << "[" << GetTickCount64() << "] " << msg << "\n";
        _file.flush();
    }

    void LogW(const std::wstring& msg) { Log(WideToUtf8(msg)); }

private:
    std::ofstream _file;
};

HostLogger g_log;
std::atomic<bool> g_stopRequested{false};

BOOL WINAPI ConsoleCtrlHandler(DWORD ctrlType) {
    if (ctrlType == CTRL_C_EVENT || ctrlType == CTRL_CLOSE_EVENT || ctrlType == CTRL_BREAK_EVENT) {
        g_stopRequested.store(true);
        return TRUE;
    }
    return FALSE;
}

bool ParseArgs(int argc, wchar_t** argv, HostOptions& opts) {
    for (int i = 1; i < argc; ++i) {
        const std::wstring arg = argv[i];
        auto next = [&]() -> std::wstring {
            return (i + 1 < argc) ? std::wstring(argv[++i]) : std::wstring();
        };
        if (arg == L"--hwnd") {
            const auto v = next();
            if (!v.empty()) {
                const uint64_t raw = std::stoull(v, nullptr, 0);
                opts.targetHwnd = reinterpret_cast<HWND>(static_cast<uintptr_t>(raw));
            }
        } else if (arg == L"--parent") {
            const auto v = next();
            if (!v.empty()) opts.parentPid = static_cast<DWORD>(std::stoul(v, nullptr, 0));
        } else if (arg == L"--quality") {
            const auto v = next();
            if (v == L"standard") opts.quality = frayxel_host::QualityPreset::Standard;
            else if (v == L"performance") opts.quality = frayxel_host::QualityPreset::Performance;
            else opts.quality = frayxel_host::QualityPreset::Balanced;
        } else if (arg == L"--mode") {
            opts.adaptive = (next() == L"adaptive");
        } else if (arg == L"--multiplier") {
            const auto v = next();
            if (!v.empty()) opts.multiplier = std::clamp<uint32_t>(std::stoul(v), 2u, 6u);
        } else if (arg == L"--target-fps") {
            const auto v = next();
            if (!v.empty()) opts.targetFps = std::clamp<uint32_t>(std::stoul(v), 30u, 240u);
        } else if (arg == L"--hdr") {
            const auto v = next();
            opts.wantHdr = (v == L"1" || v == L"true" || v == L"auto");
        } else if (arg == L"--tearing") {
            const auto v = next();
            opts.allowTearing = !(v == L"0" || v == L"false");
        } else if (arg == L"--cursor") {
            const auto v = next();
            opts.captureCursor = !(v == L"0" || v == L"false");
        } else if (arg == L"--require-foreground") {
            const auto v = next();
            opts.requireForeground = !(v == L"0" || v == L"false");
        } else if (arg == L"--timing") {
            const auto v = next();
            opts.collectTiming = (v == L"1" || v == L"true");
        } else if (arg == L"--status") {
            opts.statusPath = next();
        } else if (arg == L"--log") {
            opts.logPath = next();
        } else if (arg == L"--stop-event") {
            opts.stopEventName = next();
        } else if (arg == L"--sdk-dll") {
            opts.sdkDllPath = next();
        } else if (arg == L"--probe-dll") {
            opts.probeDllPath = next();
        }
    }

    if (opts.statusPath.empty()) opts.statusPath = DefaultSidecarPath(L"FrayxelHost.status.json");
    if (opts.logPath.empty()) opts.logPath = DefaultSidecarPath(L"FrayxelHost.log");
    if (!opts.probeDllPath.empty()) return true;
    return opts.targetHwnd != nullptr && IsWindow(opts.targetHwnd);
}

bool GetTargetCaptureScreenRect(HWND hwnd, RECT& outRect) {
    RECT rc{};
    if (FAILED(DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, &rc, sizeof(rc)))) {
        if (!GetWindowRect(hwnd, &rc)) return false;
    }
    outRect = rc;
    return (outRect.right - outRect.left) >= 32 && (outRect.bottom - outRect.top) >= 32;
}

bool IsTargetActiveForeground(HWND targetHwnd, DWORD targetPid, HWND overlayHwnd) {
    const HWND fg = GetForegroundWindow();
    if (!fg) return false;
    if (fg == targetHwnd || fg == overlayHwnd) return true;
    DWORD fgPid = 0;
    GetWindowThreadProcessId(fg, &fgPid);
    return fgPid == targetPid;
}

struct StatusSnapshot {
    DWORD pid = 0;
    DWORD gamePid = 0;
    uintptr_t hwnd = 0;
    std::string state = "starting";
    bool active = false;
    bool paused = false;
    bool hdrRequested = false;
    bool hdrActive = false;
    std::string quality = "balanced";
    std::string mode = "fixed";
    uint32_t multiplier = 2;
    uint32_t targetFps = 120;
    uint32_t width = 0;
    uint32_t height = 0;
    double sourceFps = 0.0;
    double outputFps = 0.0;
    double flowMs = 0.0;
    double fusionMs = 0.0;
    std::string sdkVersion;
    std::string error;
};

void WriteStatusFileSync(const std::wstring& path, const StatusSnapshot& st) {
    if (path.empty()) return;
    std::ostringstream ss;
    ss << std::fixed << std::setprecision(2);
    ss << "{\n"
       << "  \"pid\": " << st.pid << ",\n"
       << "  \"gamePid\": " << st.gamePid << ",\n"
       << "  \"hwnd\": " << st.hwnd << ",\n"
       << "  \"stampMs\": " << GetTickCount64() << ",\n"
       << "  \"state\": \"" << EscapeJson(st.state) << "\",\n"
       << "  \"active\": " << (st.active ? "true" : "false") << ",\n"
       << "  \"paused\": " << (st.paused ? "true" : "false") << ",\n"
       << "  \"hdrRequested\": " << (st.hdrRequested ? "true" : "false") << ",\n"
       << "  \"hdrActive\": " << (st.hdrActive ? "true" : "false") << ",\n"
       << "  \"quality\": \"" << EscapeJson(st.quality) << "\",\n"
       << "  \"mode\": \"" << EscapeJson(st.mode) << "\",\n"
       << "  \"multiplier\": " << st.multiplier << ",\n"
       << "  \"targetFps\": " << st.targetFps << ",\n"
       << "  \"width\": " << st.width << ",\n"
       << "  \"height\": " << st.height << ",\n"
       << "  \"sourceFps\": " << st.sourceFps << ",\n"
       << "  \"outputFps\": " << st.outputFps << ",\n"
       << "  \"flowMs\": " << st.flowMs << ",\n"
       << "  \"fusionMs\": " << st.fusionMs << ",\n"
       << "  \"sdkVersion\": \"" << EscapeJson(st.sdkVersion) << "\",\n"
       << "  \"error\": \"" << EscapeJson(st.error) << "\"\n"
       << "}\n";

    // No MOVEFILE_WRITE_THROUGH: avoids stalling disk flush during gameplay
    const std::wstring tmpPath = path + L".tmp";
    {
        std::ofstream f(tmpPath, std::ios::out | std::ios::trunc | std::ios::binary);
        if (!f.is_open()) return;
        const auto data = ss.str();
        f.write(data.data(), static_cast<std::streamsize>(data.size()));
    }
    MoveFileExW(tmpPath.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING);
}

// Asynchronous background status publisher so the render loop NEVER blocks on disk I/O.
class AsyncStatusWriter {
public:
    AsyncStatusWriter(std::wstring path) : _path(std::move(path)) {
        _wakeEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    }

    ~AsyncStatusWriter() { Stop(); }

    void Start(const StatusSnapshot& initial) {
        {
            std::lock_guard<std::mutex> lock(_mtx);
            _snapshot = initial;
            _dirty = true;
        }
        _running.store(true);
        _thread = std::thread([this]() {
            SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL);
            while (_running.load()) {
                WaitForSingleObject(_wakeEvent, 450);
                StatusSnapshot copy;
                {
                    std::lock_guard<std::mutex> lock(_mtx);
                    copy = _snapshot;
                    _dirty = false;
                }
                WriteStatusFileSync(_path, copy);
            }
        });
    }

    void Publish(const StatusSnapshot& st, bool immediate = false) {
        {
            std::lock_guard<std::mutex> lock(_mtx);
            _snapshot = st;
            _dirty = true;
        }
        if (immediate && _wakeEvent) SetEvent(_wakeEvent);
    }

    void Stop(const StatusSnapshot* finalState = nullptr) {
        if (_running.exchange(false)) {
            if (_wakeEvent) SetEvent(_wakeEvent);
            if (_thread.joinable()) _thread.join();
        }
        if (finalState) {
            WriteStatusFileSync(_path, *finalState);
        }
        if (_wakeEvent) {
            CloseHandle(_wakeEvent);
            _wakeEvent = nullptr;
        }
    }

private:
    std::wstring _path;
    std::mutex _mtx;
    StatusSnapshot _snapshot{};
    bool _dirty = false;
    std::atomic<bool> _running{false};
    HANDLE _wakeEvent = nullptr;
    std::thread _thread;
};

class RollingFps {
public:
    void Record(double nowSec) {
        _stamps.push_back(nowSec);
        while (!_stamps.empty() && (nowSec - _stamps.front()) > 1.0) {
            _stamps.pop_front();
        }
    }

    void Clear() { _stamps.clear(); }

    double Value(double nowSec) {
        while (!_stamps.empty() && (nowSec - _stamps.front()) > 1.0) {
            _stamps.pop_front();
        }
        if (_stamps.size() < 2) return 0.0;
        const double span = _stamps.back() - _stamps.front();
        if (span <= 0.05) return 0.0;
        return static_cast<double>(_stamps.size() - 1) / span;
    }

private:
    std::deque<double> _stamps;
};

int64_t NowQpc() {
    LARGE_INTEGER li{};
    QueryPerformanceCounter(&li);
    return li.QuadPart;
}

double QpcFreq() {
    static const double freq = []() {
        LARGE_INTEGER li{};
        QueryPerformanceFrequency(&li);
        return static_cast<double>(li.QuadPart);
    }();
    return freq;
}

// Wait until targetQpc, waking early if frameEvent or stopEvent signals.
void WaitUntilOrWake(int64_t targetQpc, HANDLE frameEvent, HANDLE stopEvent) {
    const double invFreqMs = 1000.0 / QpcFreq();
    for (;;) {
        const int64_t now = NowQpc();
        if (now >= targetQpc || g_stopRequested.load()) return;

        const double remainMs = static_cast<double>(targetQpc - now) * invFreqMs;
        if (remainMs <= 1.0) {
            if (WaitForSingleObject(frameEvent, 0) == WAIT_OBJECT_0) return;
            if (stopEvent && WaitForSingleObject(stopEvent, 0) == WAIT_OBJECT_0) {
                g_stopRequested.store(true);
                return;
            }
            YieldProcessor();
            continue;
        }

        const DWORD waitMs = static_cast<DWORD>(std::max(1.0, remainMs - 1.0));
        HANDLE handles[2] = {frameEvent, stopEvent};
        const DWORD count = stopEvent ? 2u : 1u;
        const DWORD wr = WaitForMultipleObjects(count, handles, FALSE, waitMs);
        if (wr == WAIT_OBJECT_0) return;
        if (stopEvent && wr == WAIT_OBJECT_0 + 1) {
            g_stopRequested.store(true);
            return;
        }
    }
}

bool CopyCaptureTexture(ID3D11Device* device, ID3D11DeviceContext* ctx,
                        ID3D11Texture2D* src,
                        ComPtr<ID3D11Texture2D>& dst,
                        ComPtr<ID3D11ShaderResourceView>& dstSrv,
                        uint32_t& outW, uint32_t& outH) {
    D3D11_TEXTURE2D_DESC sd{};
    src->GetDesc(&sd);
    outW = sd.Width;
    outH = sd.Height;

    bool needCreate = !dst || !dstSrv;
    if (!needCreate) {
        D3D11_TEXTURE2D_DESC dd{};
        dst->GetDesc(&dd);
        if (dd.Width != sd.Width || dd.Height != sd.Height || dd.Format != sd.Format) {
            needCreate = true;
        }
    }
    if (needCreate) {
        dst.Reset();
        dstSrv.Reset();
        D3D11_TEXTURE2D_DESC dd{};
        dd.Width = sd.Width;
        dd.Height = sd.Height;
        dd.MipLevels = 1;
        dd.ArraySize = 1;
        dd.Format = sd.Format;
        dd.SampleDesc.Count = 1;
        dd.Usage = D3D11_USAGE_DEFAULT;
        dd.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        if (FAILED(device->CreateTexture2D(&dd, nullptr, &dst))) return false;
        if (FAILED(device->CreateShaderResourceView(dst.Get(), nullptr, &dstSrv))) return false;
    }

    ctx->CopyResource(dst.Get(), src);
    return true;
}

const char* QualityName(frayxel_host::QualityPreset q) {
    switch (q) {
        case frayxel_host::QualityPreset::Standard: return "standard";
        case frayxel_host::QualityPreset::Performance: return "performance";
        case frayxel_host::QualityPreset::Balanced:
        default: return "balanced";
    }
}

} // namespace

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE, PWSTR, int) {
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    SetConsoleCtrlHandler(ConsoleCtrlHandler, TRUE);

    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    HostOptions opts{};
    const bool argsOk = argv && ParseArgs(argc, argv, opts);
    if (argv) LocalFree(argv);

    g_log.Open(opts.logPath);

    StatusSnapshot status{};
    status.pid = GetCurrentProcessId();
    status.hwnd = reinterpret_cast<uintptr_t>(opts.targetHwnd);
    status.hdrRequested = opts.wantHdr;
    status.quality = QualityName(opts.quality);
    status.mode = opts.adaptive ? "adaptive" : "fixed";
    status.multiplier = opts.multiplier;
    status.targetFps = opts.targetFps;

    if (!argsOk) {
        status.state = "error";
        status.error = "Invalid or missing --hwnd target window.";
        WriteStatusFileSync(opts.statusPath, status);
        g_log.Log(status.error);
        return 2;
    }

    if (!opts.probeDllPath.empty()) {
        std::string ver;
        std::wstring errW;
        const bool ok = frayxel_host::FrayxelEngine::ProbeDll(opts.probeDllPath, ver, errW);
        status.state = ok ? "probe-ok" : "error";
        status.sdkVersion = ver;
        status.error = ok ? "" : WideToUtf8(errW);
        if (!opts.statusPath.empty()) WriteStatusFileSync(opts.statusPath, status);
        return ok ? 0 : 3;
    }

    DWORD targetPid = 0;
    GetWindowThreadProcessId(opts.targetHwnd, &targetPid);
    status.gamePid = targetPid;
    WriteStatusFileSync(opts.statusPath, status);

    HANDLE parentHandle = nullptr;
    if (opts.parentPid != 0) {
        parentHandle = OpenProcess(SYNCHRONIZE, FALSE, opts.parentPid);
    }
    HANDLE stopEvent = nullptr;
    if (!opts.stopEventName.empty()) {
        stopEvent = CreateEventW(nullptr, TRUE, FALSE, opts.stopEventName.c_str());
    }
    HANDLE frameEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);

    timeBeginPeriod(1);
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
    winrt::init_apartment(winrt::apartment_type::multi_threaded);

    AsyncStatusWriter statusWriter(opts.statusPath);
    int exitCode = 0;
    try {
        ComPtr<IDXGIFactory4> factory;
        if (FAILED(CreateDXGIFactory2(0, IID_PPV_ARGS(&factory)))) {
            throw std::runtime_error("CreateDXGIFactory2 failed.");
        }

        ComPtr<ID3D11Device> device;
        ComPtr<ID3D11DeviceContext> context;
        D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
        D3D_FEATURE_LEVEL achieved{};
        HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
                                       D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                                       levels, static_cast<UINT>(std::size(levels)),
                                       D3D11_SDK_VERSION, &device, &achieved, &context);
        if (FAILED(hr)) {
            throw std::runtime_error("D3D11CreateDevice failed.");
        }
        ComPtr<ID3D11Multithread> mt;
        if (SUCCEEDED(device.As(&mt))) {
            mt->SetMultithreadProtected(TRUE);
        }

        // Prioritize Frayxel GPU commands & cap frame latency so a busy 3D game doesn't starve pacing
        ComPtr<IDXGIDevice1> dxgiDevice1;
        if (SUCCEEDED(device.As(&dxgiDevice1))) {
            dxgiDevice1->SetMaximumFrameLatency(1);
            dxgiDevice1->SetGPUThreadPriority(5);
        }

        const HMONITOR hmon = MonitorFromWindow(opts.targetHwnd, MONITOR_DEFAULTTONEAREST);
        const bool monitorHdr = frayxel_host::OverlayPresenter::IsMonitorHdrEnabled(hmon, factory.Get());
        const bool requestScrgb = opts.wantHdr && monitorHdr;
        g_log.Log(std::string("Init: wantHdr=") + (opts.wantHdr ? "1" : "0") +
                  " monitorHdr=" + (monitorHdr ? "1" : "0") +
                  " quality=" + QualityName(opts.quality) +
                  " mode=" + (opts.adaptive ? "adaptive" : "fixed") +
                  " mult=" + std::to_string(opts.multiplier) +
                  " targetFps=" + std::to_string(opts.targetFps));

        frayxel_host::FrayxelEngine engine;
        std::wstring errW;
        if (!engine.Initialize(device.Get(), opts.quality, requestScrgb, opts.sdkDllPath, opts.collectTiming, errW)) {
            throw std::runtime_error(WideToUtf8(errW));
        }
        status.hdrActive = engine.IsHdrActive();
        status.sdkVersion = engine.VersionString();
        g_log.Log("Frayxel SDK loaded v" + status.sdkVersion +
                  " hdrActive=" + (status.hdrActive ? "1" : "0") +
                  " cachedFlow=" + (engine.SupportsCachedFlow() ? "1" : "0"));

        RECT targetRect{};
        if (!GetTargetCaptureScreenRect(opts.targetHwnd, targetRect)) {
            targetRect = {0, 0, 1280, 720};
        }

        frayxel_host::OverlayPresenter presenter;
        if (!presenter.Initialize(hInstance, device.Get(), context.Get(), factory.Get(),
                                  targetRect, status.hdrActive, opts.allowTearing, errW)) {
            throw std::runtime_error(WideToUtf8(errW));
        }

        ComPtr<IDXGIDevice> dxgiDevice;
        if (FAILED(device.As(&dxgiDevice))) {
            throw std::runtime_error("QueryInterface IDXGIDevice failed.");
        }
        winrt::com_ptr<IInspectable> inspectableDevice;
        if (FAILED(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.Get(), inspectableDevice.put()))) {
            throw std::runtime_error("CreateDirect3D11DeviceFromDXGIDevice failed.");
        }
        auto winrtDevice = inspectableDevice.as<wgd3d::IDirect3DDevice>();

        auto activationFactory = winrt::get_activation_factory<wgc::GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        wgc::GraphicsCaptureItem item{nullptr};
        hr = activationFactory->CreateForWindow(opts.targetHwnd,
                                                winrt::guid_of<ABI::Windows::Graphics::Capture::IGraphicsCaptureItem>(),
                                                winrt::put_abi(item));
        if (FAILED(hr) || !item) {
            throw std::runtime_error("WGC CreateForWindow failed (target may be elevated or unsupported).");
        }

        const auto pixelFormat = status.hdrActive
            ? wgdx::DirectXPixelFormat::R16G16B16A16Float
            : wgdx::DirectXPixelFormat::B8G8R8A8UIntNormalized;

        auto lastSize = item.Size();
        // 3 buffers prevent WGC producer starvation when pacing waits on the render thread
        auto framePool = wgc::Direct3D11CaptureFramePool::CreateFreeThreaded(winrtDevice, pixelFormat, 3, lastSize);
        auto session = framePool.CreateCaptureSession(item);
        try { session.IsCursorCaptureEnabled(opts.captureCursor); } catch (...) {}
        try { session.IsBorderRequired(false); } catch (...) {}

        std::mutex slotMutex;
        CapturedFrameSlot pendingSlot{};
        std::atomic<bool> itemClosed{false};

        auto closedToken = item.Closed([&](auto&&, auto&&) {
            itemClosed.store(true);
            SetEvent(frameEvent);
        });

        auto frameToken = framePool.FrameArrived([&](wgc::Direct3D11CaptureFramePool const& sender, auto&&) {
            auto frame = sender.TryGetNextFrame();
            if (!frame) return;
            const int64_t qpc = NowQpc();
            const uint64_t tsNs = static_cast<uint64_t>(std::max<int64_t>(0, frame.SystemRelativeTime().count())) * 100ull;
            {
                std::lock_guard<std::mutex> lock(slotMutex);
                if (pendingSlot.frame) pendingSlot.frame.Close();
                pendingSlot.frame = std::move(frame);
                pendingSlot.arriveQpc = qpc;
                pendingSlot.wgcTimestampNs = tsNs;
            }
            SetEvent(frameEvent);
        });

        session.StartCapture();
        g_log.Log("WGC capture started.");

        ComPtr<ID3D11Texture2D> currentOrigTex;
        ComPtr<ID3D11ShaderResourceView> currentOrigSrv;
        uint64_t frameId = 0;
        bool needReset = true;
        bool wasPaused = false;
        int64_t lastRealArriveQpc = 0;
        double smoothedIntervalSec = 1.0 / 60.0;
        double nextAdaptiveTargetSec = 0.0;
        RollingFps srcFps, outFps;
        uint64_t lastStatusPublishMs = 0;
        bool hasPresentedGenerated = false;

        status.state = "warmup";
        status.active = true;
        statusWriter.Start(status);

        const double qpcFreq = QpcFreq();

        while (!g_stopRequested.load() && !itemClosed.load()) {
            presenter.PumpMessages();

            if (!IsWindow(opts.targetHwnd)) break;
            if (parentHandle && WaitForSingleObject(parentHandle, 0) == WAIT_OBJECT_0) break;
            if (stopEvent && WaitForSingleObject(stopEvent, 0) == WAIT_OBJECT_0) break;

            const bool iconic = IsIconic(opts.targetHwnd) != FALSE;
            const bool visibleWin = IsWindowVisible(opts.targetHwnd) != FALSE;
            const bool fgOk = !opts.requireForeground ||
                              IsTargetActiveForeground(opts.targetHwnd, targetPid, presenter.Hwnd());
            RECT clientRect{};
            const bool rectOk = !iconic && visibleWin && GetTargetCaptureScreenRect(opts.targetHwnd, clientRect);
            const bool shouldShow = fgOk && rectOk;

            if (!shouldShow) {
                if (!wasPaused) {
                    presenter.UpdateBounds(targetRect, false);
                    engine.Reset();
                    srcFps.Clear();
                    outFps.Clear();
                    needReset = true;
                    lastRealArriveQpc = 0;
                    nextAdaptiveTargetSec = 0.0;
                    wasPaused = true;
                    status.paused = true;
                    status.state = "paused";
                    status.sourceFps = 0.0;
                    status.outputFps = 0.0;
                    statusWriter.Publish(status, true);
                }
                HANDLE waitHandles[2] = {frameEvent, stopEvent};
                WaitForMultipleObjects(stopEvent ? 2u : 1u, waitHandles, FALSE, 50);
                std::lock_guard<std::mutex> lock(slotMutex);
                if (pendingSlot.frame) {
                    pendingSlot.frame.Close();
                    pendingSlot.frame = nullptr;
                }
                continue;
            }

            if (wasPaused) {
                wasPaused = false;
                needReset = true;
                status.paused = false;
                status.state = "warmup";
                statusWriter.Publish(status, true);
            }
            targetRect = clientRect;
            presenter.UpdateBounds(targetRect, true);

            CapturedFrameSlot slot{};
            {
                std::lock_guard<std::mutex> lock(slotMutex);
                slot = std::move(pendingSlot);
                pendingSlot = {};
            }
            if (!slot.frame) {
                HANDLE waitHandles[2] = {frameEvent, stopEvent};
                WaitForMultipleObjects(stopEvent ? 2u : 1u, waitHandles, FALSE, 25);
                const uint64_t nowMs = GetTickCount64();
                if (nowMs - lastStatusPublishMs >= 400) {
                    const double nowSec = static_cast<double>(NowQpc()) / qpcFreq;
                    status.sourceFps = srcFps.Value(nowSec);
                    status.outputFps = outFps.Value(nowSec);
                    status.flowMs = engine.Stats().lastFlowMs;
                    status.fusionMs = engine.Stats().lastFusionMs;
                    statusWriter.Publish(status, false);
                    lastStatusPublishMs = nowMs;
                }
                continue;
            }

            const auto contentSize = slot.frame.ContentSize();
            if (contentSize.Width != lastSize.Width || contentSize.Height != lastSize.Height) {
                if (contentSize.Width >= 32 && contentSize.Height >= 32) {
                    lastSize = contentSize;
                    framePool.Recreate(winrtDevice, pixelFormat, 3, lastSize);
                    needReset = true;
                }
            }

            ComPtr<ID3D11Texture2D> capturedTex;
            {
                auto access = slot.frame.Surface().as<Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
                hr = access->GetInterface(IID_PPV_ARGS(&capturedTex));
            }
            slot.frame.Close();
            if (FAILED(hr) || !capturedTex) continue;

            uint32_t texW = 0, texH = 0;
            if (!CopyCaptureTexture(device.Get(), context.Get(), capturedTex.Get(),
                                    currentOrigTex, currentOrigSrv, texW, texH)) {
                continue;
            }
            status.width = texW;
            status.height = texH;

            if (!engine.EnsureSize(texW, texH, errW)) {
                g_log.LogW(L"EnsureSize failed: " + errW);
                continue;
            }

            const int64_t arriveQpc = slot.arriveQpc;
            const double arriveSec = static_cast<double>(arriveQpc) / qpcFreq;
            srcFps.Record(arriveSec);

            if (lastRealArriveQpc > 0) {
                const double dt = static_cast<double>(arriveQpc - lastRealArriveQpc) / qpcFreq;
                if (dt >= 0.003 && dt <= 0.12) {
                    // Reject single-frame spike outliers to keep pacing smooth
                    const double clampedDt = std::clamp(dt, smoothedIntervalSec * 0.5, smoothedIntervalSec * 1.8);
                    smoothedIntervalSec = smoothedIntervalSec * 0.82 + clampedDt * 0.18;
                } else if (dt > 0.25) {
                    needReset = true;
                }
            }
            lastRealArriveQpc = arriveQpc;

            ++frameId;
            const bool doReset = needReset;
            needReset = false;

            auto presentAndTrack = [&](ID3D11ShaderResourceView* srv) -> bool {
                const HRESULT phr = presenter.PresentTexture(srv);
                if (phr == DXGI_ERROR_DEVICE_REMOVED || phr == DXGI_ERROR_DEVICE_RESET) {
                    return false;
                }
                outFps.Record(static_cast<double>(NowQpc()) / qpcFreq);
                return true;
            };

            auto hasNewerRealFrame = [&]() -> bool {
                std::lock_guard<std::mutex> lock(slotMutex);
                return pendingSlot.frame != nullptr;
            };

            if (engine.SupportsCachedFlow()) {
                const int32_t frc = engine.SubmitFlow(currentOrigSrv.Get(), frameId, slot.wgcTimestampNs, doReset);
                if (frc == FXRT_DEVICE_LOST) {
                    throw std::runtime_error("D3D11 device lost during Frayxel flow.");
                }
                if (frc != FXRT_OK) {
                    if (!presentAndTrack(currentOrigSrv.Get())) {
                        throw std::runtime_error("SwapChain device lost.");
                    }
                } else {
                    std::vector<float> phases;
                    std::vector<int64_t> presentTimesQpc;

                    if (!opts.adaptive) {
                        const uint32_t M = opts.multiplier;
                        const double stepSec = smoothedIntervalSec / static_cast<double>(M);
                        for (uint32_t i = 1; i < M; ++i) {
                            phases.push_back(static_cast<float>(i) / static_cast<float>(M));
                            const double offsetSec = static_cast<double>(i - 1) * stepSec;
                            presentTimesQpc.push_back(arriveQpc + static_cast<int64_t>(offsetSec * qpcFreq));
                        }
                    } else {
                        const double dtTarget = 1.0 / static_cast<double>(opts.targetFps);
                        if (smoothedIntervalSec > dtTarget * 1.08) {
                            if (nextAdaptiveTargetSec < arriveSec - dtTarget || nextAdaptiveTargetSec > arriveSec + smoothedIntervalSec) {
                                nextAdaptiveTargetSec = arriveSec;
                            }
                            const double endSec = arriveSec + smoothedIntervalSec - dtTarget * 0.45;
                            while (nextAdaptiveTargetSec < endSec && phases.size() < FX_MAX_OUTPUTS) {
                                const double rel = (nextAdaptiveTargetSec - arriveSec) / smoothedIntervalSec;
                                const float ph = std::clamp(static_cast<float>(0.10 + rel * 0.80), 0.05f, 0.95f);
                                if (phases.empty() || ph > phases.back() + 0.01f) {
                                    phases.push_back(ph);
                                    presentTimesQpc.push_back(static_cast<int64_t>(nextAdaptiveTargetSec * qpcFreq));
                                }
                                nextAdaptiveTargetSec += dtTarget;
                            }
                        }
                    }

                    bool nextFrameReady = false;
                    for (size_t idx = 0; idx < phases.size(); ++idx) {
                        if (idx > 0) {
                            WaitUntilOrWake(presentTimesQpc[idx], frameEvent, stopEvent);
                            if (g_stopRequested.load()) break;
                        }
                        if (hasNewerRealFrame()) {
                            nextFrameReady = true;
                            break;
                        }

                        ID3D11ShaderResourceView* genSrv = nullptr;
                        if (engine.ComposeSingle(frameId, phases[idx], &genSrv) == FXRT_OK && genSrv) {
                            if (!presentAndTrack(genSrv)) {
                                throw std::runtime_error("SwapChain device lost.");
                            }
                            hasPresentedGenerated = true;
                        }
                    }

                    // Present real frame B last unless a newer frame C already arrived
                    if (!g_stopRequested.load()) {
                        if (!nextFrameReady && !phases.empty() && !hasNewerRealFrame()) {
                            const double tailOffsetSec = opts.adaptive
                                ? std::max(0.0, nextAdaptiveTargetSec - arriveSec)
                                : smoothedIntervalSec * (static_cast<double>(opts.multiplier - 1) / static_cast<double>(opts.multiplier));
                            const int64_t realPresentQpc = arriveQpc + static_cast<int64_t>(tailOffsetSec * qpcFreq);
                            WaitUntilOrWake(realPresentQpc, frameEvent, stopEvent);
                            if (opts.adaptive) {
                                nextAdaptiveTargetSec = (static_cast<double>(NowQpc()) / qpcFreq) +
                                                        (1.0 / static_cast<double>(opts.targetFps));
                            }
                        }
                        if (!presentAndTrack(currentOrigSrv.Get())) {
                            throw std::runtime_error("SwapChain device lost.");
                        }
                    }
                }
            } else {
                uint32_t validMask = 0;
                const uint32_t M = opts.adaptive
                    ? std::clamp<uint32_t>(static_cast<uint32_t>(std::lround(smoothedIntervalSec * opts.targetFps)), 2u, 6u)
                    : opts.multiplier;
                const int32_t rc = engine.SubmitFixedBatch(currentOrigSrv.Get(), frameId, slot.wgcTimestampNs,
                                                           M, doReset, validMask);
                if (rc == FXRT_OK && validMask != 0) {
                    const double stepSec = smoothedIntervalSec / static_cast<double>(M);
                    for (uint32_t i = 0; i < M - 1; ++i) {
                        if (!(validMask & (1u << i))) continue;
                        if (i > 0) {
                            WaitUntilOrWake(arriveQpc + static_cast<int64_t>(static_cast<double>(i) * stepSec * qpcFreq),
                                            frameEvent, stopEvent);
                        }
                        if (hasNewerRealFrame()) break;
                        if (!presentAndTrack(engine.OutputSrv(i))) {
                            throw std::runtime_error("SwapChain device lost.");
                        }
                        hasPresentedGenerated = true;
                    }
                    if (!hasNewerRealFrame()) {
                        WaitUntilOrWake(arriveQpc + static_cast<int64_t>(static_cast<double>(M - 1) * stepSec * qpcFreq),
                                        frameEvent, stopEvent);
                    }
                }
                if (!presentAndTrack(currentOrigSrv.Get())) {
                    throw std::runtime_error("SwapChain device lost.");
                }
            }

            const uint64_t nowMs = GetTickCount64();
            const bool firstScaling = hasPresentedGenerated && status.state != "scaling";
            if (firstScaling || nowMs - lastStatusPublishMs >= 400) {
                const double nowSec = static_cast<double>(NowQpc()) / qpcFreq;
                status.state = hasPresentedGenerated ? "scaling" : "warmup";
                status.sourceFps = srcFps.Value(nowSec);
                status.outputFps = outFps.Value(nowSec);
                status.flowMs = engine.Stats().lastFlowMs;
                status.fusionMs = engine.Stats().lastFusionMs;
                statusWriter.Publish(status, firstScaling);
                lastStatusPublishMs = nowMs;
            }
        }

        framePool.FrameArrived(frameToken);
        item.Closed(closedToken);
        session.Close();
        framePool.Close();
        presenter.Shutdown();
        engine.Shutdown();

        status.state = "stopped";
        status.active = false;
        status.paused = false;
        statusWriter.Stop(&status);
        g_log.Log("Clean shutdown.");
    } catch (const winrt::hresult_error& ex) {
        status.state = "error";
        status.active = false;
        status.error = WideToUtf8(std::wstring(ex.message().c_str()));
        statusWriter.Stop(&status);
        g_log.Log("WinRT error: " + status.error);
        exitCode = 1;
    } catch (const std::exception& ex) {
        status.state = "error";
        status.active = false;
        status.error = ex.what();
        statusWriter.Stop(&status);
        g_log.Log(std::string("Error: ") + ex.what());
        exitCode = 1;
    }

    timeEndPeriod(1);
    if (frameEvent) CloseHandle(frameEvent);
    if (stopEvent) CloseHandle(stopEvent);
    if (parentHandle) CloseHandle(parentHandle);
    return exitCode;
}
