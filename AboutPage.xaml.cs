using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace GameLocker;

/// <summary>
/// 关于页：软件信息 + 更新设置（检查/下载 GitHub 最新版本、启动自动检查）
/// + 运行日志（默认关闭，开启后复现问题再导出到桌面）+ 作者入口。
/// 手柄：方向=选择条目，A=执行（检查/安装/切换/打开），X=导出日志，View(Select)/B=返回设置主页。
/// </summary>
public sealed partial class AboutPage : Page, ISettingsGamepad
{
    private int _index;
    private bool _ready;

    /// <summary>可导航卡片：检查与更新 / 导入导出数据 / 日志 / GitHub / QQ / 打赏</summary>
    private Button[] _cards = [];

    /// <summary>点在卡片内嵌按钮/开关上时，抑制卡片本身的一次点击</summary>
    private bool _suppressCardClick;

    /// <summary>正在导入或导出全量数据，防止重复触发</summary>
    private bool _dataBusy;
    private ContentDialog? _dataDialog;
    private ContentDialogResult? _dataDialogOverrideResult;
    internal bool IsDataDialogOpen => _dataDialog is not null;

    private static readonly SolidColorBrush CursorBrush = LauncherPageTheme.Accent;
    private static readonly SolidColorBrush ClearBrush =
        new(Microsoft.UI.Colors.Transparent);
    private SelectionGlow? _glow;

    /// <summary>本轮会话中找到的新版本（null=已是最新或尚未检查）</summary>
    private UpdateInfo? _update;

    /// <summary>正在检查或下载，防止重复触发</summary>
    private bool _busy;

    /// <summary>检查代次：切换正式/测试通道时递增，丢弃上一通道未返回的检查结果</summary>
    private int _checkEpoch;

    /// <summary>关于页软件图标连续点击 5 次切换正式版/测试版更新通道</summary>
    private readonly BetaChannelTapCounter _betaTapCounter = new();

    /// <summary>正在导出日志，防止重复触发</summary>
    private bool _exporting;

    /// <summary>下载进度轮询：下载在 UpdateService 里后台跑，页面重建后仍能接上进度</summary>
    private DispatcherTimer? _downloadWatch;

    public AboutPage()
    {
        InitializeComponent();
        // 卡片用手绘白框当光标：子控件拿到焦点时不再画系统焦点框
        FocusRing.Attach(this);
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, themeBrush: LauncherPageTheme.Accent);

        RefreshVersionBadge();

        // 非打包应用按输出目录直接取图标；文件缺失或解码失败时静默不显示
        try
        {
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "GameLocker-256.png");
            if (File.Exists(icon)) AppIconImage.Source = new BitmapImage(new Uri(icon));
        }
        catch { }

        GithubSub.Text = Text(AboutInfo.GithubUrl);
        QqSub.Text = AboutInfo.QqGroupNo.Length > 0
            ? $"群号 {AboutInfo.QqGroupNo}"
            : Text(AboutInfo.QqGroupUrl);
        DonateSub.Text = "你的支持就是我的动力！";
        CopyrightText.Text = $"© 2026 {AboutInfo.Author} · 保留所有权利";

        AutoCheckToggle.IsOn = SettingsService.Current.AutoCheckUpdates;
        LogToggle.IsOn = SettingsService.Current.DiagnosticLog;

        _cards =
        [
            UpdateCard, DataBackupCard, LogCard, GithubCard, QqCard, DonateCard
        ];

        // 卡片网格：宽窗口两列并整块居中，侧边栏窄窗口回成一列
        ContentScroll.SizeChanged += (_, _) => { LayoutCards(); CenterFooter(); };
        ContentStack.SizeChanged += (_, _) => CenterFooter();
        FooterSection.SizeChanged += (_, _) => CenterFooter();
        Loaded += (_, _) =>
        {
            LayoutCards();
            ApplyThemeVisuals(SettingsService.Current.TileTheme);
            CenterFooter();
            UpdateCursor(_index);
        };

        ShowKnownUpdate();
        RestoreDownloadState();
    }

    /// <summary>可否排两列的最小可用宽度</summary>
    private const double TwoColumnMinWidth = 560;

    /// <summary>按可用宽度重排：宽=两列 + 上下居中；窄=单列 + 靠上</summary>
    private void LayoutCards()
    {
        if (LinkGrid is null || ContentScroll is null) return;
        var avail = ContentScroll.ViewportWidth;
        if (avail <= 0) return;
        var two = avail >= TwoColumnMinWidth;

        LinkGrid.ColumnDefinitions[1].Width = two
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);

        for (var i = 0; i < _cards.Length; i++)
        {
            Grid.SetRow(_cards[i], two ? i / 2 : i);
            Grid.SetColumn(_cards[i], two ? i % 2 : 0);
        }
    }

    /// <summary>底部落款在「卡片下方的空白带」里垂直居中；空间不足时退回紧凑间距，随内容滚动</summary>
    private void CenterFooter()
    {
        if (ContentScroll is null || ContentStack is null || FooterSection is null) return;
        var viewport = ContentScroll.ViewportHeight;
        if (viewport <= 0) return;

        var paddingY = ContentScroll.Padding.Top + ContentScroll.Padding.Bottom;
        var footerHeight = FooterSection.ActualHeight;
        // 内容本体高度 = 整栈高度 - 落款自身高度 - 落款上下边距 - 与上一项的间距
        var body = ContentStack.ActualHeight - footerHeight
                   - FooterSection.Margin.Top - FooterSection.Margin.Bottom - ContentStack.Spacing;
        var band = viewport - paddingY - body - ContentStack.Spacing;
        var gap = Math.Clamp((band - footerHeight) / 2, 20, 200);

        if (Math.Abs(gap - FooterSection.Margin.Top) < 1) return;
        FooterSection.Margin = new Thickness(
            FooterSection.Margin.Left, gap, FooterSection.Margin.Right, FooterSection.Margin.Bottom);
    }

    private static readonly FontFamily FooterSansFont = new("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI");

    /// <summary>按当前主题同步底部「永久免费」胶囊与版权行的字体、材质、同心圆角与渐隐细线。</summary>
    internal void ApplyThemeVisuals(TileTheme theme)
    {
        if (FooterSection is null) return;
        var light = LauncherAppearance.UsesLightPages(theme);
        var comic = theme == TileTheme.PopComic;
        var accent = LauncherPageTheme.Accent.Color;
        var muted = LauncherPageTheme.MutedInk.Color;

        var footerFont = theme switch
        {
            TileTheme.PixelArcade => PixelArcadeVisuals.Type,
            TileTheme.RetroCrt => RetroCrtVisuals.MonoFont,
            _ => FooterSansFont
        };
        var badgeFontSize = theme == TileTheme.PixelArcade ? 13.5 : theme == TileTheme.RetroCrt ? 14.0 : 15.0;
        var thanksFontSize = theme == TileTheme.PixelArcade ? 14.0 : theme == TileTheme.RetroCrt ? 14.5 : 16.0;
        var copyrightFontSize = theme == TileTheme.PixelArcade ? 11.0 : 12.0;

        if (FreeBadgeText is not null)
        {
            FreeBadgeText.FontFamily = footerFont;
            FreeBadgeText.FontSize = badgeFontSize;
        }
        if (ThanksText is not null)
        {
            ThanksText.FontFamily = footerFont;
            ThanksText.FontSize = thanksFontSize;
        }
        if (CopyrightText is not null)
        {
            CopyrightText.FontFamily = footerFont;
            CopyrightText.FontSize = copyrightFontSize;
        }

        // 同心圆角：外胶囊 = 内标签圆角 + 6px 内边距，几何主题保持锋利方角/小切角
        var (outerRadius, innerRadius) = theme switch
        {
            TileTheme.PixelArcade or TileTheme.RetroCrt or TileTheme.Cyberpunk => (0.0, 0.0),
            TileTheme.MechaWorkshop => (4.0, 2.0),
            TileTheme.NightVoyage => (5.0, 3.0),
            TileTheme.PopComic or TileTheme.CrimsonObsidian => (6.0, 4.0),
            _ => (20.0, 14.0)
        };

        if (SloganPill is not null)
        {
            SloganPill.CornerRadius = new CornerRadius(outerRadius);
            SloganPill.BorderThickness = new Thickness(comic ? 1.5 : 1.0);
            if (comic)
            {
                SloganPill.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xF8, 0xE4));
                SloganPill.BorderBrush = new SolidColorBrush(PopComicVisuals.Ink);
            }
            else if (light)
            {
                SloganPill.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
                SloganPill.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x5C, accent.R, accent.G, accent.B));
            }
            else
            {
                var cardStop = LauncherPageTheme.Card.GradientStops.Count > 0
                    ? LauncherPageTheme.Card.GradientStops[0].Color
                    : Windows.UI.Color.FromArgb(0xFF, 0x20, 0x24, 0x2E);
                var tinted = LauncherAppearance.CompositeLayer(
                    Windows.UI.Color.FromArgb(0x18, accent.R, accent.G, accent.B),
                    Windows.UI.Color.FromArgb(0xFF, cardStop.R, cardStop.G, cardStop.B));
                SloganPill.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD6, tinted.R, tinted.G, tinted.B));
                SloganPill.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, accent.R, accent.G, accent.B));
            }
        }

        if (FreeBadge is not null)
        {
            FreeBadge.CornerRadius = new CornerRadius(innerRadius);
            FreeBadge.BorderThickness = new Thickness(comic ? 1.0 : 0.0);
            FreeBadge.BorderBrush = comic ? new SolidColorBrush(PopComicVisuals.Ink) : ClearBrush;
        }

        var rulePeak = Windows.UI.Color.FromArgb(light ? (byte)0x5C : (byte)0x68, muted.R, muted.G, muted.B);
        var ruleZero = Windows.UI.Color.FromArgb(0, muted.R, muted.G, muted.B);
        if (CopyrightLeftRule is not null)
        {
            CopyrightLeftRule.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = ruleZero },
                    new GradientStop { Offset = 1, Color = rulePeak }
                }
            };
        }
        if (CopyrightRightRule is not null)
        {
            CopyrightRightRule.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = rulePeak },
                    new GradientStop { Offset = 1, Color = ruleZero }
                }
            };
        }
    }

    /// <summary>未配置的入口显示为提示文字，避免空行</summary>
    private static string Text(string url) => string.IsNullOrWhiteSpace(url) ? "（未配置）" : url;

    private void RefreshVersionBadge() =>
        VersionText.Text = UpdateChannelLogic.FormatCurrentBadgeText(
            UpdateService.CurrentBuild, SettingsService.Current.UseBetaUpdates);

    private string FormatUpToDateText()
    {
        if (UpdateService.IsBetaChannelEnabled)
        {
            if (UpdateService.LastBetaReleaseMissing)
                return "测试通道已开启，暂无可用测试版";
            if (UpdateService.CurrentBuild.IsBeta)
                return UpdateService.CurrentBuild.BetaBuild is > 0
                    ? $"已是最新测试版 v{FormatVersion(UpdateService.CurrentVersion)} #{UpdateService.CurrentBuild.BetaBuild}"
                    : $"已是最新测试版 v{FormatVersion(UpdateService.CurrentVersion)}";
            return $"测试通道暂无更新（当前 v{FormatVersion(UpdateService.CurrentVersion)}）";
        }
        return $"已是最新版本 v{FormatVersion(UpdateService.CurrentVersion)}";
    }

    /// <summary>把启动时自动检查的结果同步到界面（无需再次联网）</summary>
    private void ShowKnownUpdate()
    {
        if (UpdateService.LatestFound is { } info)
        {
            ApplyUpdate(info);
            return;
        }
        if (UpdateService.AutoChecked)
            UpdateSub.Text = FormatUpToDateText();
        else if (UpdateService.IsBetaChannelEnabled)
            UpdateSub.Text = "点击立即检查 GitHub 最新测试版";
        else
            UpdateSub.Text = "点击立即检查 GitHub 新版本";
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = true;
        _index = 0;
        _betaTapCounter.Reset();
        RefreshVersionBadge();
        ApplyThemeVisuals(SettingsService.Current.TileTheme);
        FocusIndex(0);

        ShowKnownUpdate();
        RestoreDownloadState();
        // 启动自动检查关闭或尚未完成时，进入关于页补一次静默检查
        if (_update is null && !UpdateService.AutoChecked && SettingsService.Current.AutoCheckUpdates)
            _ = CheckAsync(silent: true);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _ready = false;
        _betaTapCounter.Reset();
        _dataDialog?.Hide();
        _downloadWatch?.Stop();
    }

    public bool ConsumedBack { get; private set; }

    public void HandleGamepad(GamepadButtons buttons)
    {
        if (!_ready) return;
        ConsumedBack = false;

        if (_dataDialog is { } dataDialog)
        {
            ConsumedBack = true;
            HandleDataDialogGamepad(dataDialog, buttons);
            return;
        }

        if (RedeemOverlay.Visibility == Visibility.Visible)
        {
            if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
            {
                CloseRedeemOverlay();
                ConsumedBack = true;
            }
            return;
        }

        if (buttons.HasFlag(GamepadButtons.DPadUp)) MoveBy(0, -1);
        else if (buttons.HasFlag(GamepadButtons.DPadDown)) MoveBy(0, 1);
        else if (buttons.HasFlag(GamepadButtons.DPadLeft)) MoveBy(-1, 0);
        else if (buttons.HasFlag(GamepadButtons.DPadRight)) MoveBy(1, 0);
        else if (buttons.HasFlag(GamepadButtons.X))
            _ = ExportAsync();
        else if (buttons.HasFlag(GamepadButtons.A))
            Open(_cards[_index].Tag as string);
    }

    /// <summary>宽窗口两列时左右换列、上下换行；单列时四个方向都是逐项移动</summary>
    private void MoveBy(int dx, int dy)
    {
        var two = LinkGrid.ColumnDefinitions[1].Width.Value > 0;
        if (!two)
        {
            var step = dx != 0 ? dx : dy;
            var nextSingle = Math.Clamp(_index + step, 0, _cards.Length - 1);
            if (nextSingle != _index) FocusIndex(nextSingle);
            return;
        }

        var row = _index / 2;
        var col = _index % 2;
        if (dx != 0)
        {
            var nc = col + dx;
            if (nc < 0 || nc > 1) return;
            var target = row * 2 + nc;
            if (target < _cards.Length) FocusIndex(target);
            return;
        }

        var nr = row + dy;
        var rows = (_cards.Length + 1) / 2;
        if (nr < 0 || nr >= rows) return;
        FocusIndex(Math.Min(nr * 2 + col, _cards.Length - 1));
    }

    /// <summary>移动光标：白框 + 必要时滚动到可见</summary>
    private void FocusIndex(int index)
    {
        _index = index;
        UpdateCursor(index);

        var c = _cards[index];
        try
        {
            SelectionGlow.ScrollIntoView(ContentScroll, c);
        }
        catch { }
    }

    /// <summary>给当前卡片画白框</summary>
    private void UpdateCursor(int index)
    {
        // 光标是卡片白框：先撤掉可能残留的系统焦点框，避免卡片内按钮上多出一圈
        FocusRing.HideCurrent(XamlRoot);
        for (var i = 0; i < _cards.Length; i++)
            _cards[i].BorderBrush = i == index ? CursorBrush : ClearBrush;
        if (index >= 0 && index < _cards.Length) _glow?.Show(_cards[index]);
        else _glow?.Hide();
    }

    /// <summary>鼠标/触摸点击卡片直接执行</summary>
    private void OnLinkCardClick(object sender, RoutedEventArgs e)
    {
        // 点在卡片内的「导出」按钮上时，不再执行卡片本身（避免顺带切换日志开关）
        if (_suppressCardClick)
        {
            _suppressCardClick = false;
            return;
        }
        if (sender is not Button card) return;
        var idx = Array.IndexOf(_cards, card);
        if (idx >= 0) FocusIndex(idx);
        Open(card.Tag as string);
    }

    /// <summary>按卡片 Tag 执行对应动作</summary>
    private void Open(string? tag)
    {
        switch (tag)
        {
            case "update":
                _ = CheckOrInstallAsync();
                break;
            case "databackup":
                _ = ShowDataBackupChoiceAsync();
                break;
            case "log":
                ToggleLog();
                break;
            case "qq":
                OpenUrl(AboutInfo.QqGroupUrl);
                break;
            case "donate":
                OpenUrl(AboutInfo.DonateUrl);
                break;
            default:
                OpenUrl(AboutInfo.GithubUrl);
                break;
        }
    }

    /// <summary>隐藏入口：关于页软件图标连续点击 5 次切换正式版/测试版更新通道</summary>
    private void OnAppIconPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
            && !e.GetCurrentPoint(AppIconBorder).Properties.IsLeftButtonPressed)
            return;

        if (!_betaTapCounter.RegisterTap(DateTimeOffset.UtcNow)) return;
        ToggleBetaChannel();
    }

    private void ToggleBetaChannel()
    {
        if (UpdateService.IsDownloading)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            return;
        }

        var next = !SettingsService.Current.UseBetaUpdates;
        SettingsService.Update(s => s.UseBetaUpdates = next);
        UpdateService.ResetCheckState();
        _update = null;
        _busy = false;
        RefreshVersionBadge();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);

        _ = CheckAsync(
            silent: false,
            force: true,
            checkingStatus: next ? "已切换到测试版通道，正在检查测试版…" : "已切回正式版通道，正在检查正式版…");
    }

    /// <summary>更新条目：无新版本时检查，有新版本时下载并安装</summary>
    private async Task CheckOrInstallAsync()
    {
        if (_busy) return;
        if (_update is { } info) Install(info);
        else await CheckAsync();
    }

    /// <summary>检查 GitHub 最新版本；silent=true 时不显示进度动画、失败也不改状态文字</summary>
    private async Task CheckAsync(bool silent = false, bool force = false, string? checkingStatus = null)
    {
        if (UpdateService.IsDownloading) return;
        if (_busy && !force) return;
        var epoch = ++_checkEpoch;
        _busy = true;
        if (!silent)
        {
            UpdateTitle.Text = "检查与更新";
            UpdateSub.Text = checkingStatus
                             ?? (UpdateService.IsBetaChannelEnabled ? "正在检查测试版…" : "正在检查…");
            UpdateProgress.Value = 0;
            UpdateProgress.IsIndeterminate = true;
            UpdateProgress.Visibility = Visibility.Visible;
        }
        try
        {
            var info = await UpdateService.CheckAsync();
            if (epoch != _checkEpoch) return;
            if (info is null)
            {
                _update = null;
                UpdateTitle.Text = "检查与更新";
                UpdateSub.Text = FormatUpToDateText();
            }
            else
            {
                ApplyUpdate(info);
            }
        }
        catch (Exception ex)
        {
            if (epoch != _checkEpoch) return;
            if (!silent) UpdateSub.Text = "检查失败：" + ex.Message;
        }
        finally
        {
            if (epoch == _checkEpoch)
            {
                _busy = false;
                UpdateProgress.IsIndeterminate = false;
                UpdateProgress.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ApplyUpdate(UpdateInfo info)
    {
        _update = info;
        var target = UpdateChannelLogic.FormatUpdateDisplayName(info);
        if (info.IsBeta)
        {
            UpdateTitle.Text = UpdateService.CurrentBuild.IsBeta
                ? $"下载并安装 {target}"
                : $"切换到 {target}";
        }
        else
        {
            UpdateTitle.Text = UpdateService.CurrentBuild.IsBeta
                ? $"切换回正式版 {target}"
                : $"下载并安装 {target}";
        }
        UpdateSub.Text = FirstLine(info.Notes)
                         ?? $"发现可安装版本（当前 v{FormatVersion(UpdateService.CurrentVersion)}），点击下载安装";
    }

    /// <summary>
    /// 下载安装包并静默启动安装。下载任务由 UpdateService 单例持有：
    /// 中途切出关于页不会重置进度，也不会重复下载同一个安装包。
    /// </summary>
    private void Install(UpdateInfo info)
    {
        _update = info;
        _busy = true;
        UpdateTitle.Text = $"正在下载 {UpdateChannelLogic.FormatUpdateDisplayName(info)}";
        UpdateSub.Text = "开始下载…";
        UpdateProgress.Value = 0;
        UpdateProgress.IsIndeterminate = false;
        UpdateProgress.Visibility = Visibility.Visible;
        try
        {
            var task = UpdateService.StartDownloadAsync(info);
            // 错误通过 UpdateService.LastDownloadError 在轮询里显示，这里只避免任务异常未观察
            _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            _busy = false;
            ShowDownloadFailed(info, ex.Message);
            return;
        }
        StartDownloadWatch();
    }

    /// <summary>重新进入关于页时：如果还在下载就恢复进度显示，而不是重置成"下载并安装"</summary>
    private void RestoreDownloadState()
    {
        if (UpdateService.DownloadingInfo is { } info && UpdateService.IsDownloading)
        {
            _update = info;
            _busy = true;
            UpdateTitle.Text = $"正在下载 {UpdateChannelLogic.FormatUpdateDisplayName(info)}";
            UpdateProgress.IsIndeterminate = false;
            UpdateProgress.Visibility = Visibility.Visible;
            ShowDownloadProgress();
            StartDownloadWatch();
            return;
        }
        if (UpdateService.LastDownloadError is { } error && _update is { } failed)
            ShowDownloadFailed(failed, error);
    }

    /// <summary>轮询 UpdateService 的下载进度（页面可能被重建，进度仍保存在服务里）</summary>
    private void StartDownloadWatch()
    {
        _downloadWatch ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _downloadWatch.Tick -= OnDownloadWatchTick;
        _downloadWatch.Tick += OnDownloadWatchTick;
        _downloadWatch.Start();
    }

    private void ShowDownloadProgress()
    {
        var percent = Math.Floor(UpdateService.DownloadProgress * 100);
        UpdateProgress.Value = percent;
        UpdateSub.Text = $"{UpdateService.DownloadStatus}… {percent:0}%";
    }

    private void OnDownloadWatchTick(object? sender, object e)
    {
        if (UpdateService.IsDownloading)
        {
            ShowDownloadProgress();
            return;
        }

        _downloadWatch?.Stop();
        if (UpdateService.LastDownloadError is { } error)
        {
            _busy = false;
            UpdateProgress.Visibility = Visibility.Collapsed;
            if (_update is { } info) ShowDownloadFailed(info, error);
            return;
        }
        // 安装程序已启动，旧实例正在退出；保持 busy 防止重复触发。
        UpdateProgress.Value = 100;
        UpdateSub.Text = "安装程序已启动，正在退出以完成更新…";
    }

    private void ShowDownloadFailed(UpdateInfo info, string error)
    {
        _busy = false;
        UpdateProgress.Visibility = Visibility.Collapsed;
        UpdateTitle.Text = $"重试下载并安装 {UpdateChannelLogic.FormatUpdateDisplayName(info)}";
        UpdateSub.Text = "更新失败：" + error;
    }

    /// <summary>打开神秘礼品兑换浮层。</summary>
    private void OnRedeemClick(object sender, RoutedEventArgs e)
    {
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        OpenRedeemOverlay();
    }

    private void OpenRedeemOverlay()
    {
        LauncherPageTheme.ApplyPopup(RedeemOverlay);
        // 强制兑换面板背景 100% 不透明，保留当前主题渐变配色，避免玻璃模式下透出底层文字
        var opaqueBg = new LinearGradientBrush
        {
            StartPoint = LauncherPageTheme.Popup.StartPoint,
            EndPoint = LauncherPageTheme.Popup.EndPoint
        };
        foreach (var stop in LauncherPageTheme.Popup.GradientStops)
        {
            opaqueBg.GradientStops.Add(new GradientStop
            {
                Offset = stop.Offset,
                Color = Windows.UI.Color.FromArgb(255, stop.Color.R, stop.Color.G, stop.Color.B)
            });
        }
        RedeemDialogCard.Background = opaqueBg;
        RedeemCodeInput.Text = "";
        RedeemFeedbackBanner.Visibility = Visibility.Collapsed;
        RedeemOverlay.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(() => RedeemCodeInput.Focus(FocusState.Programmatic));
    }

    private void CloseRedeemOverlay()
    {
        RedeemOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnRedeemBackdropTapped(object sender, TappedRoutedEventArgs e) => CloseRedeemOverlay();

    private void OnRedeemCardTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void OnRedeemCloseClick(object sender, RoutedEventArgs e) => CloseRedeemOverlay();

    private void OnRedeemInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            SubmitRedeemCode();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CloseRedeemOverlay();
        }
    }

    private void OnRedeemSubmitClick(object sender, RoutedEventArgs e) => SubmitRedeemCode();

    private void SubmitRedeemCode()
    {
        var result = RedeemGiftService.TryRedeem(RedeemCodeInput.Text);
        RedeemFeedbackTitle.Text = result.Title;
        RedeemFeedbackDetail.Text = result.Message;
        RedeemFeedbackIcon.Glyph = result.Success ? "\uE73E" : "\uE783";
        RedeemFeedbackIcon.Foreground = result.Success ? LauncherPageTheme.Accent : LauncherPageTheme.Danger;
        RedeemFeedbackTitle.Foreground = result.Success ? LauncherPageTheme.Ink : LauncherPageTheme.Danger;
        RedeemFeedbackBanner.Background = result.Success ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
        RedeemFeedbackBanner.BorderBrush = result.Success ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Danger;
        RedeemFeedbackBanner.Visibility = Visibility.Visible;

        if (result.Success)
        {
            RedeemCodeInput.Text = "";
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        }
        else if (SettingsService.Current.UiSoundEnabled)
        {
            UiSound.Play(UiSoundKind.Error);
        }
    }

    /// <summary>点击融合更新卡内的“启动检查”开关：只切换自动检查，不触发手动检查更新</summary>
    private void OnAutoCheckToggleClick(object sender, RoutedEventArgs e)
    {
        _suppressCardClick = true;
        DispatcherQueue.TryEnqueue(() => _suppressCardClick = false);
        ToggleAutoCheck();
    }

    /// <summary>切换“启动时检查更新”并立即保存</summary>
    private void ToggleAutoCheck()
    {
        var on = !AutoCheckToggle.IsOn;
        AutoCheckToggle.IsOn = on;
        SettingsService.Update(s => s.AutoCheckUpdates = on);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        if (on && !UpdateService.AutoChecked) _ = CheckAsync(silent: true);
    }

    /// <summary>点击卡片内的「导出」按钮：导出全部数据为可跨设备迁移的 zip 压缩包</summary>
    private void OnExportDataClick(object sender, RoutedEventArgs e)
    {
        _suppressCardClick = true;
        DispatcherQueue.TryEnqueue(() => _suppressCardClick = false);
        _ = ExportAllDataAsync();
    }

    /// <summary>点击卡片内的「导入」按钮：从备份 zip 恢复全部数据</summary>
    private void OnImportDataClick(object sender, RoutedEventArgs e)
    {
        _suppressCardClick = true;
        DispatcherQueue.TryEnqueue(() => _suppressCardClick = false);
        _ = ImportAllDataAsync();
    }

    /// <summary>点击卡片主体或手柄按 A 时提供导出/导入二选一弹窗</summary>
    private async Task ShowDataBackupChoiceAsync()
    {
        if (_dataBusy || IsDataDialogOpen || XamlRoot is null) return;
        var hints = new GamepadHintBar
        {
            TouchMode = true,
            CapsuleChips = true,
            UseLauncherTheme = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            Hints = "A:导入|X:导出|B:关闭"
        };
        hints.ApplyPanelStyle(SettingsService.Current.TileTheme, popup: true);
        var dlg = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "导入导出数据",
            Content = hints
        };
        dlg.Resources["ContentDialogMinHeight"] = 0d;
        dlg.Resources["ContentDialogMinWidth"] = 280d;
        dlg.Resources["ContentDialogMaxWidth"] = 320d;
        hints.HintTapped += key => HandleDataDialogGamepad(dlg, GamepadHintBar.ToGamepadButtons(key));
        dlg.PreviewKeyDown += OnDataChoiceKeyDown;
        var res = await ShowDataDialogAsync(dlg);
        if (res == ContentDialogResult.Primary) await ImportAllDataAsync();
        else if (res == ContentDialogResult.Secondary) await ExportAllDataAsync();
    }

    private void OnDataChoiceKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not ContentDialog dialog) return;
        var buttons = e.Key switch
        {
            VirtualKey.Enter or VirtualKey.A => GamepadButtons.A,
            VirtualKey.X => GamepadButtons.X,
            VirtualKey.Escape or VirtualKey.B => GamepadButtons.B,
            _ => GamepadButtons.None
        };
        if (buttons == GamepadButtons.None) return;
        e.Handled = true;
        HandleDataDialogGamepad(dialog, buttons);
    }

    private async Task<ContentDialogResult> ShowDataDialogAsync(ContentDialog dialog)
    {
        var settings = SettingsService.Current;
        var theme = settings.TileTheme;
        LauncherPageTheme.ApplyContentDialogChrome(dialog, settings);
        dialog.Title = new TextBlock
        {
            Text = (string)dialog.Title,
            FontFamily = GameThemeVisuals.HeadingFont(theme),
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        };
        if (dialog.Content is string text)
        {
            dialog.Content = new TextBlock
            {
                Text = text,
                FontFamily = GameThemeVisuals.HintFont(theme),
                Foreground = LauncherPageTheme.Ink,
                TextWrapping = TextWrapping.Wrap
            };
            dialog.Opened += OnDataDialogOpened;
        }

        var resources = dialog.Resources;
        resources["ContentDialogPadding"] = new Thickness(16, 16, 16, 16);
        resources["ButtonBackground"] = LauncherPageTheme.Surface;
        resources["ButtonBackgroundPointerOver"] = LauncherPageTheme.AccentTint;
        resources["ButtonBackgroundPressed"] = LauncherPageTheme.AccentTint;
        resources["ButtonForeground"] = LauncherPageTheme.Ink;
        resources["ButtonForegroundPointerOver"] = LauncherPageTheme.Ink;
        resources["ButtonForegroundPressed"] = LauncherPageTheme.Ink;
        resources["ButtonBorderBrush"] = LauncherPageTheme.Border;
        resources["ButtonBorderBrushPointerOver"] = LauncherPageTheme.AccentBorder;
        resources["ButtonBorderBrushPressed"] = LauncherPageTheme.Accent;
        resources["AccentButtonBackground"] = LauncherPageTheme.Accent;
        resources["AccentButtonBackgroundPointerOver"] = AccentState(Windows.UI.Color.FromArgb(0x18, 255, 255, 255));
        resources["AccentButtonBackgroundPressed"] = AccentState(Windows.UI.Color.FromArgb(0x20, 0, 0, 0));
        resources["AccentButtonForeground"] = LauncherPageTheme.OnAccent;
        resources["AccentButtonForegroundPointerOver"] = LauncherPageTheme.OnAccent;
        resources["AccentButtonForegroundPressed"] = LauncherPageTheme.OnAccent;
        _dataDialog = dialog;
        _dataDialogOverrideResult = null;
        _glow?.Hide();
        try
        {
            var result = await dialog.ShowAsync();
            return _ready ? _dataDialogOverrideResult ?? result : ContentDialogResult.None;
        }
        finally
        {
            dialog.Opened -= OnDataDialogOpened;
            dialog.PreviewKeyDown -= OnDataChoiceKeyDown;
            _dataDialog = null;
            _dataDialogOverrideResult = null;
            if (_ready) UpdateCursor(_index);
        }

        static SolidColorBrush AccentState(Windows.UI.Color overlay)
        {
            var color = LauncherAppearance.CompositeLayer(overlay, LauncherPageTheme.Accent.Color);
            return new SolidColorBrush(LauncherAppearance.EnsureTextContrast(color, LauncherPageTheme.OnAccent.Color));
        }
    }

    private static void OnDataDialogOpened(ContentDialog dialog, ContentDialogOpenedEventArgs args)
    {
        foreach (var button in FindDataDialogButtons(dialog))
        {
            var (key, label) = button.Name switch
            {
                "PrimaryButton" => ("A", dialog.PrimaryButtonText),
                "SecondaryButton" => ("X", dialog.SecondaryButtonText),
                "CloseButton" => ("B", dialog.CloseButtonText),
                _ => ("", "")
            };
            if (string.IsNullOrEmpty(label)) continue;

            var badge = new GamepadHintBar { TouchMode = true, UseLauncherTheme = true, Hints = key };
            badge.ApplyPanelStyle(SettingsService.Current.TileTheme, popup: true);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, IsHitTestVisible = false };
            row.Children.Add(badge);
            row.Children.Add(new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            button.Padding = new Thickness(6, 4, 6, 4);
            button.Content = row;
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAcceleratorKey(button, key);
        }
    }

    private static IEnumerable<Button> FindDataDialogButtons(DependencyObject root)
    {
        if (root is Button button)
        {
            yield return button;
            yield break;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var child in FindDataDialogButtons(VisualTreeHelper.GetChild(root, i)))
                yield return child;
        }
    }

    private void HandleDataDialogGamepad(ContentDialog dialog, GamepadButtons buttons)
    {
        if (!ReferenceEquals(_dataDialog, dialog) || _dataDialogOverrideResult is not null) return;
        var choice = dialog.Content is GamepadHintBar;
        if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
            _dataDialogOverrideResult = ContentDialogResult.None;
        else if (buttons.HasFlag(GamepadButtons.A) && dialog.IsPrimaryButtonEnabled && (choice || !string.IsNullOrEmpty(dialog.PrimaryButtonText)))
            _dataDialogOverrideResult = ContentDialogResult.Primary;
        else if (buttons.HasFlag(GamepadButtons.X) && dialog.IsSecondaryButtonEnabled && (choice || !string.IsNullOrEmpty(dialog.SecondaryButtonText)))
            _dataDialogOverrideResult = ContentDialogResult.Secondary;
        else return;
        dialog.Hide();
    }

    private async Task ExportAllDataAsync()
    {
        if (_dataBusy) return;
        _dataBusy = true;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.Desktop,
                SuggestedFileName = $"GameLocker-数据备份-{DateTime.Now:yyyyMMdd-HHmm}"
            };
            picker.FileTypeChoices.Add("GameLocker 备份包 (.zip)", [".zip"]);
            if (App.Main is not null)
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Main));

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            DataBackupSub.Text = "正在打包导出全部数据…";
            var result = await AppDataTransferService.ExportAsync(file.Path);
            DataBackupSub.Text = $"已导出 {result.FileCount} 个文件（{AppDataTransferService.FormatSize(result.TotalBytes)}）：{file.Name}";
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        }
        catch (Exception ex)
        {
            DataBackupSub.Text = "导出失败：" + ex.Message;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
        }
        finally
        {
            _dataBusy = false;
        }
    }

    private async Task ImportAllDataAsync()
    {
        if (_dataBusy) return;
        _dataBusy = true;
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.Desktop
            };
            picker.FileTypeFilter.Add(".zip");
            if (App.Main is not null)
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Main));

            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            var manifest = AppDataTransferService.InspectBackup(file.Path);
            if (manifest is null)
            {
                DataBackupSub.Text = "导入失败：所选文件不是有效的 GameLocker 备份包";
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                return;
            }

            if (XamlRoot is not null)
            {
                var localTime = manifest.ExportedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                var sections = manifest.Sections.Length > 0 ? string.Join("、", manifest.Sections) : "全部配置";
                var confirm = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = "确认导入备份数据",
                    Content = $"备份时间：{localTime}\n来源设备：{manifest.SourceMachine}（v{manifest.AppVersion}）\n包含内容：{sections}\n文件数量：{manifest.FileCount} 个（{AppDataTransferService.FormatSize(manifest.TotalBytes)}）\n\n导入将覆盖本机现有配置与磁贴（导入前会自动保留一份本地回滚副本）。是否继续？",
                    PrimaryButtonText = "确认导入",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await ShowDataDialogAsync(confirm) != ContentDialogResult.Primary) return;
            }

            DataBackupSub.Text = "正在导入并恢复数据…";
            var result = await AppDataTransferService.ImportAsync(file.Path);

            // 同步当前页与主题状态
            AutoCheckToggle.IsOn = SettingsService.Current.AutoCheckUpdates;
            LogToggle.IsOn = SettingsService.Current.DiagnosticLog;
            RefreshVersionBadge();
            App.Main?.ApplyBackground();

            DataBackupSub.Text = $"已导入 {result.FileCount} 个文件（{AppDataTransferService.FormatSize(result.TotalBytes)}），建议重启软件生效";
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);

            if (XamlRoot is not null)
            {
                var restartDlg = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = "数据导入完成",
                    Content = $"已成功恢复 {result.FileCount} 个数据文件（含主页磁贴、设置、底栏、游戏库与封面壁纸）。\n立即重启软件即可让全部页面与磁贴完整生效。",
                    PrimaryButtonText = "立即重启",
                    CloseButtonText = "稍后重启",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await ShowDataDialogAsync(restartDlg) == ContentDialogResult.Primary)
                    AppDataTransferService.RestartApplication();
            }
        }
        catch (Exception ex)
        {
            DataBackupSub.Text = "导入失败：" + ex.Message;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
        }
        finally
        {
            _dataBusy = false;
        }
    }

    /// <summary>
    /// 切换「记录运行日志」并立即保存。打开时清空旧日志（导出即本次复现的内容），
    /// 关闭时先写一行再禁用，便于日志里看到用户何时停用。
    /// </summary>
    private void ToggleLog()
    {
        var on = !LogToggle.IsOn;
        LogToggle.IsOn = on;
        if (!on) DebugLog.Write("日志已关闭（用户手动关闭）");
        SettingsService.Update(s => s.DiagnosticLog = on);
        if (on) DebugLog.Reset();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        ExportSub.Text = on
            ? "正在记录，复现问题后点「导出」保存"
            : "默认关闭，复现问题后点「导出」保存";
    }

    /// <summary>点击卡片内的「导出」按钮：只导出，不切换日志开关</summary>
    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        _suppressCardClick = true;
        // 卡片 Click 会紧随其后同步触发，本轮事件结束后再放开抑制
        DispatcherQueue.TryEnqueue(() => _suppressCardClick = false);
        _ = ExportAsync();
    }

    /// <summary>把运行日志 + 显卡/温度诊断导出成一个 txt 到桌面（默认位置），结果显示在条目说明里</summary>
    private async Task ExportAsync()
    {
        if (_exporting) return;
        _exporting = true;
        ExportSub.Text = "正在导出…";
        try
        {
            var path = await Task.Run(DebugLog.Export);
            ExportSub.Text = path is null
                ? "导出失败：桌面目录不可写"
                : $"已导出到桌面：{Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            ExportSub.Text = "导出失败：" + ex.Message;
        }
        finally
        {
            _exporting = false;
        }
    }

    /// <summary>release 说明取第一行非空文本，跳过 HTML 元数据注释并去掉 markdown 符号后限长</summary>
    private static string? FirstLine(string? notes) => UpdateChannelLogic.FirstReadableLine(notes);

    private static string FormatVersion(Version v) => UpdateChannelLogic.FormatVersion(v);

    /// <summary>交给系统默认浏览器/应用打开；链接未配置或非法时静默忽略</summary>
    private static async void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri(url)); }
        catch { }
    }

    public bool IsCapturing => false;
    public void CaptureButtons(GamepadButtons pressed) { }
    public void NotifyAllReleased() { }
}

/// <summary>
/// 关于页展示的作者信息。改这里即可（留空则页面显示「（未配置）」）：
/// GitHub 仓库地址、QQ 群号与加群链接、打赏跳转链接、作者署名。
/// </summary>
internal static class AboutInfo
{
    public const string Author = "V";

    /// <summary>GitHub 仓库地址</summary>
    public const string GithubUrl = "https://github.com/Mr-zhoujiacheng/GameLocker";

    /// <summary>QQ 群号（仅展示用，可留空）</summary>
    public const string QqGroupNo = "1109469118";

    /// <summary>QQ 加群链接（点击跳转，可留空）</summary>
    public const string QqGroupUrl =
        "https://qun.qq.com/universal-share/share?ac=1" +
        "&authKey=0vDImrfZWREe3%2Bj4NBiLBrD41v1YG4JD763v1SJBX4SdZUiFJk0ByM272XbwRUBa" +
        "&busi_data=eyJncm91cENvZGUiOiIxMTA5NDY5MTE4IiwidG9rZW4iOiJhZTZDdWVIU09EK21va3hmalFqOC9aNTN6QXRrdEhpR2VEZUU3UThTdy9aQmRkd0ptcHRaUU8rcmxEdWU3dFFYIiwidWluIjoiMTI4MDMyNDIwNSJ9" +
        "&data=DJLSbt2o1eIocRPUQjMLoW6HbmHDqk4oXvij7xdehJC3e6FcsjJodTIAz4k9zjKjl1nfYzlOw9S6CXqRdtNKSw" +
        "&svctype=4&tempid=h5_group_info";

    /// <summary>打赏跳转链接（爱发电 / 赞赏码页面等）</summary>
    public const string DonateUrl = "https://afdian.com/a/MRZhou";
}
