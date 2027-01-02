using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using GameLocker.Services;

namespace GameLocker;

/// <summary>应用入口：创建主窗口并启动托盘/热键常驻</summary>
public partial class App : Application
{
    public static MainWindow? Main { get; private set; }

    private TrayHotkeyService? _tray;
    private Window? _fseHomeWindow;
    private Window? _onboardingPreview;
    private Mutex? _instanceMutex;
    private readonly CancellationTokenSource _startupCancellation = new();
    private Task _startupWork = Task.CompletedTask;
    private volatile bool _ownsMainInstance;

    public App()
    {
        XboxFullScreenStartupService.SyncResourcesPriInAppDir();
        InstallCrashLogging();
        InitializeComponent();
        // 兜底：即使退出路径没有走到 MainWindow.Closed，也把「任务栏隐藏」恢复
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (!_ownsMainInstance) return;
            try { SystemKeyboardWatcher.Apply(false); } catch { }
            try { ForegroundWatcherService.ResumeAutomaticPause(); } catch { }
            try { TaskbarControl.Shutdown(); } catch { }
            try { TopTaskbarMode.ForceRestore(); } catch { }
            try { StatusBarHost.Shutdown(); } catch { }
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    private bool AcquireSingleInstance(bool showDuplicateMessage = true)
    {
        try
        {
            _instanceMutex = new Mutex(false, @"Local\GameLocker.MainInstance");
            try
            {
                if (_instanceMutex.WaitOne(0)) return true;
            }
            catch (AbandonedMutexException)
            {
                // 上次异常退出时，系统已将互斥锁的所有权交给当前线程。
                return true;
            }
        }
        catch (UnauthorizedAccessException)
        {
            // 已提权的实例持有互斥锁时，普通权限实例也不能再次启动。
        }
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        if (showDuplicateMessage)
            MessageBoxW(IntPtr.Zero, "软件已在运行，请使用托盘图标打开现有窗口。", "GameLocker", 0x00000040 | 0x00010000);
        return false;
    }

    private bool BeginDesktopSession(bool fromAutoStart = false)
    {
        if (!AcquireSingleInstance(showDuplicateMessage: !fromAutoStart))
        {
            Exit();
            return false;
        }
        TopTaskbarMode.SetRestoreOwner(true);
        _ownsMainInstance = true;
        return true;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 提权监控助手模式（--monitor-helper <父进程PID>）：只跑 ETW 帧率采集并写共享内存，
        // 不创建主窗口，父进程退出或发出停止事件后自行结束。
        var argv = Environment.GetCommandLineArgs();
        if (argv.Length > 1 && argv[1] == TrainerWindowHost.Argument)
        {
            Environment.Exit(Task.Run(() => TrainerWindowHost.RunHelper(argv)).GetAwaiter().GetResult());
            return;
        }
        if (argv.Length > 1 && argv[1] == MsiClawSession.Argument)
        {
            Environment.Exit(Task.Run(() => MsiClawSession.RunHelper(argv)).GetAwaiter().GetResult());
            return;
        }

        // 主实例未运行时，允许显式恢复上次异常退出留下的顶部任务栏状态。
        if (Array.IndexOf(argv, "--restore-taskbar") >= 0)
        {
            try
            {
                if (AcquireSingleInstance())
                {
                    TopTaskbarMode.SetRestoreOwner(true);
                    TopTaskbarMode.ForceRestore();
                }
            }
            finally { Exit(); }
            return;
        }

        // 仅显示 XBOX 大屏幕模式预览（--xbox-big-screen-preview [--bigscreen-theme ps|xbox|switch]）：独立全屏预览主机风格游戏库主页，不启动常驻托盘。
        if (Array.IndexOf(argv, XboxFullScreenStartupService.PreviewArgument) >= 0)
        {
            var bsThemeIdx = Array.IndexOf(argv, "--bigscreen-theme");
            if (bsThemeIdx >= 0 && bsThemeIdx + 1 < argv.Length)
            {
                var raw = argv[bsThemeIdx + 1].Trim().ToLowerInvariant();
                SettingsService.Current.BigScreenTheme = raw switch
                {
                    "xbox" or "xb" => Models.BigScreenTheme.Xbox,
                    "switch" or "ns" or "nintendo" => Models.BigScreenTheme.Switch,
                    _ => Models.BigScreenTheme.PlayStation
                };
            }
            var swModeIdx = Array.IndexOf(argv, "--switch-mode");
            if (swModeIdx >= 0 && swModeIdx + 1 < argv.Length
                && Enum.TryParse<SwitchColorMode>(argv[swModeIdx + 1], ignoreCase: true, out var previewSwMode))
            {
                SettingsService.Current.SwitchColorMode = previewSwMode;
                SwitchThemeClock.Mode = previewSwMode;
            }
            Models.AppSettings.IsBigScreenSessionActive = true;
            var preview = new Window { Title = "Game Locker · 全屏模式预览" };
            preview.ExtendsContentIntoTitleBar = true;
            if (preview.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
            }
            var frame = new Frame();
            LauncherPageTheme.Apply(frame, SettingsService.Current, SettingsService.Current.GlassEffect);
            frame.NavigationFailed += (_, e) =>
            {
                LogCrash("XboxBigScreenPreview NavigationFailed", e.Exception);
                e.Handled = true;
            };
            preview.Content = Controls.XboxStartupView.Wrap(frame);
            var bounds = Microsoft.UI.Windowing.DisplayArea.Primary.OuterBounds;
            preview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
            XboxBigScreenHomeWindow.ApplyBorderlessFullscreenStyle(WinRT.Interop.WindowNative.GetWindowHandle(preview));
            preview.Activate();
            await Task.Delay(Array.IndexOf(argv, "--slow-start") >= 0 ? 3500 : 80);
            if (!preview.Visible) return;
            var ok = frame.Navigate(typeof(XboxBigScreenPage), null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            if (frame.Content is XboxBigScreenPage previewPage) previewPage.HostWindow = preview;
            if (!ok) LogCrash("XboxBigScreenPreview Navigate returned false", null);
            return;
        }

        // 仅显示设置主页（--settings-hub-preview）：确认「顶栏2」卡片位置，不启动启动器。
        if (Array.IndexOf(argv, "--settings-hub-preview") >= 0)
        {
            var preview = new Window { Title = "设置预览" };
            preview.Content = CreateLauncherPreviewFrame(preview);
            if (preview.Content is Frame frame) frame.Navigate(typeof(SettingsPage));
            preview.Activate();
            return;
        }

        // 右键诊断（--right-click-test）：把光标放到桌面并注入一次右键。
        if (Array.IndexOf(argv, "--right-click-test") >= 0)
        {
            SetCursorPos(600, 400);
            Thread.Sleep(150);
            KeySendService.SendMouse(KeySendService.MouseRight);
            return;
        }

        // 仅测试打开系统托盘（--open-tray-preview）。
        if (Array.IndexOf(argv, "--open-tray-preview") >= 0)
        {
            _ = TrayIconService.SetSystemTrayOpenAsync(true);
            return;
        }

        // 仅显示控制中心（--control-center-preview）：调弹层版式，不启动启动器/顶栏。
        if (Array.IndexOf(argv, "--control-center-preview") >= 0)
        {
            var monitor = Monitors.Primary();
            StatusBarControlCenterWindow.Toggle(monitor.Bounds.Right, monitor.Bounds.Top, monitor.Bounds.Top + 64, false);
            return;
        }

        // 仅显示「顶栏2」设置页（--statusbar-settings-preview）：用于调设置页版式，不启动启动器。
        if (Array.IndexOf(argv, "--statusbar-settings-preview") >= 0)
        {
            var preview = new Window { Title = "系统 设置预览" };
            preview.Content = CreateLauncherPreviewFrame(preview);
            if (preview.Content is Frame frame) frame.Navigate(typeof(StatusBarSettingsPage));
            preview.Activate();
            return;
        }

        // 仅显示系统优化预览（--sysopt-preview [panel|tiles]）：核对融合内存图标与隐私禁用更新开关，不启动常驻托盘。
        var sysOptPreviewIndex = Array.IndexOf(argv, "--sysopt-preview");
        if (sysOptPreviewIndex >= 0)
        {
            var mode = sysOptPreviewIndex + 1 < argv.Length ? argv[sysOptPreviewIndex + 1].ToLowerInvariant() : "panel";
            var preview = new Window { Title = $"系统优化预览 · {mode}" };
            preview.ExtendsContentIntoTitleBar = true;
            if (preview.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
            }
            var frame = CreateLauncherPreviewFrame(preview);
            preview.Content = frame;
            if (mode == "icons")
            {
                preview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, 1400, 1080));
                var host = new Grid
                {
                    Background = LauncherPageTheme.WorkSurface,
                    Padding = new Thickness(24)
                };
                var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                for (var c = 0; c < 6; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(98) });
                for (var r = 0; r < 4; r++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(92) });

                var accent = Windows.UI.Color.FromArgb(0xFF, 0x0E, 0xB4, 0xA4);
                var brush = TileStyle.ThemeGlyphBrush(darkInk: false, accent, noColor: false);
                var entries = new (Models.WidgetKind Kind, string Name)[]
                {
                    (Models.WidgetKind.Music, "音乐"),
                    (Models.WidgetKind.Weather, "天气"),
                    (Models.WidgetKind.System, "系统"),
                    (Models.WidgetKind.Performance, "性能控制"),
                    (Models.WidgetKind.Monitor, "性能监控"),
                    (Models.WidgetKind.DownloadMode, "下载模式"),
                    (Models.WidgetKind.Trainer, "修改器"),
                    (Models.WidgetKind.Backup, "游戏存档"),
                    (Models.WidgetKind.OptiScaler, "OptiScaler"),
                    (Models.WidgetKind.LosslessScaling, "小黄鸭"),
                    (Models.WidgetKind.Photos, "图片组"),
                    (Models.WidgetKind.Wallpaper, "壁纸"),
                    (Models.WidgetKind.Mapping, "磁贴映射"),
                    (Models.WidgetKind.GamepadMap, "手柄映射"),
                    (Models.WidgetKind.Foreground, "前台应用"),
                    (Models.WidgetKind.ScreenTranslate, "屏幕翻译"),
                    (Models.WidgetKind.Clash, "Clash"),
                    (Models.WidgetKind.FileTransfer, "文件传输"),
                    (Models.WidgetKind.Keyboard, "屏幕键盘"),
                    (Models.WidgetKind.RecycleBin, "回收站"),
                    (Models.WidgetKind.SystemOptimizer, "系统优化"),
                    (Models.WidgetKind.Power, "电源"),
                    (Models.WidgetKind.Settings, "设置"),
                };
                for (var i = 0; i < entries.Length; i++)
                {
                    var (kind, name) = entries[i];
                    var card = new Border
                    {
                        CornerRadius = new CornerRadius(10),
                        Background = LauncherPageTheme.Card,
                        BorderBrush = LauncherPageTheme.Border,
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(6),
                        Child = new StackPanel
                        {
                            Spacing = 7,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                WidgetIcons.Create(kind, 34, brush),
                                new TextBlock
                                {
                                    Text = name,
                                    FontSize = 11.5,
                                    Foreground = LauncherPageTheme.Ink,
                                    HorizontalAlignment = HorizontalAlignment.Center
                                }
                            }
                        }
                    };
                    Grid.SetRow(card, i / 6);
                    Grid.SetColumn(card, i % 6);
                    grid.Children.Add(card);
                }
                host.Children.Add(grid);
                frame.Content = host;
                preview.Activate();
                return;
            }

            if (mode == "widgets")
            {
                preview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, 1380, 960));
                var host = new Grid
                {
                    Background = LauncherPageTheme.WorkSurface,
                    Padding = new Thickness(24)
                };
                var outer = new StackPanel
                {
                    Spacing = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var small = TileStyle.Unit;
                var wideW = TileStyle.Unit * 2 + TileStyle.Gap;
                var accent = Windows.UI.Color.FromArgb(0xFF, 0x0E, 0xB4, 0xA4);

                // Row 1: 1x1 Small 尺寸合集（6 款）
                var smallRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
                var monS = new Models.LaunchItem { Name = "性能监控", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.Monitor, Size = Models.TileSize.Small };
                var (monSTile, monSRefs) = TileStyle.BuildMonitorTile(monS, small, small, accent, false);
                TileStyle.FillMonitorState(monSRefs, monS);
                var dlS = new Models.LaunchItem { Name = "下载模式", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.DownloadMode, Size = Models.TileSize.Small };
                var (dlSTile, dlSRefs) = TileStyle.BuildDownloadTile(dlS, small, small, accent, false);
                TileStyle.FillDownloadState(dlSRefs, dlS);
                var trS = new Models.LaunchItem { Name = "屏幕翻译", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.ScreenTranslate, Size = Models.TileSize.Small };
                var (trSTile, trSRefs) = TileStyle.BuildScreenTranslateTile(trS, small, small, accent, false);
                TileStyle.FillScreenTranslateState(trSRefs, trS);
                var optiSTile = TileStyle.BuildOptiScalerTile(new Models.LaunchItem { Name = "OptiScaler", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.OptiScaler, Size = Models.TileSize.Small }, small, small, accent, false);
                var bakSTile = TileStyle.BuildBackupTile(new Models.LaunchItem { Name = "游戏存档", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.Backup, Size = Models.TileSize.Small }, small, small, accent, false);
                var clashS = new Models.LaunchItem { Name = "Clash", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.Clash, Size = Models.TileSize.Small };
                var (clashSTile, clashSRefs) = TileStyle.BuildProxyTile(clashS, small, small, accent, false);
                TileStyle.FillProxyTile(clashSRefs, clashS);
                foreach (var t in new UIElement[] { monSTile, dlSTile, trSTile, optiSTile, bakSTile, clashSTile })
                    smallRow.Children.Add(t);
                outer.Children.Add(smallRow);

                // Row 2: 2x1 Wide 尺寸合集（2 行 × 3 列）
                var wideGrid = new Grid { ColumnSpacing = 12, RowSpacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
                for (var c = 0; c < 3; c++) wideGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                for (var r = 0; r < 2; r++) wideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var monW = new Models.LaunchItem { Name = "性能监控", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.Monitor, Size = Models.TileSize.Wide };
                var (monWTile, monWRefs) = TileStyle.BuildMonitorTile(monW, wideW, small, accent, false);
                TileStyle.FillMonitorState(monWRefs, monW);
                var dlW = new Models.LaunchItem { Name = "下载模式", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.DownloadMode, Size = Models.TileSize.Wide };
                var (dlWTile, dlWRefs) = TileStyle.BuildDownloadTile(dlW, wideW, small, accent, false);
                TileStyle.FillDownloadState(dlWRefs, dlW);
                var trW = new Models.LaunchItem { Name = "屏幕翻译", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.ScreenTranslate, Size = Models.TileSize.Wide };
                var (trWTile, trWRefs) = TileStyle.BuildScreenTranslateTile(trW, wideW, small, accent, false);
                TileStyle.FillScreenTranslateState(trWRefs, trW);
                var optiWTile = TileStyle.BuildOptiScalerTile(new Models.LaunchItem { Name = "OptiScaler", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.OptiScaler, Size = Models.TileSize.Wide }, wideW, small, accent, false);
                var bakWTile = TileStyle.BuildBackupTile(new Models.LaunchItem { Name = "游戏存档", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.Backup, Size = Models.TileSize.Wide }, wideW, small, accent, false);
                var clashW = new Models.LaunchItem { Name = "Clash", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.Clash, Size = Models.TileSize.Wide };
                var (clashWTile, clashWRefs) = TileStyle.BuildProxyTile(clashW, wideW, small, accent, false);
                TileStyle.FillProxyTile(clashWRefs, clashW);

                UIElement[] wTiles = [monWTile, dlWTile, trWTile, optiWTile, bakWTile, clashWTile];
                for (var i = 0; i < wTiles.Length; i++)
                {
                    Grid.SetRow((FrameworkElement)wTiles[i], i / 3);
                    Grid.SetColumn((FrameworkElement)wTiles[i], i % 3);
                    wideGrid.Children.Add(wTiles[i]);
                }
                outer.Children.Add(wideGrid);

                // Row 3: 2x2 Large 尺寸合集（3 款：有状态 + 双键）
                var largeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
                var monL = new Models.LaunchItem { Name = "性能监控", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.Monitor, Size = Models.TileSize.Large };
                var (monLTile, monLRefs) = TileStyle.BuildMonitorTile(monL, wideW, wideW, accent, false);
                TileStyle.FillMonitorState(monLRefs, monL);
                var optiLTile = TileStyle.BuildOptiScalerTile(new Models.LaunchItem { Name = "OptiScaler", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.OptiScaler, Size = Models.TileSize.Large }, wideW, wideW, accent, false);
                var clashL = new Models.LaunchItem { Name = "Clash", Kind = Models.LaunchKind.Widget, WidgetKind = Models.WidgetKind.Clash, Size = Models.TileSize.Large };
                var (clashLTile, clashLRefs) = TileStyle.BuildProxyTile(clashL, wideW, wideW, accent, false);
                TileStyle.FillProxyTile(clashLRefs, clashL);
                foreach (var t in new UIElement[] { monLTile, optiLTile, clashLTile })
                    largeRow.Children.Add(t);
                outer.Children.Add(largeRow);

                host.Children.Add(outer);
                frame.Content = host;
                preview.Activate();
                return;
            }

            if (mode == "tiles")
            {
                preview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, 760, 440));
                var host = new Grid
                {
                    Background = LauncherPageTheme.WorkSurface,
                    Padding = new Thickness(28, 24, 28, 24)
                };
                var stack = new StackPanel
                {
                    Spacing = 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var topHint = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Padding = new Thickness(12, 6, 12, 6),
                    CornerRadius = new CornerRadius(10),
                    Background = LauncherPageTheme.Surface,
                    BorderBrush = LauncherPageTheme.Border,
                    BorderThickness = new Thickness(1),
                    Child = new Controls.GamepadHintBar
                    {
                        BadgeScale = 0.9,
                        Highlight = true,
                        KeycapStyle = true,
                        TextScale = 1.25,
                        Hints = "A:一键清理",
                        UseLauncherTheme = true
                    }
                };
                stack.Children.Add(topHint);

                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 18,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var accent = Windows.UI.Color.FromArgb(0xFF, 0x0E, 0xB4, 0xA4);
                var sizes = new[]
                {
                    (Models.TileSize.Small, TileStyle.Unit, TileStyle.Unit),
                    (Models.TileSize.Wide, TileStyle.Unit * 2 + TileStyle.Gap, TileStyle.Unit),
                    (Models.TileSize.Large, TileStyle.Unit * 2 + TileStyle.Gap, TileStyle.Unit * 2 + TileStyle.Gap)
                };
                foreach (var (sz, w, h) in sizes)
                {
                    var sample = new Models.LaunchItem
                    {
                        Name = "系统优化",
                        Kind = Models.LaunchKind.Widget,
                        WidgetKind = Models.WidgetKind.SystemOptimizer,
                        OptimizerHomeAction = Models.SystemOptimizerAction.CleanMemory,
                        Size = sz
                    };
                    var (tile, refs) = TileStyle.BuildSystemOptimizerTile(sample, w, h, accent, noColor: false);
                    TileStyle.FillSystemOptimizerState(refs, sample);
                    row.Children.Add(tile);
                }
                stack.Children.Add(row);
                host.Children.Add(stack);
                frame.Content = host;
                preview.Activate();
                return;
            }

            preview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, 740, 820));
            frame.Navigate(typeof(MainPage));
            preview.Activate();
            if (frame.Content is MainPage mp)
            {
                mp.Loaded += (_, _) =>
                {
                    mp.DispatcherQueue.TryEnqueue(async () =>
                    {
                        await Task.Delay(180);
                        mp.OpenSystemOptimizerPanel(null, SystemOptimizerService.TweakCategory.Privacy);
                    });
                };
            }
            return;
        }

        // 仅显示抽屉展开大卡预览（--drawer-preview [index|demo|allapps|fan]）：用于截图核对抽屉卡片视觉，不启动常驻托盘。
        var drawerPreviewIndex = Array.IndexOf(argv, "--drawer-preview");
        if (drawerPreviewIndex >= 0)
        {
            var arg = drawerPreviewIndex + 1 < argv.Length ? argv[drawerPreviewIndex + 1] : "0";
            var demo = string.Equals(arg, "demo", StringComparison.OrdinalIgnoreCase);
            var specialMode = string.Equals(arg, "allapps", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "allapps-cat", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "running", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "fan", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "uninstall", StringComparison.OrdinalIgnoreCase)
                ? arg
                : null;
            var cardIndex = !demo && specialMode is null && int.TryParse(arg, out var idx) ? idx : 0;
            var preview = new Window { Title = "抽屉展开预览" };
            preview.ExtendsContentIntoTitleBar = true;
            if (preview.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
            }
            var frame = CreateLauncherPreviewFrame(preview);
            preview.Content = frame;
            preview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(120, 60, 960, 980));
            frame.Navigate(typeof(MainPage));
            preview.Activate();
            if (frame.Content is MainPage mp)
            {
                mp.Loaded += (_, _) =>
                {
                    mp.DispatcherQueue.TryEnqueue(async () =>
                    {
                        await Task.Delay(260);
                        mp.PreviewExpandedDrawer(cardIndex, demo, specialMode);
                    });
                };
            }
            return;
        }

        // 仅显示指定设置页（--settings-page-preview <name> [width height]）：用于批量截图核对所有设置页版式。
        var settingsPagePreviewIndex = Array.IndexOf(argv, "--settings-page-preview");
        if (settingsPagePreviewIndex >= 0 && settingsPagePreviewIndex + 1 < argv.Length)
        {
            var name = argv[settingsPagePreviewIndex + 1].ToLowerInvariant();
            var targetType = name switch
            {
                "settings" or "hub" => typeof(SettingsPage),
                "general" => typeof(GeneralPage),
                "appearance" => typeof(AppearancePage),
                "system" or "statusbar" => typeof(StatusBarSettingsPage),
                "keybind" or "controls" => typeof(KeybindPage),
                "drawer" => typeof(DrawerSettingsPage),
                "library" or "cardpack" => typeof(GameLibrarySettingsPage),
                "about" => typeof(AboutPage),
                _ => typeof(SettingsPage)
            };
            var preview = new Window { Title = $"设置预览 · {name}" };
            preview.ExtendsContentIntoTitleBar = true;
            if (preview.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
            }
            preview.Content = CreateLauncherPreviewFrame(preview);
            var previewWidth = 1024;
            var previewHeight = 1600;
            if (settingsPagePreviewIndex + 3 < argv.Length
                && int.TryParse(argv[settingsPagePreviewIndex + 2], out var reqW) && reqW > 0
                && int.TryParse(argv[settingsPagePreviewIndex + 3], out var reqH) && reqH > 0)
            {
                previewWidth = reqW;
                previewHeight = reqH;
            }
            preview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, previewWidth, previewHeight));
            if (preview.Content is Frame frame) frame.Navigate(targetType);
            preview.Activate();
            return;
        }

        // 仅显示「常规」设置页（--general-preview [width height]）：用于检查常规设置版式，不启动启动器。
        var generalPreviewIndex = Array.IndexOf(argv, "--general-preview");
        if (generalPreviewIndex >= 0)
        {
            var preview = new Window { Title = "常规 设置预览" };
            preview.ExtendsContentIntoTitleBar = true;
            if (preview.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
            }
            preview.Content = CreateLauncherPreviewFrame(preview);
            var previewWidth = 1024;
            var previewHeight = 1600;
            if (generalPreviewIndex + 2 < argv.Length
                && int.TryParse(argv[generalPreviewIndex + 1], out var reqW) && reqW > 0
                && int.TryParse(argv[generalPreviewIndex + 2], out var reqH) && reqH > 0)
            {
                previewWidth = reqW;
                previewHeight = reqH;
            }
            preview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, previewWidth, previewHeight));
            if (preview.Content is Frame frame) frame.Navigate(typeof(GeneralPage));
            preview.Activate();
            return;
        }

        // 仅显示「关于」页（--about-preview）：用于检查卡片圆角等版式，不启动启动器。
        if (Array.IndexOf(argv, "--about-preview") >= 0)
        {
            var preview = new Window { Title = "关于 设置预览" };
            preview.Content = CreateLauncherPreviewFrame(preview);
            if (preview.Content is Frame frame) frame.Navigate(typeof(AboutPage));
            preview.Activate();
            return;
        }

        // 仅显示添加小组件画廊页（--widget-preview）：用于检查小组件卡片版式，不启动启动器。
        if (Array.IndexOf(argv, "--widget-preview") >= 0)
        {
            var preview = new Window { Title = "小组件画廊预览" };
            preview.ExtendsContentIntoTitleBar = true;
            if (preview.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
            }
            preview.Content = CreateLauncherPreviewFrame(preview);
            if (preview.Content is Frame frame) frame.Navigate(typeof(WidgetPage));
            preview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, 1024, 1600));
            preview.Activate();
            return;
        }

        // 仅显示首次安装引导（--onboarding-preview）：不启动托盘常驻，便于直接预览与调试引导动效。
        if (Array.IndexOf(argv, "--onboarding-preview") >= 0)
        {
            var onboarding = new OnboardingWindow(isFirstRun: true, previewStandalone: true);
            _onboardingPreview = onboarding;
            onboarding.Closed += (_, _) => _onboardingPreview = null;
            onboarding.Activate();
            return;
        }

        // 仅显示磁贴编辑页（--edit-preview app|widget [WidgetKind]）：用于截图"项目编辑"/"组件设置"两页，
        // 不启动启动器；页面标题与表单由 AddItemPage 自身按传入条目决定。
        var editPreviewIndex = Array.IndexOf(argv, "--edit-preview");
        if (editPreviewIndex >= 0)
        {
            var wantWidget = editPreviewIndex + 1 < argv.Length
                && string.Equals(argv[editPreviewIndex + 1], "widget", StringComparison.OrdinalIgnoreCase);
            var widgetKind = Models.WidgetKind.Weather;
            if (wantWidget && editPreviewIndex + 2 < argv.Length
                && Enum.TryParse<Models.WidgetKind>(argv[editPreviewIndex + 2], true, out var requestedKind)
                && Enum.IsDefined(requestedKind))
                widgetKind = requestedKind;
            Models.LaunchItem? target = null;
            try
            {
                var saved = ConfigService.Load();
                target = wantWidget
                    ? saved.FirstOrDefault(i => i.Kind == Models.LaunchKind.Widget && i.WidgetKind == widgetKind)
                    : saved.FirstOrDefault(i => i.Kind == Models.LaunchKind.App);
            }
            catch (Exception ex) { DebugLog.Write("[预览] 编辑页读取条目失败：" + ex); }
            target ??= wantWidget
                ? new Models.LaunchItem
                {
                    Kind = Models.LaunchKind.Widget, WidgetKind = widgetKind,
                    Size = Models.TileSize.Large,
                    Name = widgetKind switch
                    {
                        Models.WidgetKind.Weather => "天气",
                        Models.WidgetKind.LosslessScaling => "小黄鸭",
                        Models.WidgetKind.Performance => "性能控制",
                        _ => widgetKind.ToString(),
                    },
                }
                : new Models.LaunchItem { Kind = Models.LaunchKind.App, Name = "Microsoft Edge" };
            var editPreview = new Window { Title = wantWidget ? $"组件设置预览 · {widgetKind}" : "项目编辑预览" };
            // 与主窗口一致：无边框 + 玻璃底 + 背景色叠色，页面本身是透明底
            editPreview.ExtendsContentIntoTitleBar = true;
            if (editPreview.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
            }
            var editFrame = CreateLauncherPreviewFrame(editPreview);
            editPreview.Content = editFrame;
            editFrame.Navigate(typeof(AddItemPage), target);
            var editPreviewSize = new Windows.Graphics.SizeInt32(1024, 1600);
            var editPreviewSizeIndex = Array.IndexOf(argv, "--edit-preview-size");
            if (editPreviewSizeIndex >= 0 && editPreviewSizeIndex + 2 < argv.Length
                && int.TryParse(argv[editPreviewSizeIndex + 1], out var previewWidth) && previewWidth > 0
                && int.TryParse(argv[editPreviewSizeIndex + 2], out var previewHeight) && previewHeight > 0)
                editPreviewSize = new Windows.Graphics.SizeInt32(previewWidth, previewHeight);
            editPreview.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, editPreviewSize.Width, editPreviewSize.Height));
            editPreview.Activate();
            return;
        }

        // 仅显示系统顶栏（--statusbar-preview）：用于截图调样式，不启动启动器。
        if (Array.IndexOf(argv, "--statusbar-preview") >= 0)
        {
            if (!BeginDesktopSession()) return;
            try
            {
                _ = StatusBarHost.InitializeAsync();
                _ = new StatusBarSettingsPage(); // 验证设置页 XAML 可构造
                DebugLog.Write("[预览] 顶栏2 已创建");
            }
            catch (Exception ex) { DebugLog.Write("[预览] 顶栏2 失败：" + ex); }
            return;
        }

        // 仅显示底栏与系统顶栏（--dock-preview）：用于截图与调样式，不启动启动器。
        if (Array.IndexOf(argv, "--dock-preview") >= 0)
        {
            if (!BeginDesktopSession()) return;
            try
            {
                _ = DockHost.InitializeAsync();
                _ = StatusBarHost.InitializeAsync();
                // 构建设置页，验证 XAML 与行构建不会在运行时抛异常
                _ = new DockSettingsPage();
                DebugLog.Write("[预览] 底栏已创建");
            }
            catch (Exception ex) { DebugLog.Write("[预览] 失败：" + ex); }
            return;
        }

        var xboxFseHelperIndex = Array.IndexOf(argv, XboxFullScreenStartupService.HelperArgument);
        if (xboxFseHelperIndex >= 0)
        {
            var operation = xboxFseHelperIndex + 1 < argv.Length ? argv[xboxFseHelperIndex + 1] : "";
            var validParent = xboxFseHelperIndex + 3 < argv.Length
                && int.TryParse(argv[xboxFseHelperIndex + 2], out _)
                && long.TryParse(argv[xboxFseHelperIndex + 3], out _);
            Environment.Exit(validParent
                ? XboxFullScreenStartupService.RunHelper(operation, int.Parse(argv[xboxFseHelperIndex + 2]), long.Parse(argv[xboxFseHelperIndex + 3]))
                : 2);
            return;
        }

        var edgePolicyIndex = Array.IndexOf(argv, SystemEdgeSwipePolicy.HelperArgument);
        if (edgePolicyIndex >= 0)
        {
            var operation = edgePolicyIndex + 1 < argv.Length ? argv[edgePolicyIndex + 1] : "";
            var validParent = edgePolicyIndex + 3 < argv.Length
                && int.TryParse(argv[edgePolicyIndex + 2], out _)
                && long.TryParse(argv[edgePolicyIndex + 3], out _);
            Environment.Exit(validParent
                ? SystemEdgeSwipePolicy.RunHelper(operation, int.Parse(argv[edgePolicyIndex + 2]), long.Parse(argv[edgePolicyIndex + 3]))
                : 2);
            return;
        }
        var sysOptIndex = Array.IndexOf(argv, SystemOptimizerService.HelperArgument);
        if (sysOptIndex >= 0)
        {
            var spec = sysOptIndex + 1 < argv.Length ? argv[sysOptIndex + 1] : "";
            var validParent = sysOptIndex + 3 < argv.Length
                && int.TryParse(argv[sysOptIndex + 2], out _)
                && long.TryParse(argv[sysOptIndex + 3], out _);
            Environment.Exit(validParent
                ? SystemOptimizerService.RunHelper(spec, int.Parse(argv[sysOptIndex + 2]), long.Parse(argv[sysOptIndex + 3]))
                : 2);
            return;
        }
        // 登录计划任务模式（--apply-cpu-power）：以管理员权限把已保存的 CPU 功耗写回硬件后退出，
        // 不创建窗口。放在单实例检查之前，避免开机自启已经在跑时任务被吞掉。
        if (Array.IndexOf(argv, "--apply-cpu-power") >= 0)
        {
            CpuPowerAutoApply.RunFromTask();
            Environment.Exit(0);
        }
        var powerIndex = Array.IndexOf(argv, "--cpu-power-helper");
        if (powerIndex >= 0 && powerIndex + 2 < argv.Length
            && int.TryParse(argv[powerIndex + 1], out var powerParent))
        {
            CpuPowerService.RunHelper(powerParent, argv[powerIndex + 2]);
            Environment.Exit(0);
        }
        var helperIndex = Array.IndexOf(argv, "--monitor-helper");
        if (helperIndex >= 0 && helperIndex + 1 < argv.Length
            && int.TryParse(argv[helperIndex + 1], out var parentPid))
        {
            MonitorHelperHost.Run(parentPid);
            Environment.Exit(0);
        }

        var fromAutoStart = Array.IndexOf(argv, SettingsService.AutoStartArgument) >= 0;
        var fromXboxBigScreen = Array.IndexOf(argv, XboxFullScreenStartupService.Argument) >= 0;
        var inSystemFse = XboxFullScreenStartupService.IsSystemFseActive();
        var hasPkgIdentity = XboxFullScreenStartupService.HasPackageIdentity();

        // 在竞争单实例锁之前持有事件，直到 MainWindow 注册监听。登录任务抢在窗口初始化前发出的信号也能保留。
        using var xboxActivation = XboxFullScreenStartupService.OpenActivationEvent();

        // 若由 Windows Xbox 全屏体验拉起本主页应用（或带 --xbox-big-screen 参数），
        // 但后台桌面常驻实例已存在：唤醒现有主实例立刻展示全屏大屏主页并退出本辅助进程，
        // 保证始终只有软件本体单实例运行（完整拥有右侧停靠主页、左侧卡包与全部录制按键）。
        if ((fromXboxBigScreen || (inSystemFse && hasPkgIdentity)) && !AcquireSingleInstance(showDuplicateMessage: false))
        {
            if (xboxActivation?.Set() == true || !SettingsService.Current.XboxBigScreenMode)
            {
                Exit();
                return;
            }
            var fseHome = new XboxBigScreenHomeWindow(embeddedInMain: false, showStartup: true, startupStatus: "正在进入大屏幕模式…");
            _fseHomeWindow = fseHome;
            fseHome.ActivateForeground();
            fseHome.ScheduleHomeLoad();
            return;
        }

        // 若上面 AcquireSingleInstance 已成功拿下互斥锁，标记拥有者；否则走正常单实例流程
        if (_instanceMutex is not null)
        {
            TopTaskbarMode.SetRestoreOwner(true);
            _ownsMainInstance = true;
        }
        else if (!BeginDesktopSession(fromAutoStart || fromXboxBigScreen))
        {
            return;
        }

        MigrateLegacyConfig();
        var settings = SettingsService.Current;
        if (settings.XboxBigScreenMode && settings.SystemEnabled)
        {
            SettingsService.Update(s =>
            {
                s.XboxBigScreenSavedSystemEnabled ??= s.SystemEnabled;
                s.SystemEnabled = false;
            });
        }
        var launchXboxBigScreen = XboxFullScreenStartupService.ShouldLaunchBigScreen(
            settings.XboxBigScreenMode, fromAutoStart, fromXboxBigScreen, inSystemFse);
        DebugLog.Write($"启动：PID={Environment.ProcessId} 自启={fromAutoStart} 大屏参数={fromXboxBigScreen} 大屏={launchXboxBigScreen} FSE={inSystemFse} Pkg={hasPkgIdentity} 程序={Environment.ProcessPath}");
        XboxBigScreenHomeWindow? startupHome = null;
        if (launchXboxBigScreen)
        {
            // 开机直达大屏模式：第一时间清理系统可能拉起的原版 Xbox 客户端进程，避免闪现抢屏
            _ = Task.Run(() => XboxFullScreenStartupService.CloseDefaultXboxHomeProcesses());
            // 先让合成器显示过渡动画，再初始化托盘、手柄、侧边栏和游戏库。
            startupHome = new XboxBigScreenHomeWindow(embeddedInMain: true, showStartup: true, startupStatus: "正在启动大屏幕模式…");
            startupHome.ActivateForeground();
            await Task.Delay(60);
            if (startupHome.IsClosed) return;
        }
        Main = new MainWindow();
        Main.Closed += (_, _) => SystemKeyboardWatcher.Apply(false);
        var main = Main;
        main.HideToTray(animate: false);
        _tray = new TrayHotkeyService(
            () => main.DispatcherQueue.TryEnqueue(main.ShowLauncherFromTray),
            () => main.DispatcherQueue.TryEnqueue(main.ExitApp),
            () => main.DispatcherQueue.TryEnqueue(main.OpenGamepadHelp),
            () => main.DispatcherQueue.TryEnqueue(main.EnterXboxBigScreenMode));

        if (startupHome != null)
            main.CompleteXboxStartup(startupHome);
        else if (!fromAutoStart && !launchXboxBigScreen && !settings.OnboardingCompleted)
            main.DispatcherQueue.TryEnqueue(() => main.OpenOnboarding(isFirstRun: true));

        var token = _startupCancellation.Token;
        _startupWork = Task.Run(() => InitializeBackground(token));
        main.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            if (token.IsCancellationRequested) return;
            SystemKeyboardWatcher.Apply(SettingsService.Current.TakeOverSystemKeyboard);
            // 初始化底栏/顶栏宿主（大屏幕模式下 SystemEnabled 已自动关闭，不会弹出窗口，同时保证关闭大屏后可立即恢复）
            try { await DockHost.InitializeAsync(); }
            catch (Exception ex) { DebugLog.Write("底栏初始化失败：" + ex); }
            if (token.IsCancellationRequested) return;
            try { await StatusBarHost.InitializeAsync(); }
            catch (Exception ex) { DebugLog.Write("顶栏初始化失败：" + ex); }
        });
        if (settings.AutoCheckUpdates)
            _ = CheckUpdatesAfterStartupAsync(token);
    }

    private static Frame CreateLauncherPreviewFrame(Window window)
    {
        var frame = new Frame();
        var settings = SettingsService.Current;
        var argv = Environment.GetCommandLineArgs();
        var themeIdx = Array.IndexOf(argv, "--preview-theme");
        if (themeIdx >= 0 && themeIdx + 1 < argv.Length
            && Enum.TryParse<Models.TileTheme>(argv[themeIdx + 1], ignoreCase: true, out var overrideTheme))
        {
            if (Models.AppSettings.TryGetBigScreenTheme(overrideTheme, out var previewBigScreen))
            {
                Models.AppSettings.IsBigScreenSessionActive = true;
                settings.BigScreenTheme = previewBigScreen;
            }
            else
            {
                settings.TileTheme = overrideTheme;
                settings.BackgroundColor = LauncherAppearance.ThemeBackground(overrideTheme);
            }
        }
        var swModeIdx = Array.IndexOf(argv, "--switch-mode");
        if (swModeIdx >= 0 && swModeIdx + 1 < argv.Length
            && Enum.TryParse<SwitchColorMode>(argv[swModeIdx + 1], ignoreCase: true, out var previewSwitchMode))
        {
            settings.SwitchColorMode = previewSwitchMode;
            SwitchThemeClock.Mode = previewSwitchMode;
        }
        AlwaysActiveAcrylicBackdrop? acrylic = null;
        var glass = LauncherPageTheme.ApplyWindowGlass(window, settings, ref acrylic);
        LauncherPageTheme.Apply(frame, settings, glass);
        if (LauncherPageTheme.UsesWindowSurface(settings)) frame.Background = LauncherPageTheme.WorkSurface;
        return frame;
    }

    private static void InitializeBackground(CancellationToken token)
    {
        try
        {
            SettingsService.EnsureAutoStartPath();
            var settings = SettingsService.Current;
            if (settings.UiSoundEnabled) UiSound.WarmUp();
            var coreResult = GameCpuService.Configure(settings.GameCoreCount, settings.GameCoreMode);
            if (!coreResult.Ok) LaunchService.Diag(coreResult.Message);
            PerformanceService.RememberBaseScheme();
            if (token.IsCancellationRequested) return;
            PowerProfileService.SynchronizeSavedCpuTarget();
            PowerProfileWatcher.Start();
            PowerProfileWatcher.Applied += SystemOptimizerService.EnforceHandheldSleepPolicyOnPowerChange;
            PowerResumeWatcher.Resumed += CpuPowerAutoApply.ReapplyIfActive;
            PowerResumeWatcher.Resumed += SystemOptimizerService.EnforceHandheldSleepPolicyOnResume;
            PowerResumeWatcher.Start();
            if (!token.IsCancellationRequested) CpuPowerService.ResumeSavedTakeover();
            if (!token.IsCancellationRequested) SystemOptimizerService.EnforceHandheldSleepPolicyIfActive("启动");
        }
        catch (Exception ex) { DebugLog.Write("后台初始化失败：" + ex); }
    }

    private static async Task CheckUpdatesAfterStartupAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            if (SettingsService.Current.AutoCheckUpdates) await UpdateService.AutoCheckAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { DebugLog.Write("自动检查更新失败：" + ex.Message); }
    }

    internal void BeginShutdown() => _startupCancellation.Cancel();

    internal async Task StopBackgroundWorkAsync()
    {
        await _startupWork;
        PowerProfileWatcher.Applied -= SystemOptimizerService.EnforceHandheldSleepPolicyOnPowerChange;
        PowerResumeWatcher.Resumed -= CpuPowerAutoApply.ReapplyIfActive;
        PowerResumeWatcher.Resumed -= SystemOptimizerService.EnforceHandheldSleepPolicyOnResume;
        await PowerProfileWatcher.StopAsync();
    }

    internal void DisposeTray()
    {
        _tray?.Dispose();
        _tray = null;
    }

    /// <summary>全局异常记录：写入 %APPDATA%\GameLocker\crash.log，便于定位闪退</summary>
    private void InstallCrashLogging()
    {
        UnhandledException += (_, e) =>
        {
            LogCrash($"WinUI UnhandledException ({e.Message})", e.Exception);
            e.Handled = true; // 记录后不闪退，便于连续复现
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogCrash("AppDomain", e.ExceptionObject as Exception);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash("UnobservedTask", e.Exception);
            e.SetObserved();
        };
        // 原生回调（窗口过程 / WinEvent）里抛出的互操作异常不会走到上面三个处理器就直接崩进程，
        // 这里只记录入口点/依赖库两类（0x80131523 / DllNotFound），作为闪退定位的最后依据
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is EntryPointNotFoundException or DllNotFoundException)
                LogCrash("FirstChance", e.Exception);
        };
    }

    private static void LogCrash(string source, Exception? ex)
    {
        try
        {
            // 导出的运行日志不包含 crash.log；仅同步本次记录期间的大屏异常，避免带出历史日志。
            if (DebugLog.Enabled && ex?.StackTrace?.Contains("GameLocker.XboxBigScreen", StringComparison.Ordinal) == true)
                DebugLog.Write($"[Xbox FSE] {source} 0x{ex.HResult:X8}\n{ex}");

            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}\n{ex}\n\n");
        }
        catch { }
    }

    /// <summary>旧名 GameLauncher 时期的配置迁移到新目录（仅当新目录尚无文件）</summary>
    private static void MigrateLegacyConfig()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var old = Path.Combine(appData, "GameLauncher");
        var @new = Path.Combine(appData, "GameLocker");
        if (!Directory.Exists(old)) return;
        Directory.CreateDirectory(@new);
        foreach (var file in new[] { "items.json", "settings.json" })
        {
            var src = Path.Combine(old, file);
            var dst = Path.Combine(@new, file);
            if (File.Exists(src) && !File.Exists(dst))
                File.Copy(src, dst);
        }
    }
}
