using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace GameLocker;

public sealed partial class MainWindow
{
    private bool _gameLibrarySideConflict;
    private bool _dismissingGameLibrary;
    private int _edgeRequest;
    private int _parkedLibraryVersion;

    // UI 忙时只执行最后一次滑入意图，不积压过期的导航、激活和布局操作。
    private void QueueEdgeSummon(SummonPage page)
    {
        var request = Interlocked.Increment(ref _edgeRequest);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_exiting || request != Volatile.Read(ref _edgeRequest) || LibraryInputBlocked) return;
            try
            {
                if (page == SummonPage.Library)
                {
                    if (GameLibraryEdgeAvailable && (!_inGameLibrary || !_shown || !IsLauncherForeground))
                        ShowFromTray(SummonPage.Library);
                }
                else if (SettingsService.Current.EdgeGestureSummon && (_inGameLibrary || !_shown || !IsLauncherForeground))
                    ShowLauncherFromTray();
            }
            catch (Exception ex) { DebugLog.Write($"[边缘切换] {page} {ex}"); }
        });
    }
    private MsiClawButton? _clawButton;
    private readonly MsiClawSession _clawSession = new();
    internal MsiClawButton.State ClawButtonStatus { get; private set; }
    private Frame Root => _inGameLibrary ? GameLibraryFrame : LauncherFrame;

    private DockSide LauncherDockSideForLibrary => SettingsService.Current.StartMenuMode
        ? StartMenuEdge() switch
        {
            SummonEdge.Left => DockSide.Left,
            SummonEdge.Right => DockSide.Right,
            _ => DockSide.Center
        }
        : SettingsService.Current.SidebarSide;

    internal (DockSide Side, bool Conflict) GameLibraryDockPosition => GameLibrarySummonSettings.ResolveSide(
        SettingsService.Current.GameLibraryDockSide, LauncherDockSideForLibrary);

    internal bool IsGameLibrarySideAvailable(GameLibrarySide side) =>
        !GameLibrarySummonSettings.ResolveSide(side, LauncherDockSideForLibrary).Conflict;

    private static bool WantsGameLibraryEdge(AppSettings settings) =>
        settings.GameLibraryEnabled && settings.GameLibraryEdgeSummon;

    internal bool GameLibraryEdgeAvailable => _edgePolicyReady && WantsGameLibraryEdge(SettingsService.Current)
        && !GameLibraryDockPosition.Conflict;

    private SummonEdge LauncherGestureEdge()
    {
        if (SettingsService.Current.StartMenuMode) return StartMenuEdge();
        if (_fullscreen || (_inGameLibrary && _restoreFullscreenAfterGameLibrary)) return SummonEdge.Top;
        return SettingsService.Current.SidebarSide switch
        {
            DockSide.Left => SummonEdge.Left,
            DockSide.Right => SummonEdge.Right,
            _ => SummonEdge.Top
        };
    }

    internal void SyncGameLibraryGamepad()
    {
        SyncClawButton();
        ApplyCardCombo();
    }

    private void ApplyCardCombo()
    {
        var settings = SettingsService.Current;
        Gamepad.SetGameLibrarySummonCombo(settings.GameLibraryEnabled && ClawButtonStatus != MsiClawButton.State.Listening
            ? settings.GameLibrarySummonCombo : GamepadButtons.None);
    }

    internal void SyncClawButton(bool retry = false)
    {
        if (!MsiClawButton.Supported || _exiting) return;
        var settings = SettingsService.Current;
        if (_clawButton is null)
        {
            _clawButton = new MsiClawButton(() => DispatcherQueue.TryEnqueue(OnClawButton));
            PowerResumeWatcher.Resumed += ReconnectClawButton;
        }
        var enabled = settings.GameLibraryEnabled && settings.DeviceButtonActive;
        try { _clawButton.ReceiveFromHelper(enabled); }
        catch (Exception ex)
        {
            DebugLog.Write("[Claw 键] 无法建立按键信号 " + ex.Message);
            _clawSession.SetEnabled(false);
            ClawButtonStatus = MsiClawButton.State.Failed;
            if (Root.Content is GameLibrarySettingsPage page) page.UpdateClawButton();
            return;
        }
        _clawSession.SetEnabled(enabled, retry);
        if (!enabled) KeyboardHook.CenterGuard.Cancel();
        RefreshClawButtonStatus();
    }

    private void ReconnectClawButton() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_exiting) return;
        _clawSession.Reconnect();
    });

    private void RefreshClawButtonStatus()
    {
        if (_clawButton is null) return;
        var state = _clawSession.Current;
        if (ClawButtonStatus == state) return;
        ClawButtonStatus = state;
        ApplyCardCombo();
        DebugLog.Write($"[Claw 键] 接管状态={state}");
        if (Root.Content is GameLibrarySettingsPage page) page.UpdateClawButton();
    }

    private void OnClawButton()
    {
        var settings = SettingsService.Current;
        if (_exiting || !settings.GameLibraryEnabled || !settings.DeviceButtonActive
            || _clawSession.Current != MsiClawButton.State.Listening) return;
        var foreground = GetForegroundWindow();
        var now = Environment.TickCount64;
        var prior = KeyboardHook.CenterGuard.Begin(foreground, now);
        var conflict = KeyboardHook.CenterGuard.TrySuppress(foreground, now);
        DebugLog.Write($"[Claw 键] 左键触发 前台={foreground} 原厂面板={conflict} 卡包={_inGameLibrary && _shown}");
        if (conflict && prior != 0 && !_shown && IsWindowVisibleForLaunch(prior) && !IsIconic(prior))
            SetForegroundWindow(prior);
        SummonGameLibrary();
    }

    private bool RestoreCardAfterCenter(nint foreground)
    {
        if (!_shown || !_inGameLibrary || _clawButton is null ||
            !KeyboardHook.CenterGuard.TrySuppress(foreground, Environment.TickCount64)) return false;
        if (GetForegroundWindow() == foreground) SetForegroundWindow(_hwnd);
        return true;
    }

    internal async Task SetGameLibraryEnabledAsync(bool enabled)
    {
        var settings = SettingsService.Current;
        var previous = settings.GameLibraryEnabled;
        try { SettingsService.Update(s => s.GameLibraryEnabled = enabled); }
        catch { settings.GameLibraryEnabled = previous; throw; }
        SyncGameLibraryGamepad();
        SyncEdgeGesture();

        var wantsPolicy = settings.EdgeGestureSummon || WantsGameLibraryEdge(settings);
        if (wantsPolicy != _edgePolicyReady && !await ApplyEdgeGesturePreferencesAsync(null, null))
            FloatingToastService.Show(EdgeGesturePolicyError ?? "边缘呼出暂不可用，请在设置中重试。", warning: true);
        if (enabled) SummonGameLibrary();
    }

    internal void SummonGameLibrary()
    {
        if (_exiting || !SettingsService.Current.GameLibraryEnabled || IsCapturingNow()) return;
        if (TryReturnFromLibrary()) return;
        ShowFromTray(SummonPage.Library);
    }

    private bool PrepareGameLibraryForSummon(nint foregroundBeforeSummon)
    {
        if (!_inGameLibrary)
        {
            if (GameLibraryFrame.Content is not GameLibraryPage &&
                !GameLibraryFrame.NavigateToType(typeof(GameLibraryPage), null, new FrameNavigationOptions
            {
                IsNavigationStackEnabled = false,
                TransitionInfoOverride = new SuppressNavigationTransitionInfo()
            })) return false;
            SetGameLibraryActive(true);
        }
        if (GameLibraryFrame.Content is GameLibraryPage page)
            page.PrepareForSummon(foregroundBeforeSummon);
        return true;
    }

    internal void DismissGameLibrary(GameLibraryPage page, bool controllerBack)
    {
        if (_exiting || !_shown || !IsCurrentPage(page)) return;
        if (controllerBack && TryResumeOnLibraryBack()) return;
        CloseLibraryPanel(animate: true);
    }

    private bool LibraryInputBlocked => IsCapturingNow() || Root.Content is GameLibraryPage { HasOpenDialog: true };

    private void CloseLibraryPanel(bool animate)
    {
        _dismissingGameLibrary = true;
        GameLibraryFrame.IsHitTestVisible = false;
        HideToTray(animate);
    }

    private void SetGameLibraryActive(bool active)
    {
        if (_inGameLibrary == active) return;
        StopMoveAnimation();
        _summonPending = false;
        ++_parkedLibraryVersion;
        _dismissingGameLibrary = false;
        _inGameLibrary = active;
        GameLibraryFrame.IsHitTestVisible = true;
        LauncherFrame.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        GameLibraryFrame.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        ResetPageInput();

        if (active)
        {
            (LauncherFrame.Content as MainPage)?.SetBackground(true);
            _restoreFullscreenAfterGameLibrary = _fullscreen;
            _preparingSummon = CanAnimateSummon;
            try
            {
                if (_fullscreen) ToggleFullscreen();
                else ApplySidebarLayout();
            }
            finally { _preparingSummon = false; }
        }
        else
        {
            // 左右连续切换时保留已测量的游戏列表。详情页仍按原流程释放卡片资源。
            if (_shown && _summoning && GameLibraryFrame.Content is GameLibraryPage page && page.ParkLibraryGrid())
                _ = ReleaseParkedLibraryAsync(page, _parkedLibraryVersion);
            else GameLibraryFrame.Content = null;
            var restoreFullscreen = _restoreFullscreenAfterGameLibrary;
            _restoreFullscreenAfterGameLibrary = false;
            if (restoreFullscreen && !SettingsService.Current.StartMenuMode && !_fullscreen) ToggleFullscreen();
            else ApplySidebarLayout();
        }
    }

    private async Task ReleaseParkedLibraryAsync(GameLibraryPage page, int version)
    {
        await Task.Delay(3000);
        if (_exiting || _inGameLibrary || version != _parkedLibraryVersion) return;
        if (ReferenceEquals(GameLibraryFrame.Content, page)) GameLibraryFrame.Content = null;
    }

    internal void ShowLauncherFromTray() => ShowFromTray(SummonPage.Launcher);
}
