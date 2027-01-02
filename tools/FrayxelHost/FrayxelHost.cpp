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
    uint32_t replacedCount = 0;
};

// Elevate WDDM GPU scheduling priority class so a 99%-load 3D game does not starve
// optical flow + overlay presentation on integrated / handheld GPUs.
std::string ElevateGpuProcessPriority() {
    SetPriorityClass(GetCurrentProcess(), HIGH_PRIORITY_CLASS);
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);

    using D3dkmtSetPriorityFn = LONG(NTAPI*)(HANDLE, int);
    HMODULE gdi32 = GetModuleHandleW(L"gdi32.dll");
    if (!gdi32) gdi32 = LoadLibraryW(L"gdi32.dll");
    if (!gdi32) return "cpu-only(no-gdi32)";

    auto fn = reinterpret_cast<D3dkmtSetPriorityFn>(
        GetProcAddress(gdi32, "D3DKMTSetProcessSchedulingPriorityClass"));
    if (!fn) return "cpu-only(no-d3dkmt)";

    // D3DKMT_SCHEDULINGPRIORITYCLASS_REALTIME = 5, HIGH = 4
    if (fn(GetCurrentProcess(), 5) >= 0) return "realtime";
    if (fn(GetCurrentProcess(), 4) >= 0) return "high";
    return "normal(denied)";
}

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

    const std::wstring tmpPath = path + L".tmp";
    {
        std::ofstream f(tmpPath, std::ios::out | std::ios::trunc | std::ios::binary);
        if (!f.is_open()) return;
        const auto data = ss.str();
        f.write(data.data(), static_cast<std::streamsize>(data.size()));
    }
    MoveFileExW(tmpPath.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING);
}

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
                }
                WriteStatusFileSync(_path, copy);
            }
        });
    }

    void Publish(const StatusSnapshot& st, bool immediate = false) {
        {
            std::lock_guard<std::mutex> lock(_mtx);
            _snapshot = st;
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

// Adaptive phase accumulator: distributes target output timestamps evenly across variable source intervals.
class AdaptivePhasePlanner {
public:
    void Reset() { _nextOffsetMs = 0.0; }

    void Plan(double dtMs, double targetFps, uint32_t maxOutputs,
              std::vector<float>& outPhases, bool& outPresentReal) {
        outPhases.clear();
        outPresentReal = true;
        const uint32_t cap = std::min<uint32_t>(maxOutputs, FX_MAX_OUTPUTS);
        if (cap == 0 || dtMs < 1.0 || dtMs > 150.0 || targetFps <= 0.0) {
            Reset();
            return;
        }
        const double period = 1000.0 / targetFps;
        if (dtMs <= period * 1.02) {
            _nextOffsetMs = period;
            return;
        }
        if (_nextOffsetMs <= 0.0 || _nextOffsetMs > period * 1.5) {
            _nextOffsetMs = period;
        }
        const double edge = std::min(dtMs * 0.02, period * 0.15);
        while (_nextOffsetMs <= edge) {
            _nextOffsetMs += period;
        }
        outPresentReal = false;
        float prevT = 0.0f;
        while (_nextOffsetMs < dtMs - edge) {
            if (outPhases.size() >= cap) {
                outPhases.clear();
                for (uint32_t i = 0; i < cap; ++i) {
                    outPhases.push_back(static_cast<float>(i + 1) / static_cast<float>(cap + 1));
                }
                _nextOffsetMs = period;
                outPresentReal = true;
                return;
            }
            const float t = static_cast<float>(_nextOffsetMs / dtMs);
            if (t > prevT + 0.0005f && t < 0.9995f) {
                outPhases.push_back(t);
                prevT = t;
            }
            _nextOffsetMs += period;
        }
        if (_nextOffsetMs <= dtMs + edge) {
            outPresentReal = true;
            _nextOffsetMs += period;
        }
        _nextOffsetMs = std::max(0.0, _nextOffsetMs - dtMs);
        if (outPhases.empty()) outPresentReal = true;
    }

private:
    double _nextOffsetMs = 0.0;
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

HANDLE CreateHighResTimer() {
#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
    constexpr DWORD CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
#endif
    HANDLE h = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    if (!h) {
        h = CreateWaitableTimerExW(nullptr, nullptr, 0, TIMER_ALL_ACCESS);
    }
    return h;
}

// Sub-millisecond wait until targetQpc; wakes immediately when a newer WGC frame or stop event arrives.
bool WaitUntilOrWake(int64_t targetQpc, HANDLE timer, HANDLE frameEvent, HANDLE stopEvent) {
    const double freq = QpcFreq();
    const double invFreqUs = 1000000.0 / freq;
    constexpr double kSpinMarginUs = 450.0;

    for (;;) {
        const int64_t now = NowQpc();
        if (now >= targetQpc || g_stopRequested.load()) return false;

        if (WaitForSingleObject(frameEvent, 0) == WAIT_OBJECT_0) return true;
        if (stopEvent && WaitForSingleObject(stopEvent, 0) == WAIT_OBJECT_0) {
            g_stopRequested.store(true);
            return false;
        }

        const double remainUs = static_cast<double>(targetQpc - now) * invFreqUs;
        if (remainUs <= kSpinMarginUs) {
            YieldProcessor();
            continue;
        }

        if (timer) {
            const int64_t sleep100ns = static_cast<int64_t>((remainUs - kSpinMarginUs) * 10.0);
            if (sleep100ns > 0) {
                LARGE_INTEGER due{};
                due.QuadPart = -sleep100ns;
                SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE);
                HANDLE handles[3] = {frameEvent, timer, stopEvent};
                const DWORD count = stopEvent ? 3u : 2u;
                const DWORD wr = WaitForMultipleObjects(count, handles, FALSE, 50);
                if (wr == WAIT_OBJECT_0) return true;
                if (stopEvent && wr == WAIT_OBJECT_0 + 2) {
                    g_stopRequested.store(true);
                    return false;
                }
                continue;
            }
        }

        const DWORD waitMs = static_cast<DWORD>(std::max(1.0, (remainUs - kSpinMarginUs) / 1000.0));
        HANDLE handles[2] = {frameEvent, stopEvent};
        const DWORD count = stopEvent ? 2u : 1u;
        const DWORD wr = WaitForMultipleObjects(count, handles, FALSE, waitMs);
        if (wr == WAIT_OBJECT_0) return true;
        if (stopEvent && wr == WAIT_OBJECT_0 + 1) {
            g_stopRequested.store(true);
            return false;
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
    HANDLE highResTimer = CreateHighResTimer();

    timeBeginPeriod(1);
    const std::string gpuPrio = ElevateGpuProcessPriority();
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

        ComPtr<IDXGIDevice1> dxgiDevice1;
        std::string adapterName = "unknown";
        if (SUCCEEDED(device.As(&dxgiDevice1))) {
            dxgiDevice1->SetMaximumFrameLatency(3);
            dxgiDevice1->SetGPUThreadPriority(5);
            ComPtr<IDXGIAdapter> adapter;
            if (SUCCEEDED(dxgiDevice1->GetAdapter(&adapter))) {
                DXGI_ADAPTER_DESC ad{};
                if (SUCCEEDED(adapter->GetDesc(&ad))) {
                    adapterName = WideToUtf8(ad.Description);
                }
            }
        }

        const HMONITOR hmon = MonitorFromWindow(opts.targetHwnd, MONITOR_DEFAULTTONEAREST);
        const bool monitorHdr = frayxel_host::OverlayPresenter::IsMonitorHdrEnabled(hmon, factory.Get());
        const double monitorHz = frayxel_host::OverlayPresenter::GetMonitorRefreshHz(hmon);
        const bool requestScrgb = opts.wantHdr && monitorHdr;

        frayxel_host::FrayxelEngine engine;
        std::wstring errW;
        if (!engine.Initialize(device.Get(), opts.quality, requestScrgb, opts.sdkDllPath, opts.collectTiming, errW)) {
            throw std::runtime_error(WideToUtf8(errW));
        }
        status.hdrActive = engine.IsHdrActive();
        status.sdkVersion = engine.VersionString();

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
        auto framePool = wgc::Direct3D11CaptureFramePool::CreateFreeThreaded(winrtDevice, pixelFormat, 3, lastSize);
        auto session = framePool.CreateCaptureSession(item);
        try { session.IsCursorCaptureEnabled(opts.captureCursor); } catch (...) {}
        try { session.IsBorderRequired(false); } catch (...) {}
        bool minIntervalZero = false;
        try {
            session.MinUpdateInterval(winrt::Windows::Foundation::TimeSpan{0});
            minIntervalZero = true;
        } catch (...) {}

        g_log.Log("Init: gpu=\"" + adapterName + "\" gpuPrio=" + gpuPrio +
                  " monitorHz=" + std::to_string(static_cast<int>(monitorHz)) +
                  " hdr=" + (status.hdrActive ? "1" : "0") +
                  " tearing=" + (presenter.IsTearingActive() ? "1" : "0") +
                  " wgcMinInterval0=" + (minIntervalZero ? "1" : "0") +
                  " sdk=v" + status.sdkVersion +
                  " quality=" + QualityName(opts.quality) +
                  " variant=" + engine.ActiveVariantLabel() +
                  " mode=" + (opts.adaptive ? "adaptive" : "fixed") +
                  " mult=" + std::to_string(opts.multiplier) +
                  " targetFps=" + std::to_string(opts.targetFps));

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
            {
                std::lock_guard<std::mutex> lock(slotMutex);
                if (pendingSlot.frame) {
                    pendingSlot.frame.Close();
                    ++pendingSlot.replacedCount;
                }
                pendingSlot.frame = std::move(frame);
                pendingSlot.arriveQpc = qpc;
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
        AdaptivePhasePlanner adaptivePlanner;
        RollingFps srcFps, outFps;
        uint64_t lastStatusPublishMs = 0;
        uint64_t lastZOrderCheckMs = 0;
        bool hasPresentedGenerated = false;
        uint32_t overloadCooldown = 0;
        std::string loggedVariant = engine.ActiveVariantLabel();

        status.state = "warmup";
        status.active = true;
        statusWriter.Start(status);

        const double qpcFreq = QpcFreq();
        const uint32_t maxOutputsNeeded = opts.adaptive
            ? static_cast<uint32_t>(FX_MAX_OUTPUTS)
            : std::clamp<uint32_t>(opts.multiplier - 1u, 1u, static_cast<uint32_t>(FX_MAX_OUTPUTS));

        std::vector<float> adaptivePhases;
        adaptivePhases.reserve(FX_MAX_OUTPUTS);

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
                    adaptivePlanner.Reset();
                    srcFps.Clear();
                    outFps.Clear();
                    needReset = true;
                    lastRealArriveQpc = 0;
                    overloadCooldown = 0;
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
                adaptivePlanner.Reset();
                status.paused = false;
                status.state = "warmup";
                statusWriter.Publish(status, true);
            }
            targetRect = clientRect;
            presenter.UpdateBounds(targetRect, true);

            const uint64_t tickMs = GetTickCount64();
            if (tickMs - lastZOrderCheckMs >= 150) {
                presenter.EnsureAbove(opts.targetHwnd);
                lastZOrderCheckMs = tickMs;
            }

            CapturedFrameSlot slot{};
            {
                std::lock_guard<std::mutex> lock(slotMutex);
                slot = std::move(pendingSlot);
                pendingSlot = {};
            }
            if (!slot.frame) {
                HANDLE waitHandles[2] = {frameEvent, stopEvent};
                WaitForMultipleObjects(stopEvent ? 2u : 1u, waitHandles, FALSE, 20);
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

            if (!engine.EnsureSize(texW, texH, maxOutputsNeeded, errW)) {
                g_log.LogW(L"EnsureSize failed: " + errW);
                continue;
            }
            if (engine.ActiveVariantLabel() != loggedVariant) {
                loggedVariant = engine.ActiveVariantLabel();
                g_log.Log("Resolution " + std::to_string(texW) + "x" + std::to_string(texH) +
                          " -> active variant=" + loggedVariant);
            }

            const int64_t processStartQpc = NowQpc();
            const int64_t arriveQpc = slot.arriveQpc;
            const double arriveSec = static_cast<double>(arriveQpc) / qpcFreq;
            srcFps.Record(arriveSec);

            double rawDtSec = smoothedIntervalSec;
            if (lastRealArriveQpc > 0) {
                rawDtSec = static_cast<double>(arriveQpc - lastRealArriveQpc) / qpcFreq;
                if (rawDtSec >= 0.002 && rawDtSec <= 0.15) {
                    const double clampedDt = std::clamp(rawDtSec, smoothedIntervalSec * 0.5, smoothedIntervalSec * 1.8);
                    smoothedIntervalSec = smoothedIntervalSec * 0.80 + clampedDt * 0.20;
                } else if (rawDtSec > 0.20) {
                    needReset = true;
                    adaptivePlanner.Reset();
                }
            }
            lastRealArriveQpc = arriveQpc;

            ++frameId;
            const bool doReset = needReset;
            needReset = false;

            auto presentAndTrack = [&](ID3D11Texture2D* tex, ID3D11ShaderResourceView* srv) -> bool {
                const HRESULT phr = presenter.PresentTexture(tex, srv);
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

            // Overload guard: if frames are already piling up in the WGC mailbox or we just stalled,
            // update history without running optical flow and present the newest real frame immediately.
            const double captureAgeSec = std::max(0.0, static_cast<double>(processStartQpc - arriveQpc) / qpcFreq);
            const bool behindSchedule = (slot.replacedCount >= 2) ||
                                        (captureAgeSec > smoothedIntervalSec * 1.25 && hasNewerRealFrame());
            if (behindSchedule) {
                overloadCooldown = 2;
            }

            if (overloadCooldown > 0) {
                --overloadCooldown;
                const int32_t rc = engine.SubmitHistoryOnly(currentOrigSrv.Get(), frameId, doReset);
                if (rc == FXRT_DEVICE_LOST) {
                    throw std::runtime_error("D3D11 device lost during Frayxel history update.");
                }
                if (!presentAndTrack(currentOrigTex.Get(), currentOrigSrv.Get())) {
                    throw std::runtime_error("SwapChain device lost.");
                }
            } else if (!opts.adaptive) {
                uint32_t validMask = 0;
                const uint32_t M = opts.multiplier;
                const int32_t rc = engine.SubmitFixedBatch(currentOrigSrv.Get(), frameId, M, doReset, validMask);
                if (rc == FXRT_DEVICE_LOST) {
                    throw std::runtime_error("D3D11 device lost during Frayxel fixed batch.");
                }
                if (rc == FXRT_OK && validMask != 0) {
                    // Use slightly compressed pacing (0.85) so real frame B lands cleanly
                    // before frame C arrives, minimizing input latency and avoiding queue buildup.
                    const double pacedSpanSec = std::clamp(smoothedIntervalSec, 0.004, 0.060) * 0.85;
                    const double stepSec = pacedSpanSec / static_cast<double>(M);

                    for (uint32_t i = 0; i < M - 1; ++i) {
                        if (!(validMask & (1u << i))) continue;
                        if (!presentAndTrack(engine.OutputTex(i), engine.OutputSrv(i))) {
                            throw std::runtime_error("SwapChain device lost.");
                        }
                        hasPresentedGenerated = true;
                        if (g_stopRequested.load() || hasNewerRealFrame()) break;

                        const int64_t dueQpc = arriveQpc + static_cast<int64_t>(stepSec * static_cast<double>(i + 1) * qpcFreq);
                        if (WaitUntilOrWake(dueQpc, highResTimer, frameEvent, stopEvent)) {
                            break;
                        }
                    }
                }
                if (!g_stopRequested.load()) {
                    if (!presentAndTrack(currentOrigTex.Get(), currentOrigSrv.Get())) {
                        throw std::runtime_error("SwapChain device lost.");
                    }
                }
            } else {
                bool presentReal = true;
                if (doReset) {
                    adaptivePhases.clear();
                    adaptivePlanner.Reset();
                } else {
                    const double dtMs = std::clamp(rawDtSec * 1000.0, 1.0, 150.0);
                    adaptivePlanner.Plan(dtMs, static_cast<double>(opts.targetFps), maxOutputsNeeded,
                                         adaptivePhases, presentReal);
                }

                uint32_t validMask = 0;
                const int32_t rc = engine.SubmitPhasesBatch(currentOrigSrv.Get(), frameId,
                                                            adaptivePhases, doReset, validMask);
                if (rc == FXRT_DEVICE_LOST) {
                    throw std::runtime_error("D3D11 device lost during Frayxel adaptive batch.");
                }
                bool presentedAnyGen = false;
                if (rc == FXRT_OK && validMask != 0 && !adaptivePhases.empty()) {
                    const double spanSec = std::clamp(rawDtSec, 0.004, 0.060) * 0.85;
                    const double firstFrac = static_cast<double>(adaptivePhases[0]);
                    for (uint32_t i = 0; i < static_cast<uint32_t>(adaptivePhases.size()); ++i) {
                        if (!(validMask & (1u << i))) continue;
                        if (!presentAndTrack(engine.OutputTex(i), engine.OutputSrv(i))) {
                            throw std::runtime_error("SwapChain device lost.");
                        }
                        presentedAnyGen = true;
                        hasPresentedGenerated = true;
                        if (g_stopRequested.load() || hasNewerRealFrame()) break;

                        if (presentReal || (i + 1 < adaptivePhases.size())) {
                            const double nextFrac = (i + 1 < adaptivePhases.size())
                                ? static_cast<double>(adaptivePhases[i + 1])
                                : 1.0;
                            const double relOffset = std::max(0.0, nextFrac - firstFrac);
                            const int64_t dueQpc = arriveQpc + static_cast<int64_t>(spanSec * relOffset * qpcFreq);
                            if (WaitUntilOrWake(dueQpc, highResTimer, frameEvent, stopEvent)) {
                                break;
                            }
                        }
                    }
                }
                if (!g_stopRequested.load() && (presentReal || !presentedAnyGen)) {
                    if (!presentAndTrack(currentOrigTex.Get(), currentOrigSrv.Get())) {
                        throw std::runtime_error("SwapChain device lost.");
                    }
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
    if (highResTimer) CloseHandle(highResTimer);
    if (frameEvent) CloseHandle(frameEvent);
    if (stopEvent) CloseHandle(stopEvent);
    if (parentHandle) CloseHandle(parentHandle);
    return exitCode;
}
