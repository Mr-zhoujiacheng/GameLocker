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
        var settings = SettingsService.Current;
        Gamepad.SetGameLibrarySummonCombo(settings.GameLibraryEnabled ? settings.GameLibrarySummonCombo : GamepadButtons.None);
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
        if (_inGameLibrary && _shown && IsLauncherForeground) return;
        var foregroundBeforeSummon = LaunchService.Foreground;
        if (!_inGameLibrary)
        {
            if (!GameLibraryFrame.NavigateToType(typeof(GameLibraryPage), null, new FrameNavigationOptions
            {
                IsNavigationStackEnabled = false,
                TransitionInfoOverride = new SuppressNavigationTransitionInfo()
            })) return;
            SetGameLibraryActive(true);
        }
        if (GameLibraryFrame.Content is GameLibraryPage page)
            page.PrepareForSummon(foregroundBeforeSummon);
        ShowFromTray();
    }

    internal void DismissGameLibrary(GameLibraryPage page)
    {
        if (_exiting || !_shown || !IsCurrentPage(page)) return;
        _dismissingGameLibrary = true;
        GameLibraryFrame.IsHitTestVisible = false;
        HideToTray();
    }

    private void SetGameLibraryActive(bool active)
    {
        if (_inGameLibrary == active) return;
        StopMoveAnimation();
        _summonPending = false;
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
            GameLibraryFrame.Content = null;
            var restoreFullscreen = _restoreFullscreenAfterGameLibrary;
            _restoreFullscreenAfterGameLibrary = false;
            if (restoreFullscreen && !SettingsService.Current.StartMenuMode && !_fullscreen) ToggleFullscreen();
            else ApplySidebarLayout();
        }
    }

    internal void ShowLauncherFromTray()
    {
        if (_exiting) return;
        if (_inGameLibrary) ShowMainPage();
        ShowFromTray();
    }
}
