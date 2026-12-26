using System.Diagnostics;
using System.Runtime.InteropServices;
using GameLocker.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker.Services;

/// <summary>
/// 游戏启动壁纸遮盖过渡：启动游戏时展开全屏游戏壁纸并播放淡入与轻缩放动画，
/// 等待目标游戏窗口出现/切至前台后平滑淡出并置为点击穿透，消除黑屏闪烁与生硬切换。
/// </summary>
internal static class GameLaunchTransitionService
{
    private const int FadeInMs = 280;
    private const int FadeOutMs = 420;
    private const int FastFadeOutMs = 180;
    private const int MinDisplayMs = 800;
    private const int GameSettleMs = 480;
    private const int LauncherSettleMs = 450;
    private const int PlatformLauncherFadeMs = 1600;
    private const int PollIntervalMs = 180;
    private const int ProcessPollStride = 4;
    private const int SoftFocusAfterMs = 1800;
    private const int MaxWaitBeforeProcessMs = 35_000;
    private const int MaxWaitWithActiveProcessMs = 90_000;
    private const int ProcessGoneGraceMs = 2_600;
    private const int MinReadyWindowWidth = 400;
    private const int MinReadyWindowHeight = 260;

    private static Window? _window;
    private static nint _hwnd;
    private static DispatcherQueue? _uiQueue;
    private static DispatcherQueueTimer? _alphaTimer;
    private static Grid? _root;
    private static Image? _wallpaperImage;
    private static Image? _coverImage;
    private static Border? _coverFrame;
    private static Grid? _auroraBackdrop;
    private static ScaleTransform? _wallpaperScale;
    private static CompositeTransform? _cardTransform;
    private static StackPanel? _cardPanel;
    private static TextBlock? _titleText;
    private static TextBlock? _platformText;
    private static Border? _platformBadge;
    private static TextBlock? _statusText;
    private static Grid? _progressTrack;
    private static TranslateTransform? _glintTransform;
    private static Storyboard? _glintLoop;
    private static Storyboard? _contentAnim;

    private static int _sessionId;
    private static long _shownAtMs;
    private static long _alphaStartMs;
    private static int _alphaDurationMs;
    private static byte _alphaFrom;
    private static byte _alphaTo;
    private static byte _currentAlpha;
    private static bool _isClosingFade;
    private static bool _isVisible;
    private static bool _exiting;
    private static bool _animationsEnabled = true;

    internal static bool IsActive => _isVisible && !_isClosingFade;

    internal static void Begin(GameLibraryEntry game, nint anchorHwnd = 0)
    {
        if (_exiting) return;
        var queue = DispatcherQueue.GetForCurrentThread() ?? App.Main?.DispatcherQueue;
        if (queue is null) return;
        _uiQueue = queue;

        if (!queue.HasThreadAccess)
        {
            queue.TryEnqueue(() => Begin(game, anchorHwnd));
            return;
        }

        _animationsEnabled = ReadAnimationsEnabled();
        var session = ++_sessionId;
        _isClosingFade = false;
        _shownAtMs = Environment.TickCount64;

        EnsureWindow();
        if (_window is null || _hwnd == 0) return;

        var initialForeground = GetForegroundWindow();
        ApplyGameContent(game);
        PositionOnMonitor(anchorHwnd != 0 ? anchorHwnd : initialForeground);

        // 确保窗口不抢焦点、不进任务栏，且展开期不穿透；淡出期再切换穿透
        SetClickThrough(false);
        SetAlpha(0);
        SetWindowPos(_hwnd, HWND_TOPMOST, _winX, _winY, _winW, _winH, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        _isVisible = true;

        StartEntranceAnimation();
        if (_animationsEnabled)
            StartAlphaFade(from: 0, to: 255, durationMs: FadeInMs, onDone: null);
        else
            SetAlpha(255);

        _ = WatchGameLaunchAsync(session, game, initialForeground);
    }

    internal static void BeginReturn(GameLibraryEntry game, nint targetHomeHwnd = 0, int holdMs = 760)
    {
        if (_exiting) return;
        var queue = DispatcherQueue.GetForCurrentThread() ?? App.Main?.DispatcherQueue;
        if (queue is null) return;
        _uiQueue = queue;

        if (!queue.HasThreadAccess)
        {
            queue.TryEnqueue(() => BeginReturn(game, targetHomeHwnd, holdMs));
            return;
        }

        _animationsEnabled = ReadAnimationsEnabled();
        var session = ++_sessionId;
        _isClosingFade = false;
        _shownAtMs = Environment.TickCount64;

        EnsureWindow();
        if (_window is null || _hwnd == 0) return;

        ApplyGameContent(game, statusOverride: "正在返回游戏库…");
        PositionOnMonitor(targetHomeHwnd != 0 ? targetHomeHwnd : GetForegroundWindow());

        SetClickThrough(false);
        SetAlpha(0);
        SetWindowPos(_hwnd, HWND_TOPMOST, _winX, _winY, _winW, _winH, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        _isVisible = true;

        StartReturnEntranceAnimation();
        if (_animationsEnabled)
            StartAlphaFade(from: 0, to: 255, durationMs: 160, onDone: null);
        else
            SetAlpha(255);

        _ = FinishReturnAfterHoldAsync(session, targetHomeHwnd, Math.Clamp(holdMs, 360, 1800));
    }

    internal static void BeginClosing(GameLibraryEntry game, nint anchorHwnd = 0)
    {
        if (_exiting) return;
        var queue = DispatcherQueue.GetForCurrentThread() ?? App.Main?.DispatcherQueue;
        if (queue is null) return;
        _uiQueue = queue;

        if (!queue.HasThreadAccess)
        {
            queue.TryEnqueue(() => BeginClosing(game, anchorHwnd));
            return;
        }

        _animationsEnabled = ReadAnimationsEnabled();
        var session = ++_sessionId;
        _isClosingFade = false;
        _shownAtMs = Environment.TickCount64;

        EnsureWindow();
        if (_window is null || _hwnd == 0) return;

        ApplyGameContent(game, statusOverride: "正在退出游戏…");
        PositionOnMonitor(anchorHwnd != 0 ? anchorHwnd : GetForegroundWindow());

        SetClickThrough(false);
        SetAlpha(0);
        SetWindowPos(_hwnd, HWND_TOPMOST, _winX, _winY, _winW, _winH, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        _isVisible = true;

        StartReturnEntranceAnimation();
        if (_animationsEnabled)
            StartAlphaFade(from: 0, to: 255, durationMs: 180, onDone: null);
        else
            SetAlpha(255);

        // 安全兜底：避免极端情况下调用方未收尾导致遮罩常驻
        _ = AutoDismissIfStaleAsync(session, 18_000);
    }

    internal static void CompleteClosing(nint targetHomeHwnd = 0, int settleMs = 460)
    {
        if (_exiting || !_isVisible || _uiQueue is null) return;
        if (!_uiQueue.HasThreadAccess)
        {
            _uiQueue.TryEnqueue(() => CompleteClosing(targetHomeHwnd, settleMs));
            return;
        }
        var session = Volatile.Read(ref _sessionId);
        SetStatus("正在返回游戏库…");
        _ = FinishReturnAfterHoldAsync(session, targetHomeHwnd, Math.Clamp(settleMs, 260, 1200));
    }

    private static async Task FinishReturnAfterHoldAsync(int session, nint targetHomeHwnd, int holdMs)
    {
        try
        {
            await Task.Delay(holdMs).ConfigureAwait(false);
            if (_exiting || session != Volatile.Read(ref _sessionId)) return;
            if (targetHomeHwnd != 0 && IsWindowVisible(targetHomeHwnd))
                SetForegroundWindow(targetHomeHwnd);
        }
        catch { }

        if (!_exiting && session == Volatile.Read(ref _sessionId))
        {
            _uiQueue?.TryEnqueue(() =>
            {
                if (!_exiting && session == Volatile.Read(ref _sessionId))
                    BeginFadeOut(session, FadeOutMs);
            });
        }
    }

    private static async Task AutoDismissIfStaleAsync(int session, int timeoutMs)
    {
        try { await Task.Delay(timeoutMs).ConfigureAwait(false); }
        catch { return; }
        if (!_exiting && session == Volatile.Read(ref _sessionId))
        {
            _uiQueue?.TryEnqueue(() =>
            {
                if (!_exiting && session == Volatile.Read(ref _sessionId))
                    BeginFadeOut(session, FadeOutMs);
            });
        }
    }

    internal static void SetStatus(string status)
    {
        if (_exiting || !_isVisible || _uiQueue is null) return;
        if (!_uiQueue.HasThreadAccess)
        {
            _uiQueue.TryEnqueue(() => SetStatus(status));
            return;
        }
        if (_statusText is not null) _statusText.Text = status;
    }

    internal static void DismissFast()
    {
        if (_exiting || !_isVisible || _uiQueue is null) return;
        if (!_uiQueue.HasThreadAccess)
        {
            _uiQueue.TryEnqueue(DismissFast);
            return;
        }
        var session = ++_sessionId;
        BeginFadeOut(session, FastFadeOutMs);
    }

    internal static void Shutdown()
    {
        _exiting = true;
        ++_sessionId;
        try { _alphaTimer?.Stop(); } catch { }
        try { _glintLoop?.Stop(); } catch { }
        try { _contentAnim?.Stop(); } catch { }
        _alphaTimer = null;
        if (_window is { } win)
        {
            _window = null;
            _hwnd = 0;
            try { win.Close(); } catch { }
        }
    }

    private static bool ReadAnimationsEnabled()
    {
        try { return new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; }
        catch { return true; }
    }

    private static void EnsureWindow()
    {
        if (_window is not null) return;

        _wallpaperScale = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
        _wallpaperImage = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _wallpaperScale
        };

        _auroraBackdrop = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 6, 9, 18)),
            Children =
            {
                new Grid
                {
                    Background = new RadialGradientBrush
                    {
                        Center = new Point(0.30, 0.35),
                        GradientOrigin = new Point(0.30, 0.35),
                        RadiusX = 0.58,
                        RadiusY = 0.78,
                        GradientStops =
                        {
                            new GradientStop { Offset = 0, Color = Color.FromArgb(110, 48, 42, 128) },
                            new GradientStop { Offset = 0.6, Color = Color.FromArgb(40, 22, 26, 68) },
                            new GradientStop { Offset = 1, Color = Color.FromArgb(0, 6, 9, 18) }
                        }
                    }
                },
                new Grid
                {
                    Background = new RadialGradientBrush
                    {
                        Center = new Point(0.72, 0.62),
                        GradientOrigin = new Point(0.72, 0.62),
                        RadiusX = 0.56,
                        RadiusY = 0.74,
                        GradientStops =
                        {
                            new GradientStop { Offset = 0, Color = Color.FromArgb(92, 18, 96, 134) },
                            new GradientStop { Offset = 0.6, Color = Color.FromArgb(30, 12, 48, 74) },
                            new GradientStop { Offset = 1, Color = Color.FromArgb(0, 6, 9, 18) }
                        }
                    }
                }
            }
        };

        // 暗角与底部渐变蒙版，保证文字在任何亮色壁纸上都清晰可读
        var vignette = new Grid
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(140, 4, 7, 14) },
                    new GradientStop { Offset = 0.42, Color = Color.FromArgb(72, 4, 7, 14) },
                    new GradientStop { Offset = 0.78, Color = Color.FromArgb(196, 4, 7, 14) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(242, 4, 7, 14) }
                }
            }
        };

        _coverImage = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _coverFrame = new Border
        {
            Width = 148,
            Height = 198,
            CornerRadius = new CornerRadius(14),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 210, 232, 255)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(180, 12, 18, 30)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _coverImage
        };

        _titleText = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Display, Microsoft YaHei UI"),
            FontSize = 36,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(250, 246, 250, 255)),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 820,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        _platformText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(235, 198, 224, 255))
        };
        _platformBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 3, 9, 3),
            Background = new SolidColorBrush(Color.FromArgb(88, 32, 66, 118)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(120, 120, 180, 255)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _platformText
        };

        _statusText = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            Foreground = new SolidColorBrush(Color.FromArgb(215, 196, 216, 242)),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        _glintTransform = new TranslateTransform();
        _progressTrack = new Grid
        {
            Width = 220,
            Height = 3.5,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromArgb(46, 216, 235, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, 220, 3.5) },
            Children =
            {
                new Border
                {
                    Width = 112,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    CornerRadius = new CornerRadius(2),
                    RenderTransform = _glintTransform,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 0),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0, 124, 156, 255) },
                            new GradientStop { Offset = 0.3, Color = Color.FromArgb(255, 158, 148, 255) },
                            new GradientStop { Offset = 0.65, Color = Color.FromArgb(255, 106, 228, 255) },
                            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0, 134, 255, 239) }
                        }
                    }
                }
            }
        };

        _cardTransform = new CompositeTransform();
        _cardPanel = new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _cardTransform,
            Children =
            {
                _coverFrame,
                _platformBadge,
                _titleText,
                _statusText,
                _progressTrack
            }
        };

        _root = new Grid
        {
            RequestedTheme = ElementTheme.Dark,
            Background = new SolidColorBrush(Color.FromArgb(255, 5, 8, 17)),
            Children =
            {
                _auroraBackdrop,
                _wallpaperImage,
                vignette,
                _cardPanel
            }
        };

        var win = new Window
        {
            Title = "正在启动游戏",
            ExtendsContentIntoTitleBar = true,
            Content = _root
        };
        win.AppWindow.IsShownInSwitchers = false;
        win.AppWindow.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true;
        };

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(win);
        var style = GetWindowLongPtr(_hwnd, GWL_STYLE).ToInt64();
        style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
        style |= WS_POPUP;
        SetWindowLongPtr(_hwnd, GWL_STYLE, (nint)style);

        var exStyle = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, (nint)exStyle);

        _window = win;

        _glintLoop = new Storyboard();
        var sweep = new DoubleAnimation
        {
            From = -112,
            To = 220,
            Duration = TimeSpan.FromMilliseconds(1080),
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(sweep, _glintTransform);
        Storyboard.SetTargetProperty(sweep, "X");
        _glintLoop.Children.Add(sweep);
    }

    private static void ApplyGameContent(GameLibraryEntry game, string? statusOverride = null)
    {
        var heroPath = game.HeroPath;
        var coverPath = game.CoverPath ?? game.SquareCoverPath;
        var bgPath = heroPath ?? coverPath;

        if (_wallpaperImage is not null)
        {
            _wallpaperImage.Source = bgPath is not null ? GameLibraryMediaCache.GetOrCreateBitmap(bgPath) : null;
            _wallpaperImage.Opacity = heroPath is not null ? 0.94 : (bgPath is not null ? 0.34 : 0.0);
        }

        if (_coverFrame is not null && _coverImage is not null)
        {
            var showCover = heroPath is null && coverPath is not null;
            _coverFrame.Visibility = showCover ? Visibility.Visible : Visibility.Collapsed;
            _coverImage.Source = showCover ? GameLibraryMediaCache.GetOrCreateBitmap(coverPath, decodePixelWidth: 320) : null;
        }

        if (_titleText is not null)
            _titleText.Text = game.DisplayName;

        if (_platformBadge is not null && _platformText is not null)
        {
            var plat = string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : game.Platform;
            _platformText.Text = plat;
            _platformBadge.Visibility = Visibility.Visible;
        }

        if (_statusText is not null)
            _statusText.Text = statusOverride ?? (LaunchService.WillOpenLauncher(game) ? "正在打开游戏启动器…" : "正在启动游戏…");

        if (_progressTrack is not null)
            _progressTrack.Visibility = _animationsEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private static int _winX, _winY, _winW, _winH;

    private static void PositionOnMonitor(nint anchorHwnd)
    {
        var monitor = anchorHwnd != 0 ? MonitorFromWindow(anchorHwnd, MONITOR_DEFAULTTONEAREST) : IntPtr.Zero;
        if (monitor == IntPtr.Zero)
            monitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            _winX = info.rcMonitor.Left;
            _winY = info.rcMonitor.Top;
            _winW = Math.Max(320, info.rcMonitor.Right - info.rcMonitor.Left);
            _winH = Math.Max(240, info.rcMonitor.Bottom - info.rcMonitor.Top);
        }
        else
        {
            _winX = 0;
            _winY = 0;
            _winW = 1920;
            _winH = 1080;
        }
    }

    private static void StartEntranceAnimation()
    {
        _contentAnim?.Stop();
        _glintLoop?.Stop();

        if (!_animationsEnabled)
        {
            if (_wallpaperScale is not null) { _wallpaperScale.ScaleX = 1; _wallpaperScale.ScaleY = 1; }
            if (_cardTransform is not null) { _cardTransform.TranslateY = 0; }
            if (_cardPanel is not null) { _cardPanel.Opacity = 1; }
            return;
        }

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        if (_wallpaperScale is not null)
        {
            _wallpaperScale.ScaleX = 1.06;
            _wallpaperScale.ScaleY = 1.06;
            AddDoubleAnim(sb, _wallpaperScale, "ScaleX", 1.06, 1.0, 560, easeOut);
            AddDoubleAnim(sb, _wallpaperScale, "ScaleY", 1.06, 1.0, 560, easeOut);
        }
        if (_cardTransform is not null && _cardPanel is not null)
        {
            _cardTransform.TranslateY = 18;
            _cardPanel.Opacity = 0;
            AddDoubleAnim(sb, _cardTransform, "TranslateY", 18, 0, 400, easeOut);
            AddDoubleAnim(sb, _cardPanel, "Opacity", 0, 1, 340, easeOut);
        }
        _contentAnim = sb;
        sb.Begin();
        _glintLoop?.Begin();
    }

    private static void StartReturnEntranceAnimation()
    {
        _contentAnim?.Stop();
        _glintLoop?.Stop();

        if (!_animationsEnabled)
        {
            if (_wallpaperScale is not null) { _wallpaperScale.ScaleX = 1; _wallpaperScale.ScaleY = 1; }
            if (_cardTransform is not null) { _cardTransform.TranslateY = 0; }
            if (_cardPanel is not null) { _cardPanel.Opacity = 1; }
            return;
        }

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        if (_wallpaperScale is not null)
        {
            _wallpaperScale.ScaleX = 1.0;
            _wallpaperScale.ScaleY = 1.0;
            AddDoubleAnim(sb, _wallpaperScale, "ScaleX", 1.0, 1.035, 520, easeOut);
            AddDoubleAnim(sb, _wallpaperScale, "ScaleY", 1.0, 1.035, 520, easeOut);
        }
        if (_cardTransform is not null && _cardPanel is not null)
        {
            _cardTransform.TranslateY = -12;
            _cardPanel.Opacity = 0;
            AddDoubleAnim(sb, _cardTransform, "TranslateY", -12, 0, 320, easeOut);
            AddDoubleAnim(sb, _cardPanel, "Opacity", 0, 1, 240, easeOut);
        }
        _contentAnim = sb;
        sb.Begin();
        _glintLoop?.Begin();
    }

    private static bool IsReadyGameWindow(nint hwnd)
    {
        if (hwnd == 0 || hwnd == _hwnd || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
        if (!GetWindowRect(hwnd, out var rc)) return false;
        return (rc.Right - rc.Left) >= MinReadyWindowWidth && (rc.Bottom - rc.Top) >= MinReadyWindowHeight;
    }

    private static bool IsReadyNewFullscreenGame(nint fg, nint initialForeground)
    {
        if (fg == 0 || fg == _hwnd || fg == initialForeground || !IsReadyGameWindow(fg)) return false;
        GetWindowThreadProcessId(fg, out var pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return false;
        try { return GameWindowDetector.IsFullscreenGame(fg, pid); }
        catch { return false; }
    }

    private static bool IsReadyInteractiveLauncherForeground(nint fg, nint initialForeground, GameLibraryEntry game)
    {
        if (fg == 0 || fg == _hwnd || fg == initialForeground || !IsReadyGameWindow(fg)) return false;
        if (LaunchService.MatchesLibraryGameLauncher(game, fg)) return true;
        if (!game.IsPlatformGame && !LaunchService.HasLauncherEntry(game)) return false;
        var path = LaunchService.ReadWindowExecutablePath(fg);
        if (string.IsNullOrWhiteSpace(path)) return false;
        return GameLibraryImport.IsLauncherExecutable(path) || IsKnownPlatformLauncherPath(path);
    }

    private static bool IsKnownPlatformLauncherPath(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        return stem is "steam" or "epicgameslauncher" or "eadesktop" or "ealauncher" or "upc" or "ubisoftconnect"
            or "goggalaxy" or "galaxyclient" or "battle.net" or "riotclientux" or "riotclientservices"
            or "wegame" or "rail" or "hyp" or "hoyoplay" or "launcher_main";
    }

    private static async Task WatchGameLaunchAsync(int session, GameLibraryEntry game, nint initialForeground)
    {
        var watch = Stopwatch.StartNew();
        var gameWindowSeenAt = -1L;
        var lastSeenWindow = nint.Zero;
        var launcherWindowSeenAt = -1L;
        var lastSeenLauncher = nint.Zero;
        var platformFgSeenAt = -1L;
        var lastPlatformFg = nint.Zero;
        var processSeenAt = -1L;
        var processGoneSince = -1L;
        var pollCount = 0;
        var waitHintShown = false;

        try
        {
            while (!_exiting && session == Volatile.Read(ref _sessionId))
            {
                await Task.Delay(PollIntervalMs).ConfigureAwait(false);
                if (_exiting || session != Volatile.Read(ref _sessionId)) return;

                pollCount++;
                var elapsed = watch.ElapsedMilliseconds;
                var maxWait = processSeenAt >= 0 ? MaxWaitWithActiveProcessMs : MaxWaitBeforeProcessMs;
                if (elapsed >= maxWait) break;

                // 1. 检查当前前台窗口是否已是就绪的目标游戏主窗口（过滤 0x0 初始化窗/极小启动条）
                var fg = GetForegroundWindow();
                var fgReadyGame = false;
                if (IsReadyGameWindow(fg))
                {
                    try { fgReadyGame = LaunchService.MatchesLibraryGame(game, fg); }
                    catch { }
                    if (!fgReadyGame && elapsed >= 1500)
                        fgReadyGame = IsReadyNewFullscreenGame(fg, initialForeground);
                }

                if (fgReadyGame)
                {
                    SetStatus("游戏已就绪，正在进入…");
                    var remainMin = MinDisplayMs - elapsed;
                    var waitMs = (int)Math.Max(GameSettleMs, remainMin);
                    await Task.Delay(waitMs).ConfigureAwait(false);
                    if (_exiting || session != Volatile.Read(ref _sessionId)) return;

                    // 再次确认窗口未在极短启动闪屏后关闭：若已关闭则继续等待真正的主游戏窗口出现
                    var fgAfter = GetForegroundWindow();
                    if (IsReadyGameWindow(fg) || (IsReadyGameWindow(fgAfter) && (LaunchService.MatchesLibraryGame(game, fgAfter) || IsReadyNewFullscreenGame(fgAfter, initialForeground))))
                        break;

                    SetStatus("游戏进程已启动，正在加载画面…");
                    continue;
                }

                // 2. 部分游戏（或经过平台启动器拉起后）主窗口已可见但暂未夺得前台焦点
                if (elapsed >= 600)
                {
                    var matchingWin = nint.Zero;
                    var matchingLauncher = nint.Zero;
                    try
                    {
                        foreach (var w in AppWindows.Enumerate())
                        {
                            if (w.Handle == _hwnd || !IsReadyGameWindow(w.Handle)) continue;
                            if (LaunchService.MatchesLibraryGame(game, w.Handle))
                            {
                                matchingWin = w.Handle;
                                break;
                            }
                            if (matchingLauncher == 0 && LaunchService.MatchesLibraryGameLauncher(game, w.Handle))
                                matchingLauncher = w.Handle;
                        }
                    }
                    catch { }

                    if (matchingWin != 0)
                    {
                        if (gameWindowSeenAt < 0 || lastSeenWindow != matchingWin)
                        {
                            gameWindowSeenAt = elapsed;
                            lastSeenWindow = matchingWin;
                            SetStatus("游戏已启动，正在切换至游戏画面…");
                        }
                        if (elapsed - gameWindowSeenAt >= SoftFocusAfterMs)
                        {
                            SetForegroundWindow(matchingWin);
                            await Task.Delay(GameSettleMs).ConfigureAwait(false);
                            if (_exiting || session != Volatile.Read(ref _sessionId)) return;
                            if (IsReadyGameWindow(matchingWin))
                                break;
                            gameWindowSeenAt = -1;
                            lastSeenWindow = nint.Zero;
                            continue;
                        }
                    }
                    else
                    {
                        if (gameWindowSeenAt >= 0)
                        {
                            // 之前看到的只是瞬态启动闪屏，现已关闭，复位继续等待真实游戏窗口
                            gameWindowSeenAt = -1;
                            lastSeenWindow = nint.Zero;
                        }

                        // 2b. 检测到游戏自带启动器窗口（如 鸣潮 launcher_main / HoYoPlay / REDprelauncher / LariLauncher）
                        //     持续可见达到短稳定期后，主动把启动器切到前台并淡出遮罩，避免遮罩盖住启动器无法点击开始游戏
                        if (matchingLauncher != 0)
                        {
                            if (launcherWindowSeenAt < 0 || lastSeenLauncher != matchingLauncher)
                            {
                                launcherWindowSeenAt = elapsed;
                                lastSeenLauncher = matchingLauncher;
                                SetStatus("启动器已就绪，正在进入…");
                            }
                            if (elapsed - launcherWindowSeenAt >= LauncherSettleMs)
                            {
                                SetForegroundWindow(matchingLauncher);
                                var remainMin = MinDisplayMs - elapsed;
                                if (remainMin > 0)
                                    await Task.Delay((int)remainMin).ConfigureAwait(false);
                                if (_exiting || session != Volatile.Read(ref _sessionId)) return;
                                if (IsReadyGameWindow(matchingLauncher))
                                    break;
                                launcherWindowSeenAt = -1;
                                lastSeenLauncher = nint.Zero;
                            }
                        }
                        else if (launcherWindowSeenAt >= 0)
                        {
                            // 启动器已自行关闭（可能是自动跳过/已拉起游戏），继续等待游戏本体窗口
                            launcherWindowSeenAt = -1;
                            lastSeenLauncher = nint.Zero;
                            SetStatus("正在加载游戏画面…");
                        }
                    }
                }

                // 2c. 兜底：若平台启动器（Steam / Epic / EA / Ubisoft / WeGame 等）弹出交互/登录/更新窗并持续停留，及时让位
                if (elapsed >= 900 && IsReadyInteractiveLauncherForeground(fg, initialForeground, game))
                {
                    if (platformFgSeenAt < 0 || lastPlatformFg != fg)
                    {
                        platformFgSeenAt = elapsed;
                        lastPlatformFg = fg;
                    }
                    else if (elapsed - platformFgSeenAt >= PlatformLauncherFadeMs)
                    {
                        SetStatus("启动器已就绪，正在进入…");
                        break;
                    }
                }
                else
                {
                    platformFgSeenAt = -1;
                    lastPlatformFg = nint.Zero;
                }

                // 3. 周期性探测游戏（或启动器）进程是否已经拉起（反作弊/着色器预编译期间无窗口但进程已存活，动态延长等待）
                if (pollCount % ProcessPollStride == 0)
                {
                    var running = false;
                    try { running = LaunchService.IsLibraryGameRunning(game, includeLaunchers: true); }
                    catch { }

                    if (running)
                    {
                        processGoneSince = -1;
                        if (processSeenAt < 0)
                        {
                            processSeenAt = elapsed;
                            SetStatus(LaunchService.WillOpenLauncher(game) ? "启动器已启动，等待界面就绪…" : "游戏已启动，正在加载画面…");
                        }
                    }
                    else if (processSeenAt >= 0)
                    {
                        if (processGoneSince < 0)
                            processGoneSince = elapsed;
                        else if (elapsed - processGoneSince >= ProcessGoneGraceMs)
                            break; // 游戏进程已退出（取消或异常结束），不再继续遮挡
                    }
                    else if (!waitHintShown && elapsed >= 4000)
                    {
                        waitHintShown = true;
                        var waitText = game.IsPlatformGame && !string.IsNullOrWhiteSpace(game.Platform)
                            ? $"正在通过 {game.Platform} 启动游戏…"
                            : "正在等待游戏启动…";
                        SetStatus(waitText);
                    }
                }
            }
        }
        catch { }

        if (!_exiting && session == Volatile.Read(ref _sessionId))
        {
            _uiQueue?.TryEnqueue(() =>
            {
                if (!_exiting && session == Volatile.Read(ref _sessionId))
                    BeginFadeOut(session, FadeOutMs);
            });
        }
    }

    private static void BeginFadeOut(int session, int durationMs)
    {
        if (!_isVisible || _isClosingFade) return;
        _isClosingFade = true;
        SetClickThrough(true); // 淡出期间立刻放行鼠标/触控点击到游戏窗口

        if (!_animationsEnabled || durationMs <= 0)
        {
            CompleteHide(session);
            return;
        }

        _contentAnim?.Stop();
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var sb = new Storyboard();
        if (_wallpaperScale is not null)
        {
            AddDoubleAnim(sb, _wallpaperScale, "ScaleX", _wallpaperScale.ScaleX, 1.045, durationMs, ease);
            AddDoubleAnim(sb, _wallpaperScale, "ScaleY", _wallpaperScale.ScaleY, 1.045, durationMs, ease);
        }
        if (_cardPanel is not null)
            AddDoubleAnim(sb, _cardPanel, "Opacity", _cardPanel.Opacity, 0, Math.Max(140, durationMs - 80), ease);
        _contentAnim = sb;
        sb.Begin();

        StartAlphaFade(from: _currentAlpha, to: 0, durationMs: durationMs, onDone: () => CompleteHide(session));
    }

    private static void CompleteHide(int session)
    {
        if (session != _sessionId) return;
        _alphaTimer?.Stop();
        _glintLoop?.Stop();
        _contentAnim?.Stop();
        _isVisible = false;
        _isClosingFade = false;
        if (_hwnd != 0)
            ShowWindow(_hwnd, SW_HIDE);
        // 及时释放壁纸引用，避免游戏运行期间占用显存
        if (_wallpaperImage is not null) _wallpaperImage.Source = null;
        if (_coverImage is not null) _coverImage.Source = null;
    }

    private static Action? _alphaDoneCallback;

    private static void StartAlphaFade(byte from, byte to, int durationMs, Action? onDone)
    {
        if (_uiQueue is null) return;
        _alphaTimer ??= CreateAlphaTimer(_uiQueue);
        _alphaFrom = from;
        _alphaTo = to;
        _alphaDurationMs = Math.Max(1, durationMs);
        _alphaStartMs = Environment.TickCount64;
        _alphaDoneCallback = onDone;
        _alphaTimer.Start();
    }

    private static DispatcherQueueTimer CreateAlphaTimer(DispatcherQueue queue)
    {
        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Tick += (_, _) =>
        {
            var t = Math.Clamp((Environment.TickCount64 - _alphaStartMs) / (double)_alphaDurationMs, 0.0, 1.0);
            // Smooth cubic easing
            var eased = _alphaTo > _alphaFrom
                ? 1.0 - Math.Pow(1.0 - t, 3)
                : (t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2);
            var alpha = (byte)Math.Clamp(Math.Round(_alphaFrom + (_alphaTo - _alphaFrom) * eased), 0, 255);
            SetAlpha(alpha);
            if (t >= 1.0)
            {
                timer.Stop();
                var cb = _alphaDoneCallback;
                _alphaDoneCallback = null;
                cb?.Invoke();
            }
        };
        return timer;
    }

    private static void SetAlpha(byte alpha)
    {
        _currentAlpha = alpha;
        if (_hwnd != 0)
            SetLayeredWindowAttributes(_hwnd, 0, alpha, LWA_ALPHA);
    }

    private static void SetClickThrough(bool clickThrough)
    {
        if (_hwnd == 0) return;
        var ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        var next = clickThrough ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
        if (next != ex) SetWindowLongPtr(_hwnd, GWL_EXSTYLE, (nint)next);
    }

    private static void AddDoubleAnim(
        Storyboard sb, DependencyObject target, string property,
        double from, double to, int durationMs, EasingFunctionBase ease)
    {
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromMilliseconds(durationMs),
            EasingFunction = ease
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const long WS_POPUP = 0x80000000L;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_HIDE = 0;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private static readonly nint HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hWnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hWnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
}
