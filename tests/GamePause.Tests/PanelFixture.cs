// 用测试窗口状态代替 WinUI 桌面。进程句柄、前台监测服务和面板交接逻辑均来自主项目。
namespace GameLocker
{
    public sealed partial class MainWindow
    {
        private bool _shown, _routing, _inGameLibrary, _dismissingGameLibrary, _activateXboxHomeAfterHide;
        private bool IsInXboxBigScreen => false;
        internal bool LibraryInputBlocked { get; set; }
        internal bool CardShown => _shown && _inGameLibrary;
        internal bool InLibrary => _inGameLibrary;
        internal sealed record TestXboxHome(nint Hwnd, bool IsWindowForeground, bool IsClosed = false, bool IsHomePage = true, Guid? SelectedGameId = null);
        internal TestXboxHome? XboxHome { get; set; }
        private TestXboxHome? _xboxHomeWindow => XboxHome;
        internal bool ReopenCurrent() => PreparePanelInput(SummonPage.Current);
        internal bool HasPreferredSource => _preferredSummonSource != 0;
        internal bool TryLibraryBack(bool animate = false) => TryResumeOnLibraryBack(animate);
        internal bool TryLauncherBack(bool animate = true) => TryResumeOnLauncherBack(animate);
        internal bool SwipeBackCard() => TryReturnFromLibrary(animate: true);

        private void CloseLibraryPanel(bool animate)
        {
            _dismissingGameLibrary = true;
            HideToTray(animate);
            _inGameLibrary = false;
            _dismissingGameLibrary = false;
        }

        internal void PressCardKey()
        {
            if ((!_shown || !_inGameLibrary) && BlockLibraryOnXboxHome()) return;
            if (!TryReturnFromLibrary()) Open(library: true);
        }
        private readonly bool _exiting = false;
        private readonly nint _hwnd = 1;
        private static bool IsIconic(nint _) => false;
        private static bool IsWindowVisibleForLaunch(nint _) => true;
        private bool IsLauncherForeground { get; set; }
        internal nint? SimulatedForeground { get; set; }
        private nint GetForegroundWindow() => IsLauncherForeground ? _hwnd : SimulatedForeground ?? Services.GameLibrarySessions.Target?.Window ?? 0;
        internal nint CardSource { get; private set; }
        internal bool ActivateDuringNavigation { get; set; }
        internal bool NavigationFails { get; set; }
        private bool PrepareGameLibraryForSummon(nint source)
        {
            if (NavigationFails) return false;
            CardSource = source;
            _inGameLibrary = true;
            if (ActivateDuringNavigation) IsLauncherForeground = true;
            return true;
        }
        private void ShowMainPage() => _inGameLibrary = false;
        private void SetGamepadRouting(bool enabled) => _routing = enabled;
        internal bool Routing => _routing;
        internal Services.AutomaticGamePause? Overlay { get; private set; }
        internal bool OverlayFails { get; set; }
        private bool IsPauseOverlayForeground { get; set; }
        private bool SyncPauseOverlay(Services.AutomaticGamePause pause, bool activate = false)
        {
            if (OverlayFails) return false;
            Overlay = pause;
            if (activate)
            {
                IsLauncherForeground = false;
                IsPauseOverlayForeground = true;
            }
            return true;
        }
        private void HidePauseOverlay()
        {
            Overlay = null;
            IsPauseOverlayForeground = false;
        }
        private void HideToTray(bool animate) => Hide();
        internal nint ReturnedFocus { get; private set; }
        private static bool OwnsPauseWindow(Services.AutomaticGamePause pause) => pause.Window == Services.GameLibrarySessions.Target?.Window;
        private void SetForegroundWindow(nint window) => ReturnedFocus = window;
        internal bool WaitingForFocus => _awaitingPanelFocus;
        internal bool InFocusProtection => IsInSummonFocusProtection;
        internal bool CanReclaimFocus(nint foreground, bool pointerDown = false) => ShouldReclaimSummonFocus(foreground, pointerDown);
        internal void RecordReclaimAttempt() => ++_summonReclaimCount;
        internal readonly TestPad Gamepad = new();
        internal sealed class TestPad { public Services.GamepadButtons Current; }

        internal void Open(bool library = false, nint preferredSource = 0)
        {
            _preferredSummonSource = preferredSource;
            if (!PreparePanelInput(library ? SummonPage.Library : SummonPage.Launcher)) return;
            _shown = true;
            SyncPanelInput();
        }

        internal void Focus(bool focused)
        {
            IsLauncherForeground = focused;
            if (focused) IsPauseOverlayForeground = false;
            SyncPanelInput();
        }

        internal void Hide()
        {
            _shown = false;
            SetGamepadRouting(false);
            ReturnPanelInput();
        }
    }
}

namespace GameLocker.Services
{
    internal enum GamepadButtons { None, B }
    internal static class LaunchService
    {
        internal sealed record PauseTarget(Guid? GameId, nint Window, int Pid, long Started, bool IsOnline = false, string? OnlineReason = null);
    }
    internal sealed class SettingsService
    {
        internal static SettingsService Current { get; } = new();
        internal bool PauseGameOnSummon { get; set; }
    }
    internal static class GameLibrarySessions
    {
        internal static LaunchService.PauseTarget? Target;
        internal static LaunchService.PauseTarget? FindPauseTarget(nint window) => Target?.Window == window ? Target : null;
    }
    internal static class GamepadRemapService { internal static void ReleaseAllHeld() { } }
    internal static class DebugLog { internal static void Write(string text) => Console.WriteLine(text); }
    internal static class FloatingToastService
    {
        internal static string? LastInfo;
        internal static void Show(string text, bool warning)
        {
            if (warning) throw new Exception(text);
            LastInfo = text;
        }
    }
    internal static class IconExtractService
    {
        internal static string? CachedIconPath(string exe) => null;
        internal static Task<string?> ExtractAsync(string exe) => Task.FromResult<string?>(null);
    }
}
