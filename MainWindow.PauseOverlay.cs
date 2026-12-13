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
        // 整个遮罩参与命中测试，只有按钮的 Click 能请求恢复。
        return new Grid { Background = new SolidColorBrush(Color.FromArgb(255, 4, 7, 13)), Children = { content } };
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
            GetWindowThreadProcessId(pause.Window, out var owner);
            if (owner != pause.Pid) return false;
            // 切窗可能让全屏游戏临时最小化。窗口仍属于原进程时保留暂停，恢复显示后再铺回遮罩。
            if (_displayedPause == pause && (!IsWindowVisibleForLaunch(pause.Window) || IsIconic(pause.Window)))
            {
                if (IsWindowVisibleForLaunch(_pauseOverlayHwnd)) _pauseOverlay?.AppWindow.Hide();
                return true;
            }
            if (!GetWindowRect(pause.Window, out var bounds)) return false;
            var width = bounds.Right - bounds.Left;
            var height = bounds.Bottom - bounds.Top;
            if (width <= 0 || height <= 0) return false;
            EnsurePauseOverlay();
            var handle = _pauseOverlayHwnd;
            // 卡包显示时遮罩不抢焦点，收起后遮罩可以独立接收点击。
            const long noActivate = 0x08000000L;
            var ex = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
            var style = (_shown ? ex | noActivate : ex & ~noActivate) | WS_EX_LAYERED;
            if (style != ex) SetWindowLongPtr(handle, GWL_EXSTYLE, (nint)style);
            if (_displayedPause != pause)
            {
                if (!SetLayeredWindowAttributes(handle, 0, 205, LWA_ALPHA)) return false;
                _displayedPause = pause;
                (GameLibraryFrame.Content as GameLibraryPage)?.RefreshPauseState();
            }

            // 卡包占用前台时遮罩紧贴其后，独立暂停时由遮罩接收恢复操作。
            var foreground = GetForegroundWindow();
            var behindPanel = _shown && (foreground == _hwnd || foreground == handle || foreground == pause.Window);
            var after = behindPanel ? _hwnd : HWND_TOPMOST;
            if (!activate && !behindPanel && foreground != handle && foreground != pause.Window)
            {
                // 切换到其他应用时保留暂停，避免遮挡新应用。
                if (foreground == 0) return true;
                after = foreground;
            }
            if (!SetWindowPos(handle, after, bounds.Left, bounds.Top, width, height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW)) return false;
            if (activate || (!_shown && foreground == pause.Window))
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
        _pauseOverlay?.AppWindow.Hide();
        if (!_exiting) (GameLibraryFrame.Content as GameLibraryPage)?.RefreshPauseState();
    }
}
