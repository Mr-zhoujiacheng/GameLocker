using System.Text.Json;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.UI;
using Path = System.IO.Path;

namespace GameLocker;

internal sealed record NexusPopupLoginResult(bool LoggedIn, string? Username, bool IsPremium);

internal sealed record NexusPopupDownloadResult(
    string? DownloadedArchivePath,
    string? NxmUrl = null,
    bool Cancelled = false,
    string? ErrorMessage = null);

public sealed partial class GameLibraryPage
{
    private enum ModModalMode
    {
        None,
        Login,
        DownloadMod,
        Logout
    }

    private ModModalMode _modModalMode = ModModalMode.None;
    private Border? _modModalCard;
    private WebView2? _modModalWebView;
    private CoreWebView2DownloadOperation? _modModalActiveDownload;
    private string? _modModalActiveDownloadPath;
    private bool _modModalInProgressView;
    private bool _modModalHasSeenSignIn;
    private int _modModalSeq;
    private long _modModalLastTick;
    private long _modModalLastUiTick;
    private long _modModalLastBytes;
    private TaskCompletionSource<NexusPopupLoginResult>? _modModalLoginTcs;
    private TaskCompletionSource<NexusPopupDownloadResult>? _modModalDownloadTcs;

    private static string? _cachedModWebViewEnvDir;
    private static Task<CoreWebView2Environment>? _cachedModWebViewEnvTask;

    private static Task<CoreWebView2Environment> GetOrCreateModWebViewEnvironmentAsync(string userDataDir)
    {
        if (string.Equals(_cachedModWebViewEnvDir, userDataDir, StringComparison.OrdinalIgnoreCase)
            && _cachedModWebViewEnvTask is { IsFaulted: false, IsCanceled: false } existing)
        {
            return existing;
        }

        _cachedModWebViewEnvDir = userDataDir;
        var task = CoreWebView2Environment.CreateWithOptionsAsync(null, userDataDir, null).AsTask();
        _cachedModWebViewEnvTask = task;
        _ = task.ContinueWith(t =>
        {
            if (t.IsFaulted || t.IsCanceled)
            {
                if (ReferenceEquals(_cachedModWebViewEnvTask, task))
                    _cachedModWebViewEnvTask = null;
            }
        }, TaskScheduler.Default);
        return task;
    }

    private bool IsModWebModalOpen => _modModalMode != ModModalMode.None;

    private Task<NexusPopupLoginResult> ShowModWebLoginModalAsync()
    {
        CloseModWebModal(cancelled: true);

        var tcs = new TaskCompletionSource<NexusPopupLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _modModalLoginTcs = tcs;
        _modModalMode = ModModalMode.Login;

        OpenModWebModalCore(
            mode: ModModalMode.Login,
            title: "登录 Nexus Mods",
            subtitle: "登录一次即永久记住，后续下载 MOD 全程在软件内弹窗完成。",
            modTitle: "Nexus Mods",
            initialUrl: NexusWebSessionService.SignInUrl,
            downloadDir: null,
            fileNameHint: null,
            onProgress: null);

        return tcs.Task;
    }

    private Task<NexusPopupDownloadResult> ShowModWebDownloadModalAsync(
        string modName,
        string filePageUrl,
        string downloadDir,
        string? fileNameHint,
        Action<ModDownloadProgress>? onProgress = null)
    {
        CloseModWebModal(cancelled: true);

        var tcs = new TaskCompletionSource<NexusPopupDownloadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _modModalDownloadTcs = tcs;
        _modModalMode = ModModalMode.DownloadMod;

        var loggedIn = NexusWebSessionService.Load().IsLoggedIn;
        var subtitle = loggedIn
            ? "点击页面里的「Slow Download（免费）」或「Fast Download（会员）」，开始后自动接管进度并安装。"
            : "首次使用请先在此登录 N 网账号（永久记住），登录后点下载即自动接管并安装。";

        OpenModWebModalCore(
            mode: ModModalMode.DownloadMod,
            title: $"下载 MOD · {modName}",
            subtitle: subtitle,
            modTitle: modName,
            initialUrl: filePageUrl,
            downloadDir: downloadDir,
            fileNameHint: fileNameHint,
            onProgress: onProgress);

        return tcs.Task;
    }

    private Task LogoutModWebSessionAsync()
    {
        CloseModWebModal(cancelled: true);
        NexusWebSessionService.ClearMetadata();

        var tcs = new TaskCompletionSource<NexusPopupLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _modModalLoginTcs = tcs;
        _modModalMode = ModModalMode.Logout;

        OpenModWebModalCore(
            mode: ModModalMode.Logout,
            title: "退出 Nexus Mods",
            subtitle: "正在清理本地 N 网登录会话…",
            modTitle: "",
            initialUrl: "about:blank",
            downloadDir: null,
            fileNameHint: null,
            onProgress: null);

        return tcs.Task;
    }

    private void UpdateModWebModalSize()
    {
        if (_modModalCard is null || ModWebModalHost is null || ModWebModalHost.Visibility != Visibility.Visible)
            return;

        var hostW = ActualWidth > 0 ? ActualWidth : (XamlRoot?.Size.Width ?? 500);
        var hostH = ActualHeight > 0 ? ActualHeight : (XamlRoot?.Size.Height ?? 760);

        // 宽度与高度完全自适应当前侧边栏/全屏窗口尺寸，留出呼吸边距且不越界
        var horizPad = hostW >= 720 ? 48.0 : 20.0;
        var vertPad = hostH >= 760 ? 44.0 : 24.0;
        var targetWidth = Math.Min(760.0, Math.Max(260.0, hostW - horizPad));
        _modModalCard.Width = targetWidth;

        if (_modModalInProgressView || _modModalMode == ModModalMode.Logout)
        {
            _modModalCard.Height = double.NaN;
            _modModalCard.MaxHeight = Math.Min(420.0, Math.Max(220.0, hostH - vertPad));
        }
        else
        {
            _modModalCard.MaxHeight = double.PositiveInfinity;
            _modModalCard.Height = Math.Min(740.0, Math.Max(260.0, hostH - vertPad));
        }
    }

    private void OpenModWebModalCore(
        ModModalMode mode,
        string title,
        string subtitle,
        string modTitle,
        string initialUrl,
        string? downloadDir,
        string? fileNameHint,
        Action<ModDownloadProgress>? onProgress)
    {
        if (ModWebModalHost is null)
        {
            CloseModWebModal(cancelled: true);
            return;
        }

        var modalSeq = ++_modModalSeq;
        _detailGlow?.Hide();
        _modModalInProgressView = false;
        _modModalHasSeenSignIn = false;
        _modModalActiveDownload = null;
        _modModalActiveDownloadPath = null;

        var theme = SettingsService.Current.EffectiveTileTheme;
        var light = LauncherAppearance.UsesLightPages(theme);
        var modalRadiusValue = GameThemeVisuals.PanelCornerRadius(theme, 12);
        var modalRadius = new CornerRadius(modalRadiusValue);
        var btnRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 7));
        var opaquePopupBrush = LauncherPageTheme.CreateOpaquePopupBrush(SettingsService.Current);

        // 半透明主题遮罩（点击遮罩空白处可关闭，下载中与退出清理中防误触）
        var maskBrush = Application.Current.Resources.TryGetValue("LauncherPopupMask", out var rawMask) && rawMask is Brush themedMask
            ? themedMask
            : new SolidColorBrush(light ? Color.FromArgb(0x88, 0x0F, 0x17, 0x2A) : Color.FromArgb(0xBE, 0x04, 0x07, 0x0D));
        var backdrop = new Border
        {
            Background = maskBrush,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        backdrop.Tapped += (_, _) =>
        {
            if (_modModalActiveDownload is null && _modModalMode != ModModalMode.Logout)
                CloseModWebModal(cancelled: true, userInitiated: true);
        };

        // 弹窗内容根网格（顶栏 + 进度条 + WebView/下载体 + 圆角底部提示栏）
        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 1) 顶部主题标题栏
        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var subtitleBlock = new TextBlock
        {
            Text = subtitle,
            FontSize = 11.2,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var titleLine = new Grid { ColumnSpacing = 7 };
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleLine.Children.Add(mode == ModModalMode.Logout
            ? new FontIcon
            {
                Glyph = "\uE7E8",
                FontSize = 14,
                Foreground = LauncherPageTheme.Accent,
                VerticalAlignment = VerticalAlignment.Center
            }
            : CreateNexusModsLogo(17, branded: true));
        var modalTitleText = new TextBlock
        {
            Text = title,
            FontSize = 13.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(modalTitleText, 1);
        titleLine.Children.Add(modalTitleText);

        var titleStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                titleLine,
                subtitleBlock
            }
        };
        headerGrid.Children.Add(titleStack);

        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        var webView = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            DefaultBackgroundColor = light
                ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0xFF, 0x0B, 0x0F, 0x16)
        };
        _modModalWebView = webView;

        if (mode != ModModalMode.Logout)
        {
            var refreshBtn = new Button
            {
                MinWidth = 32,
                MinHeight = 32,
                Padding = new Thickness(7, 4, 7, 4),
                CornerRadius = btnRadius,
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Content = new FontIcon { Glyph = "\uE72C", FontSize = 12.5, Foreground = LauncherPageTheme.Ink }
            };
            AutomationProperties.SetName(refreshBtn, "刷新内置页面");
            ToolTipService.SetToolTip(refreshBtn, "刷新页面");
            refreshBtn.Click += (_, _) =>
            {
                try { webView.Reload(); } catch { }
            };
            headerActions.Children.Add(refreshBtn);
        }

        Button? confirmLoginBtn = null;
        if (mode == ModModalMode.Login)
        {
            confirmLoginBtn = new Button
            {
                MinHeight = 32,
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = btnRadius,
                Background = LauncherPageTheme.Accent,
                Foreground = LauncherPageTheme.OnAccent,
                BorderThickness = new Thickness(0),
                Content = new TextBlock { Text = "已登录", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.OnAccent }
            };
            AutomationProperties.SetName(confirmLoginBtn, "确认已完成登录");
            headerActions.Children.Add(confirmLoginBtn);
        }

        if (mode != ModModalMode.Logout)
        {
            var closeBtn = new Button
            {
                MinWidth = 32,
                MinHeight = 32,
                Padding = new Thickness(7, 4, 7, 4),
                CornerRadius = btnRadius,
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Content = new FontIcon { Glyph = "\uE711", FontSize = 12, Foreground = LauncherPageTheme.Ink }
            };
            AutomationProperties.SetName(closeBtn, "关闭弹窗");
            ToolTipService.SetToolTip(closeBtn, "关闭");
            closeBtn.Click += (_, _) => CloseModWebModal(cancelled: true, userInitiated: true);
            headerActions.Children.Add(closeBtn);
        }

        Grid.SetColumn(headerActions, 1);
        headerGrid.Children.Add(headerActions);

        var headerBorder = new Border
        {
            Padding = new Thickness(14, 11, 12, 10),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(modalRadius.TopLeft, modalRadius.TopRight, 0, 0),
            Child = headerGrid
        };
        cardGrid.Children.Add(headerBorder);

        // 2) 细进度条（网页加载期间显示）
        var topLoadingBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Height = 3,
            Foreground = LauncherPageTheme.Accent,
            IsIndeterminate = true,
            Visibility = Visibility.Visible
        };
        Grid.SetRow(topLoadingBar, 1);
        cardGrid.Children.Add(topLoadingBar);

        // 3) 主体容器：WebView2 + 原生下载进度视图
        var bodyHost = new Grid { Margin = new Thickness(0) };
        Grid.SetRow(bodyHost, 2);

        if (mode != ModModalMode.Logout)
            bodyHost.Children.Add(webView);
        else
        {
            // 退出登录时 WebView2 设为 1x1 透明执行清 Cookie，正面只展示原生提示
            webView.Width = 1;
            webView.Height = 1;
            webView.Opacity = 0;
            bodyHost.Children.Add(webView);
        }

        // 原生主题化下载进度面板（接管下载后隐藏网页、收缩弹窗为紧凑进度卡片）
        var dlTitleText = new TextBlock
        {
            Text = modTitle,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var dlPercentText = new TextBlock
        {
            Text = "0%",
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = LauncherPageTheme.Accent,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var dlProgressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Height = 7,
            CornerRadius = new CornerRadius(3.5),
            Foreground = LauncherPageTheme.Accent,
            IsIndeterminate = true
        };
        var dlDetailText = new TextBlock
        {
            Text = "正在连接下载节点，完成后将自动解压并启用…",
            FontSize = 11.8,
            LineHeight = 18,
            Foreground = LauncherPageTheme.MutedInk,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var cancelDlBtn = SecondaryIconButton("取消下载", "\uE711", () =>
        {
            CloseModWebModal(cancelled: true, userInitiated: true);
            return Task.CompletedTask;
        });
        cancelDlBtn.HorizontalAlignment = HorizontalAlignment.Center;
        cancelDlBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        cancelDlBtn.MinWidth = 128;

        var nativeProgressPanel = new Border
        {
            Padding = new Thickness(20, 22, 20, 20),
            Background = opaquePopupBrush,
            Visibility = mode == ModModalMode.Logout ? Visibility.Visible : Visibility.Collapsed,
            Child = new StackPanel
            {
                Spacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = mode == ModModalMode.Logout ? "\uE7E8" : "\uE896",
                        FontSize = 28,
                        Foreground = LauncherPageTheme.Accent,
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    dlTitleText,
                    dlPercentText,
                    dlProgressBar,
                    dlDetailText,
                    cancelDlBtn
                }
            }
        };
        if (mode == ModModalMode.Logout)
        {
            dlTitleText.Text = "正在退出 Nexus Mods…";
            dlPercentText.Visibility = Visibility.Collapsed;
            dlDetailText.Text = "正在清理本地登录 Cookie…";
            cancelDlBtn.Visibility = Visibility.Collapsed;
        }
        bodyHost.Children.Add(nativeProgressPanel);
        cardGrid.Children.Add(bodyHost);

        // 4) 圆角底部提示栏（隔离原生 WebView2 直角底边并提供快捷键提示）
        var footerBar = new Border
        {
            Height = 28,
            Padding = new Thickness(14, 0, 14, 0),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0, 0, Math.Max(0, modalRadiusValue - 1), Math.Max(0, modalRadiusValue - 1)),
            Child = new TextBlock
            {
                Text = mode == ModModalMode.Logout ? "正在清理登录状态…" : "按 B 或 Esc 关闭窗口",
                FontSize = 10.5,
                Foreground = LauncherPageTheme.MutedInk,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetRow(footerBar, 3);
        cardGrid.Children.Add(footerBar);

        var modalFrameHost = new Grid();
        modalFrameHost.Children.Add(cardGrid);
        if (GameThemeVisuals.CreateDialogFrame(theme) is { } themeDialogFrame)
        {
            themeDialogFrame.IsHitTestVisible = false;
            Canvas.SetZIndex(themeDialogFrame, 50);
            modalFrameHost.Children.Add(themeDialogFrame);
        }

        // 弹窗外框（完全跟随当前软件主题，含赛博切角/机甲细节/像素直角/浅色适配）
        var modalCard = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = modalRadius,
            Background = opaquePopupBrush,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            Child = modalFrameHost
        };
        _modModalCard = modalCard;

        GameThemeVisuals.ApplyPanelDetailsTo(modalCard, theme, popup: true);
        GameThemeVisuals.ApplyTypography(modalCard, theme);

        ModWebModalHost.Children.Clear();
        ModWebModalHost.Children.Add(backdrop);
        ModWebModalHost.Children.Add(modalCard);
        ModWebModalHost.Visibility = Visibility.Visible;

        SizeChanged -= OnPageSizeChangedForModModal;
        SizeChanged += OnPageSizeChangedForModModal;
        UpdateModWebModalSize();

        var loginCheckInFlight = false;
        var loginCompleted = false;
        async Task TryCompleteLoginAsync(bool manualConfirm)
        {
            if (modalSeq != _modModalSeq || _modModalMode != ModModalMode.Login || webView.CoreWebView2 is null || loginCheckInFlight || loginCompleted)
                return;
            loginCheckInFlight = true;
            try
            {
                var (loggedIn, username, isPremium) = await ProbeModModalNexusLoginAsync(webView.CoreWebView2);
                if (modalSeq != _modModalSeq || _modModalMode != ModModalMode.Login || webView.CoreWebView2 is null || loginCompleted)
                    return;
                if (!loggedIn && !manualConfirm) return;
                if (!loggedIn && manualConfirm)
                {
                    if (!_modModalHasSeenSignIn && webView.CoreWebView2.Source?.Contains("sign_in", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        subtitleBlock.Text = "请先在下方网页完成登录后再点击「已登录」。";
                        return;
                    }
                    subtitleBlock.Text = "正在校验登录状态…";
                    webView.CoreWebView2.Navigate(NexusWebSessionService.HomeUrl);
                    return;
                }

                loginCompleted = true;
                NexusWebSessionService.Save(new NexusWebSessionInfo
                {
                    IsLoggedIn = true,
                    Username = username,
                    IsPremium = isPremium
                });

                subtitleBlock.Text = !string.IsNullOrWhiteSpace(username)
                    ? $"✓ 已登录 Nexus Mods（{username}）"
                    : "✓ 已登录 Nexus Mods";
                if (confirmLoginBtn is not null) confirmLoginBtn.IsEnabled = false;
                var loginTcs = _modModalLoginTcs;
                _modModalLoginTcs = null;
                loginTcs?.TrySetResult(new NexusPopupLoginResult(true, username, isPremium));

                await Task.Delay(550);
                if (modalSeq == _modModalSeq)
                    CloseModWebModal(cancelled: false);
            }
            catch (Exception ex)
            {
                DebugLog.Write("[MOD弹窗] 检测登录态失败：" + ex.Message);
            }
            finally
            {
                loginCheckInFlight = false;
            }
        }

        if (confirmLoginBtn is not null)
            confirmLoginBtn.Click += async (_, _) => await TryCompleteLoginAsync(manualConfirm: true);

        // 异步初始化内置 WebView2（复用缓存的 CoreWebView2Environment）
        var userDataDir = NexusWebSessionService.WebViewUserDataFolder;
        _ = Task.Run(() => Directory.CreateDirectory(userDataDir)).ContinueWith(_ => DispatcherQueue.TryEnqueue(async () =>
        {
            if (modalSeq != _modModalSeq || _modModalMode != mode || !ReferenceEquals(_modModalWebView, webView)) return;
            try
            {
                var env = await GetOrCreateModWebViewEnvironmentAsync(userDataDir);
                if (modalSeq != _modModalSeq || _modModalMode != mode || !ReferenceEquals(_modModalWebView, webView)) return;

                await webView.EnsureCoreWebView2Async(env);
                if (modalSeq != _modModalSeq || _modModalMode != mode || !ReferenceEquals(_modModalWebView, webView)) return;

                var core = webView.CoreWebView2;
                if (core is null)
                    throw new InvalidOperationException("内置 WebView2 初始化失败，请确认已安装 WebView2 Runtime。");

                if (mode == ModModalMode.Logout)
                {
                    core.CookieManager.DeleteAllCookies();
                    NexusWebSessionService.ClearMetadata();
                    var logoutTcs = _modModalLoginTcs;
                    _modModalLoginTcs = null;
                    logoutTcs?.TrySetResult(new NexusPopupLoginResult(false, null, false));
                    if (modalSeq == _modModalSeq)
                        CloseModWebModal(cancelled: false);
                    return;
                }

                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = true;

                core.NewWindowRequested += (s, a) =>
                {
                    if (modalSeq != _modModalSeq) return;
                    if (!string.IsNullOrWhiteSpace(a.Uri))
                    {
                        a.Handled = true;
                        s.Navigate(a.Uri);
                    }
                };

                core.NavigationStarting += (_, a) =>
                {
                    if (modalSeq != _modModalSeq) return;
                    var uri = a.Uri ?? "";
                    if (uri.Contains("users.nexusmods.com/auth/sign_in", StringComparison.OrdinalIgnoreCase))
                        _modModalHasSeenSignIn = true;

                    if (mode == ModModalMode.DownloadMod && uri.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase))
                    {
                        a.Cancel = true;
                        var dlTcs = _modModalDownloadTcs;
                        _modModalDownloadTcs = null;
                        dlTcs?.TrySetResult(new NexusPopupDownloadResult(null, NxmUrl: uri, Cancelled: false));
                        CloseModWebModal(cancelled: false);
                        return;
                    }

                    if (_modModalActiveDownload is null)
                    {
                        topLoadingBar.IsIndeterminate = true;
                        topLoadingBar.Visibility = Visibility.Visible;
                    }
                };

                core.NavigationCompleted += async (s, _) =>
                {
                    if (modalSeq != _modModalSeq || _modModalMode != mode) return;
                    if (_modModalActiveDownload is null)
                    {
                        topLoadingBar.IsIndeterminate = false;
                        topLoadingBar.Visibility = Visibility.Collapsed;
                    }

                    var currentUrl = s.Source ?? "";
                    var isSignIn = currentUrl.Contains("users.nexusmods.com/auth/sign_in", StringComparison.OrdinalIgnoreCase)
                                   || currentUrl.Contains("users.nexusmods.com/auth/sign_up", StringComparison.OrdinalIgnoreCase);

                    if (mode == ModModalMode.Login)
                    {
                        if (!isSignIn && currentUrl.Contains("nexusmods.com", StringComparison.OrdinalIgnoreCase))
                            await TryCompleteLoginAsync(manualConfirm: false);
                    }
                    else if (mode == ModModalMode.DownloadMod && !isSignIn)
                    {
                        try
                        {
                            var (li, un, prem) = await ProbeModModalNexusLoginAsync(s);
                            if (modalSeq != _modModalSeq || _modModalMode != mode) return;
                            if (li)
                            {
                                NexusWebSessionService.Save(new NexusWebSessionInfo
                                {
                                    IsLoggedIn = true,
                                    Username = un,
                                    IsPremium = prem
                                });
                            }
                            const string scrollJs = @"(function(){
                                try {
                                    var target = document.querySelector('#slowDownloadButton, #fastDownloadButton, .mod-file-download, .download-btn, [data-e2eid=""slow-download""]');
                                    if (target && target.scrollIntoView) target.scrollIntoView({ behavior: 'smooth', block: 'center' });
                                } catch(e) {}
                            })()";
                            await s.ExecuteScriptAsync(scrollJs);
                        }
                        catch { }
                    }
                };

                core.DownloadStarting += (_, a) =>
                {
                    if (modalSeq != _modModalSeq || mode != ModModalMode.DownloadMod || string.IsNullOrWhiteSpace(downloadDir)) return;
                    try
                    {
                        Directory.CreateDirectory(downloadDir);
                        var suggested = Path.GetFileName(a.ResultFilePath);
                        if (string.IsNullOrWhiteSpace(suggested))
                            suggested = !string.IsNullOrWhiteSpace(fileNameHint) ? fileNameHint : $"nexus-mod-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.zip";
                        var safeName = SanitizeFileName(suggested);
                        var destPath = Path.Combine(downloadDir, safeName);
                        if (File.Exists(destPath))
                        {
                            try { File.Delete(destPath); }
                            catch
                            {
                                destPath = Path.Combine(downloadDir, $"{Path.GetFileNameWithoutExtension(safeName)}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}{Path.GetExtension(safeName)}");
                            }
                        }

                        a.ResultFilePath = destPath;
                        a.Handled = true;

                        var op = a.DownloadOperation;
                        _modModalActiveDownload = op;
                        _modModalActiveDownloadPath = destPath;
                        _modModalLastTick = Environment.TickCount64;
                        _modModalLastUiTick = 0;
                        _modModalLastBytes = 0;

                        // 切换为纯净主题化原生下载进度弹窗并自动收缩高度！
                        _modModalInProgressView = true;
                        webView.Visibility = Visibility.Collapsed;
                        topLoadingBar.Visibility = Visibility.Collapsed;
                        nativeProgressPanel.Visibility = Visibility.Visible;
                        subtitleBlock.Text = "正在自动下载 MOD，完成后立即解压并启用…";
                        dlTitleText.Text = string.IsNullOrWhiteSpace(modTitle) ? safeName : $"{modTitle}\n{safeName}";
                        dlPercentText.Text = "0%";
                        dlProgressBar.IsIndeterminate = true;
                        dlDetailText.Text = "正在连接 Nexus Mods 下载节点…";
                        UpdateModWebModalSize();

                        op.BytesReceivedChanged += (downloadOp, _) =>
                        {
                            if (modalSeq != _modModalSeq || !ReferenceEquals(_modModalActiveDownload, downloadOp)) return;
                            var received = downloadOp.BytesReceived;
                            long? total = downloadOp.TotalBytesToReceive > 0 ? downloadOp.TotalBytesToReceive : null;
                            var now = Environment.TickCount64;
                            var isFinal = total.HasValue && received >= total.Value;
                            if (!isFinal && _modModalLastUiTick != 0 && now - _modModalLastUiTick < 200)
                                return;

                            var elapsed = Math.Max(1, now - _modModalLastTick);
                            var speed = Math.Max(0, (received - _modModalLastBytes) * 1000.0 / elapsed);
                            _modModalLastTick = now;
                            _modModalLastUiTick = now;
                            _modModalLastBytes = received;

                            var prog = new ModDownloadProgress(received, total, speed);
                            onProgress?.Invoke(prog);

                            DispatcherQueue.TryEnqueue(() =>
                            {
                                if (modalSeq != _modModalSeq || !ReferenceEquals(_modModalActiveDownload, downloadOp)) return;
                                var sizeStr = total.HasValue
                                    ? $"{GameLibraryModService.FormatFileSize(received)} / {GameLibraryModService.FormatFileSize(total.Value)}"
                                    : GameLibraryModService.FormatFileSize(received);
                                var speedStr = speed > 0 ? $" · {GameLibraryModService.FormatFileSize((long)speed)}/s" : "";
                                dlDetailText.Text = $"{sizeStr}{speedStr}\n下载完成后自动解压部署到游戏目录";
                                if (prog.Fraction.HasValue)
                                {
                                    dlProgressBar.IsIndeterminate = false;
                                    dlProgressBar.Value = prog.Fraction.Value;
                                    dlPercentText.Text = $"{(int)Math.Round(prog.Fraction.Value * 100)}%";
                                }
                                else
                                {
                                    dlProgressBar.IsIndeterminate = true;
                                    dlPercentText.Text = GameLibraryModService.FormatFileSize(received);
                                }
                            });
                        };

                        op.StateChanged += (downloadOp, _) =>
                        {
                            if (modalSeq != _modModalSeq) return;
                            if (downloadOp.State == CoreWebView2DownloadState.Completed)
                            {
                                var finalPath = _modModalActiveDownloadPath;
                                _modModalActiveDownload = null;
                                DispatcherQueue.TryEnqueue(() =>
                                {
                                    if (modalSeq != _modModalSeq) return;
                                    dlPercentText.Text = "100%";
                                    dlProgressBar.IsIndeterminate = false;
                                    dlProgressBar.Value = 1;
                                    dlDetailText.Text = "✓ 下载完成，正在自动解压并部署…";
                                    var dlTcs = _modModalDownloadTcs;
                                    _modModalDownloadTcs = null;
                                    dlTcs?.TrySetResult(new NexusPopupDownloadResult(finalPath, Cancelled: false));
                                    CloseModWebModal(cancelled: false);
                                });
                            }
                            else if (downloadOp.State == CoreWebView2DownloadState.Interrupted)
                            {
                                var reason = downloadOp.InterruptReason.ToString();
                                _modModalActiveDownload = null;
                                DispatcherQueue.TryEnqueue(() =>
                                {
                                    if (modalSeq != _modModalSeq) return;
                                    _modModalInProgressView = false;
                                    nativeProgressPanel.Visibility = Visibility.Collapsed;
                                    webView.Visibility = Visibility.Visible;
                                    subtitleBlock.Text = $"下载中断（{reason}），可在页面重新点击下载重试。";
                                    UpdateModWebModalSize();
                                });
                            }
                        };
                    }
                    catch (Exception ex)
                    {
                        DebugLog.Write("[MOD弹窗] 接管下载流失败：" + ex.Message);
                        subtitleBlock.Text = "接管下载失败：" + ex.Message;
                    }
                };

                core.Navigate(initialUrl);
            }
            catch (Exception ex)
            {
                if (modalSeq != _modModalSeq) return;
                DebugLog.Write("[MOD弹窗] 内置 WebView2 启动失败：" + ex.Message);
                if (mode == ModModalMode.DownloadMod)
                {
                    var dlTcs = _modModalDownloadTcs;
                    _modModalDownloadTcs = null;
                    dlTcs?.TrySetResult(new NexusPopupDownloadResult(null, Cancelled: false, ErrorMessage: ex.Message));
                }
                else
                {
                    var loginTcs = _modModalLoginTcs;
                    _modModalLoginTcs = null;
                    loginTcs?.TrySetResult(new NexusPopupLoginResult(false, null, false));
                }
                CloseModWebModal(cancelled: false);
            }
        }));
    }

    private void OnPageSizeChangedForModModal(object sender, SizeChangedEventArgs e)
    {
        UpdateModWebModalSize();
    }

    private void CloseModWebModal(bool cancelled, bool userInitiated = false)
    {
        if (userInitiated && _modModalMode == ModModalMode.Logout)
            return;

        var wasOpen = _modModalMode != ModModalMode.None;
        _modModalSeq++;
        SizeChanged -= OnPageSizeChangedForModModal;

        var activeDl = _modModalActiveDownload;
        _modModalActiveDownload = null;
        if (cancelled && activeDl is { State: CoreWebView2DownloadState.InProgress })
        {
            try { activeDl.Cancel(); } catch { }
        }

        var prevWebView = _modModalWebView;
        _modModalWebView = null;
        _modModalCard = null;
        _modModalInProgressView = false;
        _modModalMode = ModModalMode.None;

        if (ModWebModalHost is not null)
        {
            ModWebModalHost.Children.Clear();
            ModWebModalHost.Visibility = Visibility.Collapsed;
        }

        if (prevWebView is not null)
        {
            try { prevWebView.Close(); } catch { }
        }

        var loginTcs = _modModalLoginTcs;
        _modModalLoginTcs = null;
        loginTcs?.TrySetResult(new NexusPopupLoginResult(false, null, false));

        var dlTcs = _modModalDownloadTcs;
        _modModalDownloadTcs = null;
        dlTcs?.TrySetResult(new NexusPopupDownloadResult(null, Cancelled: cancelled));

        if (wasOpen && _detailCursor is { } cursor && _game is not null && _dialog is null)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsModWebModalOpen && ReferenceEquals(_detailCursor, cursor) && _game is not null && _dialog is null)
                    _detailGlow?.Show(cursor);
            });
        }
    }

    private static async Task<(bool LoggedIn, string? Username, bool IsPremium)> ProbeModModalNexusLoginAsync(CoreWebView2 core)
    {
        var hasAuthCookie = false;
        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync("https://www.nexusmods.com");
            foreach (var c in cookies)
            {
                var name = c.Name ?? "";
                var val = c.Value ?? "";
                if (string.IsNullOrWhiteSpace(val)) continue;
                if ((name.Equals("member_id", StringComparison.OrdinalIgnoreCase) && long.TryParse(val, out var mid) && mid > 0)
                    || name.Equals("nexusmods_session", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("jwt_fingerprint", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("pass_hash", StringComparison.OrdinalIgnoreCase))
                {
                    hasAuthCookie = true;
                    break;
                }
            }
        }
        catch { }

        string? username = null;
        var isPremium = false;
        var domLoggedIn = false;
        try
        {
            const string script = @"(function(){
                try {
                    var name = window.current_user_name || (window.Nexus && window.Nexus.user && window.Nexus.user.name) || '';
                    var premium = !!(window.current_user_is_premium || (window.Nexus && window.Nexus.user && window.Nexus.user.isPremium));
                    if (!name) {
                        var el = document.querySelector('[data-e2eid=""user-menu-trigger""], .user-profile-menu [title], a[href*=""/users/""][title], img.user-avatar[alt]');
                        if (el) name = (el.getAttribute('title') || el.getAttribute('alt') || el.textContent || '').trim();
                    }
                    var hasLogout = !!document.querySelector('a[href*=""sign_out""], a[href*=""logout""], [data-e2eid=""user-menu-trigger""]');
                    return JSON.stringify({ loggedIn: !!(name || hasLogout), name: name || null, premium: premium });
                } catch(e) { return JSON.stringify({ loggedIn: false, name: null, premium: false }); }
            })()";

            var raw = await core.ExecuteScriptAsync(script);
            if (!string.IsNullOrWhiteSpace(raw) && raw != "null")
            {
                var json = JsonSerializer.Deserialize<string>(raw);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("loggedIn", out var li) && li.ValueKind == JsonValueKind.True)
                        domLoggedIn = true;
                    if (doc.RootElement.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String)
                    {
                        var candidate = nm.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(candidate)
                            && !candidate.Equals("Sign in", StringComparison.OrdinalIgnoreCase)
                            && !candidate.Equals("Log in", StringComparison.OrdinalIgnoreCase))
                            username = candidate;
                    }
                    if (doc.RootElement.TryGetProperty("premium", out var pr) && pr.ValueKind == JsonValueKind.True)
                        isPremium = true;
                }
            }
        }
        catch { }

        return (hasAuthCookie || domLoggedIn, username, isPremium);
    }
}
