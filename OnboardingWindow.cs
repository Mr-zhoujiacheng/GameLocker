using System.Runtime.InteropServices;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using WinRT.Interop;

namespace GameLocker;

/// <summary>
/// 首次安装引导向导宿主窗口：采用与主窗口/预览页一致的 Frame + Page 架构，
/// 无边框圆角居中展示 <see cref="OnboardingPage"/>，支持实时主题磨砂预览与手柄路由。
/// </summary>
public sealed class OnboardingWindow : Window
{
    private readonly Frame _frame = new();
    private readonly OnboardingProfile _profile;
    private readonly Action<OnboardingProfile>? _onCompleted;
    private readonly Action? _onSkipped;
    private readonly bool _previewStandalone;
    private readonly nint _hwnd;

    private AlwaysActiveAcrylicBackdrop? _acrylic;
    private GamepadService? _standaloneGamepad;
    private bool _finished;
    private bool _isActivated;

    internal bool IsClosed { get; private set; }
    internal bool IsActivated => !IsClosed && _isActivated;

    public OnboardingWindow(
        bool isFirstRun,
        Action<OnboardingProfile>? onCompleted = null,
        Action? onSkipped = null,
        bool previewStandalone = false)
    {
        _profile = OnboardingProfile.FromSettings(SettingsService.Current, isFirstRun);
        _onCompleted = onCompleted;
        _onSkipped = onSkipped;
        _previewStandalone = previewStandalone;

        Title = "Game Locker · 首次设置引导";
        ExtendsContentIntoTitleBar = true;
        _hwnd = WindowNative.GetWindowHandle(this);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        RemoveWindowBorderStyle();

        var preview = new AppSettings
        {
            TileTheme = _profile.Theme,
            BackgroundColor = LauncherAppearance.ThemeBackground(_profile.Theme),
            GlassEffect = _profile.GlassEffect,
            IgnoreBigScreenThemeOverride = true
        };
        ApplyThemePreview(preview);

        Content = _frame;
        _frame.Navigate(typeof(OnboardingPage), null, new SuppressNavigationTransitionInfo());
        if (_frame.Content is OnboardingPage page)
            page.BindHost(this, _profile, isFirstRun);

        PositionCentered();

        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "GameLocker.ico");
            if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        }
        catch { }

        if (_previewStandalone)
        {
            _standaloneGamepad = new GamepadService { RoutingEnabled = true };
            _standaloneGamepad.ButtonPressed += buttons => DispatcherQueue.TryEnqueue(() => HandleGamepad(buttons));
            _standaloneGamepad.Start();
        }

        Activated += (_, e) =>
        {
            RemoveWindowBorderStyle();
            ApplyRoundedWindowEdges();
            _isActivated = e.WindowActivationState != WindowActivationState.Deactivated;
            if (_standaloneGamepad is not null) _standaloneGamepad.RoutingEnabled = _isActivated;
            if (!_previewStandalone) App.Main?.SyncOnboardingGamepadRouting();
        };

        Closed += (_, _) =>
        {
            IsClosed = true;
            _standaloneGamepad?.Dispose();
            _standaloneGamepad = null;
            if (!_previewStandalone) App.Main?.SyncOnboardingGamepadRouting();
            if (!_finished)
            {
                _finished = true;
                RestoreSavedThemeIfNeeded();
                _onSkipped?.Invoke();
            }
        };
    }

    internal void ApplyThemePreview(AppSettings previewSettings)
    {
        ApplyRoundedWindowEdges();
        var glass = LauncherPageTheme.ApplyWindowGlass(this, previewSettings, ref _acrylic);
        LauncherPageTheme.Apply(_frame, previewSettings, glass);
    }

    private void RemoveWindowBorderStyle()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            var style = GetWindowLongPtr(_hwnd, GwlStyle).ToInt64();
            var nextStyle = (style & ~(WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu)) | WsPopup;
            if (nextStyle == style) return;
            SetWindowLongPtr(_hwnd, GwlStyle, (IntPtr)nextStyle);
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged | SwpNoActivate);
        }
        catch { }
    }

    private void ApplyRoundedWindowEdges()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            var pref = DwmwcpRound;
            DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
            var none = DwmwaColorNone;
            DwmSetWindowAttribute(_hwnd, DwmwaBorderColor, ref none, sizeof(int));
        }
        catch { }
    }

    internal void HandleGamepad(GamepadButtons buttons)
    {
        if (IsClosed || _finished) return;
        (_frame.Content as OnboardingPage)?.HandleGamepad(buttons);
    }

    internal void BeginDragMove()
    {
        if (_hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(_hwnd, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
    }

    internal void FinishCompleted(OnboardingProfile profile)
    {
        if (_finished) return;
        _finished = true;
        _onCompleted?.Invoke(profile);
        Close();
    }

    internal void FinishSkipped()
    {
        if (_finished) return;
        _finished = true;
        RestoreSavedThemeIfNeeded();
        _onSkipped?.Invoke();
        Close();
    }

    private void RestoreSavedThemeIfNeeded()
    {
        if (_previewStandalone) return;
        App.Main?.ApplyBackground();
    }

    private void PositionCentered()
    {
        var work = DisplayArea.Primary.WorkArea;
        var scale = GetDpiScale(_hwnd);
        var maxW = Math.Max(400, (int)(work.Width * 0.92));
        var maxH = Math.Max(340, (int)(work.Height * 0.92));
        var width = Math.Min((int)Math.Round(960 * scale), maxW);
        var height = Math.Min((int)Math.Round(664 * scale), maxH);
        var x = work.X + (work.Width - width) / 2;
        var y = work.Y + (work.Height - height) / 2;
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private static double GetDpiScale(nint hwnd)
    {
        try
        {
            var dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 96u;
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch
        {
            return 1.0;
        }
    }

    private const uint WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;
    private const int GwlStyle = -16;
    private const long WsCaption = 0x00C00000L;
    private const long WsThickFrame = 0x00040000L;
    private const long WsMinimizeBox = 0x00020000L;
    private const long WsMaximizeBox = 0x00010000L;
    private const long WsSysMenu = 0x00080000L;
    private const long WsPopup = 0x80000000L;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
