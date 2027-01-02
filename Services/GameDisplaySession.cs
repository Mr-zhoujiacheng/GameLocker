using GameLocker.Models;

namespace GameLocker.Services;

/// <summary>
/// 管理游戏会话期间的自动画面调整与自动 HDR：
/// - 显卡驱动显示调整：随游戏切入前台应用，切回桌面或退出游戏时恢复原值；
/// - 自动 HDR：绑定游戏进程生命周期（启动/运行中开启，确认游戏关闭后关闭，避免切出覆盖层时闪屏）。
/// </summary>
internal static class GameDisplaySession
{
    private static readonly object Gate = new();
    private static Guid? _colorGameId;
    private static GpuDisplayService.DisplaySnapshot? _colorSnapshot;

    private static readonly Dictionary<Guid, int> HdrActiveGames = [];
    private static readonly HashSet<Guid> HdrPendingEnable = [];
    private static readonly Dictionary<Guid, int> LosslessActiveGames = [];
    private static readonly HashSet<Guid> LosslessTriggeredGames = [];
    private static readonly HashSet<Guid> LosslessPendingGames = [];
    private static readonly Dictionary<Guid, (int Count, long LastTick)> LosslessAttempts = [];
    private const int MaxAutoLosslessAttempts = 2;
    private const long AutoLosslessRetryIntervalMs = 6000;
    private static bool _hdrTurnedOnByUs;
    private static nint _lastHdrHwnd;
    private static bool _busy;

    internal static bool HasActiveOrPendingHdr
    {
        get
        {
            lock (Gate) return HdrActiveGames.Count > 0 || LosslessActiveGames.Count > 0 || _hdrTurnedOnByUs;
        }
    }

    internal static bool NeedsDisplayMonitoring(GameLibraryEntry game) =>
        game.Profile.DisplayProfile is { } dp && dp.HasAnyAutomation;

    /// <summary>由 GameLibrarySessions 在游戏启动时调用：若开启自动 HDR 或自动小黄鸭，记录会话并拉起 HDR。</summary>
    internal static void NotifyGameLaunched(GameLibraryEntry game)
    {
        var dp = game.Profile.DisplayProfile;
        if (dp is null) return;
        // 走启动器的游戏不要在打开启动器界面时提前切 HDR（避免启动器界面闪屏/10 秒后因本体未起又关回），
        // 待真实游戏主窗口切入前台或后台扫描到本体进程后再自动开启。
        if (LaunchService.WillOpenLauncher(game)) return;
        if (dp.AutoHdr)
        {
            lock (Gate) HdrActiveGames[game.Id] = 0;
            _ = EnsureHdrEnabledAsync(game.Id, game.DisplayName, hwnd: 0);
        }
        if (dp.AutoLossless)
        {
            lock (Gate) LosslessActiveGames[game.Id] = 0;
        }
    }

    /// <summary>由 GameLibrarySessions 在前台游戏变化时调用：应用或恢复驱动显示调整，并按需触发一次自动小黄鸭插帧。</summary>
    internal static async Task SyncForegroundGameAsync(GameLibraryEntry? game, nint hwnd)
    {
        if (game is not null && game.Profile.DisplayProfile is { } gameDp)
        {
            if (gameDp.AutoHdr)
            {
                lock (Gate) HdrActiveGames[game.Id] = 0;
                _lastHdrHwnd = hwnd;
                _ = EnsureHdrEnabledAsync(game.Id, game.DisplayName, hwnd);
            }
            if (gameDp.AutoLossless)
            {
                lock (Gate) LosslessActiveGames[game.Id] = 0;
                TriggerAutoLosslessIfNeeded(game, hwnd);
            }
        }

        var wantsColor = game?.Profile.DisplayProfile is { HasColorOverrides: true };
        if (!wantsColor || game is null)
        {
            await RestoreColorAsync();
            return;
        }

        if (_colorGameId == game.Id && _colorSnapshot is not null) return;
        await RestoreColorAsync();

        var profile = game.Profile.DisplayProfile!;
        await Task.Run(() =>
        {
            try
            {
                var snap = GpuDisplayService.CaptureSnapshot(hwnd);
                if (snap is null) return;
                var result = GpuDisplayService.ApplyProfile(profile, hwnd, snap);
                lock (Gate)
                {
                    _colorGameId = game.Id;
                    _colorSnapshot = snap;
                }
                if (result.Ok)
                    DebugLog.Write($"[画面] 进入游戏自动应用画面预设：{game.DisplayName}（{result.Message}）");
                else
                    DebugLog.Write($"[画面] 自动应用画面预设部分失败：{game.DisplayName}（{result.Message}）");
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[画面] 进入游戏应用画面预设异常：{ex.Message}");
            }
        });
    }

    /// <summary>由后台轮询调用：跟踪所有开启自动 HDR 的运行中游戏，退出确认后自动关闭 HDR。</summary>
    internal static async Task TickRunningGamesAsync(IReadOnlySet<Guid> runningIds, IReadOnlyList<GameLibraryEntry> allGames)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var autoHdrLookup = new Dictionary<Guid, GameLibraryEntry>();
            foreach (var g in allGames)
            {
                if (g.Profile.DisplayProfile is { AutoHdr: true })
                    autoHdrLookup[g.Id] = g;
            }

            List<GameLibraryEntry> toEnable = [];
            bool shouldDisable = false;

            lock (Gate)
            {
                foreach (var id in runningIds)
                {
                    if (!autoHdrLookup.TryGetValue(id, out var g)) continue;
                    HdrActiveGames[id] = 0;
                    if (!_hdrTurnedOnByUs)
                        toEnable.Add(g);
                }

                foreach (var (id, missed) in HdrActiveGames.ToArray())
                {
                    if (runningIds.Contains(id)) continue;
                    // 若用户刚关闭了该游戏的自动 HDR 开关，直接移除
                    if (!autoHdrLookup.ContainsKey(id))
                    {
                        HdrActiveGames.Remove(id);
                        continue;
                    }
                    // 留 1 次轮询缓冲（启动器交接/退出确认）
                    if (missed < 1)
                    {
                        HdrActiveGames[id] = missed + 1;
                        continue;
                    }
                    HdrActiveGames.Remove(id);
                }

                if (HdrActiveGames.Count == 0 && _hdrTurnedOnByUs)
                    shouldDisable = true;

                // 同步追踪开启了自动小黄鸭插帧的游戏，关闭游戏后清除触发记录以便下次启动重新开启
                foreach (var id in runningIds)
                {
                    if (allGames.Any(g => g.Id == id && g.Profile.DisplayProfile?.AutoLossless == true))
                        LosslessActiveGames[id] = 0;
                }
                foreach (var (id, missed) in LosslessActiveGames.ToArray())
                {
                    if (runningIds.Contains(id)) continue;
                    if (!allGames.Any(g => g.Id == id && g.Profile.DisplayProfile?.AutoLossless == true))
                    {
                        LosslessActiveGames.Remove(id);
                        LosslessTriggeredGames.Remove(id);
                        LosslessAttempts.Remove(id);
                        continue;
                    }
                    if (missed < 1)
                    {
                        LosslessActiveGames[id] = missed + 1;
                        continue;
                    }
                    LosslessActiveGames.Remove(id);
                    LosslessTriggeredGames.Remove(id);
                    LosslessAttempts.Remove(id);
                }
            }

            if (toEnable.Count > 0)
                await EnsureHdrEnabledAsync(toEnable[0].Id, toEnable[0].DisplayName, _lastHdrHwnd);
            else if (shouldDisable)
                await DisableHdrIfOwnedAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>用户在画面卡片中修改设置时，若当前游戏正在运行则立即同步生效。</summary>
    internal static async Task SyncRunningGameAsync(GameLibraryEntry game, nint hwnd = 0)
    {
        var isRunning = await Task.Run(() => LaunchService.IsLibraryGameRunning(game));
        var dp = game.Profile.DisplayProfile;

        if (!isRunning)
        {
            // 若用户关闭了正在跟踪的自动 HDR 开关，清理状态
            var shouldDisable = false;
            lock (Gate)
            {
                if (dp is not { AutoHdr: true } && HdrActiveGames.Remove(game.Id) && HdrActiveGames.Count == 0 && _hdrTurnedOnByUs)
                    shouldDisable = true;
                if (dp is not { AutoLossless: true })
                {
                    LosslessActiveGames.Remove(game.Id);
                    LosslessTriggeredGames.Remove(game.Id);
                    LosslessAttempts.Remove(game.Id);
                }
            }
            if (shouldDisable) await DisableHdrIfOwnedAsync();
            return;
        }

        if (dp is { AutoHdr: true })
        {
            lock (Gate) HdrActiveGames[game.Id] = 0;
            await EnsureHdrEnabledAsync(game.Id, game.DisplayName, hwnd);
        }
        else
        {
            var shouldDisable = false;
            lock (Gate)
            {
                HdrActiveGames.Remove(game.Id);
                if (HdrActiveGames.Count == 0 && _hdrTurnedOnByUs)
                    shouldDisable = true;
            }
            if (shouldDisable) await DisableHdrIfOwnedAsync();
        }

        if (dp is { AutoLossless: true })
        {
            var targetHwnd = hwnd != 0 ? hwnd : await Task.Run(() => LaunchService.FindRunningLibraryGameWindow(game));
            lock (Gate)
            {
                LosslessActiveGames[game.Id] = 0;
                LosslessAttempts.Remove(game.Id);
            }
            TriggerAutoLosslessIfNeeded(game, targetHwnd, fromManualToggle: true);
        }
        else
        {
            lock (Gate)
            {
                LosslessActiveGames.Remove(game.Id);
                LosslessTriggeredGames.Remove(game.Id);
                LosslessAttempts.Remove(game.Id);
            }
        }

        if (dp is { HasColorOverrides: true })
        {
            await Task.Run(() =>
            {
                GpuDisplayService.DisplaySnapshot? snap;
                lock (Gate)
                {
                    if (_colorGameId != game.Id)
                        _colorSnapshot = GpuDisplayService.CaptureSnapshot(hwnd);
                    _colorGameId = game.Id;
                    snap = _colorSnapshot;
                }
                // 把已清空（恢复默认）的项目也回填快照原值，确保游戏中单项重置即时生效
                var merged = dp;
                if (snap is not null)
                {
                    foreach (var (kind, origVal) in snap.Values)
                    {
                        if (merged.GetValue(kind) is null)
                            merged = merged.WithValue(kind, origVal);
                    }
                }
                GpuDisplayService.ApplyProfile(merged, hwnd, snap);
            });
        }
        else if (_colorGameId == game.Id)
        {
            await RestoreColorAsync();
        }
    }

    internal static async Task RestoreColorAsync()
    {
        GpuDisplayService.DisplaySnapshot? snap;
        lock (Gate)
        {
            snap = _colorSnapshot;
            _colorSnapshot = null;
            _colorGameId = null;
        }
        if (snap is null) return;
        await Task.Run(() => GpuDisplayService.RestoreSnapshot(snap));
    }

    internal static async Task ShutdownAsync()
    {
        await RestoreColorAsync();
        lock (Gate)
        {
            HdrActiveGames.Clear();
            LosslessActiveGames.Clear();
            LosslessTriggeredGames.Clear();
            LosslessAttempts.Clear();
        }
        await DisableHdrIfOwnedAsync();
    }

    /// <summary>
    /// 当前台仍停留在同一款游戏且首次自动触发因启动过渡（如启动画/焦点切换）未命中时，
    /// 允许在冷却间隔后补试一次，避免整局游戏都不再触发。
    /// </summary>
    internal static bool NeedsAutoLosslessRetry(Guid gameId)
    {
        lock (Gate)
        {
            if (!LosslessActiveGames.ContainsKey(gameId)
                || LosslessTriggeredGames.Contains(gameId)
                || LosslessPendingGames.Contains(gameId))
                return false;
            if (!LosslessAttempts.TryGetValue(gameId, out var attempt))
                return true;
            return attempt.Count < MaxAutoLosslessAttempts
                && Environment.TickCount64 - attempt.LastTick >= AutoLosslessRetryIntervalMs;
        }
    }

    internal static void RetryAutoLosslessIfNeeded(GameLibraryEntry game, nint hwnd) =>
        TriggerAutoLosslessIfNeeded(game, hwnd, fromManualToggle: false);

    private static void TriggerAutoLosslessIfNeeded(GameLibraryEntry game, nint expectedHwnd, bool fromManualToggle = false)
    {
        int attemptNumber;
        lock (Gate)
        {
            if (LosslessTriggeredGames.Contains(game.Id) || LosslessPendingGames.Contains(game.Id))
                return;
            var now = Environment.TickCount64;
            if (!fromManualToggle && LosslessAttempts.TryGetValue(game.Id, out var prev))
            {
                if (prev.Count >= MaxAutoLosslessAttempts || now - prev.LastTick < AutoLosslessRetryIntervalMs)
                    return;
                attemptNumber = prev.Count + 1;
            }
            else
            {
                attemptNumber = 1;
            }
            LosslessAttempts[game.Id] = (attemptNumber, now);
            LosslessPendingGames.Add(game.Id);
        }

        if (App.Main?.DispatcherQueue is not { } dispatcher)
        {
            lock (Gate) LosslessPendingGames.Remove(game.Id);
            return;
        }

        dispatcher.TryEnqueue(async () =>
        {
            try
            {
                var item = ConfigService.FindLosslessWidget() ?? new LaunchItem
                {
                    Kind = LaunchKind.Widget,
                    WidgetKind = WidgetKind.LosslessScaling,
                    Name = "小黄鸭"
                };

                var isFrayxel = LosslessScalingService.UsesFrayxel(item);
                var engineName = isFrayxel ? "Frayxel" : "小黄鸭";
                if (!LosslessScalingService.IsInstalled(item))
                {
                    lock (Gate) LosslessTriggeredGames.Add(game.Id);
                    ShowToast(isFrayxel
                        ? $"内置 Frayxel 运行时缺失，请检查软件完整性（{game.DisplayName}）"
                        : $"未检测到小黄鸭，请在「参数」中指定路径（{game.DisplayName}）", warning: true);
                    return;
                }

                // 刚进游戏时留足窗口与图形交换链初始化时间；在画面卡片里手动拨开时快速响应
                await Task.Delay(fromManualToggle ? 250 : 1200);

                IntPtr ResolveGameTarget()
                {
                    var fg = LaunchService.Foreground;
                    if (fg != 0 && LaunchService.MatchesLibraryGame(game, fg))
                        return fg;
                    if (expectedHwnd != 0 && LaunchService.MatchesLibraryGame(game, expectedHwnd))
                        return expectedHwnd;
                    return LaunchService.FindRunningLibraryGameWindow(game);
                }

                var result = await LosslessScalingService.EnsureFrameGenOnAsync(
                    item,
                    ResolveGameTarget,
                    target => target != IntPtr.Zero && LaunchService.MatchesLibraryGame(game, target));

                DebugLog.Write($"[画面/小黄鸭] 自动开启结果 ({game.DisplayName} 第{attemptNumber}次): {result}");
                var isFinalAttempt = fromManualToggle || attemptNumber >= MaxAutoLosslessAttempts;
                var elevatedMismatch = LosslessScalingService.IsLosslessElevatedWithoutUs()
                    || LosslessScalingService.MinimizeBlocked;

                if (result is LosslessScalingService.ScaleResult.FrameGenOn or LosslessScalingService.ScaleResult.HostRunning)
                {
                    lock (Gate) LosslessTriggeredGames.Add(game.Id);
                    ShowToast($"已自动开启 {engineName} 插帧（{game.DisplayName}）");
                }
                else if (result == LosslessScalingService.ScaleResult.NotInstalled)
                {
                    lock (Gate) LosslessTriggeredGames.Add(game.Id);
                    ShowToast("未检测到小黄鸭，请点击「参数」指定安装路径", warning: true);
                }
                else if (result == LosslessScalingService.ScaleResult.LaunchFailed)
                {
                    ShowToast("小黄鸭启动失败，请在「参数」中检查程序路径", warning: true);
                }
                else if (result == LosslessScalingService.ScaleResult.FocusFailed)
                {
                    if (elevatedMismatch)
                    {
                        lock (Gate) LosslessTriggeredGames.Add(game.Id);
                        ShowToast("小黄鸭以管理员身份运行，普通权限无法自动切回游戏开启插帧（请关闭小黄鸭的管理员启动）", warning: true);
                    }
                    else if (isFinalAttempt)
                    {
                        ShowToast($"未能切回游戏窗口开启小黄鸭插帧（{game.DisplayName}）", warning: true);
                    }
                }
                else if (result == LosslessScalingService.ScaleResult.ToggleFailed)
                {
                    if (elevatedMismatch)
                    {
                        lock (Gate) LosslessTriggeredGames.Add(game.Id);
                        ShowToast("小黄鸭以管理员身份运行，普通权限无法自动触发热键（请关闭小黄鸭的管理员启动，或以管理员运行 GameLocker）", warning: true);
                    }
                    else if (LosslessScalingService.IsFrameGenDisabledInSettings(item.LosslessProfile))
                    {
                        lock (Gate) LosslessTriggeredGames.Add(game.Id);
                        ShowToast("小黄鸭当前配置的帧生成为「关闭」，请在「参数」中开启 LSFG 后重试", warning: true);
                    }
                    else if (isFinalAttempt)
                    {
                        var hotkeyLabel = LosslessScalingService.ReadScaleHotkey().Label;
                        ShowToast($"未能自动开启小黄鸭插帧：请确认游戏为无边框窗口化，且热键 {hotkeyLabel} 未被占用", warning: true);
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[画面/小黄鸭] 自动开启异常 ({game.DisplayName})：{ex.Message}");
            }
            finally
            {
                lock (Gate)
                {
                    LosslessPendingGames.Remove(game.Id);
                    if (LosslessAttempts.TryGetValue(game.Id, out var cur))
                        LosslessAttempts[game.Id] = (cur.Count, Environment.TickCount64);
                }
            }
        });
    }

    private static async Task EnsureHdrEnabledAsync(Guid gameId, string gameName, nint hwnd)
    {
        lock (Gate)
        {
            if (!HdrPendingEnable.Add(gameId)) return;
        }
        try
        {
            await Task.Run(() =>
            {
                var state = WindowsHdrService.GetState(hwnd);
                if (!state.Available || !state.Supported || state.ForceDisabled)
                {
                    DebugLog.Write($"[画面/HDR] 跳过自动开启（{gameName}）：{state.Message}");
                    return;
                }
                if (state.Enabled)
                {
                    DebugLog.Write($"[画面/HDR] {gameName} 启动时 HDR 已开启，保持现状");
                    return;
                }
                var res = WindowsHdrService.SetHdr(true, hwnd);
                if (res.Ok)
                {
                    lock (Gate)
                    {
                        _hdrTurnedOnByUs = true;
                        _lastHdrHwnd = hwnd;
                    }
                    ShowToast($"已自动开启 HDR（{gameName}）");
                }
                else
                {
                    ShowToast(res.Message, warning: true);
                }
            });
        }
        finally
        {
            lock (Gate) HdrPendingEnable.Remove(gameId);
        }
    }

    private static async Task DisableHdrIfOwnedAsync()
    {
        nint hwnd;
        lock (Gate)
        {
            if (!_hdrTurnedOnByUs) return;
            _hdrTurnedOnByUs = false;
            hwnd = _lastHdrHwnd;
            _lastHdrHwnd = 0;
        }
        await Task.Run(() =>
        {
            var res = WindowsHdrService.SetHdr(false, hwnd);
            if (res.Ok)
                ShowToast("游戏已关闭，已自动关闭 HDR");
            else
                DebugLog.Write($"[画面/HDR] 自动关闭失败：{res.Message}");
        });
    }

    private static void ShowToast(string message, bool warning = false)
    {
        if (App.Main?.DispatcherQueue is { } dispatcher)
            dispatcher.TryEnqueue(() => FloatingToastService.Show(message, warning: warning));
    }
}
