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
    private static readonly SolidColorBrush GoldBrush = new(Color.FromArgb(0xFF, 0xFF, 0xD1, 0x66));
    private static readonly SolidColorBrush CardDarkBg = new(Color.FromArgb(0xFF, 0x10, 0x16, 0x24));

    private sealed record DetailShelfEntry(Button Button, Action Activate);

    private readonly List<DetailShelfEntry> _row1Cards = [];
    private readonly List<DetailShelfEntry> _row2NewsCards = [];
    private readonly List<DetailShelfEntry> _row3MediaCards = [];

    private int _row1FocusIndex;
    private int _row2FocusIndex;
    private int _row3FocusIndex;
    private Task? _overviewWork;
    private int _newsImageLoads;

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

        // === 第一排左列：游戏详情画报卡 ===
        var aboutVisual = BuildAboutPosterCard(game, coverBmp, heroBmp);
        var aboutAction = new Action(() => ShowGameAboutDialog(game, coverBmp));
        var aboutBtn = CreateRow1Card(aboutVisual, 0, aboutAction);
        Row1LeftAboutHost.Children.Add(aboutBtn);
        _row1Cards.Add(new DetailShelfEntry(aboutBtn, aboutAction));

        // === 第一排右列：成就视觉卡（平台游戏展示真实成就图标墙，本地游戏展示游玩记录） ===
        var trophyAction = new Action(() => ShowTrophySummaryDialog(game, null));
        var trophyVisual = BuildTrophyCardPlaceholder(game);
        var trophyBtn = CreateRow1Card(trophyVisual, 1, () => trophyAction());
        Row1RightTrophyHost.Children.Add(trophyBtn);
        _row1Cards.Add(new DetailShelfEntry(trophyBtn, () => trophyAction()));

        // === 第二排：游戏新闻（左右滑动浏览，初始占位等待异步加载） ===
        NewsSectionSubText.Text = "正在同步最新动态…";
        var newsPlaceholderBtn = CreateHorizontalShelfCard(
            336, 188,
            BuildInfoPlaceholderVisual("\uE8A1", "游戏新闻", "正在获取官方更新与资讯…"),
            FocusZone.DetailRow2News,
            () => ShowToast("正在获取最新游戏新闻，请稍候…"));
        NewsRowPanel.Children.Add(newsPlaceholderBtn);
        _row2NewsCards.Add(new DetailShelfEntry(newsPlaceholderBtn, () => ShowToast("正在获取最新游戏新闻，请稍候…")));

        // === 第三排：官方壁纸（固定第一个） + 截图相册（紧随其后，左右滑动浏览） ===
        MediaSectionSubText.Text = "官方壁纸 · 正在扫描本地截图…";
        var wallpaperVisual = BuildHeroGalleryCard(heroBmp ?? coverBmp, "官方壁纸", $"{game.DisplayName} · 按 A 查看高清预览");
        var wallpaperAction = new Action(() => PreviewImagePath(game.HeroPath ?? game.CoverPath, game.DisplayName));
        var wallpaperBtn = CreateHorizontalShelfCard(336, 192, wallpaperVisual, FocusZone.DetailRow3Media, wallpaperAction);
        MediaRowPanel.Children.Add(wallpaperBtn);
        _row3MediaCards.Add(new DetailShelfEntry(wallpaperBtn, wallpaperAction));

        UpdateDetailRowsFocusVisuals(scrollIntoView: false);

        _overviewWork = LoadOverviewAsyncData(
            game,
            trophyBtn,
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
            Height = 204,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(18),
            Background = CardDarkBg,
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

    private Button CreateHorizontalShelfCard(double width, double height, UIElement content, FocusZone zone, Action onClick)
    {
        var btn = new Button
        {
            Width = width,
            Height = height,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            Background = CardDarkBg,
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

    private Grid BuildAboutPosterCard(GameLibraryEntry game, ImageSource? coverBmp, ImageSource? heroBmp)
    {
        var root = CreateVisualCardCanvas(heroBmp ?? coverBmp, 0.30, cornerRadius: 17);

        var grid = new Grid { Padding = new Thickness(16, 15, 16, 15), ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 左侧实体圆角封面图
        var thumbHost = new Grid
        {
            Width = 114,
            Height = 172,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x16, 0x1E, 0x30))
        };
        if (coverBmp is not null)
            thumbHost.Children.Add(new Image { Source = coverBmp, Stretch = Stretch.UniformToFill });
        else
            thumbHost.Children.Add(new FontIcon { Glyph = "\uE7FC", FontSize = 28, Foreground = MutedInkBrush });
        thumbHost.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderBrush = GetThemeIdleBorderBrush(),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false
        });
        grid.Children.Add(thumbHost);

        // 右侧精炼标签 + 简介
        var info = new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(CreateCardCornerPill("\uE946", "游戏详情", GetThemeAccentBrush()));

        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) tags.Children.Add(CreateTagPill(game.Metadata.Genre));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) tags.Children.Add(CreateTagPill(game.Metadata.Year));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.ControllerSupport)) tags.Children.Add(CreateTagPill(game.Metadata.ControllerSupport));
        if (tags.Children.Count > 0) info.Children.Add(tags);

        var desc = !string.IsNullOrWhiteSpace(game.Description)
            ? game.Description.Trim()
            : "点击或按 A 查看完整游戏资料与简介";
        info.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromArgb(0xDC, 0xE6, 0xEE, 0xFA)),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        Grid.SetColumn(info, 1);
        grid.Children.Add(info);
        root.Children.Add(grid);
        return root;
    }

    private readonly SvgImageSource _trophyArt = new(new Uri("ms-appx:///Assets/Trophy.svg"));

    private Grid CreateTrophyCanvas()
    {
        var canvas = CreateVisualCardCanvas(null, 0, cornerRadius: 17);
        canvas.Children.Add(new Image
        {
            Source = _trophyArt,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 22, 10),
            Width = 146,
            Height = 146,
            Opacity = 0.9
        });
        return canvas;
    }

    private static Viewbox FitTrophyIcons(StackPanel icons) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        StretchDirection = StretchDirection.DownOnly,
        Margin = new Thickness(0, 0, 144, 0),
        Child = icons
    };

    private Grid BuildTrophyCardPlaceholder(GameLibraryEntry game)
    {
        var root = CreateTrophyCanvas();

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(CreateCardCornerPill(game.IsPlatformGame ? "\uE734" : "\uE823", game.IsPlatformGame ? "奖杯与成就" : "游玩记录", GoldBrush));

        var pctText = new TextBlock
        {
            Text = game.IsPlatformGame ? "…" : "本地",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = GoldBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(pctText, 1);
        header.Children.Add(pctText);

        var centerIcons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (game.IsPlatformGame)
        {
            for (var i = 0; i < 6; i++)
            {
                centerIcons.Children.Add(new Border
                {
                    Width = 52,
                    Height = 52,
                    CornerRadius = new CornerRadius(14),
                    Background = new SolidColorBrush(Color.FromArgb(0x3E, 0xFF, 0xFF, 0xFF)),
                    Child = new FontIcon { Glyph = "\uE734", FontSize = 20, Foreground = MutedInkBrush, Opacity = 0.6 }
                });
            }
        }
        else
        {
            var pt = GameLibraryPlatformDataService.GetPlaytime(game);
            centerIcons.Children.Add(new TextBlock
            {
                Text = pt.TotalSeconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(pt.TotalSeconds) : "尚未游玩",
                FontSize = 28,
                FontWeight = FontWeights.Bold,
                Foreground = PureWhiteBrush
            });
        }

        var footer = new TextBlock
        {
            Text = game.IsPlatformGame ? "正在同步平台成就奖杯…" : "启动游戏后自动累计时长并支持存档自动备份",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(0xD8, 0xE6, 0xEE, 0xFA)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        };

        var layout = new Grid { Padding = new Thickness(18, 15, 18, 15) };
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

    private Grid BuildTrophyCardLoaded(GameAchievementSummary summary)
    {
        var root = CreateTrophyCanvas();

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(CreateCardCornerPill("\uE734", "奖杯与成就", GoldBrush));

        var pctText = new TextBlock
        {
            Text = $"{summary.ProgressPercent:0}%",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = GoldBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(pctText, 1);
        header.Children.Add(pctText);

        var iconStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center
        };

        var featured = summary.Items
            .OrderByDescending(x => x.Unlocked)
            .ThenByDescending(x => x.UnlockedAt ?? DateTimeOffset.MinValue)
            .Take(7)
            .ToList();

        foreach (var item in featured)
        {
            var badge = new Grid
            {
                Width = 54,
                Height = 54,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(item.Unlocked
                    ? Color.FromArgb(0x55, 0xFF, 0xD1, 0x66)
                    : Color.FromArgb(0x46, 0x16, 0x20, 0x34))
            };
            if (item.IconUri is not null)
            {
                badge.Children.Add(new Image
                {
                    Source = new BitmapImage(item.IconUri),
                    Stretch = Stretch.UniformToFill,
                    Opacity = item.Unlocked ? 1.0 : 0.42
                });
            }
            else
            {
                badge.Children.Add(new FontIcon
                {
                    Glyph = item.Unlocked ? "\uE735" : "\uE72E",
                    FontSize = 19,
                    Foreground = item.Unlocked ? GoldBrush : MutedInkBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            if (item.Unlocked)
            {
                badge.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(14),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xD1, 0x66)),
                    BorderThickness = new Thickness(1.6),
                    IsHitTestVisible = false
                });
            }
            ToolTipService.SetToolTip(badge, item.Name);
            iconStrip.Children.Add(badge);
        }

        var latest = featured.FirstOrDefault(x => x.Unlocked) ?? featured.FirstOrDefault();
        var footer = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Bottom };
        footer.Children.Add(new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = summary.ProgressPercent,
            Foreground = GoldBrush,
            Background = new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
            Height = 5,
            CornerRadius = new CornerRadius(2.5)
        });
        footer.Children.Add(new TextBlock
        {
            Text = latest is not null
                ? $"{summary.UnlockedCount} / {summary.TotalCount} · {latest.Name}"
                : $"已解锁 {summary.UnlockedCount} / {summary.TotalCount} 项成就",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PureWhiteBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });

        var layout = new Grid { Padding = new Thickness(18, 15, 18, 15) };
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
            Foreground = new SolidColorBrush(Color.FromArgb(0xD4, 0xDC, 0xE6, 0xF6)),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        Grid.SetRow(msg, 2);
        overlay.Children.Add(msg);
        root.Children.Add(overlay);
        return root;
    }

    private static Grid CreateVisualCardCanvas(ImageSource? art, double artOpacity, bool lighterScrim = false,
        double cornerRadius = 16, Image? poster = null)
    {
        var root = new Grid
        {
            Background = CardDarkBg,
            CornerRadius = new CornerRadius(cornerRadius)
        };
        if (art is not null)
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
            root.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0, Color = Color.FromArgb(0xFF, 0x1A, 0x26, 0x3E) },
                        new GradientStop { Offset = 1, Color = Color.FromArgb(0xFF, 0x0C, 0x12, 0x20) }
                    }
                }
            });
        }

        if (poster is not null) root.Children.Add(poster);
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
        return root;
    }

    private static Border CreateCardCornerPill(string glyph, string text, Brush iconBrush) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(9, 4, 10, 4),
        Background = new SolidColorBrush(Color.FromArgb(0x9A, 0x0A, 0x10, 0x1D)),
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 11.5, Foreground = iconBrush, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = PureWhiteBrush, VerticalAlignment = VerticalAlignment.Center }
            }
        }
    };

    private async Task LoadOverviewAsyncData(
        GameLibraryEntry game,
        Button trophyButton,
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
                        StatsInstallSizeValue.Text = $"占用 {GameLibraryPlatformDataService.FormatFileSize(bytes.Value)}";
                });
            }
            catch { }
        }, token);

        // 2. 第一排右列：平台奖杯与成就图标墙
        var trophiesTask = Task.CompletedTask;
        if (game.IsPlatformGame)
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
                            StatsAchievementValue.Text = "暂无成就";
                            return;
                        }
                        StatsAchievementValue.Text = $"{summary.UnlockedCount}/{summary.TotalCount} ({summary.ProgressPercent:0}%)";
                        trophyButton.Content = BuildTrophyCardLoaded(summary);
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
                        NewsSectionSubText.Text = "暂无最新官方动态";
                        var emptyBtn = CreateHorizontalShelfCard(
                            336, 188,
                            BuildInfoPlaceholderVisual("\uE8A1", "游戏新闻", "暂未获取到匹配的游戏更新与资讯"),
                            FocusZone.DetailRow2News,
                            () => ShowToast("暂未找到该游戏的最新资讯"));
                        NewsRowPanel.Children.Add(emptyBtn);
                        _row2NewsCards.Add(new DetailShelfEntry(emptyBtn, () => ShowToast("暂未找到该游戏的最新资讯")));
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
                            var newsBtn = CreateHorizontalShelfCard(336, 188, BuildNewsPosterCard(news, poster), FocusZone.DetailRow2News, open);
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
                                336, 192,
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
                        var shotBtn = CreateHorizontalShelfCard(336, 192, BuildScreenshotPhotoCard(shot), FocusZone.DetailRow3Media, () => OpenLocalMediaFile(path));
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
            ScrollDetailSectionVertically(Row2NewsSection);
            ScrollHorizontalCardIntoView(NewsRowScroll, NewsRowPanel, _row2NewsCards, _row2FocusIndex);
        }
        else if (_focusZone == FocusZone.DetailRow3Media)
        {
            ScrollDetailSectionVertically(Row3MediaSection);
            ScrollHorizontalCardIntoView(MediaRowScroll, MediaRowPanel, _row3MediaCards, _row3FocusIndex);
        }
    }

    private void ScrollDetailSectionVertically(double offset)
    {
        try { DetailRowsScroll.ChangeView(null, Math.Max(0, offset), null, disableAnimation: false); }
        catch { }
    }

    private void ScrollDetailSectionVertically(UIElement section)
    {
        try
        {
            var pt = section.TransformToVisual(DetailShelfStage).TransformPoint(new Windows.Foundation.Point(0, 0));
            DetailRowsScroll.ChangeView(null, Math.Max(0, pt.Y - 12), null, disableAnimation: false);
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
        var stack = new StackPanel { Spacing = 8 };
        if (summary is null || summary.TotalCount == 0)
        {
            var pt = GameLibraryPlatformDataService.GetPlaytime(game);
            stack.Children.Add(new TextBlock
            {
                Text = game.IsPlatformGame
                    ? (summary?.StatusMessage ?? "暂未检测到该游戏的本地成就记录。")
                    : $"累计游玩时长：{(pt.TotalSeconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(pt.TotalSeconds) : "尚未游玩")}",
                FontSize = 13.5,
                Foreground = LauncherPageTheme.Ink,
                TextWrapping = TextWrapping.Wrap
            });
            _ = LibraryDialogHost.ShowHostedInfoDialogAsync(game.DisplayName, game.IsPlatformGame ? "奖杯与成就" : "游玩记录", "\uE734", stack, HostWindow ?? App.Main);
            return;
        }

        foreach (var item in summary.Items.OrderByDescending(x => x.Unlocked).ThenByDescending(x => x.UnlockedAt ?? DateTimeOffset.MinValue).Take(24))
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 6, 8, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var iconBox = new Grid
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Background = LauncherPageTheme.Card
            };
            if (item.IconUri is not null)
                iconBox.Children.Add(new Image { Source = new BitmapImage(item.IconUri), Stretch = Stretch.UniformToFill, Opacity = item.Unlocked ? 1 : 0.4 });
            else
                iconBox.Children.Add(new FontIcon { Glyph = item.Unlocked ? "\uE735" : "\uE72E", FontSize = 15, Foreground = item.Unlocked ? GoldBrush : LauncherPageTheme.MutedInk });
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

            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = LauncherPageTheme.Surface,
                Child = row
            });
        }

        _ = LibraryDialogHost.ShowHostedInfoDialogAsync(
            game.DisplayName,
            $"已解锁 {summary.UnlockedCount} / {summary.TotalCount} 项成就（{summary.ProgressPercent:0.#}%）",
            "\uE734",
            stack,
            HostWindow ?? App.Main);
    }

    private void ShowGameAboutDialog(GameLibraryEntry game, ImageSource? coverBmp)
    {
        var stack = new StackPanel { Spacing = 12 };
        var topRow = new Grid { ColumnSpacing = 12 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (coverBmp is not null)
        {
            topRow.Children.Add(new Border
            {
                Width = 84,
                Height = 84,
                CornerRadius = new CornerRadius(14),
                Child = new Image { Source = coverBmp, Stretch = Stretch.UniformToFill }
            });
        }

        var metaStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) pills.Children.Add(CreateTagPill(game.Metadata.Genre));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) pills.Children.Add(CreateTagPill(game.Metadata.Year));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.ControllerSupport)) pills.Children.Add(CreateTagPill(game.Metadata.ControllerSupport));
        if (pills.Children.Count > 0) metaStack.Children.Add(pills);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Developer))
        {
            metaStack.Children.Add(new TextBlock
            {
                Text = $"开发商：{game.Metadata.Developer}",
                FontSize = 12,
                Foreground = LauncherPageTheme.MutedInk
            });
        }
        Grid.SetColumn(metaStack, 1);
        topRow.Children.Add(metaStack);
        stack.Children.Add(topRow);

        stack.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(game.Description) ? game.Description.Trim() : "暂无游戏简介，点击齿轮设置可在线匹配资料。",
            FontSize = 13.5,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        });

        _ = LibraryDialogHost.ShowHostedInfoDialogAsync(game.DisplayName, "游戏详情", "\uE946", stack, HostWindow ?? App.Main);
    }

    private static Border CreateTagPill(string text) => new()
    {
        CornerRadius = new CornerRadius(7),
        Padding = new Thickness(8, 2.5, 8, 2.5),
        Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = PureWhiteBrush }
    };
}
