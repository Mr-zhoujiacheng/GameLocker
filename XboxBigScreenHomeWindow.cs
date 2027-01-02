using System.Runtime.InteropServices;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WinRT.Interop;

namespace GameLocker;

/// <summary>
/// XBOX 大屏幕模式独立全屏主页窗口：
/// - 纯净无边框全屏展示 PS5 风格游戏库与底部详情页（不改变 MainWindow 侧边栏样式，不叠额外侧边控件）；
/// - 非置顶 WS_EX_APPWINDOW，因此 MainWindow（右侧贴边软件主页 / 左侧贴边卡包）可保持原貌直接滑出浮在其上方；
/// - 既可由 MainWindow 在主实例内直接持有（共享手柄服务），也可在系统 FSE 独立拉起打包进程时独立运行。
/// </summary>
internal sealed class XboxBigScreenHomeWindow : Window
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsPopup = 0x80000000L;
    private const long WsCaption = 0x00C00000L;
    private const long WsThickFrame = 0x00040000L;
    private const long WsBorder = 0x00800000L;
    private const long WsDlgFrame = 0x00400000L;
    private const long WsMinimizeBox = 0x00020000L;
    private const long WsMaximizeBox = 0x00010000L;
    private const long WsSysMenu = 0x00080000L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;
    private const uint DwmwaWindowCornerPreference = 33;
    private const uint DwmwaBorderColor = 34;
    private const int DwmwcpDoNotRound = 1;
    private const uint DwmwaColorNone = 0xFFFFFFFE;

    private readonly Frame _frame = new();
    private readonly Controls.XboxStartupView? _startupCover;
    private readonly GamepadService? _standaloneGamepad;
    private readonly bool _embeddedInMain;
    private readonly nint _hwnd;
    private bool _closing;
    private bool _isActivated;
    private bool _homeLoadScheduled;

    internal nint Hwnd => _hwnd;
    internal bool IsClosed => _closing;
    internal bool IsActivated => !_closing && _isActivated;
    internal bool IsHomePage => _frame.Content is XboxBigScreenPage;
    internal bool IsWindowForeground => !_closing && _hwnd != IntPtr.Zero && WindowFocusService.IsWindowForeground(_hwnd);
    internal Guid? SelectedGameId => (_frame.Content as XboxBigScreenPage)?.SelectedGameId;

    internal XboxBigScreenHomeWindow(bool embeddedInMain = false, bool showStartup = true, string? startupStatus = null)
    {
        _embeddedInMain = embeddedInMain;
        Title = "Game Locker";
        ExtendsContentIntoTitleBar = true;

        _hwnd = WindowNative.GetWindowHandle(this);

        var bounds = DisplayArea.Primary.OuterBounds;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = false;
        }
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        ApplyBorderlessFullscreenStyle(_hwnd);

        _frame.Background = SettingsService.Current.BigScreenTheme switch
        {
            BigScreenTheme.Xbox => new SolidColorBrush(Color.FromArgb(0xFF, 0x0C, 0x0F, 0x11)),
            BigScreenTheme.Switch => new SolidColorBrush(SwitchThemeClock.IsDaytimeNow()
                ? Color.FromArgb(0xFF, 0xF1, 0xF3, 0xF6)
                : Color.FromArgb(0xFF, 0x1B, 0x1D, 0x24)),
            _ => new SolidColorBrush(Color.FromArgb(0xFF, 0x06, 0x09, 0x11))
        };
        if (showStartup)
        {
            var (root, cover) = Controls.XboxStartupView.WrapWithCover(_frame, startupStatus);
            _startupCover = cover;
            Content = root;
        }
        else
        {
            Content = _frame;
            LoadHomePage();
        }

        if (!_embeddedInMain)
        {
            _standaloneGamepad = new GamepadService { RoutingEnabled = true };
            _standaloneGamepad.ButtonPressed += OnStandaloneGamepadButton;
            _standaloneGamepad.ConnectionChanged += connected =>
                DispatcherQueue.TryEnqueue(() => (_frame.Content as XboxBigScreenPage)?.SetGamepadConnected(connected));
            _standaloneGamepad.Start();

            XboxFullScreenStartupService.StartMonitoring(fseActive =>
            {
                if (fseActive || _closing) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_closing) return;
                    _closing = true;
                    Close();
                });
            });
        }

        Activated += (_, e) =>
        {
            var active = e.WindowActivationState != WindowActivationState.Deactivated;
            _isActivated = active;
            if (_standaloneGamepad is not null)
                _standaloneGamepad.RoutingEnabled = active;
            if (_embeddedInMain)
                App.Main?.SyncXboxHomeGamepadRouting();
            if (active && _frame.Content is XboxBigScreenPage p)
            {
                p.SetGamepadConnected(_embeddedInMain ? (App.Main?.Gamepad.HasGamepad ?? false) : (_standaloneGamepad?.HasGamepad ?? false));
                p.NotifyHostForeground();
            }
        };

        Closed += (_, _) =>
        {
            _closing = true;
            if (!_embeddedInMain)
            {
                XboxFullScreenStartupService.StopMonitoring();
                _standaloneGamepad?.Dispose();
            }
            else
            {
                App.Main?.OnXboxHomeWindowClosed(this);
            }
        };
    }

    private void LoadHomePage()
    {
        if (!_frame.Navigate(typeof(XboxBigScreenPage), null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo())
            || _frame.Content is not XboxBigScreenPage page)
            throw new InvalidOperationException("无法加载全屏游戏库");
        BindPageHost(page);
    }

    internal static void ApplyBorderlessFullscreenStyle(nint hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
            var nextStyle = (style & ~(WsCaption | WsThickFrame | WsBorder | WsDlgFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu)) | WsPopup;
            SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(nextStyle));

            var ex = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
            ex &= ~WsExToolWindow;
            ex |= WsExAppWindow;
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(ex));

            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);

            var corner = DwmwcpDoNotRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            var borderNone = DwmwaColorNone;
            DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderNone, sizeof(uint));
        }
        catch { }
    }

    internal void SetGamepadConnected(bool connected)
    {
        if (_closing) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closing && _frame.Content is XboxBigScreenPage page)
                page.SetGamepadConnected(connected);
        });
    }

    internal void SetStartupStatus(string text)
    {
        if (_closing || _startupCover is null) return;
        _startupCover.SetStatus(text);
    }

    internal void ScheduleHomeLoad()
    {
        if (_closing || _homeLoadScheduled || _frame.Content is not null) return;
        _homeLoadScheduled = true;
        DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(50);
            if (_closing) return;
            try
            {
                SetStartupStatus("正在加载游戏库…");
                RefreshOnShow();
                ActivateForeground();
            }
            catch (Exception ex)
            {
                DebugLog.Write("[Xbox FSE] 独立大屏加载游戏库失败：" + ex);
                if (!_closing)
                {
                    _closing = true;
                    Close();
                }
            }
        });
    }

    internal void RefreshTheme()
    {
        if (_closing) return;
        _frame.Background = SettingsService.Current.BigScreenTheme switch
        {
            BigScreenTheme.Xbox => new SolidColorBrush(Color.FromArgb(0xFF, 0x0C, 0x0F, 0x11)),
            BigScreenTheme.Switch => new SolidColorBrush(SwitchThemeClock.IsDaytimeNow()
                ? Color.FromArgb(0xFF, 0xF1, 0xF3, 0xF6)
                : Color.FromArgb(0xFF, 0x1B, 0x1D, 0x24)),
            _ => new SolidColorBrush(Color.FromArgb(0xFF, 0x06, 0x09, 0x11))
        };
        if (_frame.Content is XboxBigScreenPage page)
            page.RefreshOnShow();
    }

    internal void RefreshOnShow()
    {
        if (_closing) return;
        if (_frame.Content is null) LoadHomePage();
        var bounds = DisplayArea.Primary.OuterBounds;
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        ApplyBorderlessFullscreenStyle(_hwnd);
        if (_frame.Content is XboxBigScreenPage page)
        {
            page.SetGamepadConnected(_embeddedInMain ? (App.Main?.Gamepad.HasGamepad ?? false) : (_standaloneGamepad?.HasGamepad ?? false));
            page.RefreshOnShow();
        }
    }

    internal void ActivateForeground()
    {
        if (_closing || _hwnd == IntPtr.Zero) return;
        Activate();
        SetForegroundWindow(_hwnd);
        if (_frame.Content is XboxBigScreenPage page)
            page.NotifyHostForeground();
    }

    internal void NotifyGameClosingFromLibrary(Guid gameId)
    {
        if (_closing) return;
        if (_frame.Content is XboxBigScreenPage page)
            page.NotifyGameClosingFromLibrary(gameId);
    }

    internal void NotifyGameClosedFromLibrary(Guid gameId)
    {
        if (_closing) return;
        if (_frame.Content is XboxBigScreenPage page)
            page.NotifyGameClosedFromLibrary(gameId);
    }

    internal void HandleGamepad(GamepadButtons buttons)
    {
        if (_closing) return;
        if (_frame.Content is XboxBigScreenPage bigScreen)
        {
            bigScreen.HandleGamepad(buttons);
            return;
        }
        if (_frame.Content is ISettingsGamepad settingsPage)
        {
            if (settingsPage.IsCapturing)
            {
                settingsPage.CaptureButtons(buttons);
                return;
            }
            settingsPage.HandleGamepad(buttons);
            if (settingsPage.ConsumedBack) return;
            if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
            {
                if (_frame.CanGoBack) _frame.GoBack();
            }
        }
    }

    private void BindPageHost(XboxBigScreenPage page)
    {
        page.HostWindow = this;
        page.SetGamepadConnected(_embeddedInMain ? (App.Main?.Gamepad.HasGamepad ?? false) : (_standaloneGamepad?.HasGamepad ?? false));
        page.HostOpenSettings = () =>
        {
            if (_embeddedInMain)
                App.Main?.OpenSettingsFromXboxBigScreen();
            else if (_frame.Content is not SettingsPage)
                _frame.Navigate(typeof(SettingsPage));
        };
        page.HostHide = () =>
        {
            if (_embeddedInMain)
            {
                App.Main?.ExitXboxBigScreenMode(showClassic: false, exitSystemFse: true);
                return;
            }
            if (XboxFullScreenStartupService.IsSystemFseActive() && XboxFullScreenStartupService.CanSetSystemFse())
                XboxFullScreenStartupService.TrySetSystemFse(false);
            else
                Close();
        };
    }

    private void OnStandaloneGamepadButton(GamepadButtons buttons)
    {
        DispatcherQueue.TryEnqueue(() => HandleGamepad(buttons));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint dwAttribute, ref uint pvAttribute, int cbAttribute);
}
