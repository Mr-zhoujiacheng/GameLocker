using System.Diagnostics;
using GameLocker.Models;

namespace GameLocker.Services;

public static partial class LosslessScalingService
{
    /// <summary>内置 Frayxel（FXFG）双向光流插帧引擎标识。</summary>
    public const string EngineFrayxel = "FRAYXEL";

    internal static string NormalizeFrameGenEngine(string? engine) =>
        string.Equals(engine?.Trim(), EngineFrayxel, StringComparison.OrdinalIgnoreCase)
            ? EngineFrayxel
            : EngineLsfg;

    private static readonly FrayxelHostService FrayxelHost = new();
    private static readonly object FrayxelLock = new();
    private static bool _frayxelExiting;
    private static FrayxelHostStatus? _frayxelStatus;
    private static IntPtr _frayxelTargetWindow;

    public static FrayxelSdkUpdateService FrayxelSdkUpdates { get; } = new();

    public static bool UsesFrayxel(LaunchItem? item) =>
        item is not null && string.Equals(NormalizeFrameGenEngine(item.FrameGenEngine), EngineFrayxel, StringComparison.OrdinalIgnoreCase);

    public static bool IsFrayxelInstalled => FrayxelHostService.FindRuntimeDirectory() is not null;

    public static bool IsFrayxelRunning => FrayxelHost.IsRunning;

    public static bool IsFrayxelScaling
    {
        get
        {
            if (!FrayxelHost.IsRunning) return false;
            var st = FrayxelHost.ReadStatus() ?? Volatile.Read(ref _frayxelStatus);
            if (st is not null) Volatile.Write(ref _frayxelStatus, st);
            return st is not null && st.IsFresh && st.Active && !st.Paused;
        }
    }

    public static string FrayxelFailureReason { get; private set; } = "";

    public static FrayxelHostStatus? CurrentFrayxelStatus
    {
        get
        {
            if (!FrayxelHost.IsRunning) return null;
            var st = FrayxelHost.ReadStatus() ?? Volatile.Read(ref _frayxelStatus);
            if (st is not null) Volatile.Write(ref _frayxelStatus, st);
            return st;
        }
    }

    /// <summary>供 MonitorService 读取 FrayxelHost 实时状态（含原始帧率 sourceFps 与输出帧率 outputFps）。</summary>
    internal static FrayxelHostStatus? ReadFrayxelTelemetry()
    {
        if (!FrayxelHost.IsRunning) return null;
        var st = FrayxelHost.ReadStatus() ?? Volatile.Read(ref _frayxelStatus);
        if (st is not null) Volatile.Write(ref _frayxelStatus, st);
        if (st is null || !st.IsFresh || !st.Active || st.Paused) return null;
        return st;
    }

    /// <summary>供 MonitorService 识别 FrayxelHost 输出交换链 PID，从而区分原生帧与插帧后帧率。</summary>
    internal static int ActiveFrayxelOutputPid()
    {
        return ReadFrayxelTelemetry() is not null ? FrayxelHost.HostPid : 0;
    }

    internal static async Task<bool> StopFrayxelForExitAsync()
    {
        lock (FrayxelLock) _frayxelExiting = true;
        try
        {
            await FrayxelHost.StopAsync().ConfigureAwait(false);
            Volatile.Write(ref _frayxelStatus, null);
            _frayxelTargetWindow = IntPtr.Zero;
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"FrayxelHost exit cleanup: {ex}");
            return false;
        }
    }

    internal static FrayxelProfile BuildFrayxelProfile(LaunchItem item) => new FrayxelProfile(
        Quality: item.FrayxelQuality,
        Mode: item.FrayxelMode,
        Multiplier: item.FrayxelMultiplier,
        TargetFps: item.FrayxelTargetFps,
        Hdr: item.FrayxelHdr,
        AllowTearing: item.FrayxelAllowTearing,
        CaptureCursor: item.FrayxelCaptureCursor).Normalized();

    private static async Task<ScaleResult> ActivateFrayxelAsync(
        LaunchItem item,
        Func<IntPtr>? resolveTarget,
        Func<IntPtr, bool>? acceptsTarget,
        bool forceEnableOnly)
    {
        FrayxelFailureReason = "";
        lock (FrayxelLock)
        {
            if (_frayxelExiting) return ScaleResult.FrameGenOff;
        }

        if (!IsFrayxelInstalled)
        {
            FrayxelFailureReason = "缺少内置 Frayxel 运行时文件（Resources\\Frayxel\\FrayxelHost.exe / frayxel_gpu.dll）。";
            return ScaleResult.NotInstalled;
        }

        // 已在运行：手动切换直接关闭；自动开启模式若已作用在同一游戏窗口则直接返回已开启
        if (FrayxelHost.IsRunning)
        {
            if (forceEnableOnly)
            {
                var desired = resolveTarget is not null ? resolveTarget() : IntPtr.Zero;
                if (desired == IntPtr.Zero || desired == _frayxelTargetWindow)
                    return ScaleResult.FrameGenOn;
                await FrayxelHost.StopAsync().ConfigureAwait(false);
                Volatile.Write(ref _frayxelStatus, null);
                _frayxelTargetWindow = IntPtr.Zero;
            }
            else
            {
                try
                {
                    await FrayxelHost.StopAsync().ConfigureAwait(false);
                    Volatile.Write(ref _frayxelStatus, null);
                    _frayxelTargetWindow = IntPtr.Zero;
                    _lastToggleAt = Environment.TickCount64;
                    return ScaleResult.FrameGenOff;
                }
                catch (Exception ex)
                {
                    FrayxelFailureReason = ex.Message;
                    DebugLog.Write($"FrayxelHost stop failed: {ex}");
                    return ScaleResult.ToggleFailed;
                }
            }
        }

        // 与小黄鸭 LSFG 互斥，避免双重覆盖层叠加
        if (IsLsfgScaling)
        {
            FrayxelFailureReason = "小黄鸭（LSFG）正在插帧中，请先关闭后再切换 Frayxel。";
            return ScaleResult.BusyWithOtherEngine;
        }

        // 解析目标游戏窗口（与 LSFG 保持完全一致的目标识别逻辑）
        IntPtr target;
        string targetName;
        if (resolveTarget is not null)
        {
            target = resolveTarget();
            var app = target != IntPtr.Zero && IsWindow(target) ? DescribeWindowApp(target) : null;
            targetName = app is not null ? $"{app.ProcessName} hwnd={target}" : $"(未匹配 hwnd={target})";
        }
        else
        {
            var app = ForegroundWatcherService.Current;
            target = FindTargetGameWindow(app, out targetName);
            if (target == IntPtr.Zero)
            {
                ForegroundWatcherService.RefreshFrameGenTarget();
                var candidate = ForegroundWatcherService.FrameGenTargetWindow;
                if (candidate != IntPtr.Zero && IsWindow(candidate))
                {
                    var candidateApp = DescribeWindowApp(candidate);
                    if (candidateApp is not null
                        && !string.Equals(candidateApp.ProcessName, "FrayxelHost", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(candidateApp.ProcessName, "LosslessScaling", StringComparison.OrdinalIgnoreCase)
                        && TrainerService.IsGameLikeProcess(candidate, candidateApp.ProcessName))
                    {
                        target = candidate;
                        targetName = $"{candidateApp.ProcessName} hwnd={candidate}";
                    }
                }
            }
        }

        if (target == IntPtr.Zero || !IsWindow(target) || !IsWindowVisible(target) || IsIconic(target))
        {
            DebugLog.Write($"Frayxel: 未检测到可插帧的游戏窗口（{targetName}）");
            return ScaleResult.NoGame;
        }
        if (acceptsTarget is not null && !acceptsTarget(target))
            return ScaleResult.NoGame;

        var restoreLauncher = App.Main?.IsShown == true;
        try
        {
            if (App.Main is { } main)
            {
                await main.HideToTrayAndResumeGameAsync(animate: false).ConfigureAwait(false);
                await Task.Delay(220).ConfigureAwait(false);
            }

            for (var attempt = 0; attempt < 3 && !IsWindowOrOwnedForeground(target); attempt++)
            {
                BringToForeground(target);
                await Task.Delay(120).ConfigureAwait(false);
            }
            if (!IsWindowOrOwnedForeground(target))
            {
                DebugLog.Write($"Frayxel: 无法将游戏窗口切回前台（{targetName}）");
                return ScaleResult.FocusFailed;
            }

            var profile = BuildFrayxelProfile(item);
            var customSdkDll = FrayxelSdkUpdates.GetActiveUserDllPath();
            DebugLog.Write($"Frayxel: 启动宿主 target={targetName} quality={profile.Quality} mode={profile.Mode} mult={profile.Multiplier} targetFps={profile.TargetFps} hdr={profile.Hdr} sdkDll={(customSdkDll ?? "(built-in)")}");

            var st = await FrayxelHost.StartAsync(target, profile, customSdkDll).ConfigureAwait(false);
            Volatile.Write(ref _frayxelStatus, st);
            _frayxelTargetWindow = target;
            _lastToggleAt = Environment.TickCount64;

            // 短暂等待进入 scaling 状态（最多 2 秒），便于准确回报状态并记录 HDR 实际激活情况
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(2) && FrayxelHost.IsRunning)
            {
                var latest = FrayxelHost.ReadStatus();
                if (latest is not null)
                {
                    Volatile.Write(ref _frayxelStatus, latest);
                    if (latest.IsScaling) break;
                }
                await Task.Delay(150).ConfigureAwait(false);
            }

            restoreLauncher = false;
            _ = Task.Run(WatchFrayxelProcessAsync);
            return FrayxelHost.IsRunning ? ScaleResult.FrameGenOn : ScaleResult.LaunchFailed;
        }
        catch (Exception ex)
        {
            FrayxelFailureReason = ex.Message;
            DebugLog.Write($"FrayxelHost start failed: {ex}");
            return ScaleResult.LaunchFailed;
        }
        finally
        {
            if (restoreLauncher)
                App.Main?.DispatcherQueue.TryEnqueue(() => App.Main?.ShowFromTray());
        }
    }

    private static async Task WatchFrayxelProcessAsync()
    {
        try
        {
            while (FrayxelHost.IsRunning)
            {
                var st = FrayxelHost.ReadStatus();
                if (st is not null) Volatile.Write(ref _frayxelStatus, st);
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
        catch { }
        finally
        {
            Volatile.Write(ref _frayxelStatus, null);
            _frayxelTargetWindow = IntPtr.Zero;
        }
    }
}
