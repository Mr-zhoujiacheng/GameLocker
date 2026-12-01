using GameLocker.Models;
using Microsoft.UI.Dispatching;

namespace GameLocker.Services;

/// <summary>
/// 底栏生命周期与占位协调。所有调用必须在 UI 线程。
/// 多显示器：每块目标屏各自持有一个底栏窗口并独立占位（逐屏镜像就是"目标屏 = 全部屏"）。
/// </summary>
internal static class DockHost
{
    /// <summary>一块屏上的底栏实例。</summary>
    private sealed class Bar
    {
        public required DockWindow Window { get; init; }
        public IntPtr Monitor { get; init; }
    }

    private static readonly List<Bar> Bars = [];
    internal static readonly DockActivationQueue WindowActions = new();
    private static DispatcherQueue? _inputQueue;
    private static DockWindow? _mouseOwner, _hoverOwner, _touchOwner;
    private static readonly DockTouchGesture Touch = new();
    private static bool _touchCard;
    private static long _touchStartedAt;
    // All press ownership is confined to the dock dispatcher.
    private static uint _nativePointer;
    private static bool _rawTouch;
    private static DirectTouch _lastRawTouch, _lastNativeTouch;

    private readonly record struct DirectTouch(int X, int Y, nint Surface, long StartedAt)
    {
        public bool Matches(int x, int y, nint surface, long startedAt) => Surface != 0 && Surface == surface
            && Math.Abs(StartedAt - startedAt) <= 65 && Math.Abs(X - x) <= 32 && Math.Abs(Y - y) <= 32;
    }

    private static async void QueuePromotedTouch(DockInputHook.PromotedGesture gesture)
    {
        // Give the physical contact paths a chance to finish before trying the fallback.
        await Task.Delay(80).ConfigureAwait(false);
        PostInput(() => UsePromotedTouchIfNeeded(gesture));
    }

    private static void UsePromotedTouchIfNeeded(DockInputHook.PromotedGesture gesture)
    {
        bool sameRawContact = _lastRawTouch.Matches(gesture.StartX, gesture.StartY, gesture.StartWindow, gesture.StartedAt);
        if (_nativePointer != 0 || Environment.TickCount64 - gesture.EndedAt > 500
            || _lastNativeTouch.Matches(gesture.StartX, gesture.StartY, gesture.StartWindow, gesture.StartedAt))
            return;
        if (sameRawContact && !_rawTouch) return; // Raw input already handled or canceled this tap.
        if (DockInputHook.SurfaceAt(gesture.StartX, gesture.StartY) != gesture.StartWindow) return;

        // Complete an outstanding raw press if only the compatibility release arrived.
        if (!sameRawContact)
        {
            // 上一次接触的抬起被前台切换吞掉了：先彻底放弃，再按新点击重新开始，
            // 否则 HID 侧会一直把之后每次点击当成"同一根手指在动"（点了没反应）。
            _rawTouch = false;
            TouchInputHook.AbandonOwner();
            TouchDown(gesture.StartX, gesture.StartY, gesture.StartWindow);
        }
        _rawTouch = false;
        if (Touch.Active) _touchStartedAt = gesture.StartedAt;
        TouchMove(gesture.FarthestX, gesture.FarthestY);
        if (!sameRawContact && Touch.Active && !Touch.Dragged && gesture.EndWindow == gesture.StartWindow
            && gesture.EndedAt - gesture.StartedAt >= DockWindow.HoldMilliseconds)
            _touchOwner?.HandleHold();
        TouchUp(gesture.EndX, gesture.EndY, gesture.EndWindow);
    }

    internal static bool TryBeginNativeTouch(uint pointerId, int x, int y, nint hwnd, long startedAt)
    {
        if (_nativePointer == pointerId) return false;
        if (_nativePointer != 0)
        {
            _nativePointer = 0;
            _rawTouch = false;
            CancelTouch();
        }
        bool sameRawContact = _lastRawTouch.Matches(x, y, hwnd, startedAt);
        if (sameRawContact && !_rawTouch) return false;

        // Reuse the live raw press if both routes saw this contact. A separate
        // primary pointer starts fresh even if the old release was lost.
        if (!sameRawContact || !Touch.Active) TouchDown(x, y, hwnd);
        _rawTouch = false;
        _nativePointer = Touch.Active ? pointerId : 0;
        if (_nativePointer != 0) _lastNativeTouch = new(x, y, hwnd, startedAt);
        return _nativePointer != 0;
    }

    internal static void MoveNativeTouch(uint pointerId, int x, int y)
    {
        if (_nativePointer == pointerId) TouchMove(x, y);
    }

    internal static void EndNativeTouch(uint pointerId, int x, int y)
    {
        if (_nativePointer != pointerId) return;
        _nativePointer = 0;
        TouchUp(x, y, DockInputHook.SurfaceAt(x, y));
    }

    internal static void CancelNativeTouch(uint pointerId)
    {
        if (_nativePointer != pointerId) return;
        _nativePointer = 0;
        CancelTouch();
    }

    private static void InitializeInput()
    {
        if (_inputQueue is not null) return;
        _inputQueue = DispatcherQueue.GetForCurrentThread();
        DockInputHook.LeftDown = (x, y, hwnd) => PostInput(() => MouseDown(x, y, hwnd), hwnd != 0 ? "按下" : null,
            onExpired: ResetMousePress);
        DockInputHook.LeftMove = (x, y) => PostInput(() => _mouseOwner?.MovePress(x, y), priority: DispatcherQueuePriority.High);
        DockInputHook.LeftUp = (x, y, hwnd) => PostInput(() =>
        {
            var owner = _mouseOwner;
            _mouseOwner = null;
            owner?.EndPress(x, y, hwnd);
        }, "抬起", onExpired: ResetMousePress);
        DockInputHook.Hover = QueueHover;
        DockInputHook.Trace = TraceInput;
        DockInputHook.PromotedTouch = QueuePromotedTouch;
        TouchInputHook.Down += (x, y) =>
        {
            var hwnd = DockInputHook.SurfaceAt(x, y);
            if (hwnd != 0) TraceInput($"raw down ({x},{y}) surface=0x{hwnd:X}");
            var timestamp = Environment.TickCount64;
            PostInput(() =>
            {
                if (_lastNativeTouch.Matches(x, y, hwnd, timestamp)
                    || (_nativePointer != 0 && timestamp <= _lastNativeTouch.StartedAt)) return;
                _nativePointer = 0;
                TouchDown(x, y, hwnd);
                _rawTouch = Touch.Active;
                if (_rawTouch) _lastRawTouch = new(x, y, hwnd, timestamp);
            });
        };
        TouchInputHook.Move += (x, y) => PostInput(() => { if (_rawTouch) TouchMove(x, y); });
        TouchInputHook.Up += (x, y) =>
        {
            var hwnd = DockInputHook.SurfaceAt(x, y);
            PostInput(() =>
            {
                if (!_rawTouch) return;
                _rawTouch = false;
                TouchUp(x, y, hwnd);
            });
        };
        TouchInputHook.Cancelled += () => PostInput(() =>
        {
            if (!_rawTouch) return;
            _rawTouch = false;
            CancelTouch();
        });
        DockInputHook.Start();
        TouchInputHook.Start();
        ShellRestartWatcher.TaskbarRecreated += OnTaskbarRecreated;
        ShellRestartWatcher.Start();
    }

    private static int _touchTraceRemaining = 160;

    // Temporary, bounded trace. Do not write files from an input hook or pointer callback.
    internal static void TraceInput(string text)
    {
        if (!DebugLog.Enabled || Interlocked.Decrement(ref _touchTraceRemaining) < 0) return;
        long tick = Environment.TickCount64;
        _inputQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
            DebugLog.Write($"[DockTap] t={tick} {text}"));
    }

    private static void ResetMousePress()
    {
        _mouseOwner?.CancelPress();
        _mouseOwner = null;
    }

    private static void PostInput(Action action, string? mouseEvent = null, Action? onExpired = null,
        DispatcherQueuePriority priority = DispatcherQueuePriority.Normal)
    {
        long queuedAt = onExpired is not null ? Environment.TickCount64 : 0;
        _inputQueue?.TryEnqueue(onExpired is not null ? DispatcherQueuePriority.High : priority, () =>
        {
            long started = Environment.TickCount64;
            long waited = started - queuedAt;
            try
            {
                // Do not replay stale presses/releases after a dispatcher stall.
                if (onExpired is not null && waited >= 750) onExpired();
                else action();
            }
            catch (Exception ex) { DebugLog.Write("[底栏] 输入处理失败：" + ex); }
            if (mouseEvent is null) return;
            long handled = Environment.TickCount64 - started;
            if (waited >= 150 || handled >= 100)
                DebugLog.Write($"[底栏] 鼠标{mouseEvent}延迟：排队 {waited}ms，处理 {handled}ms");
        });
    }

    // Mouse hover can arrive much faster than the UI renders. Queue only the latest sample.
    private static readonly object HoverLock = new();
    private static (int X, int Y, nint Hwnd) _latestHover;
    private static bool _hoverQueued;

    private static void QueueHover(int x, int y, nint hwnd)
    {
        lock (HoverLock)
        {
            _latestHover = (x, y, hwnd);
            if (_hoverQueued) return;
            _hoverQueued = true;
        }
        PostInput(() =>
        {
            (int X, int Y, nint Hwnd) point;
            lock (HoverLock)
            {
                point = _latestHover;
                _hoverQueued = false;
            }
            if (Touch.Active || _mouseOwner is not null) return;
            var next = FindWindow(point.Hwnd);
            if (_hoverOwner != next) _hoverOwner?.HoverAt(point.X, point.Y, overDock: false);
            // 从图标移到预览卡后继续跟踪，直到鼠标也离开卡片。
            _hoverOwner = next ?? (DockPreviewHost.Contains(point.X, point.Y) ? _hoverOwner : null);
            next?.HoverAt(point.X, point.Y, overDock: true);
            if (DockPreviewHost.OwnsWindow(point.Hwnd)) DockPreviewHost.HoverAt(point.X, point.Y);
        });
    }

    private static DockWindow? FindWindow(nint hwnd) => hwnd == 0 ? null
        : Bars.FirstOrDefault(bar => bar.Window.Hwnd == hwnd)?.Window;

    private static void MouseDown(int x, int y, nint hwnd)
    {
        if (Touch.Active && hwnd == 0) return;
        CancelTouch();
        _mouseOwner?.CancelPress();
        _mouseOwner = FindWindow(hwnd);
        PreparePress(x, y, _mouseOwner);
        _mouseOwner?.BeginPress(x, y, touch: false);
    }

    private static void TouchDown(int x, int y, nint hwnd)
    {
        // A touch contact is authoritative. A previous compatibility-mouse release can be
        // lost when the foreground target changes; never let that stale press suppress taps.
        if (_mouseOwner is { } staleMouseOwner)
        {
            staleMouseOwner.CancelPress();
            _mouseOwner = null;
        }
        CancelTouch();
        var owner = FindWindow(hwnd);
        _touchCard = owner is null && DockPreviewHost.BeginTouch(x, y);
        if (_touchCard) ClearGamepadSelection();
        else PreparePress(x, y, owner);
        if (_mouseOwner is not null) return; // The active mouse press owns the dock until it is released.
        if (!_touchCard && owner?.BeginPress(x, y, touch: true) != true) return;
        _touchOwner = owner;
        _touchStartedAt = Environment.TickCount64;
        Touch.Begin(x, y, owner?.Scale ?? DockPreviewHost.TouchScale);
    }

    private static void TouchMove(int x, int y)
    {
        if (!Touch.Update(x, y)) return;
        if (_touchCard)
        {
            DockPreviewHost.CancelTouch();
            _touchCard = false;
        }
        _touchOwner?.MovePress(x, y, forceDrag: true);
    }

    private static void TouchUp(int x, int y, nint hwnd)
    {
        if (Touch.Active || hwnd != 0) TraceInput($"touch up ({x},{y}) surface=0x{hwnd:X} active={Touch.Active} raw={_rawTouch} pointer={_nativePointer}");
        if (!Touch.Active) return;
        TouchMove(x, y); // Some hardware only supplies the final position in the release report.
        if (_touchOwner is not null && Touch.Dragged
            && GameSwipeService.TryHideDockFromBar(Touch.StartX, Touch.StartY, x, y, Environment.TickCount64 - _touchStartedAt))
        {
            CancelTouch();
            return;
        }
        if (_touchCard) DockPreviewHost.TapTouch(Touch.StartX, Touch.StartY, x, y);
        var owner = _touchOwner;
        _touchOwner = null;
        _touchCard = false;
        Touch.Cancel();
        // 抬起时 WindowFromPoint 可能已经落到别的窗口上（前台刚被切走、预览/弹层盖住一角），
        // 但这次接触明确是落在这条底栏上的：用底栏自己的句柄兜底，否则这次点击会被静默丢掉。
        owner?.EndPress(x, y, hwnd != 0 ? hwnd : owner.Hwnd);
    }

    private static void CancelTouch()
    {
        if (_touchCard) DockPreviewHost.CancelTouch();
        _touchCard = false;
        Touch.Cancel();
        _touchOwner?.CancelPress();
        _touchOwner = null;
    }

    private static void PreparePress(int x, int y, DockWindow? owner)
    {
        ClearGamepadSelection();
        if (DockPopupWindow.IsOpen && !DockPopupWindow.Contains(x, y) && owner?.IsOpenFolderAnchorAt(x, y) != true)
            DockPopupWindow.HideCurrent();
        if (DockPreviewHost.IsVisible && !DockPreviewHost.Contains(x, y)) DockPreviewHost.Hide();
        foreach (var bar in Bars)
        {
            if (bar.Window == owner) owner.CancelFolderLoadUnlessAnchorAt(x, y);
            else bar.Window.PressOutside();
        }
    }

    private static nint[] _inputMonitors = [];

    private static void PublishInputWindows()
    {
        Volatile.Write(ref _inputMonitors, Bars.Select(bar => bar.Monitor).ToArray());
        DockInputHook.SetWindows(Bars.Select(bar => bar.Window.Hwnd).ToArray());
    }

    internal static bool HasBarOn(nint monitor) => monitor != 0
        && Array.IndexOf(Volatile.Read(ref _inputMonitors), monitor) >= 0;

    public static bool IsVisible => SettingsService.Current.SystemEnabled && Bars.Count > 0;

    internal static void RefreshItems()
    {
        foreach (var bar in Bars) _ = bar.Window.RefreshItemsAsync();
    }

    /// <summary>
    /// 开始菜单模式：底栏与启动器绑定——启动器呼出就展开，收起就自动隐藏，
    /// 不再常驻在桌面底部。必须在 UI 线程调用。
    /// </summary>
    private static bool LauncherBound => SettingsService.Current.SystemEnabled && SettingsService.Current.StartMenuMode;

    /// <summary>
    /// 实际生效的"自动隐藏"：只听用户设置。
    /// 以前这里额外把 <see cref="LauncherBound"/> 也算进去，导致用户关掉自动隐藏后底栏仍然会缩成一条，
    /// 触摸点时第一下只能把它"顶"出来（窗口移动 + 重新布局），点不到图标——表现为"点一次没反应，要反复点"。
    /// </summary>
    private static bool EffectiveAutoHide => SettingsService.Current.DockAutoHide;

    public static async Task InitializeAsync()
    {
        StagingService.ClearOnStartup();
        InitializeInput();
        // 手柄操作底栏（DPad/LB/RB 选择、A 打开、Y 弹出窗口卡片）只订阅一次
        DockGamepad.Initialize();
        await ApplyAsync();
    }

    /// <summary>
    /// 把一次手柄按键交给底栏。多屏时只投给主屏那条（没有主屏就用第一条），
    /// 返回 false 表示没有任何底栏接受这次按键。
    /// </summary>
    public static bool HandleGamepad(GamepadButtons buttons)
    {
        if (!IsVisible) return false;
        var primary = Monitors.Primary().Handle;
        var bar = Bars.FirstOrDefault(b => b.Monitor == primary) ?? Bars[0];
        try
        {
            return bar.Window.HandleGamepad(buttons);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[底栏] 手柄处理失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>撤掉手柄选中框（启动器呼出、底栏重建等时机）。</summary>
    public static void ClearGamepadSelection()
    {
        foreach (var bar in Bars)
        {
            try { bar.Window.ClearGamepadSelection(); } catch { }
        }
    }

    /// <summary>
    /// 手柄呼出组合键：把自动隐藏收起的底栏亮出来；底栏被关掉或还没建时按当前设置补建一次。
    /// 必须在 UI 线程调用。
    /// </summary>
    public static async Task SummonAsync()
    {
        if (App.Main?.IsExiting == true || !SettingsService.Current.SystemEnabled) return;
        if (_gameMode) _revealedInGame = true;
        if (Bars.Count == 0) await ApplyAsync();
        if (!SettingsService.Current.SystemEnabled || (_gameMode && !_revealedInGame)) return;
        foreach (var bar in Bars)
        {
            try
            {
                if (_gameMode) bar.Window.AutoHide = false;
                // 先把展开位置摆好再显示：底栏被整体藏起来时窗口还停在上次的位置，
                // 直接显示会在底部先闪一下边条。
                bar.Window.Reveal();
                bar.Window.SetVisible(true);
            }
            catch (Exception ex) { DebugLog.Write("[底栏] 呼出失败：" + ex.Message); }
        }
        // 启动器在屏幕上时，底栏不抢前台：把启动器重新提到最前（只有按呼出组合键才切换）
        if (App.Main?.Visible == true) App.Main.RaiseAboveDock();
    }

    /// <summary>
    /// 开始菜单模式：启动器呼出 → 底栏跟着展开（不是鼠标悬停触发的，是绑定关系）。
    /// 必须在 UI 线程调用。
    /// </summary>
    public static void RevealWithLauncher()
    {
        if (!LauncherBound || _gameMode || App.Main?.IsExiting == true) return;
        if (Bars.Count == 0)
        {
            // 底栏还没建（刚启动/刚打开系统）：建好后再补一次展开
            _ = RevealWithLauncherAfterApplyAsync();
            return;
        }
        foreach (var bar in Bars)
        {
            try
            {
                // 关掉自动隐藏：展开用瞬时落位（不播滑入，下面的布局要按最终上沿留高度），
                // 同时避免点启动器磁贴被当成"点到底栏外面"而把底栏收掉
                bar.Window.AutoHide = false;
                bar.Window.Reveal();
                bar.Window.SetVisible(true);
            }
            catch (Exception ex) { DebugLog.Write("[底栏] 跟随启动器展开失败：" + ex.Message); }
        }
        Relayout();
        // 跟随启动器展开后同样把启动器留在最前
        if (App.Main?.Visible == true) App.Main.RaiseAboveDock();
    }

    private static async Task RevealWithLauncherAfterApplyAsync()
    {
        await ApplyAsync();
        RevealWithLauncher();
    }

    /// <summary>开始菜单模式：启动器收起 → 底栏自动隐藏（留边缘触发带，靠呼出组合键/悬停再展开）。</summary>
    public static void CollapseWithLauncher()
    {
        if (!LauncherBound || _gameMode) return;
        // 用户关掉「自动隐藏」时底栏永不隐藏：开始菜单模式只跟随展开，不跟随收起
        if (!EffectiveAutoHide) return;
        foreach (var bar in Bars)
        {
            try
            {
                bar.Window.AutoHide = true;   // 回到自动隐藏：收起动画 + 边缘悬停可再呼出
                bar.Window.Collapse();
            }
            catch (Exception ex) { DebugLog.Write("[底栏] 跟随启动器收起失败：" + ex.Message); }
        }
    }

    /// <summary>游戏内手势下滑：把展开的底栏收回去。必须在 UI 线程调用。</summary>
    public static void CollapseAll()
    {
        foreach (var bar in Bars)
        {
            try { bar.Window.Collapse(); }
            catch (Exception ex) { DebugLog.Write("[底栏] 收起失败：" + ex.Message); }
        }
    }

    /// <summary>
    /// 游戏内手势下滑：底栏彻底隐藏（连收起后那条边线也不留），下次手势再呼出。
    /// 必须在 UI 线程调用。
    /// </summary>
    public static void HideForGame()
    {
        _revealedInGame = false;
        foreach (var bar in Bars)
        {
            try { bar.Window.HideCompletely(); }
            catch (Exception ex) { DebugLog.Write("[底栏] 隐藏失败：" + ex.Message); }
        }
    }

    /// <summary>底栏彻底隐藏后复位"游戏内已呼出"状态（否则手柄会继续被底栏接管）。</summary>
    private static void OnBarHiddenCompletely()
    {
        if (_gameMode) _revealedInGame = false;
    }

    private static volatile bool _gameMode;
    private static volatile bool _revealedInGame;

    /// <summary>游戏态底栏已被显式呼出且当前配置仍启用。</summary>
    public static bool GamepadInputRevealed => _gameMode && _revealedInGame && IsVisible;

    /// <summary>当前是否处在"游戏里"（底栏默认彻底隐藏，靠手势呼出）。</summary>
    public static bool GameMode => _gameMode;

    /// <summary>
    /// 进出游戏：进游戏把底栏整个藏起来（不留边线，避免盖住游戏底部），
    /// 离开游戏再按「自动隐藏」设置恢复——开着就收起，关着就展开。必须在 UI 线程调用。
    /// </summary>
    public static void SetGameMode(bool inGame)
    {
        if (_gameMode == inGame) return;
        _gameMode = inGame;
        _revealedInGame = false;
        foreach (var bar in Bars)
        {
            try
            {
                if (inGame)
                {
                    bar.Window.SetVisible(false);
                }
                else
                {
                    bar.Window.SetVisible(true);
                    bar.Window.AutoHide = EffectiveAutoHide;
                }
            }
            catch (Exception ex) { DebugLog.Write("[底栏] 游戏态切换失败：" + ex.Message); }
        }
        Relayout();
    }

    private static readonly SemaphoreSlim ApplyGate = new(1);
    private static bool _displayChangeQueued;

    private static void OnTaskbarRecreated() => PostInput(() =>
    {
        if (App.Main?.IsExiting != true) Relayout();
    });

    internal static void DisplayChanged()
    {
        if (_displayChangeQueued || App.Main?.IsExiting == true) return;
        _displayChangeQueued = true;
        PostInput(async () =>
        {
            try { await ApplyAsync(); }
            catch (Exception ex) { DebugLog.Write("[底栏] 显示器变更处理失败：" + ex); }
            finally { _displayChangeQueued = false; }
        });
    }

    /// <summary>按当前设置重建底栏（开关、尺寸、图标、目标屏幕）。</summary>
    public static async Task ApplyAsync()
    {
        await ApplyGate.WaitAsync();
        try { await ApplyCoreAsync(); }
        finally { ApplyGate.Release(); }
    }

    private static async Task ApplyCoreAsync()
    {
        if (App.Main?.IsExiting == true) return;
        var settings = SettingsService.Current;

        TaskbarControl.Apply(settings.SystemEnabled ? settings.DockTaskbarMode : 0);
        if (!settings.SystemEnabled)
        {
            _revealedInGame = false;
            CloseAll();
            return;
        }

        var targets = ResolveTargets(settings);

        // 关掉不再需要的屏
        for (var i = Bars.Count - 1; i >= 0; i--)
        {
            if (targets.Any(m => m.Handle == Bars[i].Monitor)) continue;
            var bar = Bars[i];
            Bars.RemoveAt(i);
            RemoveBar(bar);
        }
        PublishInputWindows();

        // 为新出现的屏建窗口
        foreach (var monitor in targets)
        {
            if (App.Main?.IsExiting == true || !SettingsService.Current.SystemEnabled) return;
            var existing = Bars.FirstOrDefault(b => b.Monitor == monitor.Handle);
            if (existing is not null)
            {
                existing.Window.AvailableWidth = monitor.Work.Right - monitor.Work.Left;
                existing.Window.AutoHide = EffectiveAutoHide && !_revealedInGame;
                await existing.Window.ApplySettingsAsync();
                continue;
            }

            var window = new DockWindow { AvailableWidth = monitor.Work.Right - monitor.Work.Left };
            window.LayoutInvalidated = Relayout;
            window.CollapsedChanged = Relayout;
            window.HiddenCompletely = OnBarHiddenCompletely;
            window.AutoHide = EffectiveAutoHide && !_revealedInGame;

            Bars.Add(new Bar { Window = window, Monitor = monitor.Handle });
            PublishInputWindows();
            await window.ApplySettingsAsync();
        }

        if (App.Main?.IsExiting == true || !SettingsService.Current.SystemEnabled) return;
        Relayout();
        foreach (var bar in Bars) bar.Window.SetVisible(!_gameMode || _revealedInGame);
    }

    /// <summary>按设置决定要挂在哪几块屏上。</summary>
    private static List<MonitorInfo> ResolveTargets(AppSettings settings)
    {
        var all = Monitors.All();
        DebugLog.Write($"[底栏] 显示器数={all.Count} mode={settings.DockMonitorMode}");
        if (all.Count == 0) return [];

        return settings.DockMonitorMode switch
        {
            // 1 = 跟随鼠标所在屏
            1 => [Monitors.UnderCursor()],
            // 2 = 指定屏
            2 => [all[Math.Clamp(settings.DockMonitorIndex, 0, all.Count - 1)]],
            // 3 = 逐屏镜像
            3 => all,
            // 0 = 主屏
            _ => [all.FirstOrDefault(m => m.Primary, all[0])]
        };
    }

    /// <summary>重新摆放每块屏上的底栏。底栏始终是浮层，不注册 AppBar、不占工作区。</summary>
    public static void Relayout()
    {
        foreach (var bar in Bars)
        {
            var window = bar.Window;
            var height = window.PreferredHeight;
            var hwnd = window.Hwnd;
            if (hwnd == IntPtr.Zero) continue;

            var rect = AppBarHost.EdgeRect(hwnd, AppBarHost.EdgeBottom, height, bar.Monitor);

            var available = Math.Max(1, rect.Right - rect.Left);
            window.AvailableWidth = available;
            var width = Math.Min(window.PreferredWidth, available);
            var x = rect.Left + (rect.Right - rect.Left - width) / 2;
            var scale = window.Scale;
            var topbarAtBottom = TopTaskbarMode.IsActive && TopTaskbarMode.Edge == TaskbarEdge.Bottom;
            // 工作区底边 + 任务栏厚度 = 显示器物理底边
            var monitorBottom = rect.Bottom + (int)Math.Round(TopTaskbarMode.HeightDip * scale);
            var y = window.IsCollapsed
                ? (topbarAtBottom
                    ? monitorBottom - (int)Math.Round(DockWindow.RevealDip * scale)
                    : rect.Bottom - (int)Math.Round(DockWindow.RevealDip * scale))
                : rect.Bottom - height - (int)Math.Round(8 * scale);
            DebugLog.Write($"[底栏] layout rectBottom={rect.Bottom} scale={scale} collapsed={window.IsCollapsed} monitorBottom={monitorBottom} y={y} h={height}");

            window.MoveToAnimated(x, y, width, height);
        }
    }

    /// <summary>下载模式等全屏遮罩期间挂起：隐藏窗口但不销毁。</summary>
    public static void Suspend(bool suspended)
    {
        foreach (var bar in Bars) bar.Window.SetVisible(!suspended && (!_gameMode || _revealedInGame));
        if (!suspended) Relayout();
    }

    public static void Shutdown()
    {
        ShellRestartWatcher.TaskbarRecreated -= OnTaskbarRecreated;
        TaskbarControl.Shutdown();
        CloseAll();
    }

    private static void CloseAll()
    {
        WindowActions.Cancel();
        CancelTouch();
        foreach (var bar in Bars) RemoveBar(bar);
        Bars.Clear();
        PublishInputWindows();
    }

    private static void RemoveBar(Bar bar)
    {
        if (_touchOwner == bar.Window) CancelTouch();
        if (_mouseOwner == bar.Window) _mouseOwner = null;
        if (_hoverOwner == bar.Window) _hoverOwner = null;
        try
        {
            bar.Window.SetVisible(false);
            // 必须真正 Close：只隐藏的话窗口对象仍然存活，WinUI 会认为还有窗口而让进程退不掉
            bar.Window.Close();
        }
        catch (Exception ex) { DebugLog.Write("[底栏] 关闭底栏窗口失败：" + ex.Message); }
    }
}
