using System.Diagnostics;
using System.Net.Http;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace GameLocker;

public sealed partial class XboxBigScreenPage
{
    private static readonly SolidColorBrush GoldBrush = new(Color.FromArgb(0xFF, 0xFF, 0xD8, 0x73));
    private static readonly SolidColorBrush GoldSoftBrush = new(Color.FromArgb(0xD8, 0xFF, 0xE6, 0xA4));
    private static readonly SolidColorBrush MemoryAccentBrush = new(Color.FromArgb(0xFF, 0xFF, 0xB8, 0x7A));
    private static readonly SolidColorBrush MemoryLilacBrush = new(Color.FromArgb(0xFF, 0xC4, 0xA8, 0xFF));
    private static readonly SolidColorBrush CardDarkBg = new(Color.FromArgb(0xFF, 0x0C, 0x12, 0x20));

    private sealed record DetailShelfEntry(Button Button, Action Activate);

    private readonly List<DetailShelfEntry> _row1Cards = [];
    private readonly List<DetailShelfEntry> _row2NewsCards = [];
    private readonly List<DetailShelfEntry> _row3MediaCards = [];

    private int _row1FocusIndex;
    private int _row2FocusIndex;
    private int _row3FocusIndex;
    private Task? _overviewWork;
    private int _newsImageLoads;

    // 详情页两排一屏自适应尺寸（由 DetailRowsScroll 视口高度动态计算，确保任意分辨率下每屏严格仅显示 2 排）
    private double _detailRow1Height = 236;
    private double _detailNewsCardWidth = 342;
    private double _detailNewsCardHeight = 206;
    private double _detailMediaCardWidth = 342;
    private double _detailMediaCardHeight = 201;
    private Grid? _aboutPosterShell;

    private void OnDetailRowsScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 100)
            UpdateDetailRowsViewportLayout(preserveCurrentPage: true);
    }

    private void UpdateDetailRowsViewportLayout(bool preserveCurrentPage = false)
    {
        if (DetailRowsScroll is null || DetailShelfStage is null) return;
        var viewport = DetailRowsScroll.ViewportHeight > 100
            ? DetailRowsScroll.ViewportHeight
            : (DetailRowsScroll.ActualHeight > 100 ? DetailRowsScroll.ActualHeight : 525.0);

        // 详情页展开时 DetailStageTransform.TranslateY = 4，扣除底部被 MainStage.Clip 裁去的 4px
        var visH = Math.Max(360.0, viewport - 4.0);
        var padTop = Math.Clamp(Math.Round(visH * 0.016), 8.0, 20.0);
        var defaultGap = Math.Max(padTop + 12.0, Math.Clamp(Math.Round(visH * 0.044), 20.0, 32.0));
        var pairTarget = Math.Max(320.0, visH + 12.0 - padTop - 2.0 * defaultGap);

        var row1H = Math.Clamp(Math.Round(pairTarget * 0.495), 196.0, 330.0);
        var row2H = Math.Clamp(Math.Round(pairTarget * 0.505), 200.0, 340.0);
        var row3H = Math.Clamp(Math.Round(pairTarget * 0.495), 196.0, 330.0);

        // 恒等式：padTop + row1H + gap + row2H + gap = visH + 12
        // → 第一页：第1排+第2排完整展示且底部留白 >=10px，第3排起点 >= visH+12（首屏 0px 露头）
        // → 第二页（滚动到 Row2TopY - padTop）：第1排底边 <= -12px（顶边 0px 残留），第2排+第3排完整同屏
        var gap = Math.Max(padTop + 12.0, Math.Ceiling((visH + 12.0 - padTop - row1H - row2H) / 2.0));

        var header2H = Row2NewsHeader?.ActualHeight > 4 ? Row2NewsHeader.ActualHeight : 22.0;
        var header3H = Row3MediaHeader?.ActualHeight > 4 ? Row3MediaHeader.ActualHeight : 22.0;
        var chrome2 = header2H + 14.0; // Section Spacing(2) + NewsRowPanel 竖向 Margin(6+6)
        var chrome3 = header3H + 14.0;

        var newsCardH = Math.Max(150.0, Math.Floor(row2H - chrome2));
        var mediaCardH = Math.Max(146.0, Math.Floor(row3H - chrome3));
        var newsCardW = Math.Clamp(Math.Round(newsCardH * 1.66), 300.0, 460.0);
        var mediaCardW = Math.Clamp(Math.Round(mediaCardH * 1.70), 300.0, 460.0);

        var actualRow2H = Math.Max(row2H, newsCardH + chrome2);
        var actualRow3H = Math.Max(row3H, mediaCardH + chrome3);

        // 保证最大可滚距离 >= Row2TopY - padTop，避免 ScrollViewer 回弹导致第1排底部残留
        var padBottom = Math.Max(16.0, Math.Ceiling(viewport - (actualRow2H + gap + actualRow3H) - padTop + 6.0));

        _detailRow1Height = row1H;
        _detailNewsCardWidth = newsCardW;
        _detailNewsCardHeight = newsCardH;
        _detailMediaCardWidth = mediaCardW;
        _detailMediaCardHeight = mediaCardH;

        DetailShelfStage.Spacing = gap;
        DetailShelfStage.Padding = new Thickness(0, padTop, 0, padBottom);
        if (Row2NewsSection is not null) Row2NewsSection.MinHeight = row2H;
        if (Row3MediaSection is not null) Row3MediaSection.MinHeight = row3H;

        ApplyDetailRowCardSizes();

        if (preserveCurrentPage && _detailExpanded && Row2NewsSection is not null && Row3MediaSection is not null)
        {
            if (_focusZone == FocusZone.DetailRow1)
                ScrollDetailSectionVertically(0);
            else if (_focusZone == FocusZone.DetailRow2News)
                ScrollDetailPairIntoView(Row2NewsSection, Row3MediaSection, focusBottom: false);
            else if (_focusZone == FocusZone.DetailRow3Media)
                ScrollDetailPairIntoView(Row2NewsSection, Row3MediaSection, focusBottom: true);
        }
    }

    private void ApplyDetailRowCardSizes()
    {
        foreach (var entry in _row1Cards)
            entry.Button.Height = _detailRow1Height;

        if (_aboutPosterShell is not null)
        {
            var posterH = Math.Clamp(Math.Round(_detailRow1Height - 34.0), 154.0, 236.0);
            _aboutPosterShell.Height = posterH;
            _aboutPosterShell.Width = Math.Round(posterH * 0.656);
        }

        foreach (var entry in _row2NewsCards)
        {
            entry.Button.Width = _detailNewsCardWidth;
            entry.Button.Height = _detailNewsCardHeight;
        }

        foreach (var entry in _row3MediaCards)
        {
            entry.Button.Width = _detailMediaCardWidth;
            entry.Button.Height = _detailMediaCardHeight;
        }
    }

    private void CancelOverviewLoads()
    {
        _overviewLoadCts?.Cancel();
        _overviewLoadCts?.Dispose();
        _overviewLoadCts = null;
        _overviewWork = null;
    }

    // ---- 三排 PS5 详情流：第一排左详情右成就 | 第二排横滑游戏新闻 | 第三排横滑官方壁纸+截图相册 ----

    private void RenderBottomDetailOverview(GameLibraryEntry game)
    {
        if (!_pageActive) { _pendingDetailGame = game; return; }
        _detailRebuildTimer?.Stop();
        _pendingDetailGame = null;
        App.Main?.ScheduleBigScreenLibraryPrewarm(game.Id, assumedRunning: false, delayMs: 260);
        DetailShelfStage.Opacity = 1;
        DetailShelfStage.IsHitTestVisible = true;
        CancelOverviewLoads();

        _row1Cards.Clear();
        _row2NewsCards.Clear();
        _row3MediaCards.Clear();
        _row1FocusIndex = 0;
        _row2FocusIndex = 0;
        _row3FocusIndex = 0;

        Row1LeftAboutHost.Children.Clear();
        Row1RightTrophyHost.Children.Clear();
        NewsRowPanel.Children.Clear();
        MediaRowPanel.Children.Clear();
        _aboutPosterShell = null;

        UpdateDetailRowsViewportLayout(preserveCurrentPage: false);

        DetailRowsScroll.ChangeView(null, 0, null, disableAnimation: true);
        NewsRowScroll.ChangeView(0, null, null, disableAnimation: true);
        MediaRowScroll.ChangeView(0, null, null, disableAnimation: true);

        var cts = new CancellationTokenSource();
        _overviewLoadCts = cts;
        var token = cts.Token;

        var heroBmp = !string.IsNullOrWhiteSpace(game.HeroPath)
            ? GameLibraryMediaCache.GetOrCreateBitmap(game.HeroPath, decodePixelWidth: 640)
            : null;
        var coverBmp = !string.IsNullOrWhiteSpace(game.CoverPath)
            ? GameLibraryMediaCache.GetOrCreateBitmap(game.CoverPath, decodePixelWidth: 320)
            : null;

        // === 第一排左列：游戏与详情画报卡 ===
        var aboutVisual = BuildAboutPosterCard(game, coverBmp, heroBmp, out var aboutSizeText);
        var aboutAction = new Action(() => ShowGameAboutDialog(game, coverBmp));
        var aboutBtn = CreateRow1Card(aboutVisual, 0, aboutAction);
        Row1LeftAboutHost.Children.Add(aboutBtn);
        _row1Cards.Add(new DetailShelfEntry(aboutBtn, aboutAction));

        // === 第一排右列：奖杯与成就（支持本地成就的平台游戏） / 游戏回忆（本地游戏或无成就游戏） ===
        var supportsAchievements = GameLibraryPlatformDataService.SupportsLocalAchievements(game);
        Action rightCardAction;
        UIElement rightCardVisual;
        if (supportsAchievements && GameLibraryPlatformDataService.TryGetCachedAchievements(game.Id, out var cachedAch))
        {
            if (cachedAch.TotalCount > 0)
            {
                rightCardVisual = BuildTrophyCardLoaded(game, cachedAch);
                rightCardAction = () => ShowTrophySummaryDialog(game, cachedAch);
            }
            else
            {
                var memory = GameLibraryPlatformDataService.BuildGameMemories(game);
                rightCardVisual = BuildMemoryCard(game, heroBmp ?? coverBmp, memory);
                rightCardAction = () => ShowGameMemoryDialog(game, coverBmp, memory);
            }
        }
        else if (supportsAchievements)
        {
            rightCardVisual = BuildTrophyCardPlaceholder(game);
            rightCardAction = () => ShowToast("正在同步平台奖杯与成就，请稍候…");
        }
        else
        {
            var memory = GameLibraryPlatformDataService.BuildGameMemories(game);
            rightCardVisual = BuildMemoryCard(game, heroBmp ?? coverBmp, memory);
            rightCardAction = () => ShowGameMemoryDialog(game, coverBmp, memory);
        }

        var trophyAction = rightCardAction;
        var trophyBtn = CreateRow1Card(rightCardVisual, 1, () => trophyAction());
        Row1RightTrophyHost.Children.Add(trophyBtn);
        _row1Cards.Add(new DetailShelfEntry(trophyBtn, () => trophyAction()));

        // === 第二排：游戏新闻（左右滑动浏览，初始占位等待异步加载） ===
        NewsSectionSubText.Text = "正在同步最新动态…";
        var newsPlaceholderBtn = CreateNewsCard(
            BuildInfoPlaceholderVisual("\uE8A1", "游戏新闻", "正在获取官方更新与资讯…"),
            () => ShowToast("正在获取最新游戏新闻，请稍候…"));
        NewsRowPanel.Children.Add(newsPlaceholderBtn);
        _row2NewsCards.Add(new DetailShelfEntry(newsPlaceholderBtn, () => ShowToast("正在获取最新游戏新闻，请稍候…")));

        // === 第三排：官方壁纸（固定第一个） + 截图相册（紧随其后，左右滑动浏览） ===
        MediaSectionSubText.Text = "官方壁纸 · 正在扫描本地截图…";
        var wallpaperVisual = BuildHeroGalleryCard(heroBmp ?? coverBmp, "官方壁纸", $"{game.DisplayName} · 按 A 查看高清预览");
        var wallpaperAction = new Action(() => PreviewImagePath(game.HeroPath ?? game.CoverPath, game.DisplayName));
        var wallpaperBtn = CreateHorizontalShelfCard(_detailMediaCardWidth, _detailMediaCardHeight, wallpaperVisual, FocusZone.DetailRow3Media, wallpaperAction);
        MediaRowPanel.Children.Add(wallpaperBtn);
        _row3MediaCards.Add(new DetailShelfEntry(wallpaperBtn, wallpaperAction));

        UpdateDetailRowsFocusVisuals(scrollIntoView: false);
        ApplySwitchLightChrome();

        _overviewWork = LoadOverviewAsyncData(
            game,
            trophyBtn,
            aboutSizeText,
            coverBmp,
            heroBmp ?? coverBmp,
            token,
            updatedAction => trophyAction = updatedAction);
    }

    private Button CreateRow1Card(UIElement content, int colIndex, Action onClick)
    {
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = _detailRow1Height,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(ThemeCardCornerRadius),
            Background = ThemeCardSurfaceBrush,
            BorderBrush = GetThemeIdleBorderBrush(),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsTabStop = false,
            AllowFocusOnInteraction = false,
            Content = content
        };

        btn.Click += (_, _) =>
        {
            if (!_detailExpanded)
            {
                _focusZone = FocusZone.DetailRow1;
                _row1FocusIndex = colIndex;
                SetDetailExpanded(true, animate: true);
                UpdateFocusVisuals();
                PlayUiSound(UiSoundKind.Move);
                return;
            }
            _focusZone = FocusZone.DetailRow1;
            _row1FocusIndex = colIndex;
            UpdateFocusVisuals();
            PlayUiSound(UiSoundKind.Confirm);
            onClick();
        };
        return btn;
    }

    private Button CreateNewsCard(UIElement content, Action onClick) =>
        CreateHorizontalShelfCard(_detailNewsCardWidth, _detailNewsCardHeight, content, FocusZone.DetailRow2News, onClick);

    private Button CreateHorizontalShelfCard(double width, double height, UIElement content, FocusZone zone, Action onClick)
    {
        var btn = new Button
        {
            Width = width,
            Height = height,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(ThemeShelfCornerRadius),
            Background = ThemeCardSurfaceBrush,
            BorderBrush = GetThemeIdleBorderBrush(),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsTabStop = false,
            AllowFocusOnInteraction = false,
            Content = content
        };

        btn.Click += (_, _) =>
        {
            var list = zone == FocusZone.DetailRow2News ? _row2NewsCards : _row3MediaCards;
            var idx = list.FindIndex(c => ReferenceEquals(c.Button, btn));
            if (idx >= 0)
            {
                _focusZone = zone;
                if (zone == FocusZone.DetailRow2News) _row2FocusIndex = idx;
                else _row3FocusIndex = idx;
                UpdateFocusVisuals();
            }
            PlayUiSound(UiSoundKind.Confirm);
            onClick();
        };
        return btn;
    }

    private Grid BuildAboutPosterCard(GameLibraryEntry game, ImageSource? coverBmp, ImageSource? heroBmp, out TextBlock footerRightText)
    {
        var root = CreateVisualCardCanvas(heroBmp ?? coverBmp, 0.34, cornerRadius: Math.Max(4, ThemeCardCornerRadius - 1));

        // 左上柔光主题环境晕染 + 顶部玻璃高光边
        var accentColor = ThemeAccentColor;
        if (_bigScreenTheme == BigScreenTheme.PlayStation)
        {
            try { accentColor = LauncherPageTheme.Accent.Color; } catch { }
        }
        root.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new Windows.Foundation.Point(0.18, 0.14),
                GradientOrigin = new Windows.Foundation.Point(0.18, 0.14),
                RadiusX = 0.72,
                RadiusY = 0.85,
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x28, accentColor.R, accentColor.G, accentColor.B) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, accentColor.R, accentColor.G, accentColor.B) }
                }
            }
        });
        root.Children.Add(CreateTopSheenLine(Color.FromArgb(0x4C, 0xFF, 0xFF, 0xFF)));

        var grid = new Grid { Padding = new Thickness(18, 16, 18, 16), ColumnSpacing = 18 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 左侧实体圆角海报封面（含底影 + 玻璃高光描边，随第一排卡片高度自适应）
        var posterH = Math.Clamp(Math.Round(_detailRow1Height - 34.0), 154.0, 236.0);
        var posterShell = new Grid { Width = Math.Round(posterH * 0.656), Height = posterH, VerticalAlignment = VerticalAlignment.Center };
        _aboutPosterShell = posterShell;
        posterShell.Children.Add(new Border
        {
            Margin = new Thickness(4, 8, 4, -2),
            CornerRadius = new CornerRadius(15),
            Background = new SolidColorBrush(Color.FromArgb(0x78, 0x00, 0x00, 0x00)),
            IsHitTestVisible = false
        });
        var thumbHost = new Grid
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x15, 0x1D, 0x30))
        };
        if (coverBmp is not null)
        {
            if (GameLibraryScraper.IsLandscapeImageFile(game.CoverPath))
            {
                // 若当前仅有横版封面，用低暗环境铺底 + 居中完整缩放展示，避免左右裁切标题；后台升级竖版封面后自动替换。
                thumbHost.Children.Add(new Image { Source = coverBmp, Stretch = Stretch.UniformToFill, Opacity = 0.28 });
                thumbHost.Children.Add(new Image { Source = coverBmp, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center });
            }
            else
            {
                thumbHost.Children.Add(new Image { Source = coverBmp, Stretch = Stretch.UniformToFill });
            }
            thumbHost.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0.68),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x00, 0x05, 0x09, 0x12) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x52, 0x05, 0x09, 0x12) }
                    }
                }
            });
        }
        else
        {
            thumbHost.Children.Add(new FontIcon { Glyph = "\uE7FC", FontSize = 30, Foreground = MutedInkBrush, Opacity = 0.65 });
        }
        thumbHost.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x54, 0xFF, 0xFF, 0xFF) },
                    new GradientStop { Offset = 0.45, Color = Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) }
                }
            }
        });
        posterShell.Children.Add(thumbHost);
        grid.Children.Add(posterShell);

        // 右侧三段编辑式排布：顶栏徽章 + 标签简介主体 + 底部资料脚标
        var infoGrid = new Grid { RowSpacing = 10 };
        infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        infoGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Row 0: 顶部标签与查看提示
        var headerRow = new Grid { ColumnSpacing = 8 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.Children.Add(CreateCardCornerPill("\uE946", "游戏与详情", GetThemeAccentBrush()));

        var moreHint = CreateCardActionHint("完整资料");
        Grid.SetColumn(moreHint, 1);
        headerRow.Children.Add(moreHint);
        Grid.SetRow(headerRow, 0);
        infoGrid.Children.Add(headerRow);

        // Row 1: 特色胶囊标签 + 高可读简介
        var bodyStack = new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre))
            tags.Children.Add(CreateTagPill(game.Metadata.Genre, tintedAccent: true));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year))
            tags.Children.Add(CreateTagPill(game.Metadata.Year));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.ControllerSupport))
            tags.Children.Add(CreateTagPill(game.Metadata.ControllerSupport, glyph: "\uE7FC"));
        if (tags.Children.Count == 0)
            tags.Children.Add(CreateTagPill(game.IsPlatformGame ? game.Platform! : "本地收录", tintedAccent: true));
        bodyStack.Children.Add(tags);

        var hasDesc = !string.IsNullOrWhiteSpace(game.Description);
        var desc = hasDesc
            ? game.Description!.Trim()
            : "暂未收录游戏简介，点击进入详情或打开设置匹配官方资料与介绍。";
        bodyStack.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 13,
            LineHeight = 20,
            Foreground = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1C, 0x20))
                : hasDesc
                    ? new SolidColorBrush(Color.FromArgb(0xE8, 0xEC, 0xF3, 0xFF))
                    : new SolidColorBrush(Color.FromArgb(0xA6, 0xC8, 0xD8, 0xEE)),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetRow(bodyStack, 1);
        infoGrid.Children.Add(bodyStack);

        // Row 2: 底部细分隔线 + 开发商/来源与占用空间
        var footerWrap = new StackPanel { Spacing = 8 };
        footerWrap.Children.Add(new Border
        {
            Height = 1,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = IsSwitchTheme ? Color.FromArgb(0xFF, 0xE0, 0xE3, 0xE8) : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) },
                    new GradientStop { Offset = 0.75, Color = IsSwitchTheme ? Color.FromArgb(0x88, 0xE0, 0xE3, 0xE8) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF) }
                }
            }
        });
        var footerRow = new Grid { ColumnSpacing = 12 };
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var devOrSource = !string.IsNullOrWhiteSpace(game.Metadata?.Developer)
            ? $"开发商 · {game.Metadata.Developer}"
            : (game.IsPlatformGame ? $"来源 · {game.Platform} 游戏库" : "来源 · 本地电脑收录");
        footerRow.Children.Add(new TextBlock
        {
            Text = devOrSource,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x55, 0x5C, 0x68))
                : new SolidColorBrush(Color.FromArgb(0xB8, 0xCC, 0xDC, 0xF2)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        });

        var cachedSize = GameLibraryPlatformDataService.TryGetCachedInstallSize(game.Id, out var bytes) && bytes is > 0
            ? GameLibraryPlatformDataService.FormatFileSize(bytes.Value)
            : (game.IsPlatformGame ? game.Platform! : "按 A 查看");
        footerRightText = new TextBlock
        {
            Text = cachedSize,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1C, 0x20))
                : new SolidColorBrush(Color.FromArgb(0xD4, 0xDC, 0xEA, 0xFC)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(footerRightText, 1);
        footerRow.Children.Add(footerRightText);
        footerWrap.Children.Add(footerRow);

        Grid.SetRow(footerWrap, 2);
        infoGrid.Children.Add(footerWrap);

        Grid.SetColumn(infoGrid, 1);
        grid.Children.Add(infoGrid);
        root.Children.Add(grid);
        return root;
    }

    private readonly SvgImageSource _trophyArt = new(new Uri("ms-appx:///Assets/Trophy.svg"));

    private Grid CreateTrophyCanvas()
    {
        var canvas = CreateVisualCardCanvas(null, 0, cornerRadius: Math.Max(4, ThemeCardCornerRadius - 1));
        canvas.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new Windows.Foundation.Point(0.84, 0.24),
                GradientOrigin = new Windows.Foundation.Point(0.84, 0.24),
                RadiusX = 0.68,
                RadiusY = 0.88,
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x36, 0xFF, 0xC8, 0x54) },
                    new GradientStop { Offset = 0.52, Color = Color.FromArgb(0x14, 0xE6, 0x9C, 0x2E) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x0C, 0x12, 0x20) }
                }
            }
        });
        canvas.Children.Add(new Image
        {
            Source = _trophyArt,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, -6, 0),
            Width = 156,
            Height = 156,
            Opacity = 0.28,
            IsHitTestVisible = false
        });
        canvas.Children.Add(CreateTopSheenLine(Color.FromArgb(0x5E, 0xFF, 0xDF, 0x8A)));
        return canvas;
    }

    private Grid CreateMemoryCanvas(ImageSource? backdropArt)
    {
        var canvas = CreateVisualCardCanvas(backdropArt, backdropArt is not null ? 0.22 : 0, cornerRadius: Math.Max(4, ThemeCardCornerRadius - 1));
        if (IsSwitchTheme)
        {
            canvas.Children.Add(new Border
            {
                IsHitTestVisible = false,
                CornerRadius = new CornerRadius(Math.Max(4, ThemeCardCornerRadius - 1)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xE0, 0xE3, 0xE8)),
                BorderThickness = new Thickness(1)
            });
        }
        else
        {
            canvas.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xA8, 0x14, 0x19, 0x30) },
                        new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xB4, 0x0E, 0x14, 0x26) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xCC, 0x08, 0x0C, 0x18) }
                    }
                }
            });
        }
        // 右上暖琥珀星芒光晕 + 左下微蓝紫氛围光
        canvas.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new Windows.Foundation.Point(0.86, 0.16),
                GradientOrigin = new Windows.Foundation.Point(0.86, 0.16),
                RadiusX = 0.64,
                RadiusY = 0.82,
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x36, 0xFF, 0xA0, 0x64) },
                    new GradientStop { Offset = 0.55, Color = Color.FromArgb(0x14, 0xD8, 0x7A, 0x56) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x0A, 0x0F, 0x1E) }
                }
            }
        });
        canvas.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new Windows.Foundation.Point(0.14, 0.92),
                GradientOrigin = new Windows.Foundation.Point(0.14, 0.92),
                RadiusX = 0.58,
                RadiusY = 0.70,
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x22, 0x78, 0x9C, 0xFF) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x0A, 0x0F, 0x1E) }
                }
            }
        });
        // 细腻同心时光星环水印
        var haloHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, -28, 0),
            Width = 172,
            Height = 172,
            IsHitTestVisible = false
        };
        haloHost.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 166,
            Height = 166,
            Stroke = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xC4, 0x8C)),
            StrokeThickness = 1.2
        });
        haloHost.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 118,
            Height = 118,
            Stroke = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 1
        });
        haloHost.Children.Add(new FontIcon
        {
            Glyph = "\uE81C",
            FontSize = 44,
            Foreground = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xCA, 0x94)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        canvas.Children.Add(haloHost);
        canvas.Children.Add(CreateTopSheenLine(Color.FromArgb(0x58, 0xFF, 0xBE, 0x86)));
        return canvas;
    }

    private static Border CreateTopSheenLine(Color peakColor) => new()
    {
        Height = 1,
        Margin = new Thickness(22, 0, 22, 0),
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false,
        Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 0),
            GradientStops =
            {
                new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, peakColor.R, peakColor.G, peakColor.B) },
                new GradientStop { Offset = 0.25, Color = peakColor },
                new GradientStop { Offset = 0.75, Color = peakColor },
                new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, peakColor.R, peakColor.G, peakColor.B) }
            }
        }
    };

    private StackPanel CreateCardActionHint(string text)
    {
        var hintInk = IsSwitchTheme
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0x55, 0x5C, 0x68))
            : new SolidColorBrush(Color.FromArgb(0xA4, 0xD8, 0xE6, 0xF8));
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = text,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = hintInk,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new FontIcon
                {
                    Glyph = "\uE76C",
                    FontSize = 10,
                    Foreground = hintInk,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };
    }

    private static Viewbox FitTrophyIcons(StackPanel icons) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        StretchDirection = StretchDirection.DownOnly,
        Child = icons
    };

    private Grid BuildTrophyCardPlaceholder(GameLibraryEntry game)
    {
        var root = CreateTrophyCanvas();

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        leftHeader.Children.Add(CreateCardCornerPill("\uE734", "奖杯与成就", GoldBrush));
        if (!string.IsNullOrWhiteSpace(game.Platform))
            leftHeader.Children.Add(CreateTagPill(game.Platform));
        header.Children.Add(leftHeader);

        var syncText = new TextBlock
        {
            Text = "同步中…",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x8A, 0x5A, 0x12))
                : GoldSoftBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(syncText, 1);
        header.Children.Add(syncText);

        var centerIcons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        for (var i = 0; i < 6; i++)
        {
            centerIcons.Children.Add(new Border
            {
                Width = 56,
                Height = 56,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xD8, 0x78)),
                BorderThickness = new Thickness(1),
                Child = new FontIcon { Glyph = "\uE734", FontSize = 19, Foreground = GoldSoftBrush, Opacity = 0.48 }
            });
        }

        var footer = new StackPanel { Spacing = 7 };
        footer.Children.Add(BuildGlowingProgressTrack(0, isGold: true));
        footer.Children.Add(new TextBlock
        {
            Text = "正在读取平台奖杯进度与最新解锁成就…",
            FontSize = 12,
            Foreground = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x55, 0x5C, 0x68))
                : new SolidColorBrush(Color.FromArgb(0xC8, 0xDC, 0xE6, 0xF6)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });

        var layout = new Grid { Padding = new Thickness(18, 16, 18, 16), RowSpacing = 10 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(header, 0);
        var icons = FitTrophyIcons(centerIcons);
        Grid.SetRow(icons, 1);
        Grid.SetRow(footer, 2);
        layout.Children.Add(header);
        layout.Children.Add(icons);
        layout.Children.Add(footer);
        root.Children.Add(layout);
        return root;
    }

    private Grid BuildTrophyCardLoaded(GameLibraryEntry game, GameAchievementSummary summary)
    {
        var root = CreateTrophyCanvas();

        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        leftHeader.Children.Add(CreateCardCornerPill("\uE734", "奖杯与成就", GoldBrush));
        if (!string.IsNullOrWhiteSpace(summary.PlatformName))
            leftHeader.Children.Add(CreateTagPill(summary.PlatformName));
        header.Children.Add(leftHeader);

        // 右上金色进度百分比 + 计数胶囊
        var progressHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        progressHeader.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2.5, 8, 2.5),
            Background = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xD1, 0x66)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xDC, 0x82)),
            BorderThickness = new Thickness(0.8),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"{summary.UnlockedCount} / {summary.TotalCount}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = GoldSoftBrush
            }
        });
        var pctStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        pctStack.Children.Add(new TextBlock
        {
            Text = $"{summary.ProgressPercent:0}",
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = GoldBrush,
            LineHeight = 26
        });
        pctStack.Children.Add(new TextBlock
        {
            Text = "%",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = GoldSoftBrush,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 2)
        });
        progressHeader.Children.Add(pctStack);
        Grid.SetColumn(progressHeader, 1);
        header.Children.Add(progressHeader);

        // 中部成就徽章陈列排（最多展示 6 枚 + 超出计数徽章）
        var iconStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };

        const int maxIcons = 6;
        var hasOverflow = summary.TotalCount > maxIcons;
        var showCount = hasOverflow ? maxIcons - 1 : maxIcons;
        var featured = summary.Items
            .OrderByDescending(x => x.Unlocked)
            .ThenByDescending(x => x.UnlockedAt ?? DateTimeOffset.MinValue)
            .Take(showCount)
            .ToList();

        foreach (var item in featured)
        {
            var badge = new Grid
            {
                Width = 58,
                Height = 58,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(item.Unlocked
                    ? Color.FromArgb(0x44, 0xFF, 0xC8, 0x52)
                    : Color.FromArgb(0x64, 0x11, 0x18, 0x28))
            };
            if (item.IconUri is not null)
            {
                badge.Children.Add(new Image
                {
                    Source = new BitmapImage(item.IconUri),
                    Stretch = Stretch.UniformToFill,
                    Opacity = item.Unlocked ? 1.0 : 0.36
                });
            }
            else
            {
                badge.Children.Add(new FontIcon
                {
                    Glyph = item.Unlocked ? "\uE735" : "\uE72E",
                    FontSize = 20,
                    Foreground = item.Unlocked ? GoldBrush : MutedInkBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            badge.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderBrush = item.Unlocked
                    ? new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0),
                        EndPoint = new Windows.Foundation.Point(1, 1),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xF0, 0xFF, 0xEB, 0xA2) },
                            new GradientStop { Offset = 0.5, Color = Color.FromArgb(0xC8, 0xF0, 0xAC, 0x3E) },
                            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x88, 0xB8, 0x70, 0x1E) }
                        }
                    }
                    : new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(item.Unlocked ? 1.6 : 1),
                IsHitTestVisible = false
            });

            // 右下角微章（已解锁金星 / 未解锁小锁）
            badge.Children.Add(new Border
            {
                Width = 17,
                Height = 17,
                CornerRadius = new CornerRadius(8.5),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 3, 3),
                Background = new SolidColorBrush(item.Unlocked
                    ? Color.FromArgb(0xE8, 0x16, 0x12, 0x08)
                    : Color.FromArgb(0xCC, 0x0B, 0x10, 0x1C)),
                BorderBrush = new SolidColorBrush(item.Unlocked
                    ? Color.FromArgb(0xCC, 0xFF, 0xD8, 0x73)
                    : Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0.8),
                IsHitTestVisible = false,
                Child = new FontIcon
                {
                    Glyph = item.Unlocked ? "\uE735" : "\uE72E",
                    FontSize = 8.5,
                    Foreground = item.Unlocked ? GoldBrush : MutedInkBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });

            ToolTipService.SetToolTip(badge, string.IsNullOrWhiteSpace(item.Description) ? item.Name : $"{item.Name}\n{item.Description}");
            iconStrip.Children.Add(badge);
        }

        if (hasOverflow)
        {
            var remaining = Math.Max(1, summary.TotalCount - featured.Count);
            iconStrip.Children.Add(new Border
            {
                Width = 58,
                Height = 58,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(0x2C, 0xFF, 0xD1, 0x66)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x46, 0xFF, 0xDA, 0x7C)),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"+{remaining}",
                            FontSize = 15,
                            FontWeight = FontWeights.Bold,
                            Foreground = GoldBrush,
                            HorizontalAlignment = HorizontalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = "全部",
                            FontSize = 10,
                            Foreground = GoldSoftBrush,
                            HorizontalAlignment = HorizontalAlignment.Center
                        }
                    }
                }
            });
        }

        // 底部流光进度条 + 最新解锁成就 + 查看全部提示
        var latestUnlocked = featured.FirstOrDefault(x => x.Unlocked);
        var footer = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom };
        footer.Children.Add(BuildGlowingProgressTrack(summary.ProgressPercent, isGold: true));

        var footerRow = new Grid { ColumnSpacing = 10 };
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var latestStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        latestStack.Children.Add(new FontIcon
        {
            Glyph = latestUnlocked is not null ? "\uE735" : "\uE734",
            FontSize = 11.5,
            Foreground = latestUnlocked is not null ? GoldBrush : MutedInkBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        var summaryCaption = summary.UnlockedCount >= summary.TotalCount && summary.TotalCount > 0
            ? $"全部 {summary.TotalCount} 项奖杯已完美达成"
            : latestUnlocked is not null
                ? $"最近解锁 · {latestUnlocked.Name}"
                : $"共 {summary.TotalCount} 项奖杯等待解锁";
        latestStack.Children.Add(new TextBlock
        {
            Text = summaryCaption,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1C, 0x20))
                : PureWhiteBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        });
        footerRow.Children.Add(latestStack);

        var viewAllHint = CreateCardActionHint("全部奖杯");
        Grid.SetColumn(viewAllHint, 1);
        footerRow.Children.Add(viewAllHint);
        footer.Children.Add(footerRow);

        var layout = new Grid { Padding = new Thickness(18, 16, 18, 16), RowSpacing = 10 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(header, 0);
        var icons = FitTrophyIcons(iconStrip);
        Grid.SetRow(icons, 1);
        Grid.SetRow(footer, 2);
        layout.Children.Add(header);
        layout.Children.Add(icons);
        layout.Children.Add(footer);
        root.Children.Add(layout);
        return root;
    }

    private Grid BuildMemoryCard(GameLibraryEntry game, ImageSource? backdropArt, GameMemorySummary? memoryOverride = null)
    {
        var memory = memoryOverride ?? GameLibraryPlatformDataService.BuildGameMemories(game);
        var root = CreateMemoryCanvas(backdropArt);

        // Row 0: 顶部「游戏回忆」胶囊 + 里程碑徽章 + 查看提示
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        leftHeader.Children.Add(CreateCardCornerPill("\uE81C", "游戏回忆", MemoryAccentBrush));
        leftHeader.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2.5, 8, 2.5),
            Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0x9E, 0x68)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x46, 0xFF, 0xB8, 0x82)),
            BorderThickness = new Thickness(0.8),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = memory.MilestoneTitle,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = IsSwitchTheme
                    ? new SolidColorBrush(Color.FromArgb(0xFF, 0x8A, 0x4B, 0x12))
                    : new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xE0, 0xC2))
            }
        });
        header.Children.Add(leftHeader);

        var detailHint = CreateCardActionHint("回忆足迹");
        Grid.SetColumn(detailHint, 1);
        header.Children.Add(detailHint);

        // Row 1: 三枚玻璃质感数据小卡（玩了多久 / 玩了多少次 / 场均或相伴）
        var statsGrid = new Grid { ColumnSpacing = 10, VerticalAlignment = VerticalAlignment.Center };
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var (durNum, durUnit) = GameLibraryPlatformDataService.FormatPlaytimeParts(memory.TotalPlaytimeSeconds);
        var tile1 = CreateMemoryStatTile(
            "\uE823",
            "玩了多久",
            memory.TotalPlaytimeSeconds > 0 ? durNum : "0",
            memory.TotalPlaytimeSeconds > 0 ? durUnit : "分钟",
            new SolidColorBrush(Color.FromArgb(0xFF, 0x72, 0xD2, 0xFF)));
        Grid.SetColumn(tile1, 0);
        statsGrid.Children.Add(tile1);

        var tile2 = CreateMemoryStatTile(
            "\uE768",
            "玩了多少次",
            memory.PlayCount.ToString(),
            "次",
            MemoryAccentBrush);
        Grid.SetColumn(tile2, 1);
        statsGrid.Children.Add(tile2);

        Border tile3;
        if (memory.AverageSessionSeconds >= 60 && memory.PlayCount >= 2)
        {
            var (avgNum, avgUnit) = GameLibraryPlatformDataService.FormatPlaytimeParts(memory.AverageSessionSeconds);
            tile3 = CreateMemoryStatTile("\uE916", "场均游玩", avgNum, avgUnit, MemoryLilacBrush);
        }
        else if (memory.CompanionDays > 0)
        {
            tile3 = CreateMemoryStatTile("\uE787", "相伴时光", memory.CompanionDays.ToString(), "天", MemoryLilacBrush);
        }
        else
        {
            tile3 = CreateMemoryStatTile("\uE734", "收录状态", "待启程", "", MemoryLilacBrush, compactValue: true);
        }
        Grid.SetColumn(tile3, 2);
        statsGrid.Children.Add(tile3);

        // Row 2: 底部时光注脚 + 近 7 天游玩律动条
        var footerRow = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Bottom };
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string timelineText;
        if (memory.FirstPlayedAt is { } first && memory.LastPlayedAt is { } last)
        {
            var firstStr = FormatShortCalendarDate(first);
            timelineText = memory.RecentTwoWeeksSeconds >= 60
                ? $"初遇 {firstStr} · 近两周 {GameLibraryPlatformDataService.FormatPlaytime(memory.RecentTwoWeeksSeconds)}"
                : $"初遇 {firstStr} · 最近游玩 {FormatRelativeTime(last)}";
        }
        else if (memory.TotalPlaytimeSeconds >= 60)
        {
            timelineText = memory.RecentTwoWeeksSeconds >= 60
                ? $"近两周累计 {GameLibraryPlatformDataService.FormatPlaytime(memory.RecentTwoWeeksSeconds)} · 自动记录存档与时长"
                : "已记录本地游玩时长 · 按 A 查看完整游戏回忆";
        }
        else
        {
            timelineText = "开启游戏后自动记录游玩时长、次数与每日足迹";
        }

        footerRow.Children.Add(new TextBlock
        {
            Text = timelineText,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x55, 0x5C, 0x68))
                : new SolidColorBrush(Color.FromArgb(0xC6, 0xDC, 0xE6, 0xF8)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        });

        var sparkline = BuildMini7DayActivityStrip(memory.Recent7Days);
        Grid.SetColumn(sparkline, 1);
        footerRow.Children.Add(sparkline);

        var layout = new Grid { Padding = new Thickness(18, 16, 18, 16), RowSpacing = 10 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(header, 0);
        Grid.SetRow(statsGrid, 1);
        Grid.SetRow(footerRow, 2);
        layout.Children.Add(header);
        layout.Children.Add(statsGrid);
        layout.Children.Add(footerRow);
        root.Children.Add(layout);
        return root;
    }

    private Border CreateMemoryStatTile(string glyph, string label, string value, string unit, Brush accentBrush, bool compactValue = false)
    {
        var valueInk = IsSwitchTheme ? new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1C, 0x20)) : PureWhiteBrush;
        var unitInk = IsSwitchTheme
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0x55, 0x5C, 0x68))
            : new SolidColorBrush(Color.FromArgb(0xBA, 0xD2, 0xE2, 0xF8));
        var valueRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        valueRow.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = compactValue ? 16 : 22,
            FontWeight = FontWeights.Bold,
            Foreground = valueInk,
            LineHeight = compactValue ? 22 : 26
        });
        if (!string.IsNullOrEmpty(unit))
        {
            valueRow.Children.Add(new TextBlock
            {
                Text = unit,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = unitInk,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 2)
            });
        }

        return new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 10, 12, 10),
            Background = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0xF4, 0xF6, 0xF8))
                : new SolidColorBrush(Color.FromArgb(0x5A, 0x0A, 0x10, 0x1E)),
            BorderBrush = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0xE0, 0xE3, 0xE8))
                : new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 5,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon { Glyph = glyph, FontSize = 10.5, Foreground = accentBrush, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock
                            {
                                Text = label,
                                FontSize = 11,
                                FontWeight = FontWeights.Medium,
                                Foreground = IsSwitchTheme
                                    ? new SolidColorBrush(Color.FromArgb(0xFF, 0x55, 0x5C, 0x68))
                                    : new SolidColorBrush(Color.FromArgb(0xA8, 0xCC, 0xDC, 0xF4)),
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        }
                    },
                    valueRow
                }
            }
        };
    }

    private StackPanel BuildMini7DayActivityStrip(IReadOnlyList<DailyPlayPoint> days)
    {
        var maxSecs = Math.Max(60, days.Max(d => d.Seconds));
        var container = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        container.Children.Add(new TextBlock
        {
            Text = "近7日",
            FontSize = 10.5,
            Foreground = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x55, 0x5C, 0x68))
                : new SolidColorBrush(Color.FromArgb(0x8A, 0xC6, 0xD6, 0xEC)),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 2, 1)
        });

        var bars = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Bottom
        };

        foreach (var day in days)
        {
            var ratio = day.Seconds > 0 ? Math.Clamp((double)day.Seconds / maxSecs, 0.25, 1.0) : 0.0;
            var barHeight = day.Seconds > 0 ? Math.Round(5 + ratio * 15) : 4;
            var bar = new Border
            {
                Width = 5,
                Height = barHeight,
                CornerRadius = new CornerRadius(2.5),
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = day.Seconds > 0
                    ? new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 1),
                        EndPoint = new Windows.Foundation.Point(0, 0),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0xF2, 0x8E, 0x52) },
                            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0xFF, 0xDA, 0x8E) }
                        }
                    }
                    : new SolidColorBrush(day.IsToday
                        ? Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF)
                        : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))
            };
            var dayLabel = day.IsToday ? "今天" : $"{day.Date.Month}/{day.Date.Day}";
            var tip = day.Seconds > 0
                ? $"{dayLabel} · 游玩 {GameLibraryPlatformDataService.FormatPlaytime(day.Seconds)}"
                : $"{dayLabel} · 未游玩";
            ToolTipService.SetToolTip(bar, tip);
            bars.Children.Add(bar);
        }

        container.Children.Add(bars);
        return container;
    }

    private static Grid BuildGlowingProgressTrack(double percent, bool isGold)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        var track = new Grid
        {
            Height = 5.5,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF))
        };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, clamped), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100 - clamped), GridUnitType.Star) });

        if (clamped > 0)
        {
            var fill = new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = isGold ? Color.FromArgb(0xFF, 0xE4, 0x97, 0x2E) : Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8) },
                        new GradientStop { Offset = 1.0, Color = isGold ? Color.FromArgb(0xFF, 0xFF, 0xEA, 0x9A) : Color.FromArgb(0xFF, 0x90, 0xE4, 0xFF) }
                    }
                }
            };
            Grid.SetColumn(fill, 0);
            track.Children.Add(fill);
        }
        return track;
    }

    private static string FormatShortCalendarDate(DateTimeOffset dt)
    {
        var local = dt.LocalDateTime;
        return local.Year == DateTime.Now.Year ? $"{local.Month}月{local.Day}日" : $"{local:yyyy/M/d}";
    }

    private static readonly HttpClient NewsImageClient = new(new HttpClientHandler { MaxConnectionsPerServer = 6 })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 8 * 1024 * 1024
    };
    private readonly Dictionary<Uri, BitmapImage> _newsImages = [];

    private async Task<BitmapImage?> LoadNewsImageAsync(Uri uri, CancellationToken token)
    {
        if (_newsImages.TryGetValue(uri, out var cached)) return cached;
        ++_newsImageLoads;
        try
        {
            foreach (var source in SteamNewsImages.Sources(uri))
            {
                if (token.IsCancellationRequested) return null;
                try
                {
                    var bytes = await NewsImageClient.GetByteArrayAsync(source, token);
                    if (token.IsCancellationRequested) return null;
                    using var stream = new MemoryStream(bytes).AsRandomAccessStream();
                    var image = new BitmapImage { DecodePixelWidth = 672 };
                    await image.SetSourceAsync(stream);
                    if (token.IsCancellationRequested) return null;
                    if (image.PixelWidth <= 0 || image.PixelHeight <= 0) continue;

                    if (_newsImages.Count >= 24) _newsImages.Remove(_newsImages.Keys.First());
                    _newsImages[uri] = image;
                    return image;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
                catch (Exception error)
                {
                    DebugLog.Write($"[游戏新闻] 配图加载失败 {source.Host}：{error.Message}");
                }
            }
            return null;
        }
        finally { --_newsImageLoads; }
    }

    // 卡片与已打开的详情共用同一次加载。只在解码成功后替换卡片的本地壁纸。
    private static async Task ShowNewsImageAsync(Image target, Task<BitmapImage?> loading)
    {
        if (await loading is { } image)
        {
            target.Source = image;
            target.Visibility = Visibility.Visible;
        }
    }

    private Grid BuildNewsPosterCard(GameNewsItem news, Image poster)
    {
        var root = CreateVisualCardCanvas(null, 0, cornerRadius: 15, poster: poster);
        var overlay = new Grid { Padding = new Thickness(15, 13, 15, 14) };
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        overlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var pill = CreateCardCornerPill(
            "\uE8A1",
            $"{news.Source} · {GameLibraryNewsService.FormatRelativeDate(news.PublishedAt)}",
            new SolidColorBrush(Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)));
        Grid.SetRow(pill, 0);
        overlay.Children.Add(pill);

        var bottomStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Bottom };
        bottomStack.Children.Add(new TextBlock
        {
            Text = news.Title,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = PureWhiteBrush,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(news.Summary))
        {
            bottomStack.Children.Add(new TextBlock
            {
                Text = news.Summary.Trim(),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xC6, 0xD8, 0xE6, 0xF8)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            });
        }
        Grid.SetRow(bottomStack, 2);
        overlay.Children.Add(bottomStack);

        root.Children.Add(overlay);
        return root;
    }

    private Grid BuildHeroGalleryCard(ImageSource? img, string badgeText, string caption)
    {
        var root = CreateVisualCardCanvas(img, 0.94, lighterScrim: true, cornerRadius: 15);
        var overlay = new Grid { Padding = new Thickness(14, 12, 14, 12) };
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        overlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var pill = CreateCardCornerPill("\uEB9F", badgeText, GetThemeAccentBrush());
        Grid.SetRow(pill, 0);
        overlay.Children.Add(pill);

        var bottomText = new TextBlock
        {
            Text = caption,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = PureWhiteBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        Grid.SetRow(bottomText, 2);
        overlay.Children.Add(bottomText);

        root.Children.Add(overlay);
        return root;
    }

    private Grid BuildScreenshotPhotoCard(GameScreenshotItem shot)
    {
        var bmp = GameLibraryMediaCache.GetOrCreateBitmap(shot.ThumbnailPath, decodePixelWidth: 640);
        var root = CreateVisualCardCanvas(bmp, 0.96, lighterScrim: true, cornerRadius: 15);

        var overlay = new Grid { Padding = new Thickness(14, 12, 14, 12) };
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        overlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var pill = CreateCardCornerPill(
            shot.IsVideo ? "\uE714" : "\uEB9F",
            shot.IsVideo ? "游戏录屏" : "截图相册",
            shot.IsVideo ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x7A, 0x7A)) : GetThemeAccentBrush());
        Grid.SetRow(pill, 0);
        overlay.Children.Add(pill);

        var bottomText = new TextBlock
        {
            Text = $"{shot.Source} · {FormatRelativeTime(shot.CapturedAt)}",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(0xE8, 0xF0, 0xF6, 0xFF)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        Grid.SetRow(bottomText, 2);
        overlay.Children.Add(bottomText);

        root.Children.Add(overlay);
        return root;
    }

    private Grid BuildInfoPlaceholderVisual(string glyph, string badge, string message)
    {
        var root = CreateVisualCardCanvas(null, 0, cornerRadius: 15);
        var overlay = new Grid { Padding = new Thickness(15, 13, 15, 14) };
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        overlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        overlay.Children.Add(CreateCardCornerPill(glyph, badge, GetThemeAccentBrush()));

        var msg = new TextBlock
        {
            Text = message,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = _bigScreenTheme == BigScreenTheme.Switch
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1C, 0x20))
                : new SolidColorBrush(Color.FromArgb(0xD4, 0xDC, 0xE6, 0xF6)),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        Grid.SetRow(msg, 2);
        overlay.Children.Add(msg);
        root.Children.Add(overlay);
        return root;
    }

    private Grid CreateVisualCardCanvas(ImageSource? art, double artOpacity, bool lighterScrim = false,
        double cornerRadius = -1, Image? poster = null)
    {
        var r = cornerRadius >= 0 ? cornerRadius : ThemeShelfCornerRadius;
        var root = new Grid
        {
            Background = ThemeCardSurfaceBrush,
            CornerRadius = new CornerRadius(r)
        };
        var imageCard = poster is not null || artOpacity >= 0.9;
        if (art is not null && !(_bigScreenTheme == BigScreenTheme.Switch && !imageCard))
        {
            root.Children.Add(new Image
            {
                Source = art,
                Stretch = Stretch.UniformToFill,
                Opacity = artOpacity,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        else
        {
            var newsLike = poster is not null;
            var topColor = _bigScreenTheme switch
            {
                BigScreenTheme.Xbox => Color.FromArgb(0xFF, 0x1D, 0x24, 0x28),
                BigScreenTheme.Switch when newsLike => Color.FromArgb(0xFF, 0x2A, 0x30, 0x38),
                BigScreenTheme.Switch => Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF),
                _ => Color.FromArgb(0xFF, 0x1A, 0x26, 0x3E)
            };
            var botColor = _bigScreenTheme switch
            {
                BigScreenTheme.Xbox => Color.FromArgb(0xFF, 0x13, 0x16, 0x1A),
                BigScreenTheme.Switch when newsLike => Color.FromArgb(0xFF, 0x1A, 0x1E, 0x24),
                BigScreenTheme.Switch => Color.FromArgb(0xFF, 0xF7, 0xF8, 0xFA),
                _ => Color.FromArgb(0xFF, 0x0C, 0x12, 0x20)
            };
            root.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0, Color = topColor },
                        new GradientStop { Offset = 1, Color = botColor }
                    }
                }
            });
        }

        if (poster is not null) root.Children.Add(poster);
        if (_bigScreenTheme == BigScreenTheme.Switch && !imageCard)
        {
            root.Children.Add(new Border
            {
                IsHitTestVisible = false,
                CornerRadius = new CornerRadius(r),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xE0, 0xE3, 0xE8)),
                BorderThickness = new Thickness(1)
            });
        }
        var skipScrim = _bigScreenTheme == BigScreenTheme.Switch && !imageCard;
        if (!skipScrim)
        {
            root.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(lighterScrim ? (byte)0x54 : (byte)0x78, 0x06, 0x0A, 0x14) },
                        new GradientStop { Offset = 0.45, Color = Color.FromArgb(lighterScrim ? (byte)0x18 : (byte)0x56, 0x06, 0x0A, 0x14) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(lighterScrim ? (byte)0xBA : (byte)0xDF, 0x06, 0x0A, 0x14) }
                    }
                }
            });
        }
        return root;
    }

    private Border CreateCardCornerPill(string glyph, string text, Brush iconBrush) => new()
    {
        Tag = "keep-light",
        HorizontalAlignment = HorizontalAlignment.Left,
        CornerRadius = new CornerRadius(11),
        Padding = new Thickness(10, 4.5, 11, 4.5),
        Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x09, 0x0F, 0x1D)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
        BorderThickness = new Thickness(0.9),
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 11.5, Foreground = iconBrush, VerticalAlignment = VerticalAlignment.Center, Tag = "keep-light" },
                new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = PureWhiteBrush, VerticalAlignment = VerticalAlignment.Center, Tag = "keep-light" }
            }
        }
    };

    private async Task LoadOverviewAsyncData(
        GameLibraryEntry game,
        Button trophyButton,
        TextBlock aboutSizeText,
        ImageSource? coverBmp,
        ImageSource? newsFallback,
        CancellationToken token,
        Action<Action> updateTrophyAction)
    {
        // 1. 安装体积
        var sizeTask = Task.Run(async () =>
        {
            try
            {
                var bytes = await GameLibraryPlatformDataService.GetInstallSizeBytesAsync(game, token);
                if (token.IsCancellationRequested || bytes is not > 0) return;
                _uiQueue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested && IsLoaded && SelectedGame?.Id == game.Id)
                    {
                        UpdateHeaderInstallSize(game, bytes.Value);
                        aboutSizeText.Text = GameLibraryPlatformDataService.FormatFileSize(bytes.Value);
                    }
                });
            }
            catch { }
        }, token);

        // 2. 第一排右列：支持本地成就的平台游戏加载奖杯墙，若无成就则自动切换为「游戏回忆」
        var trophiesTask = Task.CompletedTask;
        if (GameLibraryPlatformDataService.SupportsLocalAchievements(game))
        {
            trophiesTask = Task.Run(async () =>
            {
                try
                {
                    var summary = await GameLibraryPlatformDataService.GetAchievementsAsync(game, token);
                    if (token.IsCancellationRequested) return;
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || !IsLoaded || SelectedGame?.Id != game.Id) return;
                        if (summary is null || summary.TotalCount == 0)
                        {
                            var memory = GameLibraryPlatformDataService.BuildGameMemories(game);
                            ApplyHeaderStatsMemoryMode(game, memory);
                            trophyButton.Content = BuildMemoryCard(game, newsFallback, memory);
                            updateTrophyAction(() => ShowGameMemoryDialog(game, coverBmp, memory));
                            return;
                        }
                        ApplyHeaderStatsTrophyMode(game, summary);
                        trophyButton.Content = BuildTrophyCardLoaded(game, summary);
                        updateTrophyAction(() => ShowTrophySummaryDialog(game, summary));
                    });
                }
                catch { }
            }, token);
        }

        // 3. 第二排：游戏新闻（横滑卡片流）
        var newsTask = Task.Run(async () =>
        {
            try
            {
                var items = await GameLibraryNewsService.FetchAsync(game, token);
                if (token.IsCancellationRequested) return;
                _uiQueue.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested || !IsLoaded || SelectedGame?.Id != game.Id) return;
                    _row2NewsCards.Clear();
                    NewsRowPanel.Children.Clear();
                    _row2FocusIndex = 0;

                    if (items.Count == 0)
                    {
                        NewsSectionSubText.Text = "暂无最新官方动态 · 按 A 重试";
                        Action retryNews = () =>
                        {
                            GameLibraryNewsService.Invalidate(game.Id);
                            if (SelectedGame is { } cur && cur.Id == game.Id)
                                RenderBottomDetailOverview(cur);
                        };
                        var emptyBtn = CreateNewsCard(
                            BuildInfoPlaceholderVisual("\uE8A1", "游戏新闻", "暂未获取到匹配资讯，按 A 重新加载"),
                            retryNews);
                        NewsRowPanel.Children.Add(emptyBtn);
                        _row2NewsCards.Add(new DetailShelfEntry(emptyBtn, retryNews));
                    }
                    else
                    {
                        NewsSectionSubText.Text = $"左右滑动浏览 · {items.Count} 条动态";
                        foreach (var news in items.Take(6))
                        {
                            var poster = new Image { Source = newsFallback, Stretch = Stretch.UniformToFill, Opacity = 0.94 };
                            var loading = news.ImageUri is { } uri ? LoadNewsImageAsync(uri, token) : null;
                            if (loading is not null) _ = ShowNewsImageAsync(poster, loading);
                            Action open = () => _ = OpenNewsItemAsync(news, loading, token);
                            var newsBtn = CreateNewsCard(BuildNewsPosterCard(news, poster), open);
                            NewsRowPanel.Children.Add(newsBtn);
                            _row2NewsCards.Add(new DetailShelfEntry(newsBtn, open));
                        }
                    }
                    UpdateDetailRowsFocusVisuals(scrollIntoView: false);
                });
            }
            catch { }
        }, token);

        // 4. 第三排：官方壁纸（第一个） + 本地截图相册（紧跟在后，左右滑动）
        var mediaTask = Task.Run(async () =>
        {
            try
            {
                var shots = await GameLibraryPlatformDataService.GetScreenshotsAsync(game, token);
                if (token.IsCancellationRequested) return;
                _uiQueue.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested || !IsLoaded || SelectedGame?.Id != game.Id) return;
                    if (shots.Count == 0)
                    {
                        MediaSectionSubText.Text = "官方壁纸 · 暂未发现本地截图";
                        // 若有游戏封面且不同于壁纸，再补一张官方封面预览，保持画廊饱满
                        if (coverBmp is not null && !string.Equals(game.CoverPath, game.HeroPath, StringComparison.OrdinalIgnoreCase))
                        {
                            var coverPreviewAction = new Action(() => PreviewImagePath(game.CoverPath, game.DisplayName));
                            var coverCard = CreateHorizontalShelfCard(
                                _detailMediaCardWidth, _detailMediaCardHeight,
                                BuildHeroGalleryCard(coverBmp, "官方封面", "按 A 查看高清封面"),
                                FocusZone.DetailRow3Media,
                                coverPreviewAction);
                            MediaRowPanel.Children.Add(coverCard);
                            _row3MediaCards.Add(new DetailShelfEntry(coverCard, coverPreviewAction));
                        }
                        UpdateDetailRowsFocusVisuals(scrollIntoView: false);
                        return;
                    }

                    MediaSectionSubText.Text = $"官方壁纸 + {shots.Count} 项本地截图/录屏";
                    foreach (var shot in shots.Take(12))
                    {
                        var path = shot.FilePath;
                        var shotBtn = CreateHorizontalShelfCard(_detailMediaCardWidth, _detailMediaCardHeight, BuildScreenshotPhotoCard(shot), FocusZone.DetailRow3Media, () => OpenLocalMediaFile(path));
                        MediaRowPanel.Children.Add(shotBtn);
                        _row3MediaCards.Add(new DetailShelfEntry(shotBtn, () => OpenLocalMediaFile(path)));
                    }
                    UpdateDetailRowsFocusVisuals(scrollIntoView: false);
                });
            }
            catch { }
        }, token);

        try { await Task.WhenAll(sizeTask, trophiesTask, newsTask, mediaTask); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    // ---- 三排详情流焦点视觉、卡片抬起与纵/横平滑滚屏 ----

    private void UpdateDetailRowsFocusVisuals(bool scrollIntoView)
    {
        var accent = GetThemeAccentBrush();
        var idleBorder = GetThemeIdleBorderBrush();

        // 第一排：左游戏详情 / 右成就
        for (var i = 0; i < _row1Cards.Count; i++)
        {
            var btn = _row1Cards[i].Button;
            var focused = _focusZone == FocusZone.DetailRow1 && i == _row1FocusIndex;
            Canvas.SetZIndex(btn, focused ? 10 : 1);
            btn.BorderBrush = focused ? accent : idleBorder;
            btn.BorderThickness = new Thickness(focused ? 2.5 : 1);
            AnimateTileTransform(btn, focused ? 1.018 : 1.0, focused ? -3.0 : 0.0, focused ? 1.0 : 0.94, animate: true);
        }

        // 第二排：游戏新闻横滑
        for (var i = 0; i < _row2NewsCards.Count; i++)
        {
            var btn = _row2NewsCards[i].Button;
            var focused = _focusZone == FocusZone.DetailRow2News && i == _row2FocusIndex;
            Canvas.SetZIndex(btn, focused ? 10 : 1);
            btn.BorderBrush = focused ? accent : idleBorder;
            btn.BorderThickness = new Thickness(focused ? 2.5 : 1);
            AnimateTileTransform(btn, focused ? 1.035 : 1.0, focused ? -4.0 : 0.0, focused ? 1.0 : 0.92, animate: true);
        }

        // 第三排：官方壁纸 + 截图相册横滑
        for (var i = 0; i < _row3MediaCards.Count; i++)
        {
            var btn = _row3MediaCards[i].Button;
            var focused = _focusZone == FocusZone.DetailRow3Media && i == _row3FocusIndex;
            Canvas.SetZIndex(btn, focused ? 10 : 1);
            btn.BorderBrush = focused ? accent : idleBorder;
            btn.BorderThickness = new Thickness(focused ? 2.5 : 1);
            AnimateTileTransform(btn, focused ? 1.035 : 1.0, focused ? -4.0 : 0.0, focused ? 1.0 : 0.92, animate: true);
        }

        if (!scrollIntoView) return;

        if (_focusZone == FocusZone.DetailRow1)
        {
            ScrollDetailSectionVertically(0);
        }
        else if (_focusZone == FocusZone.DetailRow2News)
        {
            ScrollDetailPairIntoView(Row2NewsSection, Row3MediaSection, focusBottom: false);
            ScrollHorizontalCardIntoView(NewsRowScroll, NewsRowPanel, _row2NewsCards, _row2FocusIndex);
        }
        else if (_focusZone == FocusZone.DetailRow3Media)
        {
            ScrollDetailPairIntoView(Row2NewsSection, Row3MediaSection, focusBottom: true);
            ScrollHorizontalCardIntoView(MediaRowScroll, MediaRowPanel, _row3MediaCards, _row3FocusIndex);
        }
    }

    private void ScrollDetailSectionVertically(double offset)
    {
        try { DetailRowsScroll.ChangeView(null, Math.Max(0, offset), null, disableAnimation: false); }
        catch { }
    }

    /// <summary>让游戏新闻与官方壁纸/截图相册同屏完整展示，且将第一排完全滚出顶部视野（每屏严格仅显示两排）。</summary>
    private void ScrollDetailPairIntoView(FrameworkElement topSection, FrameworkElement bottomSection, bool focusBottom)
    {
        try
        {
            var topY = topSection.TransformToVisual(DetailShelfStage).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            var bottomY = bottomSection.TransformToVisual(DetailShelfStage).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            var bottomEnd = bottomY + bottomSection.ActualHeight;
            var viewport = DetailRowsScroll.ViewportHeight;
            var padTop = DetailShelfStage.Padding.Top;
            double desired;
            if (viewport > 0 && bottomEnd - topY <= viewport + 8)
            {
                desired = Math.Max(0, topY - padTop);
            }
            else if (focusBottom && viewport > 0)
            {
                desired = Math.Max(0, bottomEnd - viewport + 8);
            }
            else
            {
                desired = Math.Max(0, topY - padTop);
            }
            DetailRowsScroll.ChangeView(null, desired, null, disableAnimation: false);
        }
        catch { }
    }

    private static void ScrollHorizontalCardIntoView(ScrollViewer scroll, Panel panel, List<DetailShelfEntry> cards, int index)
    {
        if (index < 0 || index >= cards.Count) return;
        try
        {
            var target = cards[index].Button;
            var pt = target.TransformToVisual(panel).TransformPoint(new Windows.Foundation.Point(0, 0));
            var desired = Math.Max(0, pt.X - 96);
            scroll.ChangeView(desired, null, null, disableAnimation: false);
        }
        catch { }
    }

    // ---- 详情卡片点击 / A 键弹窗预览 ----

    private static bool IsImageFilePath(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".gif", StringComparison.OrdinalIgnoreCase);
    }

    private void OpenLocalMediaFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (IsImageFilePath(path))
        {
            PreviewImagePath(path, SelectedGame?.DisplayName ?? "截图相册", "截图相册预览");
            return;
        }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { ShowToast("无法打开媒体文件：" + ex.Message, isWarning: true); }
    }

    private void PreviewImagePath(string? path, string title, string subtitle = "高清壁纸预览")
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            ShowToast("暂无高清壁纸，点击设置按钮可自定义壁纸", isWarning: true);
            return;
        }
        var bmp = GameLibraryMediaCache.GetOrCreateBitmap(path, decodePixelWidth: 1280);
        if (bmp is null) return;
        var img = new Border
        {
            CornerRadius = new CornerRadius(12),
            Child = new Image { Source = bmp, Stretch = Stretch.Uniform, MaxHeight = 460 }
        };
        _ = LibraryDialogHost.ShowHostedInfoDialogAsync(title, subtitle, "\uEB9F", img, HostWindow ?? App.Main);
    }

    private async Task OpenNewsItemAsync(GameNewsItem news, Task<BitmapImage?>? loading, CancellationToken token)
    {
        if (token.IsCancellationRequested || HasOpenDialog) return;
        using var preview = CancellationTokenSource.CreateLinkedTokenSource(token);
        var stack = new StackPanel { Spacing = 12 };
        if (loading is not null)
        {
            var art = new Image { Stretch = Stretch.Uniform, MaxHeight = 240, Visibility = Visibility.Collapsed };
            stack.Children.Add(art);
            _ = ShowNewsImageAsync(art, loading);
        }
        var bodyText = !string.IsNullOrWhiteSpace(news.FullContent)
            ? news.FullContent.Trim()
            : (!string.IsNullOrWhiteSpace(news.Summary) ? news.Summary.Trim() : "暂无详细正文内容。");
        var body = new TextBlock
        {
            Text = bodyText,
            FontSize = 13.5,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        };
        var hint = new TextBlock { Text = "正在翻译正文…", FontSize = 12, Foreground = LauncherPageTheme.Accent };
        stack.Children.Add(hint);
        stack.Children.Add(body);
        if (news.Url is { } url)
        {
            var openUrlBtn = new Button
            {
                Content = "在浏览器打开原文",
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 7, 14, 7),
                Background = LauncherPageTheme.Surface,
                Foreground = LauncherPageTheme.Ink,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1)
            };
            openUrlBtn.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(url.ToString()) { UseShellExecute = true }); }
                catch (Exception ex) { ShowToast("无法打开链接：" + ex.Message, isWarning: true); }
            };
            stack.Children.Add(openUrlBtn);
        }
        var translation = TranslateBodyAsync(preview.Token);
        try
        {
            await LibraryDialogHost.ShowHostedInfoDialogAsync(news.Title, $"{news.Source} · {GameLibraryNewsService.FormatRelativeDate(news.PublishedAt)}", "\uE8A1", stack, HostWindow ?? App.Main);
        }
        finally
        {
            preview.Cancel();
            await translation;
        }

        async Task TranslateBodyAsync(CancellationToken ct)
        {
            try
            {
                var localized = await GameLibraryNewsService.GetLocalizedFullContentAsync(news, ct);
                if (!ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(localized)) body.Text = localized;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { DebugLog.Write("[游戏新闻] 正文翻译失败：" + ex.Message); }
            finally { if (!ct.IsCancellationRequested) hint.Visibility = Visibility.Collapsed; }
        }
    }

    private void ShowTrophySummaryDialog(GameLibraryEntry game, GameAchievementSummary? summary)
    {
        if (summary is null || summary.TotalCount == 0)
        {
            ShowGameMemoryDialog(game, !string.IsNullOrWhiteSpace(game.CoverPath)
                ? GameLibraryMediaCache.GetOrCreateBitmap(game.CoverPath, decodePixelWidth: 320)
                : null);
            return;
        }

        var stack = new StackPanel { Spacing = 10 };

        // 顶部成就进度总览横幅
        var bannerContent = new StackPanel { Spacing = 8 };
        var bannerHeader = new Grid { ColumnSpacing = 12 };
        bannerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bannerHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftMeta = new StackPanel { Spacing = 2 };
        leftMeta.Children.Add(new TextBlock
        {
            Text = $"{summary.PlatformName} 成就总进度",
            FontSize = 12,
            Foreground = LauncherPageTheme.MutedInk
        });
        leftMeta.Children.Add(new TextBlock
        {
            Text = $"已解锁 {summary.UnlockedCount} / {summary.TotalCount} 项奖杯",
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink
        });
        bannerHeader.Children.Add(leftMeta);

        var pctText = new TextBlock
        {
            Text = $"{summary.ProgressPercent:0.#}%",
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = GoldBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(pctText, 1);
        bannerHeader.Children.Add(pctText);
        bannerContent.Children.Add(bannerHeader);
        bannerContent.Children.Add(BuildGlowingProgressTrack(summary.ProgressPercent, isGold: true));

        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = bannerContent
        });

        foreach (var item in summary.Items
            .OrderByDescending(x => x.Unlocked)
            .ThenByDescending(x => x.UnlockedAt ?? DateTimeOffset.MinValue)
            .Take(32))
        {
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 8, 10, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBox = new Grid
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(10),
                Background = LauncherPageTheme.Card
            };
            if (item.IconUri is not null)
                iconBox.Children.Add(new Image { Source = new BitmapImage(item.IconUri), Stretch = Stretch.UniformToFill, Opacity = item.Unlocked ? 1 : 0.38 });
            else
                iconBox.Children.Add(new FontIcon { Glyph = item.Unlocked ? "\uE735" : "\uE72E", FontSize = 16, Foreground = item.Unlocked ? GoldBrush : LauncherPageTheme.MutedInk });
            if (item.Unlocked)
            {
                iconBox.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xD1, 0x66)),
                    BorderThickness = new Thickness(1.3),
                    IsHitTestVisible = false
                });
            }
            row.Children.Add(iconBox);

            var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            textCol.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = item.Unlocked ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(item.Description))
            {
                textCol.Children.Add(new TextBlock
                {
                    Text = item.Description,
                    FontSize = 11.5,
                    Foreground = LauncherPageTheme.MutedInk,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2
                });
            }
            Grid.SetColumn(textCol, 1);
            row.Children.Add(textCol);

            var statusBadge = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(7, 2.5, 7, 2.5),
                VerticalAlignment = VerticalAlignment.Center,
                Background = item.Unlocked
                    ? new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xD1, 0x66))
                    : LauncherPageTheme.Card,
                Child = new TextBlock
                {
                    Text = item.Unlocked
                        ? (item.UnlockedAt is { } uat ? $"{FormatShortCalendarDate(uat)} 解锁" : "已解锁")
                        : "未解锁",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = item.Unlocked ? GoldBrush : LauncherPageTheme.MutedInk
                }
            };
            Grid.SetColumn(statusBadge, 2);
            row.Children.Add(statusBadge);

            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = LauncherPageTheme.Surface,
                BorderBrush = item.Unlocked
                    ? new SolidColorBrush(Color.FromArgb(0x46, 0xFF, 0xD1, 0x66))
                    : LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Child = row
            });
        }

        _ = LibraryDialogHost.ShowHostedInfoDialogAsync(
            game.DisplayName,
            $"奖杯与成就 · 已解锁 {summary.UnlockedCount} / {summary.TotalCount}（{summary.ProgressPercent:0.#}%）",
            "\uE734",
            stack,
            HostWindow ?? App.Main);
    }

    private void ShowGameMemoryDialog(GameLibraryEntry game, ImageSource? coverBmp, GameMemorySummary? memoryOverride = null)
    {
        var memory = memoryOverride ?? GameLibraryPlatformDataService.BuildGameMemories(game);
        var stack = new StackPanel { Spacing = 12 };

        // 1. 顶部回忆摘要横幅
        var heroGrid = new Grid { ColumnSpacing = 14 };
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var thumb = new Grid
        {
            Width = 68,
            Height = 92,
            CornerRadius = new CornerRadius(12),
            Background = LauncherPageTheme.Card
        };
        if (coverBmp is not null)
            thumb.Children.Add(new Image { Source = coverBmp, Stretch = Stretch.UniformToFill });
        else
            thumb.Children.Add(new FontIcon { Glyph = "\uE81C", FontSize = 24, Foreground = MemoryAccentBrush });
        heroGrid.Children.Add(thumb);

        var heroText = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        badgeRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 2.5, 9, 2.5),
            Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0x9E, 0x68)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x52, 0xFF, 0xB8, 0x82)),
            BorderThickness = new Thickness(0.9),
            Child = new TextBlock
            {
                Text = memory.MilestoneTitle,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = MemoryAccentBrush
            }
        });
        if (memory.CompanionDays > 0)
            badgeRow.Children.Add(CreateDialogTagPill($"已相伴 {memory.CompanionDays} 天"));
        heroText.Children.Add(badgeRow);

        var storyText = memory.PlayCount > 0 || memory.TotalPlaytimeSeconds >= 60
            ? $"你在「{game.DisplayName}」中共启程 {memory.PlayCount} 次，累计留下 {GameLibraryPlatformDataService.FormatPlaytime(memory.TotalPlaytimeSeconds)} 的游玩回忆。"
            : $"「{game.DisplayName}」已收录至你的游戏库，启动游玩后将自动记录时长、游玩次数与每日足迹。";
        heroText.Children.Add(new TextBlock
        {
            Text = storyText,
            FontSize = 13,
            LineHeight = 19,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(heroText, 1);
        heroGrid.Children.Add(heroText);

        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 14, 12),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = heroGrid
        });

        // 2. 四宫格核心数据（玩了多久 / 玩了多少次 / 最长或场均 / 近两周）
        var metricsGrid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        metricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metricsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        metricsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var m1 = CreateDialogMetricCard(
            "\uE823",
            "累计游玩时长",
            memory.TotalPlaytimeSeconds > 0 ? GameLibraryPlatformDataService.FormatPlaytime(memory.TotalPlaytimeSeconds) : "尚未游玩",
            memory.ActiveDays > 0 ? $"累计活跃 {memory.ActiveDays} 天" : "启动后自动计时",
            new SolidColorBrush(Color.FromArgb(0xFF, 0x60, 0xC8, 0xFF)));
        Grid.SetRow(m1, 0); Grid.SetColumn(m1, 0);
        metricsGrid.Children.Add(m1);

        var m2 = CreateDialogMetricCard(
            "\uE768",
            "游玩次数",
            $"{memory.PlayCount} 次",
            memory.PlayCountEstimated ? "含更新前的历史推算" : (memory.PlayCount > 0 ? "每次启程都会为你记下" : "等待首次启动"),
            MemoryAccentBrush);
        Grid.SetRow(m2, 0); Grid.SetColumn(m2, 1);
        metricsGrid.Children.Add(m2);

        var longestLabel = memory.LongestSessionSeconds >= 60 ? "最长单次游玩" : "场均游玩时长";
        var longestVal = memory.LongestSessionSeconds >= 60
            ? GameLibraryPlatformDataService.FormatPlaytime(memory.LongestSessionSeconds)
            : (memory.AverageSessionSeconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(memory.AverageSessionSeconds) : "暂无记录");
        var longestSub = memory.AverageSessionSeconds >= 60 && memory.LongestSessionSeconds >= 60
            ? $"场均约 {GameLibraryPlatformDataService.FormatPlaytime(memory.AverageSessionSeconds)}"
            : "单次连续游玩记录";
        var m3 = CreateDialogMetricCard("\uE916", longestLabel, longestVal, longestSub, MemoryLilacBrush);
        Grid.SetRow(m3, 1); Grid.SetColumn(m3, 0);
        metricsGrid.Children.Add(m3);

        var m4 = CreateDialogMetricCard(
            "\uE787",
            "近 14 天游玩",
            memory.RecentTwoWeeksSeconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(memory.RecentTwoWeeksSeconds) : "暂无记录",
            memory.LastPlayedAt is { } last ? $"最近游玩 · {FormatRelativeTime(last)}" : "尚未游玩",
            GoldBrush);
        Grid.SetRow(m4, 1); Grid.SetColumn(m4, 1);
        metricsGrid.Children.Add(m4);

        stack.Children.Add(metricsGrid);

        // 3. 近 7 天每日游玩足迹柱状图
        var chartCard = new StackPanel { Spacing = 10 };
        chartCard.Children.Add(new TextBlock
        {
            Text = "近 7 天游玩足迹",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink
        });

        var barsGrid = new Grid { ColumnSpacing = 8 };
        var maxDaySecs = Math.Max(60, memory.Recent7Days.Max(d => d.Seconds));
        for (var i = 0; i < memory.Recent7Days.Count; i++)
        {
            barsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var day = memory.Recent7Days[i];
            var ratio = day.Seconds > 0 ? Math.Clamp((double)day.Seconds / maxDaySecs, 0.18, 1.0) : 0.0;
            var col = new StackPanel { Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center };

            var barHost = new Grid { Height = 56, VerticalAlignment = VerticalAlignment.Bottom };
            barHost.Children.Add(new Border
            {
                Width = 14,
                Height = day.Seconds > 0 ? Math.Round(10 + ratio * 46) : 6,
                CornerRadius = new CornerRadius(5),
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = day.Seconds > 0
                    ? new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 1),
                        EndPoint = new Windows.Foundation.Point(0, 0),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0xF0, 0x8A, 0x52) },
                            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0xFF, 0xDA, 0x8E) }
                        }
                    }
                    : LauncherPageTheme.Card
            });
            col.Children.Add(barHost);
            col.Children.Add(new TextBlock
            {
                Text = day.IsToday ? "今天" : $"{day.Date.Month}/{day.Date.Day}",
                FontSize = 10.5,
                FontWeight = day.IsToday ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = day.IsToday ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            col.Children.Add(new TextBlock
            {
                Text = day.Seconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(day.Seconds) : "-",
                FontSize = 10,
                Foreground = day.Seconds > 0 ? MemoryAccentBrush : LauncherPageTheme.MutedInk,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            Grid.SetColumn(col, i);
            barsGrid.Children.Add(col);
        }
        chartCard.Children.Add(barsGrid);
        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = chartCard
        });

        // 4. 时光节点信息条
        var footItems = new List<string>();
        if (memory.FirstPlayedAt is { } fp) footItems.Add($"首次游玩：{fp.LocalDateTime:yyyy年M月d日}");
        if (memory.LastPlayedAt is { } lp) footItems.Add($"最近游玩：{FormatRelativeTime(lp)}");
        if (GameLibraryPlatformDataService.TryGetCachedInstallSize(game.Id, out var sizeBytes) && sizeBytes is > 0)
            footItems.Add($"占用空间：{GameLibraryPlatformDataService.FormatFileSize(sizeBytes.Value)}");
        if (footItems.Count > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = string.Join("   ·   ", footItems),
                FontSize = 11.5,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap
            });
        }

        _ = LibraryDialogHost.ShowHostedInfoDialogAsync(game.DisplayName, "游戏回忆", "\uE81C", stack, HostWindow ?? App.Main);
    }

    private static Border CreateDialogMetricCard(string glyph, string label, string value, string sub, Brush accentBrush) => new()
    {
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(12, 10, 12, 10),
        Background = LauncherPageTheme.Surface,
        BorderBrush = LauncherPageTheme.Border,
        BorderThickness = new Thickness(1),
        Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new FontIcon { Glyph = glyph, FontSize = 11.5, Foreground = accentBrush, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = label, FontSize = 11.5, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center }
                    }
                },
                new TextBlock
                {
                    Text = value,
                    FontSize = 18,
                    FontWeight = FontWeights.Bold,
                    Foreground = LauncherPageTheme.Ink
                },
                new TextBlock
                {
                    Text = sub,
                    FontSize = 11,
                    Foreground = LauncherPageTheme.MutedInk,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        }
    };

    private void ShowGameAboutDialog(GameLibraryEntry game, ImageSource? coverBmp)
    {
        var stack = new StackPanel { Spacing = 14 };
        var topRow = new Grid { ColumnSpacing = 14 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (coverBmp is not null)
        {
            var coverHost = new Grid
            {
                Width = 88,
                Height = 124,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x15, 0x1D, 0x30)),
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1)
            };
            if (GameLibraryScraper.IsLandscapeImageFile(game.CoverPath))
            {
                coverHost.Children.Add(new Image { Source = coverBmp, Stretch = Stretch.UniformToFill, Opacity = 0.28 });
                coverHost.Children.Add(new Image { Source = coverBmp, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center });
            }
            else
            {
                coverHost.Children.Add(new Image { Source = coverBmp, Stretch = Stretch.UniformToFill });
            }
            topRow.Children.Add(coverHost);
        }

        var metaStack = new StackPanel { Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pills.Children.Add(CreateDialogTagPill(game.IsPlatformGame ? game.Platform! : "本地游戏"));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) pills.Children.Add(CreateDialogTagPill(game.Metadata.Genre));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) pills.Children.Add(CreateDialogTagPill(game.Metadata.Year));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.ControllerSupport)) pills.Children.Add(CreateDialogTagPill(game.Metadata.ControllerSupport));
        metaStack.Children.Add(pills);

        if (!string.IsNullOrWhiteSpace(game.Metadata?.Developer))
        {
            metaStack.Children.Add(new TextBlock
            {
                Text = $"开发商：{game.Metadata.Developer}",
                FontSize = 12.5,
                Foreground = LauncherPageTheme.Ink
            });
        }

        var extraMeta = new List<string>();
        var playtime = GameLibraryPlatformDataService.GetPlaytime(game);
        if (playtime.TotalSeconds >= 60)
            extraMeta.Add($"累计游玩 {GameLibraryPlatformDataService.FormatPlaytime(playtime.TotalSeconds)}");
        if (GameLibraryPlatformDataService.TryGetCachedInstallSize(game.Id, out var sizeBytes) && sizeBytes is > 0)
            extraMeta.Add($"磁盘占用 {GameLibraryPlatformDataService.FormatFileSize(sizeBytes.Value)}");
        if (extraMeta.Count > 0)
        {
            metaStack.Children.Add(new TextBlock
            {
                Text = string.Join("  ·  ", extraMeta),
                FontSize = 12,
                Foreground = LauncherPageTheme.MutedInk
            });
        }

        Grid.SetColumn(metaStack, 1);
        topRow.Children.Add(metaStack);
        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 14, 12),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = topRow
        });

        stack.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(game.Description) ? game.Description.Trim() : "暂无游戏简介，点击齿轮设置可在线匹配官方资料与介绍。",
            FontSize = 13.5,
            LineHeight = 22,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        });

        _ = LibraryDialogHost.ShowHostedInfoDialogAsync(game.DisplayName, "游戏与详情", "\uE946", stack, HostWindow ?? App.Main);
    }

    private static Border CreateDialogTagPill(string text) => new()
    {
        CornerRadius = new CornerRadius(7),
        Padding = new Thickness(8, 2.5, 8, 2.5),
        Background = LauncherPageTheme.Card,
        BorderBrush = LauncherPageTheme.Border,
        BorderThickness = new Thickness(0.8),
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = LauncherPageTheme.Ink }
    };

    private Border CreateTagPill(string text, bool tintedAccent = false, string? glyph = null)
    {
        var accentColor = AccentBrush.Color;
        try { accentColor = LauncherPageTheme.Accent.Color; } catch { }
        var tagInk = IsSwitchTheme
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1C, 0x20))
            : PureWhiteBrush;
        var tagIcon = IsSwitchTheme
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0x2E, 0x73, 0xB8))
            : new SolidColorBrush(Color.FromArgb(0xDC, 0xE8, 0xF2, 0xFF));

        UIElement child;
        if (!string.IsNullOrEmpty(glyph))
        {
            child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = 10.5, Foreground = tagIcon, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = tagInk, VerticalAlignment = VerticalAlignment.Center }
                }
            };
        }
        else
        {
            child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = tagInk };
        }

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 3, 9, 3),
            Background = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0xF4, 0xF6, 0xF8))
                : tintedAccent
                    ? new SolidColorBrush(Color.FromArgb(0x36, accentColor.R, accentColor.G, accentColor.B))
                    : new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            BorderBrush = IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0xE0, 0xE3, 0xE8))
                : tintedAccent
                    ? new SolidColorBrush(Color.FromArgb(0x58, accentColor.R, accentColor.G, accentColor.B))
                    : new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0.8),
            Child = child
        };
    }
}
