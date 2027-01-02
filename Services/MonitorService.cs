using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using GameLocker.Models;

namespace GameLocker.Services;

public sealed record GameFrameTelemetry(
    bool HasFrameData,
    double EffectiveSeconds,
    double AvgFps,
    double OnePercentLowFps,
    double FrameMs,
    double JitterMs,
    double MaxFrameMs,
    double StabilityPercent,
    double[] FrameHistoryMs,
    int TargetHz,
    bool OnAc,
    double BatteryPercent,
    string StatusHint,
    double CurrentFps,
    long LastFrame,
    bool Paused,
    string StandbyHint,
    double PlaySeconds)
{
    public bool IsReview => HasFrameData && CurrentFps <= 0;
}

/// <summary>一次采样得到的监控数据（NaN / 0 表示该项不可用，界面显示"—"）</summary>
public sealed class MonitorSnapshot
{
    /// <summary>帧率（0=不可用）</summary>
    public double Fps;
    /// <summary>有明确原生帧标记时的 FPS；NaN 表示无法识别。</summary>
    public double OriginalFps = double.NaN;
    /// <summary>观察到生成帧或活动的外部缩放输出，不能再把提交率当作输出率。</summary>
    public bool FrameGenerationDetected;
    /// <summary>经过呈现链路确认的输出 FPS；尚无可靠来源时为 NaN。</summary>
    public double OutputFps = double.NaN;
    internal bool UseSubmissionFps;
    /// <summary>平均帧时间（毫秒，0=不可用）</summary>
    public double FrameMs;
    /// <summary>帧时间序列（毫秒，旧→新），用于绘制帧波动线</summary>
    public double[] FrameHistory = [];
    /// <summary>系统 CPU 总占用率（%）</summary>
    public double CpuUsage = double.NaN;
    /// <summary>CPU 当前平均频率（MHz，NaN=不可用）</summary>
    public double CpuMhz = double.NaN;
    /// <summary>CPU 温度（℃，NaN=不可用）</summary>
    public double CpuTemp = double.NaN;
    /// <summary>CPU 功耗（W，支持分项的 APU 取 CPU Power，其他平台取封装功耗）</summary>
    public double CpuPower = double.NaN;
    /// <summary>APU 封装（含核显）与系统计量，和 CPU 核心分项来自同一批采样。</summary>
    internal MonitorPowerMeters? Apu;
    /// <summary>所选 GPU 最忙物理引擎占用率（%，NaN=不可用）</summary>
    public double GpuUsage = double.NaN;
    /// <summary>GPU 频率（MHz，NaN=不可用；来自 NVML，无 NVIDIA 显卡时为 NaN）</summary>
    public double GpuMhz = double.NaN;
    /// <summary>GPU 功耗（W，NaN=不可用；来自 EnergyMeter / NVML / ADL / IGCL）</summary>
    public double GpuPower = double.NaN;
    /// <summary>GPU 温度（℃，NaN=不可用；来自 NVML / ADL / IGCL）</summary>
    public double GpuTemp = double.NaN;
    /// <summary>所选 GPU 显存用量（GB；Intel 核显含共享内存，NaN=不可用，0 为有效读数）</summary>
    public double GpuVram = double.NaN;
    /// <summary>电池当前电量（%，NaN=不可用）</summary>
    public double BatteryPercent = double.NaN;
    /// <summary>电池功率（W，充电时为充电功率、放电时为放电功率，NaN=不可用）</summary>
    public double BatteryPower = double.NaN;
    /// <summary>预计可用/充满时间（分钟，NaN=不可用）</summary>
    public double BatteryMinutes = double.NaN;
    /// <summary>是否正在充电</summary>
    public bool Charging;
    /// <summary>是否已接外接电源</summary>
    public bool OnAc;
    /// <summary>物理内存占用率（%）</summary>
    public double MemPercent = double.NaN;
    /// <summary>已用物理内存（GiB，NaN=不可用）</summary>
    public double MemUsedGb = double.NaN;
    /// <summary>总物理内存（GiB，NaN=不可用）</summary>
    public double MemTotalGb = double.NaN;
}

/// <summary>
/// 性能监控：前台进程帧率（ETW/DXGI Present）+ 系统 CPU/GPU/电池/内存采样，
/// 驱动一个置顶、点击穿透的 Win32 悬浮条（屏幕上方居中）。全部数据来自 Windows 接口。
/// 帧率依赖 ETW 实时会话，必须管理员权限：本进程已提权则本地采集，
/// 否则以 runas 拉起 <see cref="MonitorHelperHost"/> 采集，其余指标始终本地采样。
/// </summary>
public static class MonitorService
{
    private static readonly object Gate = new();
    private static MonitorSnapshot _snapshot = new();
    private static Timer? _timer;
    private static MonitorOverlayWindow? _overlay;
    private static FrameCapture? _etw;
    private static int _frameTargetPid;
    private static int _lastOutputPid;
    private static double _lastOutputFps = double.NaN;
    private static long _lastOutputTick;
    private static double _lastOriginalFps = double.NaN;
    private static long _lastOriginalTick;
    private static bool _lastOutputGenerated;
    private static int _ticking;
    private static int _tickCount;
    /// <summary>上次刷新睿频缓存的时间（悬浮条勾选"CPU 睿频"时每 5 秒刷一次 powercfg）</summary>
    private static long _lastCpuSettingsRefresh;

    /// <summary>主窗口当前是否处于前台（Activated 且非 Deactivated）。MainWindow 在 Activated/Deactivated 里驱动。
    /// 后台时降低采样/重绘频率以省资源，但 ETW 帧率会话保持全速（后台玩游戏仍要显示真实帧数据）</summary>
    private static int _appIsForeground = 1;
    private static int _backgroundTick;

    /// <summary>主窗口切换前台/后台；由 MainWindow 在 Activated/Deactivated 时调用</summary>
    public static void SetAppForeground(bool foreground)
    {
        var prev = Interlocked.Exchange(ref _appIsForeground, foreground ? 1 : 0);
        if (prev == (foreground ? 1 : 0)) return;
        if (foreground) _backgroundTick = 0;
        // 切出时也尽快隐藏悬浮条，保留少量时间让前台窗口稳定。
        _timer?.Change(200, 1000);
    }

    private static ulong _lastIdle, _lastKernel, _lastUser;

    private static double _gpuUsage = double.NaN;
    private static double _gpuVram = double.NaN;
    private static double _cpuTemp = double.NaN;
    /// <summary>提权助手通过 PawnIO 读到的 CPU 封装温度 / 功耗（NaN=不可用）</summary>
    private static double _helperCpuTemp = double.NaN;
    private static double _helperCpuPower = double.NaN;
    private static double _helperGpuTemp = double.NaN;
    private static string? _gpuAdapterKey;
    private static uint _gpuVendorId;
    private static ulong _gpuDedicatedBytes;
    private static uint _gpuLuidLow, _gpuLuidHigh;
    private static bool _gpuSensorsAligned;
    private static double _cpuPower = double.NaN;
    private static MonitorPowerMeters? _apuMeters;
    private static double _cpuMhzFallback = double.NaN;
    private static long _cpuMhzWmiTick;
    private static double _acpiCpuTemp = double.NaN;
    private static long _acpiCpuTempTick;
    /// <summary>面板拉起提权助手的下一次允许时间（助手退出/监控关闭后可自动重拉，避免一次失败后永久不采集）</summary>
    private static long _statusHelperRetryAt;
    /// <summary>用户取消过 UAC：之后只在用户主动刷新时再请求授权，不反复弹窗</summary>
    private static volatile bool _helperUacDeclined;
    private static int _historyPid;

    private static (double Discharge, double Charge) _batteryRate = (double.NaN, double.NaN);

    // 提权助手通道
    private static MonitorShared? _shared;
    private static Process? _helper;
    private static EventWaitHandle? _stopEvent;
    private static bool _helperAlive;

    /// <summary>监控是否处于开启状态</summary>
    public static bool IsRunning { get; private set; }

    /// <summary>帧率是否可用（本地 ETW 成功，或提权助手已启动）</summary>
    public static bool FpsAvailable => _etw is { Available: true } || _helperAlive;

    /// <summary>最近一次开启时的提示（提权被取消、暂无数据等），无异常时为空串</summary>
    public static string LastError { get; private set; } = "";

    /// <summary>开关状态变化（UI 线程订阅，用于刷新磁贴文字）</summary>
    public static event Action? StateChanged;

    /// <summary>最近一次采样快照（供磁贴显示摘要）</summary>
    public static MonitorSnapshot Current
    {
        get { lock (Gate) return _snapshot; }
    }

    /// <summary>性能面板独立读取设备状态；与监控采样互斥。</summary>
    private static readonly object HelperGate = new();
    private static volatile bool _exiting;
    private static CancellationTokenSource? _localSensorCancellation;
    private static Task? _localSensorStartup;

    public static MonitorSnapshot? ReadDeviceStatus()
    {
        if (_exiting || IsStopping || Interlocked.Exchange(ref _ticking, 1) == 1) return null;
        try
        {
            var s = new MonitorSnapshot { CpuMhz = ReadCpuMhz() };
            if (!double.IsFinite(s.CpuMhz)) s.CpuMhz = ReadCpuMhzWmi();
            _batteryRate = ReadBatteryRate();
            ReadBattery(s);
            if (IsElevated())
            {
                PawnIoMsr.EnsureReady();
                s.CpuTemp = PawnIoMsr.ReadTemperature();
            }
            else
            {
                // 和性能监控同源：未提权时用提权助手回传的硬件温度/功耗；首次进面板时补拉起助手
                EnsureStatusHelper();
                var shared = _shared;
                shared?.SetPanelDemandUntil(Environment.TickCount64 + 6500);
                if (shared is not null && TryReadHelperTemps(shared))
                {
                    s.CpuTemp = _helperCpuTemp;
                    if (IsRunning) s.CpuTemp = Current.CpuTemp;
                }
                else if (IsRunning)
                {
                    s.CpuTemp = Current.CpuTemp;
                }
            }
            // 仍拿不到（未授权/助手未就绪）时退回 ACPI 热区，至少给出可参考的 CPU 温度
            if (!double.IsFinite(s.CpuTemp)) s.CpuTemp = ReadAcpiCpuTemp();
            ReadGpuUsage(); // 先确认适配器身份，再读对应厂商传感器。
            s.GpuTemp = ReadGpuTemp();
            var meters = ReadApuMeters(cpu: true, gpu: true);
            s.Apu = meters?.HasApuDomains == true ? meters : null;
            s.CpuPower = ReadCpuPower(meters);
            s.GpuPower = ReadGpuPower(meters);
            s.GpuMhz = ReadGpuClock();
            return s;
        }
        finally { Interlocked.Exchange(ref _ticking, 0); }
    }

    private static readonly object GameFrameGate = new();
    private static FrameCapture? _panelEtw;
    private static long _lastPanelSample;
    private static int _historyStarting;
    private static long _historyRetryAt;
    private static nint _historyWindow;
    private static volatile GameFrameHistory.Target? _historyTarget;
    private static nint _lastGameWindow;
    private static long _historyCheckedAt;

    // 前台事件和定时兜底都在主窗口线程执行，独立于性能卡片的创建和卸载。
    internal static void ObserveGameForeground(nint window)
    {
        if (_exiting) return;
        var rawForeground = window;
        var now = Environment.TickCount64;
        // 卡包取得焦点后仍跟踪原游戏。即使挂起，监听器也要收完暂停前尚未送达的批次。
        GetWindowThreadProcessId(window, out var owner);
        if (owner == Environment.ProcessId || (window == 0 && now - _historyCheckedAt < 3000))
            window = ForegroundWatcherService.AutomaticPause?.Window ?? _lastGameWindow;
        if (window != 0 && !GameWindowDetector.IsUsableWindow(window)) window = 0;
        if (window != _historyWindow || now - _historyCheckedAt >= 3000)
        {
            if (DebugLog.Enabled && (_etw ?? _panelEtw) is { } local)
                DebugLog.Write($"[游戏状态] {local.Diagnostics} fps={local.Etw.GetStats().Fps:0.##}");
            _historyWindow = window;
            _historyCheckedAt = now;
            GameFrameHistory.Target? next = null;
            try { next = GameLibrarySessions.FindPerformanceGame(window); }
            catch (Exception ex) { DebugLog.Write("[游戏状态] 识别游戏失败：" + ex.Message); }
            _historyTarget = next;
            if (next is not null) _lastGameWindow = next.Window;
            else if (owner != Environment.ProcessId && owner > 0) _lastGameWindow = 0;
        }

        var target = _historyTarget;
        var pid = target is not null && GetWindowThreadProcessId(window, out var rawPid) != 0
            && rawPid == target.Pid ? target.Pid : 0;
        var frozen = pid > 0 && ForegroundWatcherService.IsProcessFrozen(pid);
        GameFrameHistory.Shared.Observe(target?.Game ?? Guid.Empty, frozen ? 0 : pid,
            DateTime.UtcNow.ToFileTimeUtc(), target?.Started ?? 0);
        if (Interlocked.Exchange(ref _historyPid, pid) != pid)
            DebugLog.Write($"[游戏状态] 帧率目标 pid={pid} 暂停={frozen} 助手={IsHelperRunning()}");
        if (pid > 0 && !frozen)
        {
            GameLibrarySessions.WarmupOnlineDetection(pid, window, target?.Game);
            if (target is { Game: var gameId } && gameId != Guid.Empty)
                App.Main?.ScheduleRunningGameLibraryPrewarm(gameId);
        }
        else if (rawForeground != 0 && owner != Environment.ProcessId && owner > 4
            && SettingsService.Current.PauseGameOnSummon
            && (LaunchService.IsTrackedProcess((int)owner) || GameWindowDetector.IsGameForSystemBars(rawForeground, owner)))
            GameLibrarySessions.WarmupOnlineDetection((int)owner, rawForeground);
        if (_shared is { } shared)
        {
            shared.PausedPid = frozen ? pid : 0;
            shared.GamePid = pid;
            shared.DrainFrames(GameFrameHistory.Shared);
        }
        if (_overlay is not null) RefreshOverlayVisibility(rawForeground);
        if (pid == 0 && _panelEtw is null) return;
        if (pid > 0 && ((_panelEtw is { Available: true } panel && panel.Etw.TargetPid == pid && now - _lastPanelSample < 500) || _etw is { Available: true } ||
            (_shared is not null && IsHelperRunning()))) return;
        if (IsStopping || Interlocked.Exchange(ref _historyStarting, 1) != 0) return;
        _lastPanelSample = now;
        _ = Task.Run(() =>
        {
            try { SyncGameFrameSource(); }
            catch (Exception ex) { DebugLog.Write("[游戏状态] 采集失败：" + ex.Message); }
            finally { Volatile.Write(ref _historyStarting, 0); }
        });
    }

    private static void SyncGameFrameSource()
    {
        if (_exiting || IsStopping) return;
        if (!IsElevated())
        {
            if (Volatile.Read(ref _historyPid) > 0) EnsureStatusHelper();
            if (_shared is { } shared) shared.GamePid = Volatile.Read(ref _historyPid);
            return;
        }

        lock (GameFrameGate)
        {
            if (_exiting || IsStopping) return;
            var pid = Volatile.Read(ref _historyPid);
            if (pid == 0 || _etw is { Available: true })
            {
                _panelEtw?.Dispose();
                _panelEtw = null;
                return;
            }
            if (_panelEtw is { Available: false } stopped)
            {
                DebugLog.Write($"[游戏状态] ETW 采集中断 err={stopped.Etw.ProcessTraceError}");
                stopped.Dispose();
                _panelEtw = null;
            }
            if (_etw is { Available: false } overlay)
            {
                overlay.Dispose();
                _etw = null;
            }
            if (_panelEtw is null)
            {
                if (Environment.TickCount64 < _historyRetryAt) return;
                _historyRetryAt = Environment.TickCount64 + 10000;
                var candidate = new FrameCapture(GameFrameHistory.Shared.Record);
                if (!candidate.Start())
                {
                    DebugLog.Write($"[游戏状态] ETW 启动失败 err={candidate.Etw.StartError} {candidate.Etw.StartDiagnostic}");
                    candidate.Dispose();
                    return;
                }
                candidate.Update(pid, 0, ForegroundWatcherService.IsProcessFrozen(pid));
                if (IsRunning && NeedsFrameStats()) _etw = candidate;
                else _panelEtw = candidate;
                _historyRetryAt = 0;
                return;
            }
            _panelEtw.Update(pid, 0, ForegroundWatcherService.IsProcessFrozen(pid));
        }
    }

    private static void StopGameFrameTelemetry()
    {
        Volatile.Write(ref _historyPid, 0);
        lock (GameFrameGate)
        {
            _panelEtw?.Dispose();
            _panelEtw = null;
        }
        if (_shared is { } shared) shared.GamePid = 0;
    }

    internal static GameFrameTelemetry ReadGameFrameTelemetry(GameLibraryEntry game, bool running, bool userRequested = false)
    {
        var power = new MonitorSnapshot();
        try { ReadBattery(power); } catch { }
        var hz = FrameLimitService.ReadDisplayHz();
        if (hz <= 0) hz = 60;
        var target = _historyTarget;
        var pid = target?.Game == game.Id && target.Pid == Volatile.Read(ref _historyPid) ? target.Pid : 0;
        var pause = ForegroundWatcherService.AutomaticPause;
        if (pause?.GameId == game.Id) pid = pause.Pid;
        var paused = pid > 0 && ForegroundWatcherService.IsProcessFrozen(pid);
        if (pid > 0 && userRequested) EnsureStatusHelper(userRequested: true);
        var history = GameFrameHistory.Shared;
        _shared?.DrainFrames(history);
        var now = DateTime.UtcNow.ToFileTimeUtc();
        var (fps, end) = history.ReadCurrent(game.Id, pid, now, paused);
        var stats = history.Read(game.Id);
        // 当前没有实时帧时回看最近一次有效记录，短暂启动或采集失败不覆盖旧数据。
        if (fps <= 0 && stats is not { Ready: true }) stats = history.ReadSaved(game.Id);
        var hint = paused ? "暂停前尚无有效帧数据" : pid == 0
            ? (running ? "切回游戏后开始采集" : "启动游戏后开始采集")
            : fps > 0 ? "" : !IsElevated() && !IsHelperRunning() ? HelperStatusHint() : "等待游戏画面更新";
        if (stats is null)
            return new(false, 0, 0, 0, 0, 0, 0, 0, [], hz, power.OnAc, power.BatteryPercent,
                pid == 0 ? "暂无记录" : paused ? "暂停前无样本" : "等待帧数据", 0, 0, paused, hint, 0);

        return new(true, stats.Seconds, stats.AverageFps, stats.LowFps, stats.MeanMs,
            stats.JitterMs, stats.MaxMs, stats.Stability, stats.Wave, hz, power.OnAc, power.BatteryPercent,
            stats.Quality, fps, end, paused, hint, stats.PlaySeconds > 0 ? stats.PlaySeconds : stats.Seconds);
    }

    /// <summary>
    /// 性能面板需要帧率/真实温度时，若未提权且助手未运行，拉起提权助手（与监控同一通道）。
    /// 助手退出、监控关闭后会自动重拉；用户取消过 UAC 时只在主动刷新时重试。
    /// </summary>
    private static void EnsureStatusHelper(bool userRequested = false)
    {
        if (_exiting || IsStopping || IsElevated()) return;
        lock (HelperGate)
        {
            ReapExitedStatusHelper();
            if (_helper is not null || _shared is not null) return;
            var now = Environment.TickCount64;
            if (!userRequested && (_helperUacDeclined || now < Interlocked.Read(ref _statusHelperRetryAt))) return;
            Interlocked.Exchange(ref _statusHelperRetryAt, now + 10000);
            if (_exiting || IsStopping) return;
            DebugLog.Write($"[监控] 为游戏状态拉起提权助手 userRequested={userRequested}");
            StartHelperCore();
        }
    }

    /// <summary>监控未开启时，清理已退出的助手及其共享内存，允许重新拉起（调用方持有 HelperGate）</summary>
    private static void ReapExitedStatusHelper(bool force = false)
    {
        if (IsRunning && !force) return;
        var helper = _helper;
        bool exited;
        try { exited = helper is not null && helper.HasExited; }
        catch { exited = true; }
        if (!exited) return;
        DebugLog.Write("[监控] 提权助手已退出，释放通道以便重新拉起");
        try { helper?.Dispose(); } catch { }
        _helper = null;
        _helperAlive = false;
        try { _stopEvent?.Dispose(); } catch { }
        _stopEvent = null;
        _shared?.Dispose();
        _shared = null;
    }

    /// <summary>未提权且暂无助手数据时，给游戏状态面板的具体提示</summary>
    private static string HelperStatusHint()
    {
        if (_helperUacDeclined) return "已取消管理员授权 · 按刷新重试";
        if (IsHelperRunning()) return "正在启动帧率采集…";
        return LastError.Length > 0 ? LastError + " · 按刷新重试" : "正在启动帧率采集…";
    }

    private static bool IsHelperRunning()
    {
        var helper = _helper;
        try { return helper is not null && !helper.HasExited; }
        catch { return false; }
    }


    /// <summary>更新助手回传的 CPU/GPU 温度与 CPU 功耗，返回是否读到有效通道数据</summary>
    private static bool TryReadHelperTemps(MonitorShared shared)
    {
        if (!shared.TryRead(out _, out _, out _, out var helperTemp, out var helperGpuTemp, out _, out _, out var helperCpuPower))
        {
            _helperAlive = false;
            _helperCpuTemp = _helperCpuPower = _helperGpuTemp = double.NaN;
            return false;
        }
        _helperAlive = true;
        _helperCpuTemp = helperTemp is > 0 and < 130 ? helperTemp : double.NaN;
        _helperCpuPower = helperCpuPower is > 0 and < 500 ? helperCpuPower : double.NaN;
        _helperGpuTemp = helperGpuTemp is > 0 and < 130 ? helperGpuTemp : double.NaN;
        return double.IsFinite(_helperCpuTemp);
    }

    /// <summary>ACPI 热区温度（℃）：无管理员权限时 CPU 温度的兜底来源；优先走 PDH 零 WMI，缓存 2 秒</summary>
    private static double ReadAcpiCpuTemp()
    {
        var now = Environment.TickCount64;
        if (now - _acpiCpuTempTick < 2000) return _acpiCpuTemp;
        _acpiCpuTempTick = now;

        if (TryReadAcpiCpuTempPdh(out var pdhTemp))
        {
            _acpiCpuTemp = pdhTemp;
            return pdhTemp;
        }

        var result = double.NaN;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2",
                "SELECT Name, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            using var readings = searcher.Get();
            foreach (var o in readings)
            {
                using (o)
                {
                    if (o["Temperature"] is not { } v) continue;
                    var celsius = Convert.ToDouble(v) - 273.15;
                    if (celsius is < 20 or > 120) continue;
                    var name = o["Name"]?.ToString() ?? "";
                    // 优先 CPU 热区（THRM/TZ00），其余热区只在没有更好来源时保留第一个合理值
                    if (name.Contains("THRM", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("TZ00", StringComparison.OrdinalIgnoreCase))
                    {
                        result = celsius;
                        break;
                    }
                    if (!double.IsFinite(result)) result = celsius;
                }
            }
        }
        catch { }
        _acpiCpuTemp = result;
        return result;
    }

    private static Task _stopWork = Task.CompletedTask;
    internal static bool IsStopping => !_stopWork.IsCompleted;

    /// <summary>开启监控：创建悬浮条、启动帧率来源和采样计时器。</summary>
    private static LaunchItem? _sessionSettings;
    private static GameOverlayLifetime? _gameOverlay;

    internal static void StartForGame(GameLibraryEntry game, bool running)
    {
        var owner = new GameOverlayLifetime(game.Id, _historyTarget, running ||
            ForegroundWatcherService.AutomaticPause?.GameId == game.Id,
            () => LaunchService.FindRunningLibraryGamePids(game).Any(pid => !CardTrainerSession.OwnsWindow(pid)));
        StartCore(null, owner);
    }

    public static void Start(LaunchItem? sessionSettings = null, LaunchItem? widget = null) => StartCore(sessionSettings, null, widget);

    private static void StartCore(LaunchItem? sessionSettings, GameOverlayLifetime? gameOverlay, LaunchItem? widget = null)
    {
        if (_exiting || IsRunning || IsStopping) return;
        _sessionSettings = sessionSettings;
        _gameOverlay = gameOverlay;
        IsRunning = true;
        _tickCount = 0;
        _frameTargetPid = Volatile.Read(ref _historyPid);
        _lastOutputPid = 0;
        _lastOutputFps = double.NaN;
        _lastOriginalFps = double.NaN;
        _lastOutputGenerated = false;
        _lastIdle = _lastKernel = _lastUser = 0;
        LastError = "";
        _gpuUsage = _gpuVram = _cpuTemp = _cpuPower = _cpuMhzFallback = double.NaN;
        _cpuMhzWmiTick = 0;
        _apuMeters = null;
        _helperCpuTemp = _helperCpuPower = _helperGpuTemp = double.NaN;
        // 若游戏状态/性能面板此前已拉起提权助手，直接沿用其存活状态，避免悬浮条首帧闪烁“需管理员”
        _helperAlive = _shared is not null && IsHelperRunning();
        _gpuAdapterKey = null;
        _gpuVendorId = 0;
        _gpuDedicatedBytes = 0;
        _gpuLuidLow = _gpuLuidHigh = 0;
        _gpuSensorsAligned = false;
        _batteryRate = (double.NaN, double.NaN);
        _backgroundTick = 0;
        lock (KmtGate) { if (_kmtAdapter == 0) _kmtTries = 0; }
        lock (Gate) _snapshot = new MonitorSnapshot();

        // 预先采集一次增量基线，使 250ms 后的首帧立刻得到真实的 CPU 使用率/频率与 GPU 占用率，避免首帧闪烁“—”
        try { ReadCpuUsage(); } catch { }
        _ = Task.Run(() =>
        {
            try
            {
                if (Want(MonitorMetric.CpuFreq)) ReadCpuMhzPdh();
                if (Want(MonitorMetric.GpuAny | MonitorMetric.GpuVram)) WarmupGpuPdh();
            }
            catch { }
        });

        // 主页和底栏可分别放置监控组件，优先使用实际点击的那一项。
        widget ??= FindMonitorItem();
        var item = sessionSettings ?? widget;
        _metrics = NormalizeMetrics(item?.MonitorMetrics);
        // CPU 温度/功耗也需要初始化 PawnIO（Intel MSR / AMD RyzenSMU）或提权助手，不显示帧率时不启动本地 ETW。
        if (NeedsFrameStats() || Want(MonitorMetric.CpuTemp | MonitorMetric.CpuPower | MonitorMetric.GpuTemp)) StartFrameSource();
        UpdateHelperSampling(_shared, background: false);

        try
        {
            var savedSettings = SettingsService.Current;
            _overlay = new MonitorOverlayWindow(
                item?.MonitorPos ?? MonitorPosition.TopCenter,
                item?.MonitorScale ?? 1.0,
                _metrics,
                item?.MonitorColor ?? MonitorColorTheme.Default,
                widget?.MonitorAlwaysOn ?? false,
                item?.MonitorLayout ?? MonitorLayout.Horizontal,
                savedSettings.MonitorOverlayX,
                savedSettings.MonitorOverlayY,
                SaveOverlayPosition);
            if (_overlay.Create()) RefreshOverlayVisibility();
            else
            {
                _overlay.Dispose();
                _overlay = null;
            }
        }
        catch { _overlay?.Dispose(); _overlay = null; }

        _timer = new Timer(Tick, gameOverlay, 250, 1000);
        StateChanged?.Invoke();
    }

    /// <summary>当前勾选显示的指标（由监控磁贴设置驱动，用于跳过未显示的采集）</summary>
    private static MonitorMetric _metrics = MonitorMetric.All;

    private static bool Want(MonitorMetric m) => (_metrics & m) != 0;

    private static MonitorMetric NormalizeMetrics(MonitorMetric? m)
    {
        var v = m ?? MonitorMetric.All;
        if ((v & MonitorMetric.OriginalFps) != 0)
            v = (v & ~MonitorMetric.OriginalFps) | MonitorMetric.Fps;
        return v == MonitorMetric.None ? MonitorMetric.All : v;
    }

    private static bool NeedsFrameStats() =>
        Want(MonitorMetric.Fps | MonitorMetric.FrameTime | MonitorMetric.FrameGraph);

    /// <summary>按需启动帧率来源：已提权 → 本地 ETW；未提权 → 提权助手（UAC 取消则降级为无帧率）</summary>
    private static void StartFrameSource()
    {
        var elevated = IsElevated();
        if (elevated && Want(MonitorMetric.CpuTemp | MonitorMetric.CpuPower) && _localSensorStartup is null)
        {
            _localSensorCancellation = new CancellationTokenSource();
            var token = _localSensorCancellation.Token;
            _localSensorStartup = Task.Run(() => PawnIoMsr.EnsureReady(installIfMissing: true, token));
        }
        if (!elevated)
        {
            // 上一个（面板拉起的）助手已退出时先释放旧通道，否则下面的判空会让监控永远拿不到帧率
            lock (HelperGate) ReapExitedStatusHelper(force: true);
        }
        if (_etw is not null || _shared is not null || _helper is not null) return;
        if (elevated)
        {
            if (!NeedsFrameStats()) return;
            // 悬浮条和历史采集共用同名会话，优先沿用正在采集的实例。
            lock (GameFrameGate)
            {
                if (_panelEtw is not null)
                {
                    _etw = _panelEtw;
                    _panelEtw = null;
                    return;
                }
                StartOverlayEtw();
            }
        }
        else
        {
            StartHelper();
        }
    }

    private static void StartOverlayEtw()
    {
        try
        {
            PresentEtwListener.DiagnosticsEnabled = DebugLog.Enabled;
            _etw = new FrameCapture(GameFrameHistory.Shared.Record);
            if (_etw.Start()) return;
            LastError = $"帧率会话启动失败（{_etw.Etw.StartError}）";
        }
        catch (Exception ex) { LastError = "帧率初始化失败：" + ex.Message; }
        _etw?.Dispose();
        _etw = null;
    }

    private sealed record StopWork(FrameCapture? Etw,
        EventWaitHandle? StopEvent, MonitorShared? Shared, Process? Helper,
        CancellationTokenSource? SensorCancellation, Task? SensorStartup);

    public static Task ShutdownAsync()
    {
        _exiting = true;
        StopGameFrameTelemetry();
        var pending = _stopWork;
        return _stopWork = ShutdownCoreAsync(pending);
    }

    private static async Task ShutdownCoreAsync(Task pending)
    {
        try { await pending; } catch { }
        try
        {
            _shared?.DrainFrames(GameFrameHistory.Shared);
            await StopOnUiAsync(tearDownHelper: true);
        }
        finally { await Task.Run(GameFrameHistory.Shared.Flush); }
    }

    /// <summary>调用方在 UI 线程发起停止悬浮条；提权助手保留在后台空闲待命，避免与游戏状态冲突或重复弹 UAC。</summary>
    public static Task StopAsync()
    {
        _sessionSettings = null;
        return IsStopping ? _stopWork : _stopWork = StopOnUiAsync(tearDownHelper: false);
    }

    internal static Task StopSessionAsync(LaunchItem sessionSettings) =>
        ReferenceEquals(sessionSettings, _sessionSettings) ? StopAsync() : Task.CompletedTask;

    private static async Task StopOnUiAsync(bool tearDownHelper)
    {
        if (tearDownHelper)
        {
            // 若性能面板正在等待 UAC，先等其交还进程句柄。
            await Task.Run(() => { lock (HelperGate) { } });
        }
        if (!IsRunning && (!tearDownHelper || (_helper is null && _shared is null)) && _localSensorStartup is null) return;
        IsRunning = false;
        _gameOverlay = null;
        var timer = _timer;
        _timer = null;
        if (tearDownHelper)
        {
            try { _stopEvent?.Set(); } catch { }
        }
        else
        {
            // 仅关闭悬浮条采样与显示帧采集，保持提权助手存活供游戏状态复用；无面板需求时助手会自动卸载 ETW 进入低功耗空闲
            try { _shared?.SetOutputTargetPid(0); } catch { }
            UpdateHelperSampling(_shared, background: false);
        }
        _localSensorCancellation?.Cancel();
        if (timer is not null) await timer.DisposeAsync();
        await FinishStopAsync(BeginStop(tearDownHelper));
    }

    private static async Task FinishStopAsync(StopWork work)
    {
        try
        {
            var helper = work.Helper is null ? Task.CompletedTask : StopHelperAsync(work.Helper);
            await Task.WhenAll(Task.Run(() => DisposeStopResources(work)), helper).ConfigureAwait(false);
        }
        finally { work.StopEvent?.Dispose(); }
    }

    private static StopWork BeginStop(bool tearDownHelper)
    {
        var work = new StopWork(
            _etw,
            tearDownHelper ? _stopEvent : null,
            tearDownHelper ? _shared : null,
            tearDownHelper ? _helper : null,
            _localSensorCancellation,
            _localSensorStartup);
        _localSensorCancellation = null;
        _localSensorStartup = null;
        var overlay = _overlay;
        _etw = null;
        _overlay = null;
        if (tearDownHelper)
        {
            _stopEvent = null;
            _shared = null;
            _helper = null;
            _helperAlive = false;
        }
        _frameTargetPid = _lastOutputPid = 0;
        _lastOutputFps = double.NaN;
        _lastOriginalFps = double.NaN;
        _lastOutputGenerated = false;

        overlay?.Dispose();
        lock (Gate) _snapshot = new MonitorSnapshot();
        StateChanged?.Invoke();
        return work;
    }

    private static void DisposeStopResources(StopWork work)
    {
        try { work.Etw?.Dispose(); } catch (Exception ex) { DebugLog.Write("[监控] ETW 释放失败：" + ex.Message); }
        try { work.SensorStartup?.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { DebugLog.Write("[监控] 停止传感器初始化：" + ex.Message); }
        work.SensorCancellation?.Dispose();
        work.Shared?.Dispose();
    }

    private static async Task StopHelperAsync(Process helper)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try { await helper.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                if (helper.HasExited) return;
                DebugLog.Write("[监控] 助手未按时退出，终止其自有进程树");
                helper.Kill(entireProcessTree: true);
                using var killTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await helper.WaitForExitAsync(killTimeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (killTimeout.IsCancellationRequested)
                { DebugLog.Write("[监控] 助手进程树终止等待超时"); }
            }
        }
        catch (InvalidOperationException) when (helper.HasExited) { }
        catch (Exception ex) { DebugLog.Write("[监控] 停止助手失败：" + ex.Message); }
        finally { helper.Dispose(); }
    }



    /// <summary>立即持久化用户拖动后的悬浮条屏幕坐标，下次启动直接恢复到该位置</summary>
    internal static void SaveOverlayPosition(int x, int y)
    {
        try
        {
            var current = SettingsService.Current;
            if (current.MonitorOverlayX == x && current.MonitorOverlayY == y) return;
            SettingsService.Update(s =>
            {
                s.MonitorOverlayX = x;
                s.MonitorOverlayY = y;
            });
        }
        catch (Exception ex)
        {
            DebugLog.Write("[监控] 保存悬浮条位置失败：" + ex.Message);
        }
    }

    /// <summary>把监控磁贴里保存的悬浮条设置（样式 / 大小 / 配色 / 常开）实时应用；未开启时忽略</summary>
    public static void ApplySettings(LaunchItem widget)
    {
        if (!IsRunning) return;
        var item = _sessionSettings ?? widget;
        _metrics = NormalizeMetrics(item?.MonitorMetrics);
        // 运行中才勾上帧率/硬件温度功耗指标：按需补开 ETW 或 PawnIO/助手
        if (NeedsFrameStats() || Want(MonitorMetric.CpuTemp | MonitorMetric.CpuPower | MonitorMetric.GpuTemp)) StartFrameSource();
        if (!NeedsFrameStats())
        {
            _etw?.Dispose();
            _etw = null;
            try { _shared?.SetOutputTargetPid(0); } catch { }
        }
        UpdateHelperSampling(_shared, background: false);
        _overlay?.ApplySettings(
            item?.MonitorPos ?? MonitorPosition.TopCenter,
            item?.MonitorScale ?? 1.0,
            _metrics,
            item?.MonitorColor ?? MonitorColorTheme.Default,
            widget.MonitorAlwaysOn,
            item?.MonitorLayout ?? MonitorLayout.Horizontal);
        RefreshOverlayVisibility();
    }

    // 窗口滑出屏幕时未必收到 Deactivated，不能只看上一次激活事件。
    private static bool RefreshOverlayVisibility(nint? foregroundHint = null)
    {
        var overlay = _overlay;
        if (overlay is null) return false;
        var launcher = App.Main is { IsShown: true, IsLauncherForeground: true };
        var fg = foregroundHint is { } hinted && hinted != 0 ? hinted : GetForegroundWindow();
        var game = false;
        nint targetMonitorWindow = 0;

        if (!launcher && fg != 0 && GameWindowDetector.IsUsableWindow(fg)
            && GetWindowThreadProcessId(fg, out var pid) != 0 && pid != Environment.ProcessId)
        {
            // 不再强制要求严格 ±2px 盖满整屏：缩放分辨率、黑边、无边框误差或正在追踪的游戏均视为游戏态
            var tracked = pid == Volatile.Read(ref _historyPid) || LaunchService.IsTrackedProcess((int)pid);
            var isGameBar = GameWindowDetector.IsGameForSystemBars(fg, pid);
            var isFullscreenGame = FullscreenDetector.TryGet(out var fsHwnd, out _, out _)
                && fsHwnd == fg
                && GameWindowDetector.IsFullscreenGame(fg, pid);
            game = tracked || isGameBar || isFullscreenGame;
            if (game) targetMonitorWindow = fg;
        }

        overlay.SetTargetMonitorWindow(targetMonitorWindow);
        overlay.SetForeground(launcher, game);
        return overlay.AlwaysOn || launcher || game;
    }

    /// <summary>从配置里找性能监控磁贴（可能被放进抽屉，故连同抽屉一起找）</summary>
    private static LaunchItem? FindMonitorItem()
    {
        try
        {
            return DrawerService.FindAnywhere(ConfigService.Load(),
                i => i.Kind == LaunchKind.Widget && i.WidgetKind == WidgetKind.Monitor);
        }
        catch { return null; }
    }

    /// <summary>拉起提权助手采集帧率；失败/取消 UAC 时降级为不显示帧率</summary>
    private static void StartHelper()
    {
        lock (HelperGate)
        {
            if (_exiting || IsStopping || _helper is not null || _shared is not null) return;
            StartHelperCore();
        }
    }

    private static void StartHelperCore()
    {
        var shared = MonitorShared.CreateWriter();
        _shared = shared;
        if (shared is null)
        {
            LastError = "帧率通道创建失败";
            DebugLog.Write("[监控] 共享内存创建失败，无法拉起提权助手");
            return;
        }
        var started = false;
        try
        {
            started = LaunchHelperProcess(shared);
        }
        finally
        {
            if (!started)
            {
                // 失败/取消 UAC 时必须释放通道，否则 _shared 非空会让后续永远不再尝试拉起助手
                try { _stopEvent?.Dispose(); } catch { }
                _stopEvent = null;
                _shared?.Dispose();
                _shared = null;
                _helper = null;
                _helperAlive = false;
                DebugLog.Write("[监控] 提权助手未启动：" + LastError);
            }
        }
    }

    private static bool LaunchHelperProcess(MonitorShared shared)
    {
        UpdateHelperSampling(shared, background: false);
        shared.GamePid = Volatile.Read(ref _historyPid);
        try
        {
            _stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, MonitorShared.StopEventName);
            _stopEvent.Reset();
        }
        catch { _stopEvent = null; }

        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                LastError = "找不到程序路径，监控助手无法启动";
                return false;
            }
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--monitor-helper {Environment.ProcessId}",
                WorkingDirectory = AppContext.BaseDirectory,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            _helper = Process.Start(psi);
            _helperAlive = _helper is not null;
            if (!_helperAlive)
            {
                LastError = "监控助手启动失败";
                return false;
            }
            _helperUacDeclined = false;
            return true;
        }
        catch (Win32Exception ex)
        {
            _helper = null;
            _helperAlive = false;
            _helperUacDeclined = ex.NativeErrorCode == 1223;
            LastError = _helperUacDeclined
                ? "已取消管理员授权，帧率不可用"
                : "监控助手启动失败：" + ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            _helper = null;
            _helperAlive = false;
            LastError = "监控助手启动失败：" + ex.Message;
            return false;
        }
    }

    private static void UpdateHelperSampling(MonitorShared? shared, bool background)
    {
        if (shared is null) return;
        MonitorShared.Sampling options = 0;
        if (IsRunning)
        {
            if (NeedsFrameStats()) options |= MonitorShared.Sampling.Frames;
            if (Want(MonitorMetric.CpuTemp)) options |= MonitorShared.Sampling.CpuTemperature;
            if (Want(MonitorMetric.CpuPower)) options |= MonitorShared.Sampling.CpuPower;
            if (Want(MonitorMetric.GpuTemp)) options |= MonitorShared.Sampling.GpuTemperature;
            if (background) options |= MonitorShared.Sampling.Background;
        }
        shared.SetSampling(options);
    }

    private static void Tick(object? state)
    {
        if (_exiting || !IsRunning) return;
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            if (state is GameOverlayLifetime owner && owner.ShouldStop(_historyTarget, Environment.TickCount64))
            {
                App.Main?.DispatcherQueue.TryEnqueue(() =>
                {
                    // 退出回调入队后用户可能已手动关闭并从主页重新开启。
                    if (_exiting || !IsRunning || !ReferenceEquals(_gameOverlay, owner)) return;
                    DebugLog.Write("[监控] 游戏已退出，关闭性能卡片开启的悬浮条");
                    _ = StopAsync();
                });
                return;
            }
            var background = !RefreshOverlayVisibility() && Volatile.Read(ref _historyPid) <= 0;
            UpdateHelperSampling(_shared, background);
            if (background)
            {
                // 后台每 5 秒采样并重绘一次（Tick 每 1s 到，所以隔 5 轮真正采样一次）
                var bg = Interlocked.Increment(ref _backgroundTick);
                if (bg % 5 != 0) return;
            }
            else
            {
                _backgroundTick = 0;
            }

            var snapshot = Sample();
            lock (Gate) _snapshot = snapshot;
            if (_tickCount == 1) _ = Task.Run(WriteGpuDiagnostics);

            _overlay?.Update(snapshot);
            // 睿频状态来自 powercfg，悬浮条开启该项时低频刷新缓存（不阻塞采样线程）
            if (_overlay?.NeedsCpuSettings == true
                && Environment.TickCount64 - Interlocked.Read(ref _lastCpuSettingsRefresh) >= 5000)
            {
                Interlocked.Exchange(ref _lastCpuSettingsRefresh, Environment.TickCount64);
                _ = PerformanceService.RefreshCpuCacheAsync();
            }
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    private static MonitorSnapshot Sample()
    {
        var n = ++_tickCount;
        var s = new MonitorSnapshot();
        var needsFrames = NeedsFrameStats();
        var historyPid = Volatile.Read(ref _historyPid);
        var opti = needsFrames ? LosslessScalingService.ReadOptiScalerTelemetry() : null;
        var frayxel = needsFrames && opti is null ? LosslessScalingService.ReadFrayxelTelemetry() : null;
        var frayxelPid = frayxel is not null ? LosslessScalingService.ActiveFrayxelOutputPid() : 0;
        var duckPid = needsFrames && opti is null && frayxel is null ? LosslessScalingService.ActiveOutputPid() : 0;
        int targetPid;
        if (opti?.GamePid is > 0)
        {
            targetPid = opti.GamePid;
        }
        else if (frayxel?.GamePid is > 0)
        {
            targetPid = frayxel.GamePid;
        }
        else if (needsFrames || historyPid > 0)
        {
            var (fgPid, isSelf) = ReadForegroundProcess();
            var fgIsOverlayHost = fgPid > 0 && (fgPid == duckPid || fgPid == frayxelPid);
            // 与助手一致，优先使用已识别的游戏，避免切窗或外置插帧覆盖层置前时把目标错绑到宿主进程。
            if (historyPid > 0)
                targetPid = historyPid;
            else if (fgIsOverlayHost)
            {
                var scaledGamePid = duckPid > 0 ? LosslessScalingService.ActiveScalingGamePid() : 0;
                targetPid = scaledGamePid > 0 ? scaledGamePid
                    : (_frameTargetPid > 0 && _frameTargetPid != duckPid && _frameTargetPid != frayxelPid && IsProcessAlive(_frameTargetPid)
                        ? _frameTargetPid : 0);
            }
            else if (fgPid > 0 && needsFrames)
                targetPid = fgPid;
            else if (needsFrames && isSelf && _frameTargetPid > 0 && IsProcessAlive(_frameTargetPid))
                // 游戏中呼出/关闭仓库卡包期间前台是启动器自身：保持原游戏目标，不清空悬浮条帧率与曲线
                targetPid = _frameTargetPid;
            else
                targetPid = 0;
        }
        else
        {
            targetPid = 0;
        }
        var outputPid = opti?.HostPid ?? (frayxelPid > 0 ? frayxelPid : duckPid > 0 ? duckPid : needsFrames ? targetPid : 0);
        s.FrameGenerationDetected = opti?.Confirmed ?? (frayxel is not null || duckPid > 0);
        var frameTargetChanged = _frameTargetPid != targetPid;
        _frameTargetPid = targetPid;
        var local = _etw;
        local?.Update(targetPid, outputPid, targetPid > 0 && ForegroundWatcherService.IsProcessFrozen(targetPid));
        var output = local?.Output;
        // 助手温度/功耗必须先读取，失效时不能继续使用上次的读数。
        if (_shared is not null)
        {
            _shared.SetTargetPid(targetPid);
            _shared.SetOutputTargetPid(outputPid);
            if (_shared.TryRead(out var fps, out var frameMs, out var history, out var helperTemp, out var helperGpuTemp, out var originalFps, out var frameGenerationDetected, out var helperCpuPower))
            {
                _helperAlive = true;
                s.Fps = fps;
                s.FrameMs = frameMs;
                s.FrameHistory = history;
                s.OriginalFps = originalFps;
                s.FrameGenerationDetected |= frameGenerationDetected;
                _helperGpuTemp = helperGpuTemp is > 0 and < 130 ? helperGpuTemp : double.NaN;
                _helperCpuTemp = helperTemp is > 0 and < 130 ? helperTemp : double.NaN;
                _helperCpuPower = helperCpuPower is > 0 and < 500 ? helperCpuPower : double.NaN;
                if (double.IsNaN(_helperCpuTemp)) _cpuTemp = double.NaN;
            }
            else
            {
                _helperAlive = false;
                _helperCpuTemp = _helperCpuPower = _helperGpuTemp = _cpuTemp = double.NaN;
            }
        }

        // 所有高频指标改用原生 PDH / NVML / ADL / IGCL / Win32 IOCTL（零 WMI 热路径），每秒实时刷新，消除 2~4 秒滞后。
        // 身份发现先于显存及厂商传感器；仅勾选传感器时也需要发现。
        if (Want(MonitorMetric.GpuUsage | MonitorMetric.GpuVram | MonitorMetric.GpuFreq
            | MonitorMetric.GpuPower | MonitorMetric.GpuTemp))
            _gpuUsage = ReadGpuUsage();
        if (Want(MonitorMetric.GpuVram))
            _gpuVram = ReadGpuVram();
        if (Want(MonitorMetric.Battery))
            _batteryRate = ReadBatteryRate();

        var wantCpuUsage = Want(MonitorMetric.CpuUsage);
        s.CpuUsage = wantCpuUsage ? ReadCpuUsage() : double.NaN;
        s.CpuMhz = Want(MonitorMetric.CpuFreq) ? ReadCpuMhz() : double.NaN;
        if (Want(MonitorMetric.Memory))
            (s.MemPercent, s.MemUsedGb, s.MemTotalGb) = ReadMemoryUsage();
        s.GpuMhz = Want(MonitorMetric.GpuFreq) ? ReadGpuClock() : double.NaN;
        s.GpuTemp = Want(MonitorMetric.GpuTemp) ? ReadGpuTemp() : double.NaN;

        // CPU、核显分项共用同一批计量值（优先走 PDH Energy Meter，零 WMI）。仅勾选 GPU 功耗时也必须采集。
        var wantCpuPower = Want(MonitorMetric.CpuPower);
        var wantGpuPower = Want(MonitorMetric.GpuPower);
        if (wantCpuPower || wantGpuPower)
        {
            _apuMeters = ReadApuMeters(wantCpuPower, wantGpuPower);
            _cpuPower = wantCpuPower ? ReadCpuPower(_apuMeters) : double.NaN;
        }
        s.GpuPower = wantGpuPower ? ReadGpuPower(_apuMeters) : double.NaN;

        // CPU 温度每秒实时读取（内存共享/MSR 读数 <0.1ms，无额外开销）
        if (Want(MonitorMetric.CpuTemp))
        {
            var hwTemp = IsElevated() ? PawnIoMsr.ReadTemperature() : _helperCpuTemp;
            _cpuTemp = hwTemp is > 0 and < 130 ? Math.Round(hwTemp * 10) / 10 : double.NaN;
        }

        // 仅当 PDH 与 CallNtPowerInformation 均拿不到 CPU 频率时才按 10 秒间隔回退 WMI，彻底避免无意义 WMI 轮询
        if (Want(MonitorMetric.CpuFreq) && (double.IsNaN(s.CpuMhz) || s.CpuMhz <= 0))
        {
            var now = Environment.TickCount64;
            if (now - _cpuMhzWmiTick >= 10_000 || double.IsNaN(_cpuMhzFallback))
            {
                _cpuMhzWmiTick = now;
                _cpuMhzFallback = ReadCpuMhzWmi();
            }
            s.CpuMhz = _cpuMhzFallback;
        }

        s.GpuUsage = _gpuUsage;
        s.GpuVram = _gpuVram;
        s.CpuTemp = _cpuTemp;
        s.Apu = wantCpuPower && _apuMeters?.HasApuDomains == true ? _apuMeters : null;
        s.CpuPower = wantCpuPower ? _cpuPower : double.NaN;

        if (Want(MonitorMetric.Battery) || Want(MonitorMetric.BatteryPercent)) ReadBattery(s);

        // 帧率：本地 ETW 优先，否则读提权助手发布的共享内存
        if (local?.Etw is { Available: true } etw)
        {
            var (fps, frameMs, history) = etw.GetStats();
            s.Fps = fps;
            s.FrameMs = frameMs;
            s.FrameHistory = history;
            s.OriginalFps = etw.GetOriginalFps();
            s.FrameGenerationDetected |= etw.FrameGenerationDetected;
        }

        s.FrameGenerationDetected |= output?.HasGeneratedFrames(targetPid) ?? false;
        if (outputPid > 0 && !frameTargetChanged)
        {
            // 游戏允许合成显示；小黄鸭仍只读取独立显示链，不按提交率或倍率推算。
            s.OutputFps = output?.GetFps(outputPid)
                ?? _shared?.ReadOutputFps(outputPid) ?? double.NaN;
        }
        if (frameTargetChanged || _lastOutputPid != outputPid || outputPid <= 0
            || _lastOutputGenerated != s.FrameGenerationDetected)
        {
            _lastOutputPid = outputPid;
            _lastOutputFps = double.NaN;
            _lastOriginalFps = double.NaN;
            _lastOutputGenerated = s.FrameGenerationDetected;
        }
        if (double.IsFinite(s.OutputFps) && s.OutputFps > 0)
        {
            _lastOutputFps = s.OutputFps;
            _lastOutputTick = Environment.TickCount64;
            _lastOutputGenerated = s.FrameGenerationDetected;
        }
        else if (outputPid > 0 && double.IsFinite(_lastOutputFps)
            && Environment.TickCount64 - _lastOutputTick < 2500)
        {
            // 仅跨过短暂的批次间隙，避免把停更前的帧率永久显示为当前值。
            s.OutputFps = _lastOutputFps;
            s.FrameGenerationDetected |= _lastOutputGenerated;
        }
        if (s.FrameGenerationDetected && outputPid > 0)
        {
            // 1) 游戏内插帧（outputPid == targetPid）或带 FrameType 标记的输出链：
            //    若 ETW PresentFrameType 未拿到原始帧，回退读取 PresentMon 输出链中的 Application 帧率。
            if (!(double.IsFinite(s.OriginalFps) && s.OriginalFps > 0))
            {
                s.OriginalFps = output?.GetApplicationFps(outputPid)
                    ?? _shared?.ReadOutputOriginalFps(outputPid) ?? double.NaN;
            }
            // 2) 外置插帧器（如小黄鸭 LSFG）：宿主进程不发 PresentMon FrameType，游戏进程自身只提交原始帧。
            if (!(double.IsFinite(s.OriginalFps) && s.OriginalFps > 0)
                && duckPid > 0 && targetPid > 0 && targetPid != outputPid)
            {
                var gameDisplayed = output?.GetFps(targetPid) ?? double.NaN;
                if (double.IsFinite(gameDisplayed) && gameDisplayed > 0)
                    s.OriginalFps = gameDisplayed;
                else if (double.IsFinite(s.Fps) && s.Fps > 0)
                    s.OriginalFps = s.Fps;
            }
            // 3) 驱动级游戏内插帧（如 AFMF / 部分 XeFG）：游戏进程仅按原始帧率调用 DXGI Present，
            //    驱动在 Flip 阶段插入生成帧使 OutputFps 明显高于提交帧率 s.Fps。
            if (!(double.IsFinite(s.OriginalFps) && s.OriginalFps > 0)
                && outputPid == targetPid && double.IsFinite(s.Fps) && s.Fps > 0
                && double.IsFinite(s.OutputFps) && s.OutputFps > s.Fps * 1.15)
            {
                s.OriginalFps = s.Fps;
            }
        }
        if (frayxel is not null && opti is null)
        {
            // FrayxelHost 自身心跳实时上报真实 WGC 捕获源帧率（SourceFps）与 DXGI 输出帧率（OutputFps）。
            s.FrameGenerationDetected = true;
            if (double.IsFinite(frayxel.SourceFps) && frayxel.SourceFps > 0)
                s.OriginalFps = frayxel.SourceFps;
            else if (targetPid > 0 && targetPid != frayxelPid && double.IsFinite(s.Fps) && s.Fps > 0)
                s.OriginalFps = s.Fps;

            if (double.IsFinite(frayxel.OutputFps) && frayxel.OutputFps > 0)
                s.OutputFps = frayxel.OutputFps;
        }
        if (s.FrameGenerationDetected && outputPid > 0)
        {
            if (double.IsFinite(s.OriginalFps) && s.OriginalFps > 0)
            {
                _lastOriginalFps = s.OriginalFps;
                _lastOriginalTick = Environment.TickCount64;
            }
            else if (double.IsFinite(_lastOriginalFps) && Environment.TickCount64 - _lastOriginalTick < 2500)
            {
                s.OriginalFps = _lastOriginalFps;
            }
        }
        if (opti is not null)
        {
            // The host reports the capture and actual DXGI output from the same session.
            // Never carry a previously confirmed output across focus loss or a stale status.
            s.FrameGenerationDetected = opti.Confirmed;
            if (opti.Confirmed && opti.Status is { } hostStatus)
            {
                s.OriginalFps = hostStatus.CaptureFps;
                s.OutputFps = hostStatus.DxgiFps;
            }
            else
            {
                s.OriginalFps = double.NaN;
                s.OutputFps = double.NaN;
            }
        }
        // 仅普通游戏可标明提交率作为后备，不能把它写入已确认的输出数据。
        s.UseSubmissionFps = opti is null && duckPid <= 0 && !s.FrameGenerationDetected
            && !(double.IsFinite(s.OutputFps) && s.OutputFps > 0) && double.IsFinite(s.Fps) && s.Fps > 0;
        if (needsFrames && (frameTargetChanged || n % 5 == 0))
            DebugLog.Write($"[监控] 目标={targetPid} 游戏={historyPid} 输出={outputPid} 提交={s.Fps:0.##} 显示={s.OutputFps:0.##} 助手={_helperAlive} {_etw?.Diagnostics}");
        return s;
    }

    // ---- 前台进程 ----

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private static (int Pid, bool IsSelf) ReadForegroundProcess()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return (0, false);
            GetWindowThreadProcessId(hwnd, out var pid);
            var v = (int)pid;
            if (v == Environment.ProcessId) return (0, true);
            if (v <= 4) return (0, false);
            return (v, false);
        }
        catch { return (0, false); }
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 4) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch { return false; }
    }

    // ---- 当前进程是否已提权 ----

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_ELEVATION
    {
        public int TokenIsElevated;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out TOKEN_ELEVATION info,
        int infoLength, out int returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>当前进程是否以管理员身份运行（ETW 帧率的前提）</summary>
    private static bool IsElevated()
    {
        var token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x0008 /* TOKEN_QUERY */, out token)) return false;
            if (!GetTokenInformation(token, 20 /* TokenElevation */, out var info,
                    Marshal.SizeOf<TOKEN_ELEVATION>(), out _)) return false;
            return info.TokenIsElevated != 0;
        }
        catch { return false; }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    // ---- CPU 占用 ----

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint Low;
        public uint High;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    private static ulong ToValue(FILETIME t) => ((ulong)t.High << 32) | t.Low;

    private static double ReadCpuUsage()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return double.NaN;
        var i = ToValue(idle);
        var k = ToValue(kernel);
        var u = ToValue(user);
        if (_lastKernel == 0)
        {
            _lastIdle = i; _lastKernel = k; _lastUser = u;
            return double.NaN;
        }
        var di = i - _lastIdle;
        var dk = k - _lastKernel;
        var du = u - _lastUser;
        _lastIdle = i; _lastKernel = k; _lastUser = u;
        var total = dk + du; // kernel 已含 idle
        if (total == 0) return double.NaN;
        return Math.Clamp((1.0 - (double)di / total) * 100.0, 0, 100);
    }

    // ---- CPU 频率（PDH 实时睿频 % Processor Performance × 基准主频，回退 CallNtPowerInformation → WMI） ----

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESSOR_POWER_INFORMATION
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public IntPtr Name;
        public PDH_FMT_COUNTERVALUE Value;
    }

    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoCap100 = 0x00008000;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int informationLevel, IntPtr inputBuffer,
        uint inputBufferSize, IntPtr outputBuffer, uint outputBufferSize);

    [DllImport("pdh.dll")]
    private static extern int PdhOpenQueryW(IntPtr dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    // ---- 原生 PDH 数组缓冲区复用读取器（消除高频 WMI 查询、WmiPrvSE CPU 飙升与 COM 句柄泄漏） ----

    private sealed class PdhArrayBuffer
    {
        public IntPtr Ptr;
        public uint Size;

        public bool TryRead(IntPtr counter, uint format, out uint itemCount, out IntPtr buffer)
        {
            itemCount = 0;
            buffer = IntPtr.Zero;
            if (counter == IntPtr.Zero) return false;

            var bufSize = Size;
            var status = PdhGetFormattedCounterArrayW(counter, format, ref bufSize, out var count, Ptr);
            if (status == PdhMoreData && bufSize > 0)
            {
                var allocSize = Math.Max(bufSize + 4096u, Size > 0 ? Size * 2u : 8192u);
                if (allocSize > 32u * 1024u * 1024u) allocSize = bufSize;
                var next = Marshal.AllocHGlobal((int)allocSize);
                if (Ptr != IntPtr.Zero) Marshal.FreeHGlobal(Ptr);
                Ptr = next;
                Size = allocSize;
                bufSize = allocSize;
                status = PdhGetFormattedCounterArrayW(counter, format, ref bufSize, out count, Ptr);
            }
            if (status != 0) return false;
            itemCount = count;
            buffer = Ptr;
            return true;
        }
    }

    private static readonly object GpuPdhGate = new();
    private static bool _gpuPdhTried;
    private static IntPtr _gpuPdhQuery;
    private static IntPtr _gpuEngineCounter;
    private static IntPtr _gpuDedMemCounter;
    private static IntPtr _gpuSharedMemCounter;
    private static long _gpuPdhLastCollectTick;
    private static readonly PdhArrayBuffer _gpuPdhBuf = new();

    private static readonly object PowerPdhGate = new();
    private static bool _powerPdhTried;
    private static IntPtr _powerPdhQuery;
    private static IntPtr _powerMeterCounter;
    private static readonly PdhArrayBuffer _powerPdhBuf = new();

    private static readonly object ThermalPdhGate = new();
    private static bool _thermalPdhTried;
    private static IntPtr _thermalPdhQuery;
    private static IntPtr _thermalZoneCounter;
    private static readonly PdhArrayBuffer _thermalPdhBuf = new();

    private static void EnsureGpuPdhLocked()
    {
        if (_gpuPdhTried) return;
        _gpuPdhTried = true;
        try
        {
            if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out _gpuPdhQuery) != 0 || _gpuPdhQuery == IntPtr.Zero)
            {
                _gpuPdhQuery = IntPtr.Zero;
                return;
            }
            if (PdhAddEnglishCounterW(_gpuPdhQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _gpuEngineCounter) != 0)
                _gpuEngineCounter = IntPtr.Zero;
            if (PdhAddEnglishCounterW(_gpuPdhQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _gpuDedMemCounter) != 0)
                _gpuDedMemCounter = IntPtr.Zero;
            if (PdhAddEnglishCounterW(_gpuPdhQuery, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out _gpuSharedMemCounter) != 0)
                _gpuSharedMemCounter = IntPtr.Zero;

            if (_gpuEngineCounter == IntPtr.Zero && _gpuDedMemCounter == IntPtr.Zero && _gpuSharedMemCounter == IntPtr.Zero)
            {
                PdhCloseQuery(_gpuPdhQuery);
                _gpuPdhQuery = IntPtr.Zero;
                return;
            }
            PdhCollectQueryData(_gpuPdhQuery); // 首帧基线
        }
        catch
        {
            if (_gpuPdhQuery != IntPtr.Zero) { try { PdhCloseQuery(_gpuPdhQuery); } catch { } }
            _gpuPdhQuery = _gpuEngineCounter = _gpuDedMemCounter = _gpuSharedMemCounter = IntPtr.Zero;
        }
    }

    private static void WarmupGpuPdh()
    {
        lock (GpuPdhGate) EnsureGpuPdhLocked();
    }

    private static bool TryReadAcpiCpuTempPdh(out double result)
    {
        result = double.NaN;
        lock (ThermalPdhGate)
        {
            if (!_thermalPdhTried)
            {
                _thermalPdhTried = true;
                try
                {
                    if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out _thermalPdhQuery) == 0 && _thermalPdhQuery != IntPtr.Zero)
                    {
                        if (PdhAddEnglishCounterW(_thermalPdhQuery, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out _thermalZoneCounter) != 0)
                        {
                            PdhCloseQuery(_thermalPdhQuery);
                            _thermalPdhQuery = _thermalZoneCounter = IntPtr.Zero;
                        }
                    }
                }
                catch { _thermalPdhQuery = _thermalZoneCounter = IntPtr.Zero; }
            }
            if (_thermalPdhQuery == IntPtr.Zero || _thermalZoneCounter == IntPtr.Zero) return false;
            try
            {
                if (PdhCollectQueryData(_thermalPdhQuery) != 0) return false;
                if (!_thermalPdhBuf.TryRead(_thermalZoneCounter, PdhFmtDouble, out var count, out var buf) || count == 0)
                    return false;
                var stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
                var found = double.NaN;
                for (uint i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + (int)i * stride);
                    if (item.Value.CStatus > 1 || !double.IsFinite(item.Value.DoubleValue)) continue;
                    var celsius = item.Value.DoubleValue - 273.15;
                    if (celsius is < 20 or > 120) continue;
                    var name = item.Name != IntPtr.Zero ? Marshal.PtrToStringUni(item.Name) ?? "" : "";
                    if (name.Contains("THRM", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("TZ00", StringComparison.OrdinalIgnoreCase))
                    {
                        result = celsius;
                        return true;
                    }
                    if (!double.IsFinite(found)) found = celsius;
                }
                result = found;
                return double.IsFinite(found);
            }
            catch { return false; }
        }
    }

    private static bool TryReadPowerMetersPdh(MonitorPowerMeters meters, List<string>? details)
    {
        lock (PowerPdhGate)
        {
            if (!_powerPdhTried)
            {
                _powerPdhTried = true;
                try
                {
                    if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out _powerPdhQuery) == 0 && _powerPdhQuery != IntPtr.Zero)
                    {
                        if (PdhAddEnglishCounterW(_powerPdhQuery, @"\Energy Meter(*)\Power", IntPtr.Zero, out _powerMeterCounter) != 0)
                        {
                            PdhCloseQuery(_powerPdhQuery);
                            _powerPdhQuery = _powerMeterCounter = IntPtr.Zero;
                        }
                    }
                }
                catch { _powerPdhQuery = _powerMeterCounter = IntPtr.Zero; }
            }
            if (_powerPdhQuery == IntPtr.Zero || _powerMeterCounter == IntPtr.Zero) return false;
            try
            {
                if (PdhCollectQueryData(_powerPdhQuery) != 0) return false;
                if (!_powerPdhBuf.TryRead(_powerMeterCounter, PdhFmtDouble | PdhFmtNoCap100, out var count, out var buf) || count == 0)
                    return false;
                var stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
                var added = 0;
                for (uint i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + (int)i * stride);
                    if (item.Value.CStatus > 1 || !double.IsFinite(item.Value.DoubleValue)) continue;
                    var name = item.Name != IntPtr.Zero ? Marshal.PtrToStringUni(item.Name) ?? "" : "";
                    if (name.Length == 0) continue;
                    var mw = item.Value.DoubleValue;
                    meters.Add(name, mw);
                    details?.Add($"[rapl] {name} = {mw / 1000.0:0.##} W");
                    added++;
                }
                return added > 0;
            }
            catch { return false; }
        }
    }

    private static readonly object CpuPdhGate = new();
    private static bool _cpuPdhTried;
    private static bool _cpuPdhReady;
    private static IntPtr _cpuPdhQuery;
    private static IntPtr _cpuPdhPerfCounter;
    private static IntPtr _cpuPdhFreqCounter;
    private static double _cpuBaseMhz;

    private static double ReadCpuMhzPdh()
    {
        lock (CpuPdhGate)
        {
            if (!_cpuPdhTried)
            {
                _cpuPdhTried = true;
                try
                {
                    if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out _cpuPdhQuery) == 0 && _cpuPdhQuery != IntPtr.Zero)
                    {
                        var r1 = PdhAddEnglishCounterW(_cpuPdhQuery, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _cpuPdhPerfCounter);
                        PdhAddEnglishCounterW(_cpuPdhQuery, @"\Processor Information(_Total)\Processor Frequency", IntPtr.Zero, out _cpuPdhFreqCounter);
                        if (r1 == 0 && _cpuPdhPerfCounter != IntPtr.Zero)
                        {
                            _cpuPdhReady = true;
                            PdhCollectQueryData(_cpuPdhQuery); // 首帧基线
                        }
                    }
                }
                catch { _cpuPdhReady = false; }
            }
            if (!_cpuPdhReady) return double.NaN;
            try
            {
                if (PdhCollectQueryData(_cpuPdhQuery) != 0) return double.NaN;
                if (PdhGetFormattedCounterValue(_cpuPdhPerfCounter, PdhFmtDouble, out _, out var perfVal) != 0
                    || perfVal.CStatus > 1 || !double.IsFinite(perfVal.DoubleValue) || perfVal.DoubleValue <= 0)
                    return double.NaN;

                var baseMhz = _cpuBaseMhz;
                if (_cpuPdhFreqCounter != IntPtr.Zero
                    && PdhGetFormattedCounterValue(_cpuPdhFreqCounter, PdhFmtDouble, out _, out var freqVal) == 0
                    && freqVal.CStatus <= 1 && double.IsFinite(freqVal.DoubleValue) && freqVal.DoubleValue is >= 400 and <= 8000)
                {
                    baseMhz = freqVal.DoubleValue;
                    _cpuBaseMhz = baseMhz;
                }
                if (baseMhz <= 0)
                {
                    baseMhz = ReadCpuNominalMaxMhz();
                    if (baseMhz > 0) _cpuBaseMhz = baseMhz;
                }
                if (baseMhz <= 0) return double.NaN;

                // 与 Windows 任务管理器相同算法：基准频率 × (% Processor Performance / 100)，
                // 解决 Intel 12~15 代 / Core Ultra (HWP) 与 AMD Ryzen (CPPC) 下 CallNtPowerInformation 锁死基准频的问题
                var effective = baseMhz * (perfVal.DoubleValue / 100.0);
                return effective is >= 200 and <= 10000 ? effective : double.NaN;
            }
            catch { return double.NaN; }
        }
    }

    private static double ReadCpuNominalMaxMhz()
    {
        try
        {
            var count = Math.Max(1, Environment.ProcessorCount);
            var size = Marshal.SizeOf<PROCESSOR_POWER_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(size * count);
            try
            {
                if (CallNtPowerInformation(11, IntPtr.Zero, 0, ptr, (uint)(size * count)) != 0) return 0;
                uint maxMhz = 0;
                for (var i = 0; i < count; i++)
                {
                    var m = Marshal.PtrToStructure<PROCESSOR_POWER_INFORMATION>(ptr + i * size).MaxMhz;
                    if (m > maxMhz) maxMhz = m;
                }
                return maxMhz;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch { return 0; }
    }

    private static double ReadCpuMhz()
    {
        var pdh = ReadCpuMhzPdh();
        if (double.IsFinite(pdh) && pdh > 0) return pdh;
        try
        {
            var count = Math.Max(1, Environment.ProcessorCount);
            var size = Marshal.SizeOf<PROCESSOR_POWER_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(size * count);
            try
            {
                // ProcessorInformation = 11
                if (CallNtPowerInformation(11, IntPtr.Zero, 0, ptr, (uint)(size * count)) != 0)
                    return double.NaN;
                var sum = 0UL;
                for (var i = 0; i < count; i++)
                    sum += Marshal.PtrToStructure<PROCESSOR_POWER_INFORMATION>(ptr + i * size).CurrentMhz;
                return sum > 0 ? (double)sum / count : double.NaN;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch { return double.NaN; }
    }

    /// <summary>回退：WMI 报告的当前主频（仅在 PDH 与 CallNtPowerInformation 均失败时调用）</summary>
    private static double ReadCpuMhzWmi()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2",
                "SELECT CurrentClockSpeed FROM Win32_Processor");
            using var results = searcher.Get();
            var max = 0.0;
            foreach (var o in results)
            {
                using (o)
                {
                    var v = o["CurrentClockSpeed"];
                    if (v is null) continue;
                    max = Math.Max(max, Convert.ToDouble(v));
                }
            }
            return max > 0 ? max : double.NaN;
        }
        catch { return double.NaN; }
    }

    // ---- 内存占用 ----

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    private static (double Percent, double UsedGb, double TotalGb) ReadMemoryUsage()
    {
        try
        {
            var mem = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref mem)) return (double.NaN, double.NaN, double.NaN);
            const double gib = 1024d * 1024d * 1024d;
            var total = mem.TotalPhys > 0 ? mem.TotalPhys / gib : double.NaN;
            var used = mem.TotalPhys >= mem.AvailPhys && mem.TotalPhys > 0
                ? (mem.TotalPhys - mem.AvailPhys) / gib : double.NaN;
            return (mem.MemoryLoad, used, total);
        }
        catch { return (double.NaN, double.NaN, double.NaN); }
    }

    // ---- 电池 ----

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatus;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    private static void ReadBattery(MonitorSnapshot s)
    {
        if (!GetSystemPowerStatus(out var p)) return;
        s.OnAc = p.ACLineStatus == 1;
        s.Charging = (p.BatteryFlag & 0x08) != 0; // 8 = 正在充电
        if (p.BatteryLifeTime > 0 && p.BatteryLifeTime != -1)
            s.BatteryMinutes = p.BatteryLifeTime / 60.0;
        // 255 = 未知（无电池 / 读取失败）
        if (p.BatteryLifePercent != 255)
            s.BatteryPercent = p.BatteryLifePercent;

        // 充电时用充电功率，放电时用放电功率；接电源且电池已满时两者都为 0（无功率可示）
        if (s.Charging) s.BatteryPower = _batteryRate.Charge;
        else if (!s.OnAc) s.BatteryPower = _batteryRate.Discharge;
    }

    // ---- 原生 Win32 电池功率读取（IOCTL_BATTERY_QUERY_STATUS，零 WMI；接电源满电时直接跳过） ----

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint IOCTL_BATTERY_QUERY_TAG = 0x00294040;
    private const uint IOCTL_BATTERY_QUERY_INFORMATION = 0x00294044;
    private const uint IOCTL_BATTERY_QUERY_STATUS = 0x0029404C;
    private const uint BATTERY_POWER_ON_LINE = 0x00000001;
    private const uint BATTERY_DISCHARGING = 0x00000002;
    private const uint BATTERY_CHARGING = 0x00000004;
    private const uint BATTERY_CAPACITY_RELATIVE = 0x40000000;
    private const int BATTERY_UNKNOWN_RATE = unchecked((int)0x80000000);
    private static readonly Guid GuidDevClassBattery = new("72631E54-78A4-11D0-BCF7-00AA00B7B32A");

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public UIntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_QUERY_INFORMATION
    {
        public uint BatteryTag;
        public uint InformationLevel;
        public int AtRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_INFORMATION
    {
        public uint Capabilities;
        public byte Technology;
        public byte Reserved0, Reserved1, Reserved2;
        public uint Chemistry;
        public uint DesignedCapacity;
        public uint FullChargedCapacity;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
        public uint CriticalBias;
        public uint CycleCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_WAIT_STATUS
    {
        public uint BatteryTag;
        public uint Timeout;
        public uint PowerState;
        public uint LowCapacity;
        public uint HighCapacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_STATUS
    {
        public uint PowerState;
        public uint Capacity;
        public uint Voltage;
        public int Rate;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr detailData, uint detailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(IntPtr device, uint ioControlCode, ref uint inBuffer, uint inBufferSize, out uint outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(IntPtr device, uint ioControlCode, ref BATTERY_QUERY_INFORMATION inBuffer, uint inBufferSize, out BATTERY_INFORMATION outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(IntPtr device, uint ioControlCode, ref BATTERY_WAIT_STATUS inBuffer, uint inBufferSize, out BATTERY_STATUS outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);

    private static readonly object BatteryIoctlGate = new();
    private static List<string>? _batteryDevicePaths;
    private static long _batteryPathsTick;
    private static long _batteryWmiFallbackTick;
    private static (double Discharge, double Charge) _batteryWmiCache = (double.NaN, double.NaN);

    private static List<string> EnumerateBatteryDevicePathsLocked()
    {
        var now = Environment.TickCount64;
        if (_batteryDevicePaths is not null && now - _batteryPathsTick < 60_000)
            return _batteryDevicePaths;
        _batteryPathsTick = now;
        var paths = new List<string>(2);
        var guid = GuidDevClassBattery;
        var hdev = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (hdev == IntPtr.Zero || hdev == new IntPtr(-1))
        {
            _batteryDevicePaths = paths;
            return paths;
        }
        try
        {
            for (uint i = 0; i < 8; i++)
            {
                var did = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(hdev, IntPtr.Zero, ref guid, i, ref did)) break;
                SetupDiGetDeviceInterfaceDetailW(hdev, ref did, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                if (required <= 8 || required > 4096) continue;
                var detailBuf = Marshal.AllocHGlobal((int)required);
                try
                {
                    // x64 SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize = 8 (4-byte cbSize + 2-byte char + 2-byte struct padding)
                    Marshal.WriteInt32(detailBuf, 0, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetailW(hdev, ref did, detailBuf, required, out _, IntPtr.Zero))
                    {
                        var path = Marshal.PtrToStringUni(detailBuf + 4);
                        if (!string.IsNullOrEmpty(path)) paths.Add(path);
                    }
                }
                finally { Marshal.FreeHGlobal(detailBuf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(hdev); }
        _batteryDevicePaths = paths;
        return paths;
    }

    private static bool TryReadBatteryRateIoctl(out double dischargeW, out double chargeW)
    {
        dischargeW = double.NaN;
        chargeW = double.NaN;
        lock (BatteryIoctlGate)
        {
            var paths = EnumerateBatteryDevicePathsLocked();
            if (paths.Count == 0) return false;
            double totalDischarge = 0, totalCharge = 0;
            var anyRead = false;
            foreach (var path in paths)
            {
                var handle = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1)) continue;
                try
                {
                    uint wait = 0;
                    if (!DeviceIoControl(handle, IOCTL_BATTERY_QUERY_TAG, ref wait, 4, out var tag, 4, out _, IntPtr.Zero) || tag == 0)
                        continue;

                    var infoQuery = new BATTERY_QUERY_INFORMATION { BatteryTag = tag, InformationLevel = 0 };
                    if (DeviceIoControl(handle, IOCTL_BATTERY_QUERY_INFORMATION,
                            ref infoQuery, (uint)Marshal.SizeOf<BATTERY_QUERY_INFORMATION>(),
                            out var info, (uint)Marshal.SizeOf<BATTERY_INFORMATION>(), out _, IntPtr.Zero)
                        && (info.Capabilities & BATTERY_CAPACITY_RELATIVE) != 0)
                        continue; // 相对单位非 mW，交回 WMI 兜底

                    var waitStatus = new BATTERY_WAIT_STATUS { BatteryTag = tag };
                    if (!DeviceIoControl(handle, IOCTL_BATTERY_QUERY_STATUS,
                            ref waitStatus, (uint)Marshal.SizeOf<BATTERY_WAIT_STATUS>(),
                            out var status, (uint)Marshal.SizeOf<BATTERY_STATUS>(), out _, IntPtr.Zero))
                        continue;

                    anyRead = true;
                    if (status.Rate == BATTERY_UNKNOWN_RATE) continue;
                    if ((status.PowerState & BATTERY_CHARGING) != 0 && status.Rate > 0)
                        totalCharge += status.Rate;
                    else if ((status.PowerState & BATTERY_DISCHARGING) != 0 && status.Rate < 0)
                        totalDischarge += -(double)status.Rate;
                    else if (status.Rate > 0)
                        totalCharge += status.Rate;
                    else if (status.Rate < 0)
                        totalDischarge += -(double)status.Rate;
                }
                finally { CloseHandle(handle); }
            }
            if (!anyRead) return false;
            dischargeW = totalDischarge > 0 ? totalDischarge / 1000.0 : double.NaN;
            chargeW = totalCharge > 0 ? totalCharge / 1000.0 : double.NaN;
            return true;
        }
    }

    /// <summary>读取电池放电/充电功率（W）：接电源且未充电时直接跳过；优先原生 IOCTL，回退 WMI。</summary>
    private static (double Discharge, double Charge) ReadBatteryRate()
    {
        if (GetSystemPowerStatus(out var st))
        {
            var onAc = st.ACLineStatus == 1;
            var charging = (st.BatteryFlag & 0x08) != 0;
            var noBattery = (st.BatteryFlag & 0x80) != 0 || st.BatteryLifePercent == 255;
            if (noBattery || (onAc && !charging))
                return (double.NaN, double.NaN);
        }

        if (TryReadBatteryRateIoctl(out var ioctlDischarge, out var ioctlCharge))
            return (ioctlDischarge, ioctlCharge);

        // WMI 兜底（限流 2 秒并确保释放 COM 对象）
        var now = Environment.TickCount64;
        if (now - _batteryWmiFallbackTick < 2000) return _batteryWmiCache;
        _batteryWmiFallbackTick = now;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI",
                "SELECT DischargeRate, ChargeRate FROM BatteryStatus");
            using var results = searcher.Get();
            double discharge = 0, charge = 0;
            foreach (var o in results)
            {
                using (o)
                {
                    if (o["DischargeRate"] is { } d) discharge += Convert.ToDouble(d);
                    if (o["ChargeRate"] is { } c) charge += Convert.ToDouble(c);
                }
            }
            _batteryWmiCache = (discharge > 0 ? discharge / 1000.0 : double.NaN,
                                charge > 0 ? charge / 1000.0 : double.NaN);
            return _batteryWmiCache;
        }
        catch { return (double.NaN, double.NaN); }
    }

    // ---- GPU 占用与多显卡拓扑识别（全面支持单卡 / 双卡 Optimus / 核显+独显混插） ----

    private readonly record struct HardwareGpu(
        string AdapterKey, uint VendorId, uint DeviceId, string Description,
        ulong DedicatedBytes, uint LuidLow, uint LuidHigh);

    private static string _gpuEngineStatus = "未采样";
    private static string _gpuMemoryIdentityStatus = "未采样";
    private static string _gpuVramStatus = "未采样";
    private static string _gpuDxgiCandidates = "未枚举";
    private static string _gpuAlignmentStatus = "未对齐";
    private static string _gpuNvmlFallbackStatus = "未尝试";
    private static readonly object DxgiGate = new();
    private static readonly ConcurrentDictionary<(uint High, uint Low, uint Phys), string> AdapterKeyCache = new();
    private static volatile List<HardwareGpu> _dxgiHardware = [];
    private static long _dxgiHardwareTick;
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);

    /// <summary>零正则 Span 解析 PDH/WMI 显卡实例名中的 LUID 键与引擎编号（复用字符串缓存，避免每秒数百次正则与分配）。</summary>
    internal static bool TryParseGpuAdapterKey(ReadOnlySpan<char> name, out string adapterKey, out int engineId)
    {
        adapterKey = "";
        engineId = -1;
        var idx = name.IndexOf("luid_0x", StringComparison.OrdinalIgnoreCase);
        if (idx < 0 || (idx > 0 && name[idx - 1] != '_')) return false;

        var rest = name[(idx + 7)..]; // after "luid_0x"
        var sep1 = rest.IndexOf('_');
        if (sep1 <= 0) return false;
        if (!uint.TryParse(rest[..sep1], System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var high))
            return false;

        rest = rest[(sep1 + 1)..];
        if (rest.Length < 3 || rest[0] != '0' || (rest[1] != 'x' && rest[1] != 'X')) return false;
        rest = rest[2..];
        var sep2 = rest.IndexOf('_');
        if (sep2 <= 0) return false;
        if (!uint.TryParse(rest[..sep2], System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var low))
            return false;

        rest = rest[(sep2 + 1)..];
        if (!rest.StartsWith("phys_", StringComparison.OrdinalIgnoreCase)) return false;
        rest = rest[5..];
        var sep3 = rest.IndexOf('_');
        var physSpan = sep3 >= 0 ? rest[..sep3] : rest;
        if (physSpan.IsEmpty || !uint.TryParse(physSpan, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var phys))
            return false;

        adapterKey = AdapterKeyCache.GetOrAdd((high, low, phys),
            static k => FormattableString.Invariant($"luid_0x{k.High:x8}_0x{k.Low:x8}_phys_{k.Phys}"));

        if (sep3 >= 0)
        {
            var tail = rest[sep3..];
            var engIdx = tail.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase);
            if (engIdx >= 0)
            {
                var engRest = tail[(engIdx + 5)..];
                var engSep = engRest.IndexOf('_');
                var engSpan = engSep >= 0 ? engRest[..engSep] : engRest;
                if (int.TryParse(engSpan, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsedEng))
                    engineId = parsedEng;
            }
        }
        return true;
    }

    private static string? GpuAdapterKey(string name) =>
        TryParseGpuAdapterKey(name.AsSpan(), out var key, out _) ? key : null;

    private static List<HardwareGpu> GetDxgiHardwareAdapters(bool forceRefresh = false)
    {
        var now = Environment.TickCount64;
        var cached = _dxgiHardware;
        if (!forceRefresh && cached.Count > 0 && now - Volatile.Read(ref _dxgiHardwareTick) < 15_000)
            return cached;

        lock (DxgiGate)
        {
            cached = _dxgiHardware;
            if (!forceRefresh && cached.Count > 0 && now - _dxgiHardwareTick < 15_000)
                return cached;

            var candidates = new List<string>();
            var list = new List<HardwareGpu>();
            IntPtr factory = IntPtr.Zero;
            try
            {
                var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                var result = CreateDXGIFactory1(ref iid, out factory);
                if (result < 0)
                {
                    _gpuAlignmentStatus = $"创建 DXGI 工厂失败 0x{result:X8}";
                    return _dxgiHardware;
                }
                var enumerate = Marshal.GetDelegateForFunctionPointer<EnumAdaptersDelegate>(
                    Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), 12 * IntPtr.Size));
                for (uint i = 0; ; i++)
                {
                    result = enumerate(factory, i, out var adapter);
                    if (result == DxgiErrorNotFound) break;
                    if (result < 0) break;
                    try
                    {
                        var getDesc = Marshal.GetDelegateForFunctionPointer<GetAdapterDescDelegate>(
                            Marshal.ReadIntPtr(Marshal.ReadIntPtr(adapter), 8 * IntPtr.Size));
                        if (getDesc(adapter, out var desc) < 0) continue;
                        var key = AdapterKeyCache.GetOrAdd((desc.LuidHigh, desc.LuidLow, 0u),
                            static k => FormattableString.Invariant($"luid_0x{k.High:x8}_0x{k.Low:x8}_phys_0"));
                        var dedMb = desc.DedicatedVideoMemory.ToUInt64() / (1024UL * 1024UL);
                        candidates.Add(FormattableString.Invariant($"{desc.Description} vendor=0x{desc.VendorId:x4} vram={dedMb}MB {key}"));
                        // 仅保留三大硬件显卡（跳过 0x1414 Microsoft Basic Render Driver）
                        if (desc.VendorId is 0x8086 or 0x1002 or 0x10de)
                        {
                            if (!list.Any(g => string.Equals(g.AdapterKey, key, StringComparison.OrdinalIgnoreCase)))
                                list.Add(new(key, desc.VendorId, desc.DeviceId, desc.Description ?? "",
                                    desc.DedicatedVideoMemory.ToUInt64(), desc.LuidLow, desc.LuidHigh));
                        }
                    }
                    finally { Marshal.Release(adapter); }
                }
                if (list.Count > 0)
                {
                    _dxgiHardware = list;
                    Volatile.Write(ref _dxgiHardwareTick, now);
                }
            }
            catch (Exception ex) { _gpuAlignmentStatus = $"DXGI 异常 0x{ex.HResult:X8}: {ex.Message}"; }
            finally
            {
                _gpuDxgiCandidates = candidates.Count == 0 ? "无" : string.Join("；", candidates);
                if (factory != IntPtr.Zero) Marshal.Release(factory);
            }
            return _dxgiHardware;
        }
    }

    private static bool TryReadGpuEnginePdh(
        Dictionary<(string Adapter, int Engine), double> engines,
        HashSet<string> adapters)
    {
        lock (GpuPdhGate)
        {
            EnsureGpuPdhLocked();
            if (_gpuPdhQuery == IntPtr.Zero || _gpuEngineCounter == IntPtr.Zero) return false;
            try
            {
                if (PdhCollectQueryData(_gpuPdhQuery) != 0) return false;
                Volatile.Write(ref _gpuPdhLastCollectTick, Environment.TickCount64);
                if (!_gpuPdhBuf.TryRead(_gpuEngineCounter, PdhFmtDouble | PdhFmtNoCap100, out var count, out var buf))
                    return false;
                var stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
                var validCount = 0;
                for (uint i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + (int)i * stride);
                    if (item.Value.CStatus > 1 || item.Name == IntPtr.Zero) continue;
                    var usage = item.Value.DoubleValue;
                    if (!double.IsFinite(usage) || usage < 0) continue;
                    var name = Marshal.PtrToStringUni(item.Name);
                    if (string.IsNullOrEmpty(name) || !TryParseGpuAdapterKey(name.AsSpan(), out var adapter, out var engId))
                        continue;
                    adapters.Add(adapter);
                    if (engId < 0) continue;
                    validCount++;
                    var key = (adapter, engId);
                    engines.TryGetValue(key, out var sum);
                    engines[key] = sum + usage;
                }
                _gpuEngineStatus = $"PDH 成功，适配器={adapters.Count}，引擎={engines.Count}（样本={validCount}）";
                return adapters.Count > 0 || count > 0;
            }
            catch (Exception ex)
            {
                _gpuEngineStatus = $"PDH 错误 0x{ex.HResult:X8}: {ex.Message}";
                return false;
            }
        }
    }

    private static bool TryReadGpuVramPdh(string adapterKey, bool includeShared, out double bytes)
    {
        bytes = double.NaN;
        lock (GpuPdhGate)
        {
            EnsureGpuPdhLocked();
            if (_gpuPdhQuery == IntPtr.Zero || _gpuDedMemCounter == IntPtr.Zero) return false;
            try
            {
                // 若本轮 ReadGpuUsage 刚执行过 PdhCollectQueryData（<250ms），直接复用结果无需重复采集
                if (Environment.TickCount64 - Volatile.Read(ref _gpuPdhLastCollectTick) >= 250)
                {
                    if (PdhCollectQueryData(_gpuPdhQuery) != 0) return false;
                    Volatile.Write(ref _gpuPdhLastCollectTick, Environment.TickCount64);
                }

                var stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
                var ded = double.NaN;
                if (_gpuPdhBuf.TryRead(_gpuDedMemCounter, PdhFmtDouble | PdhFmtNoCap100, out var dedCount, out var dedBuf))
                {
                    for (uint i = 0; i < dedCount; i++)
                    {
                        var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(dedBuf + (int)i * stride);
                        if (item.Value.CStatus > 1 || item.Name == IntPtr.Zero) continue;
                        var name = Marshal.PtrToStringUni(item.Name);
                        if (string.IsNullOrEmpty(name) || !TryParseGpuAdapterKey(name.AsSpan(), out var key, out _)) continue;
                        if (!string.Equals(key, adapterKey, StringComparison.OrdinalIgnoreCase)) continue;
                        if (double.IsFinite(item.Value.DoubleValue) && item.Value.DoubleValue >= 0)
                        {
                            ded = item.Value.DoubleValue;
                            break;
                        }
                    }
                }
                if (!double.IsFinite(ded)) return false;

                var total = ded;
                if (includeShared && _gpuSharedMemCounter != IntPtr.Zero
                    && _gpuPdhBuf.TryRead(_gpuSharedMemCounter, PdhFmtDouble | PdhFmtNoCap100, out var shCount, out var shBuf))
                {
                    for (uint i = 0; i < shCount; i++)
                    {
                        var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(shBuf + (int)i * stride);
                        if (item.Value.CStatus > 1 || item.Name == IntPtr.Zero) continue;
                        var name = Marshal.PtrToStringUni(item.Name);
                        if (string.IsNullOrEmpty(name) || !TryParseGpuAdapterKey(name.AsSpan(), out var key, out _)) continue;
                        if (!string.Equals(key, adapterKey, StringComparison.OrdinalIgnoreCase)) continue;
                        if (double.IsFinite(item.Value.DoubleValue) && item.Value.DoubleValue >= 0)
                        {
                            total += item.Value.DoubleValue;
                            break;
                        }
                    }
                }
                bytes = total;
                _gpuVramStatus = $"PDH 匹配 {adapterKey}，口径={(includeShared ? "Dedicated+Shared（核显/Auto-UMA）" : "Dedicated")}，bytes={bytes:0}";
                return true;
            }
            catch (Exception ex)
            {
                _gpuVramStatus = $"PDH 错误 0x{ex.HResult:X8}: {ex.Message}";
                return false;
            }
        }
    }

    private static void SetSelectedHardwareGpu(HardwareGpu gpu, string reason)
    {
        _gpuAdapterKey = gpu.AdapterKey;
        _gpuVendorId = gpu.VendorId;
        _gpuDedicatedBytes = gpu.DedicatedBytes;
        _gpuLuidLow = gpu.LuidLow;
        _gpuLuidHigh = gpu.LuidHigh;
        _gpuSensorsAligned = true;
        _gpuAlignmentStatus = $"{reason} → {gpu.Description} (vendor=0x{gpu.VendorId:x4}, {gpu.AdapterKey})";
    }

    /// <summary>
    /// 识别当前最活跃显卡并读取 GPU 占用率：
    /// 1. 优先原生 PDH GPUEngine（零 WMI / 零正则）并融合 NVML / ADL 驱动利用率，多卡切换准确且无滞后；
    /// 2. PDH 不可用时自动回退 WMI（完整释放 COM 对象）与厂商驱动直读。
    /// </summary>
    private static double ReadGpuUsage()
    {
        var hardware = GetDxgiHardwareAdapters();
        var hwMap = new Dictionary<string, HardwareGpu>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in hardware) hwMap[g.AdapterKey] = g;

        var engines = new Dictionary<(string Adapter, int Engine), double>();
        var adapters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!TryReadGpuEnginePdh(engines, adapters))
        {
            engines.Clear();
            adapters.Clear();
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\CIMV2",
                    "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine");
                using var results = searcher.Get();
                foreach (var o in results)
                {
                    using (o)
                    {
                        var name = o["Name"] as string ?? "";
                        if (!TryParseGpuAdapterKey(name.AsSpan(), out var adapter, out var engId)) continue;
                        adapters.Add(adapter);
                        if (engId < 0 || o["UtilizationPercentage"] is not { } v) continue;
                        var usage = Convert.ToDouble(v);
                        if (!double.IsFinite(usage) || usage < 0) continue;
                        var key = (adapter, engId);
                        engines.TryGetValue(key, out var sum);
                        engines[key] = sum + usage;
                    }
                }
                _gpuEngineStatus = $"WMI 回退成功，适配器={adapters.Count}，引擎={engines.Count}";
            }
            catch (Exception ex)
            {
                engines.Clear();
                _gpuEngineStatus = $"错误 0x{ex.HResult:X8}: {ex.Message}";
            }
        }

        // 计算每块硬件卡在性能计数器中的最高引擎占用率（排除软件渲染器）
        var usageByAdapter = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in engines)
        {
            if (hwMap.Count > 0 && !hwMap.ContainsKey(entry.Key.Adapter)) continue;
            var clamped = Math.Clamp(entry.Value, 0, 100);
            if (!usageByAdapter.TryGetValue(entry.Key.Adapter, out var cur) || clamped > cur)
                usageByAdapter[entry.Key.Adapter] = clamped;
        }

        // 融合厂商原生驱动利用率：
        // - 单卡、PDH 无引擎数据、或该卡在 PDH 中已有活动时才查询 NVML/ADL，
        //   避免 Optimus 双卡笔记本桌面空闲时每秒调用 NVML 唤醒休眠（D3cold）的独显，既省电又防 100ms+ 唤醒卡顿。
        if (hardware.Count > 0)
        {
            var amdCount = 0;
            foreach (var g in hardware) if (g.VendorId == 0x1002) amdCount++;
            var pdhEmpty = engines.Count == 0;
            foreach (var g in hardware)
            {
                usageByAdapter.TryGetValue(g.AdapterKey, out var pdhU);
                var shouldProbeDriver = pdhEmpty || hardware.Count == 1 || pdhU > 0.5;
                if (!shouldProbeDriver) continue;

                var driverUsage = double.NaN;
                if (g.VendorId == 0x10de)
                {
                    var dev = SelectNvmlDeviceForKey(g.AdapterKey, g.LuidHigh, g.LuidLow);
                    if (dev != IntPtr.Zero) driverUsage = ReadNvmlUtilization(dev);
                }
                else if (g.VendorId == 0x1002 && amdCount == 1)
                {
                    driverUsage = ReadAdlSnapshot().Usage;
                }
                if (double.IsFinite(driverUsage) && driverUsage >= 0)
                {
                    if (!usageByAdapter.TryGetValue(g.AdapterKey, out var cur) || driverUsage > cur)
                        usageByAdapter[g.AdapterKey] = Math.Clamp(driverUsage, 0, 100);
                }
            }
        }

        // 选卡策略：
        // 1) 有明确活动负载（>1%）的卡里选最忙的（若同分优先独显/显存更大的卡）
        HardwareGpu? picked = null;
        var pickedUsage = double.NaN;
        if (hardware.Count > 0)
        {
            foreach (var g in hardware)
            {
                if (!usageByAdapter.TryGetValue(g.AdapterKey, out var u) || u <= 1.0) continue;
                if (picked is null || u > pickedUsage + 0.5
                    || (Math.Abs(u - pickedUsage) <= 0.5 && g.DedicatedBytes > picked.Value.DedicatedBytes))
                {
                    picked = g;
                    pickedUsage = u;
                }
            }
        }

        // 2) 桌面完全空闲时：单卡直接选该卡；双卡优先保留上次选中的有效硬件卡，其次选最大显存/独显
        if (picked is null && hardware.Count > 0)
        {
            if (_gpuAdapterKey is not null && hwMap.TryGetValue(_gpuAdapterKey, out var prev))
                picked = prev;
            else if (hardware.Count == 1)
                picked = hardware[0];
            else
                picked = hardware.OrderByDescending(g => g.DedicatedBytes).First();

            if (usageByAdapter.TryGetValue(picked.Value.AdapterKey, out var idleU))
                pickedUsage = idleU;
        }

        if (picked is { } chosen)
        {
            SetSelectedHardwareGpu(chosen, hardware.Count > 1 ? $"多卡({hardware.Count})自动对齐" : "单卡精准对齐");
            if (double.IsNaN(pickedUsage))
            {
                if (chosen.VendorId == 0x10de)
                {
                    var dev = SelectNvmlDeviceForKey(chosen.AdapterKey, chosen.LuidHigh, chosen.LuidLow);
                    if (dev != IntPtr.Zero) pickedUsage = ReadNvmlUtilization(dev);
                }
                else if (chosen.VendorId == 0x1002)
                {
                    pickedUsage = ReadAdlSnapshot().Usage;
                }
            }
            _gpuMemoryIdentityStatus = $"DXGI 硬件卡={hardware.Count}，已选={chosen.AdapterKey}";
            return double.IsFinite(pickedUsage) ? Math.Clamp(pickedUsage, 0, 100) : double.NaN;
        }

        // 极端情况：DXGI 枚举异常时回退旧键
        _gpuSensorsAligned = false;
        _gpuVendorId = 0;
        var busiest = double.NaN;
        foreach (var entry in engines)
        {
            if (!double.IsNaN(busiest) && entry.Value <= busiest) continue;
            busiest = entry.Value;
            _gpuAdapterKey = entry.Key.Adapter;
        }
        return double.IsFinite(busiest) ? Math.Clamp(busiest, 0, 100) : double.NaN;
    }

    /// <summary>所选适配器显存用量（GB）；优先走原生 PDH（零 WMI），Intel 核显及 AMD Auto-UMA 统计专用+共享，独显仅专用，异常时 NVIDIA 回退 NVML。</summary>
    private static double ReadGpuVram()
    {
        var key = _gpuAdapterKey;
        if (key is null)
        {
            _gpuVramStatus = "未查询：无选中适配器";
            return double.NaN;
        }
        var isIntelIntegrated = _gpuVendorId == 0x8086 && (IntelGpuTemp.IsIntegratedAdapter(key) || _gpuDedicatedBytes <= 512UL * 1024 * 1024);
        var isAmdAutoUma = _gpuVendorId == 0x1002 && _gpuDedicatedBytes <= 512UL * 1024 * 1024;
        var includeShared = isIntelIntegrated || isAmdAutoUma;

        if (TryReadGpuVramPdh(key, includeShared, out var pdhBytes))
            return pdhBytes / 1024d / 1024d / 1024d;

        // NVIDIA 在 PDH 缺失时直接走 NVML（零 WMI，极快）
        if (_gpuVendorId == 0x10de)
        {
            var dev = SelectNvmlDevice();
            if (dev != IntPtr.Zero)
            {
                var nvVram = ReadNvmlMemoryUsedGb(dev);
                if (double.IsFinite(nvVram))
                {
                    _gpuVramStatus = $"NVML 直读={nvVram:0.##} GiB";
                    return nvVram;
                }
            }
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2",
                "SELECT Name, DedicatedUsage, SharedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory");
            using var results = searcher.Get();
            var matched = false;
            foreach (var o in results)
            {
                using (o)
                {
                    if (!string.Equals(GpuAdapterKey(o["Name"] as string ?? ""), key, StringComparison.OrdinalIgnoreCase)) continue;
                    matched = true;
                    if (o["DedicatedUsage"] is not { } d) continue;
                    var bytes = Convert.ToDouble(d);
                    var shared = includeShared && o["SharedUsage"] is { } s ? Convert.ToDouble(s) : double.NaN;
                    var valid = double.IsFinite(bytes) && bytes >= 0;
                    if (includeShared && double.IsFinite(shared) && shared >= 0)
                        bytes += shared;
                    _gpuVramStatus = $"WMI 匹配 {key}，口径={(includeShared ? "Dedicated+Shared（核显/Auto-UMA）" : "Dedicated")}，有效={valid}，bytes={bytes:0}";
                    return valid ? bytes / 1024d / 1024d / 1024d : double.NaN;
                }
            }
            _gpuVramStatus = matched ? $"匹配 {key}，缺少 DedicatedUsage" : $"无匹配实例：{key}";
        }
        catch (Exception ex)
        {
            _gpuVramStatus = $"错误 0x{ex.HResult:X8}: {ex.Message}";
        }
        return double.NaN;
    }

    // ---- NVIDIA GPU（NVML 动态加载：同时兼容 DCH System32 与标准驱动 Program Files\NVIDIA Corporation\NVSMI） ----

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlInitDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetCountDelegate(out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetHandleDelegate(uint index, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetLuidDelegate(IntPtr device, [Out, MarshalAs(UnmanagedType.LPArray, SizeConst = 8)] byte[] luid, out uint deviceNodeMask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetPowerUsageDelegate(IntPtr device, out uint milliwatts);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetClockInfoDelegate(IntPtr device, int clockType, out uint mhz);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetTempDelegate(IntPtr device, int sensorType, out uint celsius);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetUtilDelegate(IntPtr device, out NvmlUtilization utilization);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetMemDelegate(IntPtr device, out NvmlMemory memory);

    private static readonly object NvmlGate = new();
    private static bool _nvmlTried;
    private static IntPtr _nvmlModule;
    private static string _nvmlPath = "未加载";
    private static readonly List<IntPtr> _nvmlDevices = [];
    private static readonly Dictionary<string, IntPtr> _nvmlKeyCache = new(StringComparer.OrdinalIgnoreCase);
    private static NvmlDeviceGetLuidDelegate? _nvmlGetLuid;
    private static NvmlDeviceGetPowerUsageDelegate? _nvmlGetPower;
    private static NvmlDeviceGetClockInfoDelegate? _nvmlGetClock;
    private static NvmlDeviceGetTempDelegate? _nvmlGetTemp;
    private static NvmlDeviceGetUtilDelegate? _nvmlGetUtil;
    private static NvmlDeviceGetMemDelegate? _nvmlGetMem;

    private static T? TryGetExport<T>(IntPtr module, string name) where T : Delegate
    {
        if (module == IntPtr.Zero) return null;
        return NativeLibrary.TryGetExport(module, name, out var addr) && addr != IntPtr.Zero
            ? Marshal.GetDelegateForFunctionPointer<T>(addr)
            : null;
    }

    private static void EnsureNvml()
    {
        lock (NvmlGate)
        {
            if (_nvmlTried) return;
            _nvmlTried = true;
            try
            {
                string[] candidates =
                [
                    Path.Combine(Environment.SystemDirectory, "nvml.dll"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll"),
                    "nvml.dll"
                ];
                foreach (var path in candidates)
                {
                    if (NativeLibrary.TryLoad(path, out _nvmlModule))
                    {
                        _nvmlPath = path;
                        break;
                    }
                }
                if (_nvmlModule == IntPtr.Zero) return;

                var init = TryGetExport<NvmlInitDelegate>(_nvmlModule, "nvmlInit_v2");
                var getCount = TryGetExport<NvmlDeviceGetCountDelegate>(_nvmlModule, "nvmlDeviceGetCount_v2");
                var getHandle = TryGetExport<NvmlDeviceGetHandleDelegate>(_nvmlModule, "nvmlDeviceGetHandleByIndex_v2");
                _nvmlGetLuid = TryGetExport<NvmlDeviceGetLuidDelegate>(_nvmlModule, "nvmlDeviceGetLuid");
                _nvmlGetPower = TryGetExport<NvmlDeviceGetPowerUsageDelegate>(_nvmlModule, "nvmlDeviceGetPowerUsage");
                _nvmlGetClock = TryGetExport<NvmlDeviceGetClockInfoDelegate>(_nvmlModule, "nvmlDeviceGetClockInfo");
                _nvmlGetTemp = TryGetExport<NvmlDeviceGetTempDelegate>(_nvmlModule, "nvmlDeviceGetTemperature");
                _nvmlGetUtil = TryGetExport<NvmlDeviceGetUtilDelegate>(_nvmlModule, "nvmlDeviceGetUtilizationRates");
                _nvmlGetMem = TryGetExport<NvmlDeviceGetMemDelegate>(_nvmlModule, "nvmlDeviceGetMemoryInfo");

                if (init is null || getCount is null || getHandle is null) return;
                if (init() != 0) return;
                if (getCount(out var count) != 0) return;
                for (uint i = 0; i < count; i++)
                {
                    if (getHandle(i, out var device) != 0) continue;
                    _nvmlDevices.Add(device);
                }
            }
            catch { }
        }
    }

    private static IntPtr SelectNvmlDevice()
    {
        if (_gpuVendorId != 0 && _gpuVendorId != 0x10de) return IntPtr.Zero;
        return SelectNvmlDeviceForKey(_gpuAdapterKey, _gpuLuidHigh, _gpuLuidLow);
    }

    private static IntPtr SelectNvmlDeviceForKey(string? key, uint high, uint low)
    {
        EnsureNvml();
        if (key is null) return IntPtr.Zero;
        lock (NvmlGate)
        {
            if (_nvmlDevices.Count == 0) return IntPtr.Zero;
            if (_nvmlKeyCache.TryGetValue(key, out var cached)) return cached;

            uint phys = 0;
            var parts = key.Split('_');
            if (parts.Length == 5
                && uint.TryParse(parts[1].AsSpan(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var parsedHigh)
                && uint.TryParse(parts[2].AsSpan(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var parsedLow)
                && uint.TryParse(parts[4], out var parsedPhys))
            {
                high = parsedHigh;
                low = parsedLow;
                phys = parsedPhys;
            }
            IntPtr matched = IntPtr.Zero;
            try
            {
                if (_nvmlGetLuid is not null)
                {
                    var luid = new byte[8];
                    foreach (var device in _nvmlDevices)
                    {
                        if (_nvmlGetLuid(device, luid, out var nodeMask) != 0) continue;
                        if (BitConverter.ToUInt32(luid, 0) != low || BitConverter.ToUInt32(luid, 4) != high) continue;
                        if (nodeMask != 0 && (phys >= 32 || (nodeMask & (1u << (int)phys)) == 0)) continue;
                        matched = device;
                        break;
                    }
                }
                if (matched == IntPtr.Zero && _nvmlDevices.Count == 1 && phys == 0 && IsUniqueNvidiaAdapter(high, low))
                    matched = _nvmlDevices[0];
            }
            catch { }
            _nvmlKeyCache[key] = matched;
            return matched;
        }
    }

    private static double ReadNvmlUtilization(IntPtr device)
    {
        if (_nvmlGetUtil is null || device == IntPtr.Zero) return double.NaN;
        try
        {
            return _nvmlGetUtil(device, out var util) == 0 && util.Gpu <= 100 ? util.Gpu : double.NaN;
        }
        catch { return double.NaN; }
    }

    private static double ReadNvmlMemoryUsedGb(IntPtr device)
    {
        if (_nvmlGetMem is null || device == IntPtr.Zero) return double.NaN;
        try
        {
            return _nvmlGetMem(device, out var mem) == 0 && mem.Total > 0
                ? mem.Used / 1024d / 1024d / 1024d
                : double.NaN;
        }
        catch { return double.NaN; }
    }

    private static bool IsUniqueNvidiaAdapter(uint high, uint low)
    {
        var hardware = GetDxgiHardwareAdapters();
        var nvidia = hardware.Where(g => g.VendorId == 0x10de).ToList();
        var matched = nvidia.Count == 1 && nvidia[0].LuidHigh == high && nvidia[0].LuidLow == low;
        _gpuNvmlFallbackStatus = matched
            ? "完整拓扑中唯一 NVIDIA 且 LUID 匹配"
            : $"拒绝：NVIDIA 数={nvidia.Count}，LUID 匹配={matched}";
        return matched;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdaptersDelegate(IntPtr factory, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAdapterDescDelegate(IntPtr adapter, out GpuAdapterDesc desc);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct GpuAdapterDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow, LuidHigh;
    }

    private static bool UseApuGpuPower(MonitorPowerMeters? meters)
    {
        var hardware = _dxgiHardware;
        if (meters == null || !_gpuSensorsAligned || _gpuVendorId != 0x1002) return false;
        var selected = hardware.Find(gpu => gpu.AdapterKey == _gpuAdapterKey);
        return meters.MatchesApuGpu(hardware.Count, selected.VendorId, selected.Description);
    }

    private static double ReadGpuPower(MonitorPowerMeters? meters)
    {
        if (UseApuGpuPower(meters)) return meters!.GpuWatts;

        // 放宽上限至 800 W 以兼容 RTX 4090 / 5090 瞬时峰值，仍过滤驱动异常大数
        var watts = ReadGpuPowerRaw();
        if (!double.IsFinite(watts) || watts is < 0 or > 800) return double.NaN;
        // Intel 核显空闲时可能真的接近 0 W（四舍五入到 0.0），保留 0 而不是当成读取失败
        var intelIntegrated = _gpuVendorId == 0x8086 && IntelGpuTemp.IsIntegratedAdapter(_gpuAdapterKey);
        if (watts > 0 || intelIntegrated) return watts;
        return double.NaN;
    }

    private static double ReadGpuPowerRaw()
    {
        if (_gpuVendorId == 0x10de)
        {
            var device = SelectNvmlDevice();
            if (device != IntPtr.Zero && _nvmlGetPower is not null)
            {
                try
                {
                    if (_nvmlGetPower(device, out var milliwatts) == 0 && milliwatts is > 0 and < 800_000)
                        return milliwatts / 1000.0;
                }
                catch { }
            }
            return double.NaN;
        }
        if (_gpuVendorId == 0x8086)
            return IntelGpuTemp.ReadPower(_gpuAdapterKey);
        if (_gpuVendorId == 0x1002)
            return ReadAdlPower();

        var fallbackNv = SelectNvmlDevice();
        if (fallbackNv != IntPtr.Zero && _nvmlGetPower is not null)
        {
            try
            {
                if (_nvmlGetPower(fallbackNv, out var mw) == 0 && mw is > 0 and < 800_000)
                    return mw / 1000.0;
            }
            catch { }
        }
        return double.NaN;
    }

    private static double ReadGpuClock()
    {
        if (_gpuVendorId == 0x10de)
        {
            var device = SelectNvmlDevice();
            if (device != IntPtr.Zero && _nvmlGetClock is not null)
            {
                try
                {
                    if (_nvmlGetClock(device, 0, out var mhz) == 0 && mhz > 0)
                        return mhz;
                }
                catch { }
            }
            return ReadKmtClock();
        }
        if (_gpuVendorId == 0x8086)
        {
            var igcl = IntelGpuTemp.ReadClock(_gpuAdapterKey);
            return !double.IsNaN(igcl) ? igcl : ReadKmtClock();
        }
        if (_gpuVendorId == 0x1002)
        {
            var adl = ReadAdlClock();
            return !double.IsNaN(adl) ? adl : ReadKmtClock();
        }
        return ReadKmtClock();
    }

    /// <summary>
    /// GPU 温度（℃）：按所选显卡厂商路由 NVML / ADL / IGCL，并统一支持 WDDM(KMT) 按 LUID 回退。
    /// Intel 核显驱动无温度时进一步回退 MSI WMI 或 HWiNFO CPU GT。
    /// </summary>
    private static double ReadGpuTemp()
    {
        var adapterKey = _gpuAdapterKey;
        var hardware = _dxgiHardware;
        HardwareGpu? selected = null;
        if (adapterKey is not null)
        {
            foreach (var g in hardware)
            {
                if (string.Equals(g.AdapterKey, adapterKey, StringComparison.OrdinalIgnoreCase))
                {
                    selected = g;
                    break;
                }
            }
        }

        if (_gpuVendorId == 0x10de)
        {
            var device = SelectNvmlDevice();
            if (device != IntPtr.Zero && _nvmlGetTemp is not null)
            {
                try
                {
                    if (_nvmlGetTemp(device, 0, out var celsius) == 0 && celsius is > 0 and < 150)
                        return celsius;
                }
                catch { }
            }
            if (selected is { } nvAdapter)
            {
                var kmtTemp = ReadKmtTemp(nvAdapter);
                if (double.IsFinite(kmtTemp)) return kmtTemp;
            }
            return double.NaN;
        }
        if (_gpuVendorId == 0x8086)
        {
            var temperature = IntelGpuTemp.Read(adapterKey);
            if (!double.IsNaN(temperature)) return temperature;
            if (selected is { } intelAdapter)
            {
                var kmtTemp = ReadKmtTemp(intelAdapter);
                if (double.IsFinite(kmtTemp)) return kmtTemp;
            }
            if (!IntelGpuTemp.IsIntegratedAdapter(adapterKey)) return double.NaN;
            // 恢复旧版 MSI 固件参考温度；此热区未经确认为独立 GT 核心温度。
            if (_helperGpuTemp is > 0 and < 130) return _helperGpuTemp;
            var vendor = MsiWmiProbe.ReadGpuTemperature();
            return vendor is > 0 and < 130 ? vendor : HwInfoGtTemperature.Read();
        }
        if (_gpuVendorId == 0x1002)
        {
            if (selected is not { VendorId: 0x1002 } adapter) return double.NaN;

            // ADL 遥测使用首个可读索引，只有单块 AMD 卡时才能确定归属。
            if (hardware.Count(gpu => gpu.VendorId == 0x1002) == 1)
            {
                var temperature = ReadAdlSnapshot().TempC;
                if (!double.IsNaN(temperature)) return temperature;
            }
            return ReadKmtTemp(adapter);
        }

        return double.NaN;
    }

    // ---- AMD GPU 遥测（ADL2 动态加载：PMLog OD8 优先 → OverdriveN → 旧版 OD5/OD6） ----

    private readonly record struct AdlTelemetry(double ClockMhz, double TempC, double PowerW, double Usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct AdlOdnPerformanceStatus
    {
        public int CoreClock;
        public int MemoryClock;
        public int DcefClock;
        public int GfxClock;
        public int UvdClock;
        public int VceClock;
        public int GpuActivityPercent;
        public int CurrentCorePerfLevel;
        public int CurrentMemPerfLevel;
        public int CurrentGfxPerfLevel;
        public int CurrentDcefPerfLevel;
        public int CurrentBusSpeed;
        public int CurrentBusLanes;
        public int MaxBusLanes;
        public int Vddc;
        public int Vddci;
        public int VddGfx;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr AdlAlloc(int size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Adl2MainCreateDelegate(AdlAlloc alloc, int enumConnected, out IntPtr context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AdlMainCreateDelegate(AdlAlloc alloc, int enumConnected);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Adl2NumAdaptersDelegate(IntPtr context, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Adl2AdapterInfoDelegate(IntPtr context, IntPtr info, int size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Adl2PmLogGetDelegate(IntPtr context, int adapterIndex, IntPtr dataOutput);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Adl2OdnPerfGetDelegate(IntPtr context, int adapterIndex, ref AdlOdnPerformanceStatus status);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Adl2OdnTempGetDelegate(IntPtr context, int adapterIndex, int tempType, out int temperature);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AdlOd5ActivityDelegate(int adapterIndex, IntPtr activity);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AdlOd5TempDelegate(int adapterIndex, int thermalControllerIndex, IntPtr temperature);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AdlOd6PowerDelegate(int adapterIndex, int powerType, out int power);

    private static readonly object AdlGate = new();
    private static bool _adlTried;
    private static bool _adlReady;
    private static int _adlCreateResult = int.MinValue;
    private static IntPtr _adlModule;
    private static IntPtr _adlContext;
    private static int _adlAdapter = -1;
    private static readonly List<int> _adlAdapters = [];
    private static int _adlActivitySize = 44;
    private static string _adlMode = "未初始化";
    private static AdlAlloc? _adlAlloc;
    private static Adl2PmLogGetDelegate? _adl2PmLogGet;
    private static Adl2OdnPerfGetDelegate? _adl2OdnPerfGet;
    private static Adl2OdnTempGetDelegate? _adl2OdnTempGet;
    private static AdlOd5ActivityDelegate? _adlOd5Activity;
    private static AdlOd5TempDelegate? _adlOd5Temp;
    private static AdlOd6PowerDelegate? _adlOd6Power;
    private static AdlTelemetry _adlCache = new(double.NaN, double.NaN, double.NaN, double.NaN);
    private static long _adlCacheTick;
    private static readonly System.Text.StringBuilder _adlProbeLog = new();

    // ---- GPU 频率兜底：WDDM 节点性能数据（D3DKMTOpenAdapterFromLuid，按选中显卡精准打开） ----

    private static readonly object KmtGate = new();
    private static int _kmtTries;
    private static uint _kmtAdapter;
    private static uint _kmtNode;
    private static uint _kmtLuidLow, _kmtLuidHigh;
    private static string _kmtDiag = "";

    private static void EnsureKmtLocked()
    {
        var wantLow = _gpuLuidLow;
        var wantHigh = _gpuLuidHigh;
        if (wantLow == 0 && wantHigh == 0) return;

        // 切换了目标显卡时释放旧句柄并重新按 LUID 打开
        if (_kmtAdapter != 0 && (_kmtLuidLow != wantLow || _kmtLuidHigh != wantHigh))
        {
            try
            {
                var close = new KMT_CLOSE_ADAPTER { hAdapter = _kmtAdapter };
                D3DKMTCloseAdapter(ref close);
            }
            catch { }
            _kmtAdapter = 0;
            _kmtTries = 0;
        }
        if (_kmtAdapter != 0 || _kmtTries >= 3) return;
        _kmtTries++;
        try
        {
            var open = new KMT_OPEN_FROM_LUID { LuidLow = wantLow, LuidHigh = wantHigh };
            var st = D3DKMTOpenAdapterFromLuid(ref open);
            if (st != 0 || open.hAdapter == 0)
            {
                _kmtDiag = $"OpenFromLuid(0x{wantHigh:x8}_{wantLow:x8})=0x{st:X8}";
                return;
            }

            ulong bestMax = 0;
            uint bestNode = 0;
            var foundNode = false;
            for (uint node = 0; node < 16; node++)
            {
                var (ret, perf) = QueryNodePerf(open.hAdapter, node);
                if (ret != 0) continue;
                if (!foundNode || perf.MaxFrequency > bestMax)
                {
                    foundNode = true;
                    bestMax = perf.MaxFrequency;
                    bestNode = node;
                }
            }
            if (foundNode)
            {
                _kmtAdapter = open.hAdapter;
                _kmtNode = bestNode;
                _kmtLuidLow = wantLow;
                _kmtLuidHigh = wantHigh;
                _kmtDiag = $"luid=0x{wantHigh:x8}_{wantLow:x8} adapter={open.hAdapter} node={bestNode} max={bestMax / 1_000_000}MHz";
            }
            else
            {
                var close = new KMT_CLOSE_ADAPTER { hAdapter = open.hAdapter };
                D3DKMTCloseAdapter(ref close);
                _kmtDiag = "所有节点查询失败";
            }
        }
        catch (Exception ex) { _kmtDiag = "异常：" + ex.Message; }
    }

    private static (int ret, KMT_NODE_PERF perf) QueryNodePerf(uint adapter, uint node)
    {
        var size = Marshal.SizeOf<KMT_NODE_PERF>();
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            for (var o = 0; o < size; o += 4) Marshal.WriteInt32(buf, o, 0);
            Marshal.StructureToPtr(new KMT_NODE_PERF { NodeOrdinal = node, PhysicalAdapterIndex = 0 }, buf, false);
            var q = new KMT_QUERY_ADAPTER_INFO { hAdapter = adapter, Type = 61, pData = buf, Size = (uint)size };
            var ret = D3DKMTQueryAdapterInfo(ref q);
            return (ret, ret == 0 ? Marshal.PtrToStructure<KMT_NODE_PERF>(buf) : default);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>WDDM 节点时钟（Hz→MHz）；接口调用失败返回 NaN</summary>
    private static double ReadKmtClock()
    {
        lock (KmtGate)
        {
            EnsureKmtLocked();
            if (_kmtAdapter == 0) return double.NaN;
            var (ret, perf) = QueryNodePerf(_kmtAdapter, _kmtNode);
            if (ret != 0) return double.NaN;
            var mhz = perf.Frequency / 1_000_000.0;
            return mhz is > 0 and < 6000 ? mhz : double.NaN;
        }
    }

    /// <summary>按所选适配器 LUID 读取 WDDM 主传感器温度（0.1℃ → ℃）；同 LUID 复用句柄避免反复开关。</summary>
    private static double ReadKmtTemp(HardwareGpu adapter)
    {
        if (adapter.LuidLow == 0 && adapter.LuidHigh == 0) return double.NaN;
        lock (KmtGate)
        {
            try
            {
                if (_kmtAdapter != 0 && _kmtLuidLow == adapter.LuidLow && _kmtLuidHigh == adapter.LuidHigh)
                {
                    var (ret, perf) = QueryAdapterPerf(_kmtAdapter);
                    return ret == 0 && perf.Temperature is > 0 and < 1500 ? perf.Temperature / 10.0 : double.NaN;
                }
                var open = new KMT_OPEN_FROM_LUID { LuidLow = adapter.LuidLow, LuidHigh = adapter.LuidHigh };
                if (D3DKMTOpenAdapterFromLuid(ref open) != 0 || open.hAdapter == 0) return double.NaN;
                try
                {
                    var (ret, perf) = QueryAdapterPerf(open.hAdapter);
                    return ret == 0 && perf.Temperature is > 0 and < 1500 ? perf.Temperature / 10.0 : double.NaN;
                }
                finally
                {
                    var close = new KMT_CLOSE_ADAPTER { hAdapter = open.hAdapter };
                    D3DKMTCloseAdapter(ref close);
                }
            }
            catch { return double.NaN; }
        }
    }

    /// <summary>WDDM 适配器性能数据。Power 以 0.1% 为单位。</summary>
    private static (int ret, KMT_ADAPTER_PERF perf) QueryAdapterPerf(uint adapter)
    {
        var size = Marshal.SizeOf<KMT_ADAPTER_PERF>();
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            for (var o = 0; o < size; o += 4) Marshal.WriteInt32(buf, o, 0);
            var q = new KMT_QUERY_ADAPTER_INFO { hAdapter = adapter, Type = 62, pData = buf, Size = (uint)size };
            var ret = D3DKMTQueryAdapterInfo(ref q);
            return (ret, ret == 0 ? Marshal.PtrToStructure<KMT_ADAPTER_PERF>(buf) : default);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KMT_ADAPTER_PERF
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PCIEBandwidth;
        public uint FanRPM;
        public uint Power;
        public uint Temperature;
        public byte PowerStateOverride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KMT_OPEN_FROM_LUID
    {
        public uint LuidLow;
        public uint LuidHigh;
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KMT_CLOSE_ADAPTER
    {
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KMT_QUERY_ADAPTER_INFO
    {
        public uint hAdapter;
        public int Type;
        public IntPtr pData;
        public uint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KMT_NODE_PERF
    {
        public uint NodeOrdinal;
        public uint PhysicalAdapterIndex;
        public ulong Frequency;
        public ulong MaxFrequency;
        public ulong MaxFrequencyOC;
        public uint Voltage;
        public uint VoltageMax;
        public uint VoltageMaxOC;
        public ulong MaxTransitionLatency;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTOpenAdapterFromLuid(ref KMT_OPEN_FROM_LUID data);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref KMT_CLOSE_ADAPTER data);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref KMT_QUERY_ADAPTER_INFO data);

    private static bool _diagWritten;

    /// <summary>
    /// 把显卡数据源探测结果写到 %APPDATA%\GameLocker\monitor-diag.txt（每次启动写一次），
    /// 方便在没有开发环境的掌机上排查"读不到 GPU 频率/功耗"。
    /// </summary>
    private static void WriteGpuDiagnostics()
    {
        if (_diagWritten) return;
        _diagWritten = true;
        try
        {
            EnsureNvml();
            EnsureAdl();
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"[GameLocker GPU 诊断] {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"OS {Environment.OSVersion.VersionString} / x64={Environment.Is64BitProcess} / 管理员={IsElevated()}");
            sb.AppendLine($"帧率采集：悬浮条={IsRunning} 游戏PID={Volatile.Read(ref _historyPid)} 助手={IsHelperRunning()} 错误={LastError}");
            var adlPath = Path.Combine(Environment.SystemDirectory, "atiadlxx.dll");
            var nvmlPath = Path.Combine(Environment.SystemDirectory, "nvml.dll");
            sb.AppendLine($"atiadlxx.dll={(File.Exists(adlPath) ? "存在" : "缺失")} ({adlPath})");
            sb.AppendLine($"nvml.dll={(File.Exists(nvmlPath) ? "存在" : "缺失")}");
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion FROM Win32_VideoController");
                using var results = searcher.Get();
                foreach (var o in results)
                {
                    using (o)
                        sb.AppendLine($"显卡: {o["Name"]} / 驱动 {o["DriverVersion"]}");
                }
            }
            catch (Exception ex) { sb.AppendLine("WMI 显卡枚举失败: " + ex.Message); }
            sb.AppendLine("[独立数据源探测：原始读数不代表已匹配浮层所选 GPU]");
            sb.AppendLine($"ADL: mode={_adlMode} create={_adlCreateResult} ready={_adlReady} adapter={_adlAdapter} candidates=[{string.Join(",", _adlAdapters)}]");
            sb.AppendLine($"ADL 探测: {_adlProbeLog}");
            var adlSnapDiag = ReadAdlSnapshot(force: true);
            sb.AppendLine($"ADL 读数: clock={adlSnapDiag.ClockMhz} MHz, temp={adlSnapDiag.TempC} ℃, power={adlSnapDiag.PowerW} W, usage={adlSnapDiag.Usage}%");
            sb.AppendLine($"NVML: path={_nvmlPath} devices={_nvmlDevices.Count} adapter={_gpuAdapterKey ?? "无"} matched={(SelectNvmlDevice() != IntPtr.Zero ? "是" : "否")}");
            var kmtClock = ReadKmtClock();
            sb.AppendLine($"WDDM(KMT): {(_kmtDiag.Length > 0 ? _kmtDiag : "未尝试")}, node={_kmtNode}, clock={kmtClock} MHz");
            lock (KmtGate)
            {
                if (_kmtAdapter != 0)
                {
                    var (aret, aperf) = QueryAdapterPerf(_kmtAdapter);
                    sb.AppendLine($"WDDM 适配器: ret={aret} memFreq={aperf.MemoryFrequency} maxMem={aperf.MaxMemoryFrequency}"
                        + $" power(0.1%)={aperf.Power} temp(0.1C)={aperf.Temperature} fan={aperf.FanRPM}");
                }
            }
            // 注意先 Read() 再取 Status：Status 是初始化时写的，顺序反了会显示"未尝试"
            var igclTemp = IntelGpuTemp.Read();
            sb.AppendLine($"ControlLib.dll={(File.Exists(Path.Combine(Environment.SystemDirectory, "ControlLib.dll")) ? "存在" : "缺失")}"
                + $" / ze_loader.dll={(File.Exists(Path.Combine(Environment.SystemDirectory, "ze_loader.dll")) ? "存在" : "缺失")}");
            sb.AppendLine($"IGCL 温度: {IntelGpuTemp.Status} / temp={igclTemp} ℃");
            var igclClock = IntelGpuTemp.ReadClock();
            sb.AppendLine($"IGCL 频率: {IntelGpuTemp.ClockStatus} / clock={igclClock} MHz");
            var igclPower = IntelGpuTemp.ReadPower();
            sb.AppendLine($"IGCL 功耗: {IntelGpuTemp.PowerStatus} / power={igclPower} W / {IntelGpuTemp.PowerDetail}");
            var vendorTemp = MsiWmiProbe.ReadGpuTemperature();
            sb.AppendLine($"厂商 WMI: {(MsiWmiProbe.Available ? "可用（" + MsiWmiProbe.MethodList + "）" : MsiWmiProbe.Status)}"
                + $" / 未验证热区原始读数={vendorTemp} ℃（不作为 GPU 温度）");
            sb.AppendLine($"CPU 温度: 采用={_cpuTemp} ℃（仅可信 MSR 来源）");
            var msrTemp = IsElevated() ? PawnIoMsr.ReadTemperature() : double.NaN;
            var msrStatus = IsElevated()
                ? PawnIoMsr.Status
                : (double.IsNaN(_helperCpuTemp) ? "主进程未提权，助手未回传" : "主进程未提权，由助手读取");
            sb.AppendLine($"PawnIO/MSR: {msrStatus} / temp={msrTemp} ℃ / 助手回传={_helperCpuTemp} ℃");
            sb.AppendLine($"厂商传感器(EC/WMI): {(_helperAlive ? "由提权助手采集（见日志末尾「厂商传感器」段）" : "监控未开启或助手未运行")}");
            foreach (var line in ThermalZoneDetails()) sb.AppendLine("  " + line);
            var meterDetails = new List<string>();
            var meters = ReadPowerMeters(meterDetails);
            if (meters.HasApuDomains)
                sb.AppendLine($"APU 封装（含核显）={V(meters.ApuWatts, "W")} / CPU 核心={V(meters.CpuWatts, "W")} / 系统计量={V(meters.SystemWatts, "W")}");
            else
                sb.AppendLine($"CPU 功耗(封装): {ReadCpuPower(meters)} W");
            sb.AppendLine($"GPU 匹配后即时探测（非浮层快照）: clock={ReadGpuClock()} MHz, power={ReadGpuPower(meters)} W, temp={ReadGpuTemp()} ℃");
            sb.AppendLine($"GPU 功耗来源: {(UseApuGpuPower(meters) ? "EnergyMeter GPU Power" : "显卡驱动")}");
            try
            {
                var frame = FrameLimitService.Read();
                sb.AppendLine($"锁帧: backend={frame.Backend} supported={frame.Supported} fps={frame.Fps}"
                    + $" range={frame.Minimum}-{frame.Maximum}/{frame.Step} msg={frame.Message}");
                sb.AppendLine($"Intel 限帧能力: {IntelGpuTemp.FrameLimitDetail}");
                sb.AppendLine($"锁帧最近应用: {FrameLimitService.LastApply}");
            }
            catch (Exception ex) { sb.AppendLine("锁帧诊断失败: " + ex.Message); }
            sb.AppendLine("[GPU 最近采样身份与匹配状态：未采样时保持未采样，不在诊断线程重置采样]");
            sb.AppendLine($"所选 GPU: {_gpuAdapterKey ?? "无"} / 单卡传感器对齐={_gpuSensorsAligned}");
            sb.AppendLine($"引擎 WMI: {_gpuEngineStatus}");
            sb.AppendLine($"显存身份 WMI: {_gpuMemoryIdentityStatus}");
            sb.AppendLine($"GPU 显存 WMI: {_gpuVramStatus}（Intel 核显含共享，独显仅专用；不含预算）");
            sb.AppendLine($"IGCL 设备身份: {IntelGpuTemp.IdentityStatus}");
            sb.AppendLine($"DXGI 候选: {_gpuDxgiCandidates}");
            sb.AppendLine($"DXGI 对齐: {_gpuAlignmentStatus}");
            sb.AppendLine($"NVML 旧驱动唯一卡回退: {_gpuNvmlFallbackStatus}");
            foreach (var line in meterDetails) sb.AppendLine("  " + line);
            sb.AppendLine($"电池功率: 放电={_batteryRate.Discharge} W / 充电={_batteryRate.Charge} W");
            // 直接把浮层当前显示的数值写进诊断：哪一项是"—"一目了然
            static string V(double v, string unit) => double.IsNaN(v) ? "—" : v.ToString("0.#") + unit;
            lock (Gate)
            {
                var s = _snapshot;
                if (s.Apu is { } apu)
                    sb.AppendLine($"浮层 APU 封装（含核显）={V(apu.ApuWatts, "W")} / 同批系统计量={V(apu.SystemWatts, "W")}");
                sb.AppendLine($"浮层 CPU: 使用 {s.CpuUsage:0}% / 频率 {V(s.CpuMhz, "MHz")} / 温度 {V(s.CpuTemp, "℃")} / {(s.Apu != null ? "核心功耗" : "功耗")} {V(s.CpuPower, "W")}");
                sb.AppendLine($"浮层 GPU 快照: 使用 {V(s.GpuUsage, "%")} / 频率 {V(s.GpuMhz, "MHz")} / 温度 {V(s.GpuTemp, "℃")} / 功耗 {V(s.GpuPower, "W")} / 显存 {V(s.GpuVram, "GB")}");
                sb.AppendLine($"浮层 电池: 电量 {V(s.BatteryPercent, "%")} / 功率 {V(s.BatteryPower, "W")} / 充电={s.Charging} / 接电源={s.OnAc}");
            }
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "monitor-diag.txt"), sb.ToString());
        }
        catch { }
    }

    /// <summary>导出日志前重新生成一次诊断（监控是否在跑都有效），保证内容反映当前状态</summary>
    public static void RefreshDiagnostics()
    {
        _diagWritten = false;
        WriteGpuDiagnostics();
    }

    /// <summary>诊断用：逐个列出性能计数器 / ACPI 热区的原始温度，便于确认"固定 28℃"是哪个源</summary>
    private static List<string> ThermalZoneDetails()
    {
        var lines = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2",
                "SELECT Name, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            using var results = searcher.Get();
            foreach (var o in results)
            {
                using (o)
                {
                    if (o["Temperature"] is not { } v) continue;
                    lines.Add($"[perf] {o["Name"]} = {Convert.ToDouble(v) - 273.15:0.##} ℃");
                }
            }
        }
        catch (Exception ex) { lines.Add("[perf] 不可用：" + ex.Message); }
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI",
                "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using var results = searcher.Get();
            foreach (var o in results)
            {
                using (o)
                {
                    if (o["CurrentTemperature"] is not { } v) continue;
                    lines.Add($"[acpi] {o["InstanceName"]} = {Convert.ToDouble(v) / 10.0 - 273.15:0.##} ℃");
                }
            }
        }
        catch (Exception ex) { lines.Add("[acpi] 不可用：" + ex.Message); }
        return lines;
    }

    private static MonitorPowerMeters ReadPowerMeters(List<string>? details = null)
    {
        var meters = new MonitorPowerMeters();
        if (TryReadPowerMetersPdh(meters, details))
            return meters;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2",
                "SELECT Name, Power FROM Win32_PerfFormattedData_PowerMeterCounter_EnergyMeter");
            using var readings = searcher.Get();
            foreach (var o in readings)
            {
                using (o)
                {
                    var name = o["Name"] as string ?? "";
                    var mw = o["Power"] is { } v ? Convert.ToDouble(v) : double.NaN;
                    meters.Add(name, mw);
                    details?.Add($"[rapl] {name} = {mw / 1000.0:0.##} W");
                }
            }
        }
        catch (Exception ex) { details?.Add("[rapl] 不可用：" + ex.Message); }
        return meters;
    }

    /// <summary>
    /// 初始化 AMD ADL2（优先）/ ADL1（回退）并枚举所有去重后的 AMD 物理显卡：
    /// 依次支持 PMLog（Overdrive 8 / RDNA 1~4 & 680M/780M/890M/Z1E）、OverdriveN（RX 400/500/Vega）以及旧版 OD5/OD6。
    /// </summary>
    private static void EnsureAdl()
    {
        lock (AdlGate)
        {
            if (_adlTried) return;
            _adlTried = true;
            try
            {
                if (!NativeLibrary.TryLoad("atiadlxx.dll", out _adlModule)
                    && !NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "atiadlxx.dll"), out _adlModule))
                {
                    _adlMode = "无 atiadlxx.dll";
                    return;
                }

                _adlAlloc = size => Marshal.AllocHGlobal(size);
                var adl2Create = TryGetExport<Adl2MainCreateDelegate>(_adlModule, "ADL2_Main_Control_Create");
                var adl2Num = TryGetExport<Adl2NumAdaptersDelegate>(_adlModule, "ADL2_Adapter_NumberOfAdapters_Get");
                var adl2Info = TryGetExport<Adl2AdapterInfoDelegate>(_adlModule, "ADL2_Adapter_AdapterInfo_Get");
                _adl2PmLogGet = TryGetExport<Adl2PmLogGetDelegate>(_adlModule, "ADL2_New_QueryPMLogData_Get");
                _adl2OdnPerfGet = TryGetExport<Adl2OdnPerfGetDelegate>(_adlModule, "ADL2_OverdriveN_PerformanceStatus_Get");
                _adl2OdnTempGet = TryGetExport<Adl2OdnTempGetDelegate>(_adlModule, "ADL2_OverdriveN_Temperature_Get");
                _adlOd5Activity = TryGetExport<AdlOd5ActivityDelegate>(_adlModule, "ADL_Overdrive5_CurrentActivity_Get");
                _adlOd5Temp = TryGetExport<AdlOd5TempDelegate>(_adlModule, "ADL_Overdrive5_Temperature_Get");
                _adlOd6Power = TryGetExport<AdlOd6PowerDelegate>(_adlModule, "ADL_Overdrive6_CurrentPower_Get");

                // 1. 优先初始化 ADL2（支持 PMLog 与 OverdriveN）
                if (adl2Create is not null)
                {
                    _adlCreateResult = adl2Create(_adlAlloc, 1, out _adlContext);
                    if (_adlCreateResult == 0 && _adlContext != IntPtr.Zero)
                    {
                        DiscoverAdl2Adapters(adl2Num, adl2Info);
                        if (_adlAdapters.Count == 0)
                        {
                            for (var i = 0; i < 8; i++) _adlAdapters.Add(i);
                        }
                        foreach (var idx in _adlAdapters)
                        {
                            if (_adl2PmLogGet is not null && TryReadAdlPmLog(_adlContext, idx, out _))
                            {
                                _adlAdapter = idx;
                                _adlMode = $"ADL2 PMLog(adapter={idx})";
                                _adlReady = true;
                                return;
                            }
                        }
                        foreach (var idx in _adlAdapters)
                        {
                            if (_adl2OdnPerfGet is not null)
                            {
                                var st = new AdlOdnPerformanceStatus();
                                if (_adl2OdnPerfGet(_adlContext, idx, ref st) == 0)
                                {
                                    _adlAdapter = idx;
                                    _adlMode = $"ADL2 OverdriveN(adapter={idx})";
                                    _adlReady = true;
                                    return;
                                }
                            }
                        }
                    }
                }

                // 2. 回退旧版 ADL1 OD5/OD6（老款 GCN 显卡）
                var adl1Create = TryGetExport<AdlMainCreateDelegate>(_adlModule, "ADL_Main_Control_Create");
                if (adl1Create is not null && _adlOd5Activity is not null)
                {
                    _adlCreateResult = adl1Create(_adlAlloc, 1);
                    if (_adlCreateResult == 0)
                    {
                        var buffer = Marshal.AllocHGlobal(160);
                        try
                        {
                            for (var i = 0; i < 8 && _adlAdapter < 0; i++)
                            {
                                foreach (var size in new[] { 44, 40, 48, 64, 68, 80, 160 })
                                {
                                    for (var off = 0; off < 160; off += 4) Marshal.WriteInt32(buffer, off, 0);
                                    Marshal.WriteInt32(buffer, 0, size);
                                    var ret = _adlOd5Activity(i, buffer);
                                    if (_adlProbeLog.Length < 600) _adlProbeLog.Append($"[{i}/{size}]={ret} ");
                                    if (ret != 0) continue;
                                    _adlAdapter = i;
                                    _adlActivitySize = size;
                                    _adlMode = $"ADL1 OD5(adapter={i},size={size})";
                                    _adlReady = true;
                                    return;
                                }
                            }
                        }
                        finally { Marshal.FreeHGlobal(buffer); }
                    }
                }
                _adlMode = $"无可用通道(create={_adlCreateResult})";
            }
            catch (Exception ex)
            {
                _adlReady = false;
                _adlMode = "ADL 异常：" + ex.Message;
            }
        }
    }

    private static void DiscoverAdl2Adapters(Adl2NumAdaptersDelegate? getNum, Adl2AdapterInfoDelegate? getInfo)
    {
        if (getNum is null || getInfo is null || _adlContext == IntPtr.Zero) return;
        if (getNum(_adlContext, out var num) != 0 || num <= 0 || num > 128) return;
        const int AdapterInfoSize = 1572; // adl_structures.h 标准 AdapterInfo 字节长度
        var totalBytes = num * AdapterInfoSize;
        var buf = Marshal.AllocHGlobal(totalBytes);
        try
        {
            for (var off = 0; off < totalBytes; off += 4) Marshal.WriteInt32(buf, off, 0);
            if (getInfo(_adlContext, buf, totalBytes) != 0) return;
            var seenBusDev = new HashSet<(int Bus, int Dev)>();
            for (var i = 0; i < num; i++)
            {
                var basePtr = buf + i * AdapterInfoSize;
                var adapterIdx = Marshal.ReadInt32(basePtr, 4);
                var bus = Marshal.ReadInt32(basePtr, 264);
                var dev = Marshal.ReadInt32(basePtr, 268);
                var vendorId = Marshal.ReadInt32(basePtr, 276);
                if (vendorId != 0x1002) continue;
                if (!seenBusDev.Add((bus, dev))) continue;
                _adlAdapters.Add(adapterIdx);
                if (_adlProbeLog.Length < 500) _adlProbeLog.Append($"amd#{adapterIdx}(bus{bus}:dev{dev}) ");
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static bool TryReadAdlPmLog(IntPtr context, int adapterIndex, out AdlTelemetry telemetry)
    {
        telemetry = new(double.NaN, double.NaN, double.NaN, double.NaN);
        if (_adl2PmLogGet is null || context == IntPtr.Zero || adapterIndex < 0) return false;
        const int BufSize = 4096; // ADLPMLogDataOutput 约 2052 字节，留足余量防新驱动越界
        var buf = Marshal.AllocHGlobal(BufSize);
        try
        {
            for (var off = 0; off < BufSize; off += 4) Marshal.WriteInt32(buf, off, 0);
            if (_adl2PmLogGet(context, adapterIndex, buf) != 0) return false;

            (bool Ok, int Val) ReadSensor(int index)
            {
                var offset = 4 + index * 8;
                var sup = Marshal.ReadInt32(buf, offset);
                var val = Marshal.ReadInt32(buf, offset + 4);
                return (sup != 0, val);
            }

            // ADL_PMLOG_SENSORS：8=TEMP_EDGE，27=TEMP_HOTSPOT，28=TEMP_GFX。
            var clkS = ReadSensor(1);
            var edgeS = ReadSensor(8);
            var gfxS = ReadSensor(28);
            var hotS = ReadSensor(27);
            var actS = ReadSensor(19);
            var asicP = ReadSensor(23);
            var boardP = ReadSensor(73);

            var clock = clkS.Ok && clkS.Val is > 0 and < 6000 ? (double)clkS.Val : double.NaN;
            double ParseTemp((bool Ok, int Val) s)
            {
                if (!s.Ok || s.Val <= 0) return double.NaN;
                var c = s.Val > 200 ? s.Val / 1000.0 : s.Val;
                return c is > 0 and < 150 ? c : double.NaN;
            }
            var temp = ParseTemp(edgeS);
            if (double.IsNaN(temp)) temp = ParseTemp(gfxS);
            if (double.IsNaN(temp)) temp = ParseTemp(hotS);

            double ParsePower((bool Ok, int Val) s)
            {
                if (!s.Ok || s.Val <= 0) return double.NaN;
                var w = s.Val > 1000 && s.Val < 800_000 ? s.Val / 1000.0 : s.Val;
                return w is > 0 and < 800 ? w : double.NaN;
            }
            var power = ParsePower(boardP);
            if (double.IsNaN(power)) power = ParsePower(asicP);

            var usage = actS.Ok && actS.Val is >= 0 and <= 100 ? (double)actS.Val : double.NaN;
            if (double.IsNaN(clock) && double.IsNaN(temp) && double.IsNaN(power) && double.IsNaN(usage))
                return false;

            telemetry = new(clock, temp, power, usage);
            return true;
        }
        catch { return false; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static AdlTelemetry ReadAdlSnapshot(bool force = false)
    {
        EnsureAdl();
        lock (AdlGate)
        {
            if (!_adlReady || _adlAdapter < 0)
                return new(double.NaN, double.NaN, double.NaN, double.NaN);

            var now = Environment.TickCount64;
            if (!force && now - _adlCacheTick < 450)
                return _adlCache;

            double clock = double.NaN, temp = double.NaN, power = double.NaN, usage = double.NaN;

            // 1. 首选 PMLog（RDNA 1/2/3/3.5/4 & 现代 AMD 核显/掌机 APU）
            if (_adlContext != IntPtr.Zero && TryReadAdlPmLog(_adlContext, _adlAdapter, out var pm))
            {
                clock = pm.ClockMhz;
                temp = pm.TempC;
                power = pm.PowerW;
                usage = pm.Usage;
            }

            // 2. 缺失项补查 OverdriveN（RX 400/500 / Vega / 早期 APU）
            if (_adlContext != IntPtr.Zero && (double.IsNaN(clock) || double.IsNaN(usage)) && _adl2OdnPerfGet is not null)
            {
                try
                {
                    var st = new AdlOdnPerformanceStatus();
                    if (_adl2OdnPerfGet(_adlContext, _adlAdapter, ref st) == 0)
                    {
                        if (double.IsNaN(clock))
                        {
                            var c = st.CoreClock > 0 ? st.CoreClock : st.GfxClock;
                            if (c > 0) clock = c / 1000.0 * 10.0; // 10kHz -> MHz
                        }
                        if (double.IsNaN(usage) && st.GpuActivityPercent is >= 0 and <= 100)
                            usage = st.GpuActivityPercent;
                    }
                }
                catch { }
            }
            if (_adlContext != IntPtr.Zero && double.IsNaN(temp) && _adl2OdnTempGet is not null)
            {
                try
                {
                    if (_adl2OdnTempGet(_adlContext, _adlAdapter, 1, out var milli) == 0 && milli > 0)
                    {
                        var c = milli / 1000.0;
                        if (c is > 0 and < 150) temp = c;
                    }
                }
                catch { }
            }

            // 3. 缺失项回退旧版 OD5/OD6
            if (double.IsNaN(clock) && _adlOd5Activity is not null)
            {
                var buffer = Marshal.AllocHGlobal(160);
                try
                {
                    for (var off = 0; off < 160; off += 4) Marshal.WriteInt32(buffer, off, 0);
                    Marshal.WriteInt32(buffer, 0, _adlActivitySize);
                    if (_adlOd5Activity(_adlAdapter, buffer) == 0)
                    {
                        var rawClk = Marshal.ReadInt32(buffer, 4);
                        if (rawClk > 0) clock = rawClk / 100.0;
                    }
                }
                catch { }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            if (double.IsNaN(temp) && _adlOd5Temp is not null)
            {
                var buffer = Marshal.AllocHGlobal(8);
                try
                {
                    Marshal.WriteInt32(buffer, 0, 8);
                    if (_adlOd5Temp(_adlAdapter, 0, buffer) == 0)
                    {
                        var milli = Marshal.ReadInt32(buffer, 4);
                        if (milli > 0 && milli / 1000.0 is > 0 and < 150) temp = milli / 1000.0;
                    }
                }
                catch { }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            if (double.IsNaN(power) && _adlOd6Power is not null)
            {
                try
                {
                    if (_adlOd6Power(_adlAdapter, 0, out var rawPower) == 0)
                    {
                        var watts = rawPower / 256.0;
                        if (watts is > 0 and < 800) power = watts;
                    }
                }
                catch { }
            }

            _adlCache = new(clock, temp, power, usage);
            _adlCacheTick = now;
            return _adlCache;
        }
    }

    /// <summary>AMD 核心频率（MHz）</summary>
    private static double ReadAdlClock() => ReadAdlSnapshot().ClockMhz;

    /// <summary>AMD 整卡/核心功耗（W）</summary>
    private static double ReadAdlPower() => ReadAdlSnapshot().PowerW;

    // ---- CPU 功耗 ----

    private static readonly bool AmdProcessor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")
        ?.Contains("AuthenticAMD", StringComparison.OrdinalIgnoreCase) == true;

    private static MonitorPowerMeters? ReadApuMeters(bool cpu, bool gpu)
    {
        if (!cpu && !gpu) return null;
        if (_gpuVendorId == 0x1002 || (cpu && AmdProcessor)) return ReadPowerMeters();
        return null;
    }

    private static double ReadCpuPower(MonitorPowerMeters? meters)
    {
        // SMU 和助手返回的都是封装总功耗，不能覆盖 Windows 提供的 CPU 分项。
        if (meters?.HasApuDomains == true) return meters.CpuWatts;
        var hwPower = IsElevated() ? PawnIoMsr.ReadPackagePower() : _helperCpuPower;
        if (double.IsFinite(hwPower) && hwPower is > 0 and < 500)
            return Math.Round(hwPower, 1);

        return Math.Round((meters ?? ReadPowerMeters()).PackageWatts, 1);
    }

}
