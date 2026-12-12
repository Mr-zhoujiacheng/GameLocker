using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GameLocker;

public sealed partial class MainWindow
{
    private Window? _pauseOverlay;
    private nint _pauseOverlayHwnd;
    private AutomaticGamePause? _displayedPause;
    private bool IsPauseOverlayForeground => _pauseOverlayHwnd != 0 && GetForegroundWindow() == _pauseOverlayHwnd;

    private static Grid CreatePauseContent(Action resume)
    {
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var ink = new SolidColorBrush(Color.FromArgb(255, 11, 18, 30));
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            CornerRadius = new CornerRadius(24), Padding = new Thickness(32, 12, 32, 12),
            Background = white, Foreground = ink,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10,
                Children =
                {
                    new FontIcon { Glyph = "\uE768", FontSize = 16 },
                    new TextBlock { Text = "恢复游戏", FontSize = 17, FontWeight = FontWeights.SemiBold }
                }
            }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "恢复游戏");
        button.Click += (_, _) => resume();
        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Spacing = 18,
            Children =
            {
                new FontIcon { Glyph = "\uE769", FontSize = 44, Foreground = white },
                new TextBlock
                {
                    Text = "游戏已暂停", Foreground = white, FontSize = 32, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12)
                },
                button
            }
        };
        var root = new Grid { Background = new SolidColorBrush(Color.FromArgb(255, 4, 7, 13)), Children = { content } };
        root.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)
            {
                e.Handled = true;
                if (!e.KeyStatus.WasKeyDown) resume();
            }
        };
        return root;
    }

    private void EnsurePauseOverlay()
    {
        if (_pauseOverlay is not null) return;
        var window = new Window
        {
            Title = "游戏已暂停", ExtendsContentIntoTitleBar = true,
            Content = CreatePauseContent(() =>
            {
                if (_displayedPause is { } pause) ResumePausedGame(pause);
            })
        };
        window.AppWindow.IsShownInSwitchers = false;
        window.AppWindow.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true;
            if (_displayedPause is { } pause) DispatcherQueue.TryEnqueue(() => ResumePausedGame(pause));
        };
        _pauseOverlayHwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        RemoveTitleBarStyle(_pauseOverlayHwnd);
        _pauseOverlay = window;
    }

    private static bool OwnsPauseWindow(AutomaticGamePause pause)
    {
        GetWindowThreadProcessId(pause.Window, out var pid);
        return pid == pause.Pid && IsWindowVisibleForLaunch(pause.Window) && !IsIconic(pause.Window);
    }

    private bool SyncPauseOverlay(AutomaticGamePause pause, bool activate = false)
    {
        try
        {
            if (!OwnsPauseWindow(pause) || !GetWindowRect(pause.Window, out var bounds)) return false;
            var width = bounds.Right - bounds.Left;
            var height = bounds.Bottom - bounds.Top;
            if (width <= 0 || height <= 0) return false;
            EnsurePauseOverlay();
            var handle = _pauseOverlayHwnd;
            var first = _displayedPause != pause;
            if (first)
            {
                const long noActivate = 0x08000000L;
                var ex = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64() | WS_EX_LAYERED;
                SetWindowLongPtr(handle, GWL_EXSTYLE, (nint)(pause.FromDetail ? ex & ~noActivate : ex | noActivate));
                if (!SetLayeredWindowAttributes(handle, 0, 205, LWA_ALPHA)) return false;
                _displayedPause = pause;
                GamepadService.ButtonDown -= OnPauseButtonDown;
                if (pause.FromDetail) GamepadService.ButtonDown += OnPauseButtonDown;
                (GameLibraryFrame.Content as GameLibraryPage)?.RefreshPauseState();
            }

            // 卡包占用前台时遮罩紧贴其后，独立暂停时由遮罩接收恢复操作。
            var foreground = GetForegroundWindow();
            var behindPanel = _shown && foreground == _hwnd;
            var after = behindPanel ? _hwnd : HWND_TOPMOST;
            if (!activate && !behindPanel && pause.FromDetail && foreground != handle && foreground != pause.Window)
            {
                // 切换到其他应用时保留暂停，避免遮挡新应用。
                if (foreground == 0) return true;
                after = foreground;
            }
            if (!SetWindowPos(handle, after, bounds.Left, bounds.Top, width, height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW)) return false;
            if (activate || (pause.FromDetail && foreground == pause.Window))
            {
                _pauseOverlay!.Activate();
                SetForegroundWindow(handle);
            }
            return IsWindowVisibleForLaunch(handle);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[暂停遮罩] " + ex.Message);
            return false;
        }
    }

    private void HidePauseOverlay()
    {
        if (_displayedPause is null) return;
        _displayedPause = null;
        GamepadService.ButtonDown -= OnPauseButtonDown;
        _pauseOverlay?.AppWindow.Hide();
        if (!_exiting) (GameLibraryFrame.Content as GameLibraryPage)?.RefreshPauseState();
    }

    private void OnPauseButtonDown(GamepadButtons buttons)
    {
        if ((buttons & GamepadButtons.A) == 0 || !IsPauseOverlayForeground) return;
        var pause = ForegroundWatcherService.AutomaticPause;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (pause is not null && !_shown && IsPauseOverlayForeground) ResumePausedGame(pause);
        });
    }
}
