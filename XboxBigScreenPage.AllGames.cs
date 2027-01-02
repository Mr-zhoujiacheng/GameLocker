using GameLocker.Models;
using GameLocker.Controls;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

public sealed partial class XboxBigScreenPage
{
    private enum AllGamesSortMode { RecentlyPlayed, Name, Playtime }

    private sealed class AllGamesCardSlot
    {
        public required GameLibraryEntry Game { get; init; }
        public required Button Button { get; init; }
        public required Border HaloBorder { get; init; }
        public required Border FocusRing { get; init; }
        public required Border RunningBadge { get; init; }
        public required Border TitleOverlay { get; init; }
        public bool IsPointerOver { get; set; }
    }

    private const double AllGamesTargetCardWidth = 190.0;
    private const double AllGamesCardGapX = 4.0;
    private const double AllGamesCardGapY = 4.0;
    private const double AllGamesGridDesktopEdgeMargin = 48.0;
    private const double AllGamesGridCompactEdgeMargin = 28.0;

    private bool _allGamesOpen;
    private bool _allGamesFilterFavorites;
    private AllGamesSortMode _allGamesSortMode = AllGamesSortMode.RecentlyPlayed;
    private bool _allGamesFocusInHeader;
    private int _allGamesHeaderFocusIndex;
    private int _allGamesFocusIndex;
    private int _allGamesLastFocusedIndex = -1;
    private Guid? _allGamesFocusedGameId;
    private int _allGamesColumns = 6;
    private int _allGamesAppliedColumns = -1;
    private int _allGamesAppliedCardCount = -1;
    private double _allGamesCardSize = AllGamesTargetCardWidth;
    private readonly List<AllGamesCardSlot> _allGamesCards = [];
    private readonly List<Button> _allGamesHeaderButtons = [];
    private readonly List<Button> _allGamesPreviewButtons = [];
    private int _allGamesPreviewActionIndex;
    private Storyboard? _allGamesOverlayStoryboard;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _allGamesBackdropTimer;
    private string? _allGamesBackdropSignature;

    private GameLibraryEntry? _libraryDetailGame;
    private bool _launchedFromLibraryDetail;

    private void InitializeAllGamesControls()
    {
        _allGamesHeaderButtons.Clear();
        _allGamesHeaderButtons.AddRange([
            AllGamesBackButton,
            AllGamesTabAllButton,
            AllGamesTabFavButton,
            AllGamesSortButton,
            AllGamesSearchIconButton,
            AllGamesAddIconButton
        ]);

        _allGamesPreviewButtons.Clear();
        _allGamesPreviewButtons.AddRange([
            OpenAllGamesPrimaryButton,
            AllGamesPreviewAddButton
        ]);

        _allGamesBackdropTimer = DispatcherQueue.CreateTimer();
        _allGamesBackdropTimer.Interval = TimeSpan.FromMilliseconds(90);
        _allGamesBackdropTimer.IsRepeating = false;
        _allGamesBackdropTimer.Tick += (_, _) => ApplyAllGamesBackdropNow();
    }

    // ---- 顶部条最右侧：主机风格「全部游戏 / 全部软件」封面磁贴 ----

    private StripTileSlot CreateAllGamesTile(int index, int totalCount)
    {
        var circular = false;
        var inset = 7.0;
        var artRadius = TileArtCornerRadius;
        var lightSwitch = IsSwitchLightSurfaceActive;
        var artHost = new Grid
        {
            Margin = new Thickness(inset),
            CornerRadius = new CornerRadius(artRadius),
            Background = _bigScreenTheme switch
            {
                BigScreenTheme.Xbox => new SolidColorBrush(Color.FromArgb(0xEA, 0x1A, 0x1F, 0x24)),
                BigScreenTheme.Switch => SwitchTileSurfaceBrush,
                _ => (Brush)new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0x1A, 0x26, 0x3E) },
                        new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xFF, 0x10, 0x18, 0x2A) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0x09, 0x0E, 0x1A) }
                    }
                }
            }
        };

        var glowColor = _bigScreenTheme switch
        {
            BigScreenTheme.Xbox => Color.FromArgb(0x3E, 0x2E, 0xD8, 0x52),
            BigScreenTheme.Switch => lightSwitch
                ? Color.FromArgb(0x1E, 0x1C, 0x90, 0xE8)
                : Color.FromArgb(0x28, 0x32, 0xD6, 0xF5),
            _ => Color.FromArgb(0x36, 0x60, 0xC8, 0xFF)
        };
        artHost.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new Point(0.3, 0.2),
                GradientOrigin = new Point(0.3, 0.2),
                RadiusX = 0.85,
                RadiusY = 0.85,
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = glowColor },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, glowColor.R, glowColor.G, glowColor.B) }
                }
            }
        });

        var gridEmblem = new Grid
        {
            Width = IsSwitchTheme ? 48 : 38,
            Height = IsSwitchTheme ? 48 : 38,
            ColumnSpacing = 6,
            RowSpacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        gridEmblem.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gridEmblem.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gridEmblem.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        gridEmblem.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var squareColors = _bigScreenTheme switch
        {
            BigScreenTheme.Xbox => new[]
            {
                Color.FromArgb(0xFF, 0x2E, 0xD8, 0x52),
                Color.FromArgb(0xD8, 0xE8, 0xFA, 0xEE),
                Color.FromArgb(0xD8, 0xE8, 0xFA, 0xEE),
                Color.FromArgb(0xFF, 0x18, 0xB8, 0x4E)
            },
            BigScreenTheme.Switch => lightSwitch
                ? new[]
                {
                    Color.FromArgb(0xFF, 0x1A, 0x90, 0xE8),
                    Color.FromArgb(0xFF, 0x48, 0x54, 0x66),
                    Color.FromArgb(0xFF, 0x48, 0x54, 0x66),
                    Color.FromArgb(0xFF, 0x20, 0xC8, 0xEC)
                }
                : new[]
                {
                    Color.FromArgb(0xFF, 0x32, 0xD6, 0xF5),
                    Color.FromArgb(0xFF, 0xC8, 0xD2, 0xE4),
                    Color.FromArgb(0xFF, 0xC8, 0xD2, 0xE4),
                    Color.FromArgb(0xFF, 0x1C, 0x96, 0xEC)
                },
            _ => new[]
            {
                Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0xC8, 0xD8, 0xEC, 0xFF),
                Color.FromArgb(0xC8, 0xD8, 0xEC, 0xFF),
                Color.FromArgb(0xEE, 0x8C, 0xDA, 0xFF)
            }
        };
        for (var i = 0; i < 4; i++)
        {
            var sq = new Border
            {
                CornerRadius = new CornerRadius(IsXboxTheme ? 2.5 : 4.5),
                Background = new SolidColorBrush(squareColors[i])
            };
            Grid.SetRow(sq, i / 2);
            Grid.SetColumn(sq, i % 2);
            gridEmblem.Children.Add(sq);
        }

        var tileTitle = _bigScreenTheme switch
        {
            BigScreenTheme.Xbox => "我的游戏",
            BigScreenTheme.Switch => "全部软件",
            _ => "全部游戏"
        };

        var countPill = new Border
        {
            CornerRadius = new CornerRadius(IsXboxTheme ? 5 : 10),
            Padding = new Thickness(9, 2, 9, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = IsSwitchTheme
                ? (lightSwitch ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg)
                : IsXboxTheme
                    ? new SolidColorBrush(Color.FromArgb(0x2E, 0x2E, 0xD8, 0x52))
                    : new SolidColorBrush(Color.FromArgb(0x28, 0x60, 0xC8, 0xFF)),
            BorderBrush = IsSwitchTheme
                ? SwitchBorderBrush
                : IsXboxTheme
                    ? new SolidColorBrush(Color.FromArgb(0x52, 0x2E, 0xD8, 0x52))
                    : new SolidColorBrush(Color.FromArgb(0x40, 0x8C, 0xDA, 0xFF)),
            BorderThickness = new Thickness(0.8),
            Child = new TextBlock
            {
                Text = totalCount.ToString(),
                FontSize = IsSwitchTheme ? 13 : 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = IsSwitchTheme
                    ? SwitchPrimaryInkBrush
                    : (IsXboxTheme
                        ? new SolidColorBrush(Color.FromArgb(0xFF, 0xC8, 0xFA, 0xD4))
                        : PureWhiteBrush),
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };

        artHost.Children.Add(new StackPanel
        {
            Spacing = IsSwitchTheme ? 12 : 9,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                gridEmblem,
                countPill
            }
        });

        var innerRim = new Border
        {
            CornerRadius = new CornerRadius(artRadius),
            BorderThickness = new Thickness(0.8),
            IsHitTestVisible = false,
            BorderBrush = IsSwitchTheme
                ? SwitchBorderBrush
                : (Brush)new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x4C, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 0.40, Color = Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF) }
                    }
                }
        };
        artHost.Children.Add(innerRim);

        var slot = WrapPs5TileShell(artHost, innerRim, index, StripTileKind.AllGames, gameId: null, runningBadge: null, circular: circular);
        ToolTipService.SetToolTip(slot.Button, $"{tileTitle}（共 {totalCount} 款）");
        slot.Button.Click += (_, _) =>
        {
            _focusZone = FocusZone.GameRow;
            SelectStripIndex(index, scrollIntoView: true);
            OpenAllGamesOverlay();
        };
        return slot;
    }

    // ---- 选中「全部游戏」封面时的环境背景（PS5 蓝幕封面墙 / Xbox 翡翠暗幕封面墙 / Switch 纯净昼夜画布） ----

    private void ShowAllGamesBackdrop(bool animate)
    {
        StopAmbientVideo();
        _lastBackdropPath = null;
        if (IsSwitchTheme)
        {
            HideAllGamesBackdrop(animate: false);
            BackdropImageA.Opacity = 0;
            BackdropImageB.Opacity = 0;
            return;
        }
        RebuildAllGamesBackdropWallIfNeeded();

        AllGamesBackdropStage.Visibility = Visibility.Visible;
        BackdropImageA.Opacity = 0;
        BackdropImageB.Opacity = 0;
        AllGamesBackdropStage.Opacity = 1.0;
    }

    private void HideAllGamesBackdrop(bool animate)
    {
        if (AllGamesBackdropStage.Visibility == Visibility.Collapsed && AllGamesBackdropStage.Opacity <= 0.001)
            return;

        AllGamesBackdropStage.Opacity = 0;
        if (!animate)
            AllGamesBackdropStage.Visibility = Visibility.Collapsed;
    }

    private void RebuildAllGamesBackdropWallIfNeeded()
    {
        var coverPaths = _filteredGames
            .Select(g => g.SquareCoverPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(15)
            .ToList();

        // 若可用去重封面较少，则按全部游戏列表循环铺满 3×5 陈列墙，保证画面饱满
        var tileSources = new List<string?>();
        if (coverPaths.Count > 0)
        {
            for (var i = 0; i < 15; i++)
                tileSources.Add(coverPaths[i % coverPaths.Count]);
        }
        else
        {
            for (var i = 0; i < 15; i++)
                tileSources.Add(null);
        }

        var sig = string.Join("|", tileSources);
        if (string.Equals(_allGamesBackdropSignature, sig, StringComparison.OrdinalIgnoreCase)
            && AllGamesBackdropWall.Children.Count > 0)
            return;

        _allGamesBackdropSignature = sig;
        AllGamesBackdropWall.Children.Clear();

        var rowOffsets = new[] { 46.0, -34.0, 12.0 };
        const int rows = 3;
        const int cols = 5;
        const double cardSize = 186.0;

        for (var r = 0; r < rows; r++)
        {
            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 16,
                Margin = new Thickness(rowOffsets[r], 0, 0, 0)
            };

            for (var c = 0; c < cols; c++)
            {
                var idx = r * cols + c;
                var path = tileSources[idx];
                var card = new Grid
                {
                    Width = cardSize,
                    Height = cardSize,
                    CornerRadius = new CornerRadius(20),
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 1),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0, Color = Color.FromArgb(0xCC, 0x1A, 0x2A, 0x48) },
                            new GradientStop { Offset = 1, Color = Color.FromArgb(0xCC, 0x0B, 0x13, 0x24) }
                        }
                    }
                };

                if (!string.IsNullOrEmpty(path))
                {
                    SquareGameCover.AddTo(card, path, 320);
                }
                else
                {
                    card.Children.Add(new FontIcon
                    {
                        Glyph = "\uE7FC",
                        FontSize = 36,
                        Foreground = MutedInkBrush,
                        Opacity = 0.28,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                // 轻薄玻璃描边与暗角，增加陈列墙层次感
                card.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(20),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(0, 1),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF) },
                            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF) }
                        }
                    },
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0.55),
                        EndPoint = new Point(0, 1),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x00, 0x04, 0x08, 0x12) },
                            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x48, 0x04, 0x08, 0x12) }
                        }
                    }
                });

                rowPanel.Children.Add(card);
            }

            AllGamesBackdropWall.Children.Add(rowPanel);
        }
    }

    // ---- 选中「全部游戏」封面时的底部预览区 ----

    private void UpdateAllGamesPreviewView()
    {
        var isFav = _topTab == TopTab.Favorites;
        var total = _filteredGames.Count;
        var hiddenCount = Math.Max(0, total - _visibleGames.Count);
        var totalSeconds = _filteredGames.Sum(g => GameLibraryPlatformDataService.GetPlaytime(g).TotalSeconds);
        var favoriteCount = _filteredGames.Count(g => g.Favorite);

        AllGamesPreviewEyebrowIcon.Glyph = isFav ? "\uEB52" : "\uF0E2";
        AllGamesPreviewEyebrowIcon.Foreground = isFav
            ? HeartPinkBrush
            : (IsSwitchTheme ? SwitchTitleAccentBrush : ThemeAllGamesEyebrowIconBrush);

        AllGamesPreviewTitle.Text = _bigScreenTheme switch
        {
            BigScreenTheme.Xbox => isFav ? "我的收藏" : "我的游戏",
            BigScreenTheme.Switch => isFav ? "喜欢的软件" : "全部软件",
            _ => isFav ? "喜欢" : "全部游戏"
        };

        if (OpenAllGamesPrimaryLabel is not null)
            OpenAllGamesPrimaryLabel.Text = "打开";
        ToolTipService.SetToolTip(OpenAllGamesPrimaryButton, _bigScreenTheme switch
        {
            BigScreenTheme.Xbox => "打开我的游戏与应用",
            BigScreenTheme.Switch => "打开全部软件",
            _ => "打开全部游戏"
        });
        ToolTipService.SetToolTip(AllGamesPreviewAddButton, IsSwitchTheme ? "添加 / 扫描软件" : "添加 / 扫描游戏");

        // 统计 1：总数（图标 + 数字）
        AllGamesStat1Icon.Glyph = isFav ? "\uEB52" : "\uE7FC";
        AllGamesStat1Value.Text = total.ToString();
        ToolTipService.SetToolTip(AllGamesStat1Host, isFav ? $"已喜欢 {total} 款" : $"已收录 {total} 款");

        // 统计 2：累计游玩时长（图标 + 精简数值）
        AllGamesStat2Icon.Glyph = "\uE823";
        AllGamesStat2Value.Text = FormatCompactPlaytime(totalSeconds);
        ToolTipService.SetToolTip(AllGamesStat2Host, totalSeconds >= 60
            ? $"累计游玩 {GameLibraryPlatformDataService.FormatPlaytime(totalSeconds)}"
            : "累计游玩时长");

        // 统计 3：喜欢数 / 平台数 / 溢出数（图标 + 数字）
        if (isFav)
        {
            var platformCount = _filteredGames
                .Select(g => g.Platform?.Trim())
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            AllGamesStat3Icon.Glyph = "\uE774";
            AllGamesStat3Value.Text = platformCount.ToString();
            ToolTipService.SetToolTip(AllGamesStat3Host, $"涵盖 {platformCount} 个平台");
        }
        else if (hiddenCount > 0)
        {
            AllGamesStat3Icon.Glyph = "\uF0E2";
            AllGamesStat3Value.Text = $"+{hiddenCount}";
            ToolTipService.SetToolTip(AllGamesStat3Host, $"还有 {hiddenCount} 款未在主页顶栏展示");
        }
        else
        {
            AllGamesStat3Icon.Glyph = "\uEB52";
            AllGamesStat3Value.Text = favoriteCount.ToString();
            ToolTipService.SetToolTip(AllGamesStat3Host, $"已喜欢 {favoriteCount} 款");
        }

        AllGamesPreviewThumbsPanel.Children.Clear();
        var overflowGames = _filteredGames.Skip(_visibleGames.Count).ToList();
        if (overflowGames.Count == 0)
        {
            AllGamesPreviewThumbsSection.Visibility = Visibility.Collapsed;
            return;
        }

        AllGamesPreviewThumbsSection.Visibility = Visibility.Visible;

        const int maxThumbs = 8;
        var thumbSize = IsSwitchTheme ? 56.0 : 52.0;
        var thumbRadius = IsXboxTheme ? 6.0 : (IsSwitchTheme ? 12.0 : 11.0);
        Brush thumbBg = IsSwitchTheme
            ? SwitchTileSurfaceBrush
            : IsXboxTheme
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1F, 0x24))
                : new SolidColorBrush(Color.FromArgb(0xFF, 0x12, 0x1A, 0x2C));
        Brush thumbBorder = IsSwitchTheme
            ? SwitchBorderBrush
            : new SolidColorBrush(Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF));

        foreach (var g in overflowGames.Take(maxThumbs))
        {
            var thumb = new Grid
            {
                Width = thumbSize,
                Height = thumbSize,
                CornerRadius = new CornerRadius(thumbRadius),
                Background = thumbBg
            };
            thumb.Children.Add(new FontIcon
            {
                Glyph = "\uE7FC",
                FontSize = 17,
                Foreground = IsSwitchTheme ? SwitchSecondaryInkBrush : MutedInkBrush,
                Opacity = 0.45,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            SquareGameCover.AddTo(thumb, g.SquareCoverPath, 160);
            thumb.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(thumbRadius),
                BorderBrush = thumbBorder,
                BorderThickness = new Thickness(0.8),
                IsHitTestVisible = false
            });

            var gameRef = g;
            var btn = new Button
            {
                Style = (Style)Resources["PsGameTileButtonStyle"],
                Width = thumbSize,
                Height = thumbSize,
                Content = thumb
            };
            ToolTipService.SetToolTip(btn, g.DisplayName);
            btn.Click += (_, _) => OpenAllGamesOverlay(initialFocusGameId: gameRef.Id);
            AllGamesPreviewThumbsPanel.Children.Add(btn);
        }

        if (overflowGames.Count > maxThumbs)
        {
            var moreBadge = new Border
            {
                Width = thumbSize,
                Height = thumbSize,
                CornerRadius = new CornerRadius(thumbRadius),
                Background = IsSwitchTheme
                    ? SwitchCardBgBrush
                    : IsXboxTheme
                        ? new SolidColorBrush(Color.FromArgb(0xE0, 0x1B, 0x24, 0x1F))
                        : new SolidColorBrush(Color.FromArgb(0x52, 0x16, 0x24, 0x3D)),
                BorderBrush = IsSwitchTheme
                    ? SwitchBorderBrush
                    : IsXboxTheme
                        ? new SolidColorBrush(Color.FromArgb(0x52, 0x2E, 0xD8, 0x52))
                        : new SolidColorBrush(Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = $"+{overflowGames.Count - maxThumbs}",
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = IsSwitchTheme ? SwitchPrimaryInkBrush : PureWhiteBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            var moreBtn = new Button
            {
                Style = (Style)Resources["PsGameTileButtonStyle"],
                Width = thumbSize,
                Height = thumbSize,
                Content = moreBadge
            };
            ToolTipService.SetToolTip(moreBtn, $"查看全部 {total} 款");
            moreBtn.Click += (_, _) => OpenAllGamesOverlay();
            AllGamesPreviewThumbsPanel.Children.Add(moreBtn);
        }
    }

    private void UpdateAllGamesPreviewActionVisuals()
    {
        for (var i = 0; i < _allGamesPreviewButtons.Count; i++)
        {
            var btn = _allGamesPreviewButtons[i];
            var focused = _focusZone == FocusZone.AllGamesPreviewActions && i == _allGamesPreviewActionIndex;
            var isPrimary = ReferenceEquals(btn, OpenAllGamesPrimaryButton);
            var idleSecondaryBorder = IsSwitchTheme ? SwitchBorderBrush : ThemeSecondaryIdleBorderBrush;
            btn.BorderBrush = focused
                ? (isPrimary ? (IsXboxTheme ? PureWhiteBrush : (IsSwitchTheme ? ThemeFocusRingBrush : GetThemeAccentBrush())) : ThemeFocusRingBrush)
                : (isPrimary ? ClearBrush : idleSecondaryBorder);
            btn.BorderThickness = new Thickness(focused ? 2.5 : (isPrimary ? 0 : 1));
        }
    }

    // ---- 打开 / 关闭「全部游戏」全屏视图 ----

    private void OpenAllGamesOverlay(Guid? initialFocusGameId = null, bool preserveFilterState = false, bool playSound = true)
    {
        StopAmbientVideo();
        SetDetailExpanded(false, animate: false);

        if (!preserveFilterState)
        {
            _allGamesFilterFavorites = _topTab == TopTab.Favorites;
            var topQuery = SearchBoxHost.Visibility == Visibility.Visible ? SearchBox.Text.Trim() : "";
            if (!string.IsNullOrEmpty(topQuery))
            {
                AllGamesSearchHost.Visibility = Visibility.Visible;
                AllGamesSearchBox.Text = topQuery;
            }
            else
            {
                AllGamesSearchBox.Text = "";
                AllGamesSearchHost.Visibility = Visibility.Collapsed;
            }
        }

        if (initialFocusGameId is { } focusId)
            _allGamesFocusedGameId = focusId;

        _allGamesOpen = true;
        _allGamesFocusInHeader = false;
        _allGamesHeaderFocusIndex = 0;
        SyncCustomHomeStageVisibility();

        AllGamesClockText.Text = DateTime.Now.ToString("HH:mm");
        UpdateAllGamesHeaderTabVisuals();
        UpdateAllGamesSortLabel();
        RebuildAllGamesGrid(preserveSelection: initialFocusGameId.HasValue || preserveFilterState);
        if (HintShoulderLabel is not null) HintShoulderLabel.Text = "分类";

        SyncThemeTopBarVisibility();
        MainStage.Visibility = Visibility.Collapsed;
        AllGamesOverlay.Visibility = Visibility.Visible;
        _allGamesOverlayStoryboard?.Stop();
        AllGamesOverlay.Opacity = 1.0;
        AllGamesOverlayTransform.TranslateY = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(IsSwitchTheme ? 180 : 220));
        var sb = new Storyboard { FillBehavior = FillBehavior.Stop };
        AddAnim(sb, AllGamesOverlay, "Opacity", 1.0, dur, ease, from: 0.0);
        if (!IsSwitchTheme)
            AddAnim(sb, AllGamesOverlayTransform, "TranslateY", 0.0, dur, ease, from: 22.0);
        _allGamesOverlayStoryboard = sb;
        sb.Begin();

        UpdateAllGamesFocusVisuals(scrollIntoView: true, animateCards: false);
        UpdateAllGamesBackdrop(immediate: true);
        if (playSound) PlayUiSound(UiSoundKind.Confirm);
        Focus(FocusState.Programmatic);
    }

    private void CloseAllGamesOverlay(bool playSound = true)
    {
        if (!_allGamesOpen) return;
        _allGamesOpen = false;
        _allGamesBackdropTimer?.Stop();
        _allGamesOverlayStoryboard?.Stop();
        _allGamesOverlayStoryboard = null;
        AllGamesOverlay.Visibility = Visibility.Collapsed;
        SyncCustomHomeStageVisibility();
        AllGamesOverlay.Opacity = 0;
        AllGamesOverlayTransform.TranslateY = 0;
        SyncThemeTopBarVisibility();
        MainStage.Visibility = Visibility.Visible;
        if (HintShoulderLabel is not null) HintShoulderLabel.Text = "切换分类";

        if (playSound) PlayUiSound(UiSoundKind.Back);

        if (_launchedFromLibraryDetail)
        {
            _launchedFromLibraryDetail = false;
            ReloadAllData();
        }
        else
        {
            UpdateSelectionDisplay(scrollIntoView: false, animateTransition: false);
            UpdateFocusVisuals();
        }
        Focus(FocusState.Programmatic);
    }

    // ---- 构建与刷新「全部游戏」网格 ----

    private List<GameLibraryEntry> QueryAllGamesOverlayEntries()
    {
        var query = AllGamesSearchHost.Visibility == Visibility.Visible ? AllGamesSearchBox.Text.Trim() : "";
        IEnumerable<GameLibraryEntry> filtered = _allGames.Where(g =>
            (!_allGamesFilterFavorites || g.Favorite)
            && (string.IsNullOrEmpty(query)
                || g.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || g.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || (g.Metadata?.OriginalName?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)));

        filtered = _allGamesSortMode switch
        {
            AllGamesSortMode.Name => filtered
                .OrderBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            AllGamesSortMode.Playtime => filtered
                .OrderByDescending(g => GameLibraryPlatformDataService.GetPlaytime(g).TotalSeconds)
                .ThenByDescending(g => g.LastLaunched ?? DateTimeOffset.MinValue)
                .ThenBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered
                .OrderByDescending(g => g.LastLaunched ?? DateTimeOffset.MinValue)
                .ThenBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase)
        };

        return filtered.ToList();
    }

    private double ThemeAllGamesCardGap => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 12.0,
        BigScreenTheme.Switch => 16.0,
        _ => AllGamesCardGapX
    };

    private double ThemeAllGamesTargetCardWidth => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 204.0,
        BigScreenTheme.Switch => 186.0,
        _ => AllGamesTargetCardWidth
    };

    private void RebuildAllGamesGrid(bool preserveSelection = true)
    {
        var entries = QueryAllGamesOverlayEntries();
        _allGamesCards.Clear();
        _allGamesLastFocusedIndex = -1;
        _allGamesAppliedColumns = -1;
        _allGamesAppliedCardCount = -1;
        AllGamesGridPanel.Children.Clear();
        AllGamesGridPanel.RowDefinitions.Clear();
        AllGamesGridPanel.ColumnDefinitions.Clear();

        var totalInScope = _allGamesFilterFavorites ? _allGames.Count(g => g.Favorite) : _allGames.Count;
        var hasSearch = AllGamesSearchHost.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(AllGamesSearchBox.Text);
        AllGamesCountText.Text = hasSearch ? $"{entries.Count}/{totalInScope}" : entries.Count.ToString();
        ToolTipService.SetToolTip(AllGamesCountBadge, hasSearch
            ? $"匹配 {entries.Count} / 共 {totalInScope} 款"
            : $"共 {entries.Count} 款");
        AllGamesSearchBox.PlaceholderText = "搜索…";

        if (entries.Count == 0)
        {
            AllGamesEmptyView.Visibility = Visibility.Visible;
            if (AllGamesFocusBanner is not null) AllGamesFocusBanner.Visibility = Visibility.Collapsed;
            AllGamesEmptyIcon.Glyph = hasSearch ? "\uE721" : (_allGamesFilterFavorites ? "\uEB51" : "\uE7FC");
            AllGamesEmptyTitle.Text = hasSearch
                ? "暂无匹配"
                : (_allGamesFilterFavorites ? "暂无收藏" : (IsSwitchTheme ? "暂无软件" : "暂无游戏"));
            _allGamesFocusIndex = 0;
            _allGamesFocusInHeader = true;
            UpdateAllGamesFocusVisuals(scrollIntoView: false);
            return;
        }

        AllGamesEmptyView.Visibility = Visibility.Collapsed;

        for (var i = 0; i < entries.Count; i++)
        {
            var slot = CreateAllGamesCard(entries[i], i);
            _allGamesCards.Add(slot);
            AllGamesGridPanel.Children.Add(slot.Button);
        }

        if (preserveSelection && _allGamesFocusedGameId is { } targetId)
        {
            var found = _allGamesCards.FindIndex(c => c.Game.Id == targetId);
            _allGamesFocusIndex = found >= 0 ? found : Math.Clamp(_allGamesFocusIndex, 0, _allGamesCards.Count - 1);
        }
        else
        {
            _allGamesFocusIndex = 0;
        }

        if (_allGamesCards.Count > 0)
            _allGamesFocusedGameId = _allGamesCards[_allGamesFocusIndex].Game.Id;

        RecalculateAllGamesColumns(forceReflow: true);
        UpdateAllGamesFocusVisuals(scrollIntoView: false, animateCards: false);
    }

    private AllGamesCardSlot CreateAllGamesCard(GameLibraryEntry game, int index)
    {
        var coverBox = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var cardR = IsSwitchTheme ? 14.0 : ThemeAllGamesCardCornerRadius;
        var lightSwitch = IsSwitchLightSurfaceActive;

        // Switch 2 轻柔投影背板
        if (IsSwitchTheme)
        {
            coverBox.Children.Add(new Border
            {
                Margin = new Thickness(5, 8, 5, 1),
                CornerRadius = new CornerRadius(cardR + 1),
                Background = new SolidColorBrush(lightSwitch
                    ? Color.FromArgb(0x1C, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x4E, 0x00, 0x00, 0x00)),
                IsHitTestVisible = false
            });
        }

        var haloBorder = new Border
        {
            CornerRadius = new CornerRadius(cardR + 5),
            BorderBrush = ThemeHaloGlowBrush,
            BorderThickness = new Thickness(IsSwitchTheme ? 2.6 : 2.2),
            Opacity = 0,
            IsHitTestVisible = false
        };

        var focusRing = new Border
        {
            Margin = new Thickness(1.5),
            CornerRadius = new CornerRadius(cardR + 3),
            BorderBrush = ClearBrush,
            BorderThickness = new Thickness(IsSwitchTheme ? 3.5 : (IsXboxTheme ? 3.0 : 1.8)),
            IsHitTestVisible = false
        };

        var artHost = new Grid
        {
            Margin = new Thickness(IsSwitchTheme ? 5 : 4),
            CornerRadius = new CornerRadius(cardR),
            Background = IsSwitchTheme ? SwitchTileSurfaceBrush : ThemeCardSurfaceBrush
        };

        if (IsSwitchTheme)
        {
            artHost.Children.Add(new FontIcon
            {
                Glyph = "\uE7FC",
                FontSize = 30,
                Foreground = SwitchSecondaryInkBrush,
                Opacity = 0.28,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        else
        {
            artHost.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0, Color = IsXboxTheme ? Color.FromArgb(0xFF, 0x1D, 0x24, 0x28) : Color.FromArgb(0xFF, 0x1E, 0x2B, 0x46) },
                        new GradientStop { Offset = 1, Color = IsXboxTheme ? Color.FromArgb(0xFF, 0x10, 0x13, 0x16) : Color.FromArgb(0xFF, 0x0C, 0x11, 0x1D) }
                    }
                }
            });

            artHost.Children.Add(new FontIcon
            {
                Glyph = "\uE7FC",
                FontSize = 30,
                Foreground = MutedInkBrush,
                Opacity = 0.42,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        SquareGameCover.AddTo(artHost, game.SquareCoverPath);

        if (!IsSwitchTheme)
        {
            // 轻柔底边暗角（PS5 / Xbox）
            artHost.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.72),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0, Color = Color.FromArgb(0x00, 0x04, 0x07, 0x0E) },
                        new GradientStop { Offset = 1, Color = Color.FromArgb(IsXboxTheme ? (byte)0x5C : (byte)0x42, 0x04, 0x07, 0x0E) }
                    }
                }
            });
        }

        // 标题叠层（图标优先精简版）：
        // - PS5：仅聚焦时底部渐显游戏名 + 平台图标 + 紧凑时间图标数值
        // - Xbox：常驻简洁底部标题条，聚焦时高亮饱满
        // - Switch：保持纯净正方形软件图标不遮挡封面，标题在上方焦点栏展示
        var (metaGlyph, metaVal) = BuildAllGamesCardCompactMeta(game);
        var platformSvg = TryGetPlatformIconSource(game.Platform);
        var metaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (platformSvg is not null)
        {
            metaRow.Children.Add(new Image
            {
                Source = platformSvg,
                Width = 11.5,
                Height = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.92
            });
        }
        if (!string.IsNullOrEmpty(metaVal))
        {
            var statPart = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!string.IsNullOrEmpty(metaGlyph))
            {
                statPart.Children.Add(new FontIcon
                {
                    Glyph = metaGlyph,
                    FontSize = 9.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xCC, 0xDE, 0xF4)),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            statPart.Children.Add(new TextBlock
            {
                Text = metaVal,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xDC, 0xEA, 0xFA)),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            metaRow.Children.Add(statPart);
        }
        else if (platformSvg is null && !string.IsNullOrWhiteSpace(game.Platform))
        {
            metaRow.Children.Add(new TextBlock
            {
                Text = game.Platform,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xCC, 0xDE, 0xF4)),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var overlayStack = new StackPanel { Spacing = 2.5 };
        overlayStack.Children.Add(new TextBlock
        {
            Text = game.DisplayName,
            FontSize = IsXboxTheme ? 13 : 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = PureWhiteBrush,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = IsXboxTheme ? 1 : 2,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (metaRow.Children.Count > 0)
            overlayStack.Children.Add(metaRow);

        var titleOverlay = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = IsXboxTheme ? new Thickness(10, 22, 10, 9) : new Thickness(11, 26, 11, 10),
            Opacity = IsXboxTheme ? 0.92 : 0.0,
            IsHitTestVisible = false,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) },
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x05, 0x08, 0x0D) },
                    new GradientStop { Offset = 0.40, Color = Color.FromArgb(IsXboxTheme ? (byte)0xCC : (byte)0xBA, 0x07, 0x0A, 0x0E) },
                    new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF4, 0x06, 0x09, 0x0D) }
                }
            },
            Child = overlayStack
        };
        if (!IsSwitchTheme)
            artHost.Children.Add(titleOverlay);

        artHost.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(cardR),
            BorderThickness = new Thickness(0.8),
            IsHitTestVisible = false,
            BorderBrush = IsSwitchTheme
                ? SwitchBorderBrush
                : (Brush)new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF) }
                    }
                }
        });

        // 运行中绿点
        var runningBadge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x07, 0x10, 0x14)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, 0x4C, 0xD9, 0x9A)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 8, 0, 0),
            Visibility = _runningGameIds.Contains(game.Id) ? Visibility.Visible : Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = RunningGreenBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        artHost.Children.Add(runningBadge);

        if (game.Favorite)
        {
            artHost.Children.Add(new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x08, 0x0C, 0x16)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0.8),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 8, 0),
                IsHitTestVisible = false,
                Child = new FontIcon
                {
                    Glyph = "\uEB52",
                    FontSize = 10.5,
                    Foreground = HeartPinkBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        coverBox.Children.Add(haloBorder);
        coverBox.Children.Add(artHost);
        coverBox.Children.Add(focusRing);

        var btn = new Button
        {
            Style = (Style)Resources["PsGameTileButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Height = _allGamesCardSize,
            Content = coverBox
        };
        ToolTipService.SetToolTip(btn, game.DisplayName);

        var slot = new AllGamesCardSlot
        {
            Game = game,
            Button = btn,
            HaloBorder = haloBorder,
            FocusRing = focusRing,
            RunningBadge = runningBadge,
            TitleOverlay = titleOverlay
        };

        btn.PointerEntered += (_, _) =>
        {
            slot.IsPointerOver = true;
            if (_allGamesFocusInHeader || _allGamesFocusIndex != index)
            {
                _allGamesFocusInHeader = false;
                _allGamesFocusIndex = index;
                _allGamesFocusedGameId = game.Id;
                UpdateAllGamesFocusVisuals(scrollIntoView: false);
                UpdateAllGamesBackdrop();
            }
            else
            {
                ApplyAllGamesCardState(slot, focused: true, animate: true);
            }
        };
        btn.PointerExited += (_, _) =>
        {
            slot.IsPointerOver = false;
            ApplyAllGamesCardState(slot, focused: !_allGamesFocusInHeader && index == _allGamesFocusIndex, animate: true);
        };
        btn.Click += (_, _) =>
        {
            _allGamesFocusInHeader = false;
            _allGamesFocusIndex = index;
            _allGamesFocusedGameId = game.Id;
            PlayUiSound(UiSoundKind.Confirm);
            OpenGameFromAllGames(game);
        };

        return slot;
    }

    private (string? IconGlyph, string? Value) BuildAllGamesCardCompactMeta(GameLibraryEntry game)
    {
        var playtime = GameLibraryPlatformDataService.GetPlaytime(game);
        if (_allGamesSortMode == AllGamesSortMode.Playtime)
        {
            return playtime.TotalSeconds >= 60
                ? ("\uE823", FormatCompactPlaytime(playtime.TotalSeconds))
                : (null, null);
        }

        if (game.LastLaunched is { } dt)
            return ("\uE81C", FormatCompactRelativeTime(dt));

        if (playtime.TotalSeconds >= 60)
            return ("\uE823", FormatCompactPlaytime(playtime.TotalSeconds));

        return (null, null);
    }

    private static string FormatCompactPlaytime(double totalSeconds)
    {
        if (totalSeconds >= 36000) return $"{totalSeconds / 3600.0:0}h";
        if (totalSeconds >= 3600) return $"{totalSeconds / 3600.0:0.0}h";
        if (totalSeconds >= 60) return $"{Math.Max(1, (int)Math.Round(totalSeconds / 60.0))}m";
        return "--";
    }

    private static string FormatCompactRelativeTime(DateTimeOffset playedAt)
    {
        var diff = DateTimeOffset.Now - playedAt;
        if (diff.TotalMinutes < 2) return "刚刚";
        if (diff.TotalHours < 1) return $"{Math.Max(1, (int)diff.TotalMinutes)}m";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h";
        if (diff.TotalDays < 2) return "昨天";
        if (diff.TotalDays < 7) return $"{(int)diff.TotalDays}天";
        var local = playedAt.LocalDateTime;
        return local.Year == DateTime.Now.Year ? $"{local.Month}/{local.Day}" : $"{local:yy/M/d}";
    }

    private double GetAllGamesViewportWidth(double? explicitViewportWidth = null)
    {
        if (explicitViewportWidth is { } w && w > 100)
            return w;
        if (AllGamesGridScroll.ActualWidth > 100)
            return AllGamesGridScroll.ActualWidth;
        if (RootGrid.ActualWidth > 100)
            return RootGrid.ActualWidth;
        if (ActualWidth > 100)
            return ActualWidth;
        return 1280.0;
    }

    private void RecalculateAllGamesColumns(bool forceReflow = false, double? explicitViewportWidth = null)
    {
        var viewportW = GetAllGamesViewportWidth(explicitViewportWidth);
        var edgeMargin = viewportW < 960.0 ? AllGamesGridCompactEdgeMargin : AllGamesGridDesktopEdgeMargin;
        var headerMarginX = edgeMargin + 4.0;
        var gap = ThemeAllGamesCardGap;
        var targetW = ThemeAllGamesTargetCardWidth;

        if (Math.Abs(AllGamesGridPanel.Margin.Left - edgeMargin) > 0.5
            || Math.Abs(AllGamesGridPanel.Margin.Right - edgeMargin) > 0.5)
        {
            AllGamesGridPanel.Margin = new Thickness(edgeMargin, 14, edgeMargin, 28);
            AllGamesHeaderBar.Margin = new Thickness(headerMarginX, 18, headerMarginX, 10);
            if (AllGamesTopRule is not null) AllGamesTopRule.Margin = new Thickness(headerMarginX, 0, headerMarginX, 8);
            if (AllGamesFocusBanner is not null) AllGamesFocusBanner.Margin = new Thickness(headerMarginX, 0, headerMarginX, 6);
        }

        var availableW = Math.Max(180.0, viewportW - edgeMargin * 2.0);
        var cols = Math.Max(2, (int)Math.Round((availableW + gap) / (targetW + gap)));
        var cardSize = Math.Max(120.0, Math.Floor((availableW - (cols - 1) * gap) / cols));

        _allGamesColumns = cols;
        _allGamesCardSize = cardSize;

        var count = _allGamesCards.Count;
        if (count == 0)
        {
            _allGamesAppliedColumns = cols;
            _allGamesAppliedCardCount = 0;
            return;
        }

        var needsReflow = forceReflow
            || _allGamesAppliedColumns != cols
            || _allGamesAppliedCardCount != count
            || Math.Abs(AllGamesGridPanel.ColumnSpacing - gap) > 0.5;

        if (needsReflow)
        {
            AllGamesGridPanel.ColumnSpacing = gap;
            AllGamesGridPanel.RowSpacing = gap;

            AllGamesGridPanel.ColumnDefinitions.Clear();
            for (var c = 0; c < cols; c++)
                AllGamesGridPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var rows = (count + cols - 1) / cols;
            AllGamesGridPanel.RowDefinitions.Clear();
            for (var r = 0; r < rows; r++)
                AllGamesGridPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (var i = 0; i < count; i++)
            {
                var btn = _allGamesCards[i].Button;
                Grid.SetRow(btn, i / cols);
                Grid.SetColumn(btn, i % cols);
            }

            _allGamesAppliedColumns = cols;
            _allGamesAppliedCardCount = count;
        }

        var center = new System.Numerics.Vector3((float)(cardSize * 0.5), (float)(cardSize * 0.5), 0f);
        for (var i = 0; i < count; i++)
        {
            var btn = _allGamesCards[i].Button;
            if (Math.Abs(btn.Height - cardSize) > 0.25)
                btn.Height = cardSize;
            if (btn.CenterPoint != center)
                btn.CenterPoint = center;
        }
    }

    private void OnAllGamesGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 100) return;
        RecalculateAllGamesColumns(explicitViewportWidth: e.NewSize.Width);
    }

    private void UpdateAllGamesFocusBanner()
    {
        if (AllGamesFocusBanner is null) return;
        if ((!IsSwitchTheme && !IsXboxTheme) || _allGamesCards.Count == 0)
        {
            AllGamesFocusBanner.Visibility = Visibility.Collapsed;
            return;
        }

        var idx = Math.Clamp(_allGamesFocusIndex, 0, _allGamesCards.Count - 1);
        var game = _allGamesCards[idx].Game;
        AllGamesFocusBanner.Visibility = Visibility.Visible;
        AllGamesFocusTitle.Text = game.DisplayName;

        var platformName = string.IsNullOrWhiteSpace(game.Platform)
            ? (IsSwitchTheme ? "本地" : "PC")
            : game.Platform;
        var platformSvg = TryGetPlatformIconSource(game.Platform);
        if (platformSvg is not null)
        {
            AllGamesFocusPlatformIcon.Source = platformSvg;
            AllGamesFocusPlatformIcon.Visibility = Visibility.Visible;
            AllGamesFocusPlatformText.Visibility = Visibility.Collapsed;
            AllGamesFocusPlatformBadge.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(AllGamesFocusPlatformBadge, platformName);
        }
        else if (!string.IsNullOrWhiteSpace(game.Platform))
        {
            AllGamesFocusPlatformIcon.Visibility = Visibility.Collapsed;
            AllGamesFocusPlatformText.Text = platformName;
            AllGamesFocusPlatformText.Visibility = Visibility.Visible;
            AllGamesFocusPlatformBadge.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(AllGamesFocusPlatformBadge, platformName);
        }
        else
        {
            AllGamesFocusPlatformBadge.Visibility = Visibility.Collapsed;
        }

        var playtime = GameLibraryPlatformDataService.GetPlaytime(game);
        if (playtime.TotalSeconds >= 60)
        {
            AllGamesFocusPlaytimeText.Text = FormatCompactPlaytime(playtime.TotalSeconds);
            AllGamesFocusPlaytimeHost.Visibility = Visibility.Visible;
        }
        else
        {
            AllGamesFocusPlaytimeHost.Visibility = Visibility.Collapsed;
        }

        if (game.LastLaunched is { } dt)
        {
            AllGamesFocusLastText.Text = FormatCompactRelativeTime(dt);
            AllGamesFocusLastHost.Visibility = Visibility.Visible;
        }
        else
        {
            AllGamesFocusLastHost.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateAllGamesFocusVisuals(bool scrollIntoView, bool animateCards = true)
    {
        // Header 按钮焦点
        var focusBrush = ThemeFocusRingBrush;
        var topFocusFill = ThemeTopBarFocusFill;
        var idleBg = ThemeTopBarIdleIconBg;
        var idleBorder = ThemeTopBarIdleIconBorder;
        for (var i = 0; i < _allGamesHeaderButtons.Count; i++)
        {
            var btn = _allGamesHeaderButtons[i];
            var focused = _allGamesFocusInHeader && i == _allGamesHeaderFocusIndex;
            if (IsSwitchTheme && (ReferenceEquals(btn, AllGamesTabAllButton) || ReferenceEquals(btn, AllGamesTabFavButton)))
            {
                var isActiveTab = (ReferenceEquals(btn, AllGamesTabAllButton) && !_allGamesFilterFavorites)
                    || (ReferenceEquals(btn, AllGamesTabFavButton) && _allGamesFilterFavorites);
                btn.BorderBrush = focused ? focusBrush : ClearBrush;
                btn.Background = focused
                    ? topFocusFill
                    : (isActiveTab
                        ? (IsSwitchLightSurfaceActive ? SwitchLightActiveTabBg : SwitchDarkActiveTabBg)
                        : ClearBrush);
            }
            else
            {
                var isIcon = ReferenceEquals(btn, AllGamesBackButton)
                    || ReferenceEquals(btn, AllGamesSortButton)
                    || ReferenceEquals(btn, AllGamesSearchIconButton)
                    || ReferenceEquals(btn, AllGamesAddIconButton);
                btn.BorderBrush = focused ? focusBrush : (isIcon ? idleBorder : ClearBrush);
                btn.Background = focused ? topFocusFill : (isIcon ? idleBg : ClearBrush);
            }
        }

        // 仅差量更新旧焦点与新焦点两张卡片，避免每次移动重跑全部卡片动画
        var nextFocused = _allGamesFocusInHeader ? -1 : _allGamesFocusIndex;
        if (_allGamesLastFocusedIndex < 0 || !animateCards)
        {
            for (var i = 0; i < _allGamesCards.Count; i++)
                ApplyAllGamesCardState(_allGamesCards[i], i == nextFocused, animate: animateCards);
        }
        else if (_allGamesLastFocusedIndex != nextFocused)
        {
            if (_allGamesLastFocusedIndex < _allGamesCards.Count)
                ApplyAllGamesCardState(_allGamesCards[_allGamesLastFocusedIndex], focused: false, animate: true);
            if (nextFocused >= 0 && nextFocused < _allGamesCards.Count)
                ApplyAllGamesCardState(_allGamesCards[nextFocused], focused: true, animate: true);
        }
        _allGamesLastFocusedIndex = nextFocused;

        UpdateAllGamesFocusBanner();

        if (scrollIntoView && !_allGamesFocusInHeader && _allGamesFocusIndex >= 0 && _allGamesFocusIndex < _allGamesCards.Count)
            ScrollAllGamesCardIntoView(_allGamesFocusIndex);

        HintConfirmLabel.Text = _allGamesFocusInHeader ? "确认" : "详情";
    }

    private void ApplyAllGamesCardState(AllGamesCardSlot slot, bool focused, bool animate)
    {
        Canvas.SetZIndex(slot.Button, focused ? 10 : 1);
        slot.FocusRing.BorderBrush = focused
            ? ThemeFocusRingBrush
            : (slot.IsPointerOver ? ThemeSoftFocusRingBrush : ClearBrush);
        slot.HaloBorder.BorderBrush = ThemeHaloGlowBrush;
        slot.HaloBorder.Opacity = focused ? (IsSwitchTheme ? 0.65 : 0.78) : 0;
        if (IsXboxTheme)
            slot.TitleOverlay.Opacity = focused ? 1.0 : 0.88;
        else if (!IsSwitchTheme)
            slot.TitleOverlay.Opacity = focused ? 1.0 : 0.0;
        var scale = focused ? (IsSwitchTheme ? 1.038 : 1.045) : (slot.IsPointerOver ? 1.018 : 1.0);
        var ty = focused ? -3.0 : 0.0;
        var opacity = focused || slot.IsPointerOver ? 1.0 : (IsSwitchTheme ? 0.98 : 0.94);
        AnimateTileTransform(slot.Button, scale, ty, opacity, animate);
    }

    private void ScrollAllGamesCardIntoView(int index)
    {
        if (index < 0 || index >= _allGamesCards.Count) return;
        try
        {
            var btn = _allGamesCards[index].Button;
            var pt = btn.TransformToVisual(AllGamesGridPanel).TransformPoint(new Point(0, 0));
            var viewTop = AllGamesGridScroll.VerticalOffset;
            var viewH = AllGamesGridScroll.ViewportHeight > 60 ? AllGamesGridScroll.ViewportHeight : 540.0;
            var cardH = btn.ActualHeight > 20 ? btn.ActualHeight : _allGamesCardSize;
            var cardTop = pt.Y + AllGamesGridPanel.Margin.Top;
            var cardBottom = cardTop + cardH;

            if (cardTop < viewTop + 16)
                AllGamesGridScroll.ChangeView(null, Math.Max(0, cardTop - 20), null, disableAnimation: false);
            else if (cardBottom > viewTop + viewH - 20)
                AllGamesGridScroll.ChangeView(null, Math.Max(0, cardBottom - viewH + 28), null, disableAnimation: false);
        }
        catch { }
    }

    private void UpdateAllGamesBackdrop(bool immediate = false)
    {
        if (!_pageActive || !_allGamesOpen) return;
        if (IsSwitchTheme)
        {
            BackdropImageA.Opacity = 0;
            BackdropImageB.Opacity = 0;
            return;
        }
        if (immediate)
        {
            _allGamesBackdropTimer?.Stop();
            ApplyAllGamesBackdropNow();
            return;
        }
        _allGamesBackdropTimer?.Stop();
        _allGamesBackdropTimer?.Start();
    }

    private void ApplyAllGamesBackdropNow()
    {
        if (!_pageActive || !_allGamesOpen) return;
        if (IsSwitchTheme) return;
        var focusedGame = _allGamesFocusIndex >= 0 && _allGamesFocusIndex < _allGamesCards.Count
            ? _allGamesCards[_allGamesFocusIndex].Game
            : null;
        UpdateBackdropForGame(focusedGame, scheduleVideo: false, animateTransition: true);
    }

    private void RefreshAllGamesRunningState()
    {
        foreach (var slot in _allGamesCards)
        {
            slot.RunningBadge.Visibility = _runningGameIds.Contains(slot.Game.Id)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    // ---- 从「全部游戏」进入游戏详情中心 & 返回 ----

    private void OpenGameFromAllGames(GameLibraryEntry game)
    {
        _allGamesBackdropTimer?.Stop();
        _allGamesFocusedGameId = game.Id;
        _libraryDetailGame = game;
        _selectedGameId = game.Id;
        _allGamesOpen = false;

        _allGamesOverlayStoryboard?.Stop();
        _allGamesOverlayStoryboard = null;
        AllGamesOverlay.Visibility = Visibility.Collapsed;
        SyncCustomHomeStageVisibility();
        AllGamesOverlay.Opacity = 0;
        SyncThemeTopBarVisibility();
        MainStage.Visibility = Visibility.Visible;
        if (HintShoulderLabel is not null) HintShoulderLabel.Text = "切换分类";

        BackToAllGamesButton.Visibility = UsesCustomHomeStage ? Visibility.Collapsed : Visibility.Visible;
        EmptyLibraryView.Visibility = Visibility.Collapsed;
        AllGamesPreviewView.Visibility = Visibility.Collapsed;
        PeekBottomScrim.Visibility = Visibility.Collapsed;
        SyncThemeDetailViewVisibility();

        UpdateGameDetailHeader(game, forceFullDetailHeader: true);
        UpdateBackdropForGame(game, scheduleVideo: !IsSwitchTheme, animateTransition: true);

        _focusZone = FocusZone.DetailActions;
        _detailActionFocusIndex = 0;
        SetDetailExpanded(true, animate: true);
        if (!UsesCustomHomeStage)
            RenderBottomDetailOverview(game);
        UpdateFocusVisuals();
        PlayGameSwitchTransition(1);
        Focus(FocusState.Programmatic);
    }

    private void ReturnFromLibraryDetailToAllGames()
    {
        var returnGameId = _libraryDetailGame?.Id ?? _allGamesFocusedGameId;
        _libraryDetailGame = null;
        BackToAllGamesButton.Visibility = Visibility.Collapsed;
        StopAmbientVideo();
        SetDetailExpanded(false, animate: false);

        if (_launchedFromLibraryDetail)
        {
            try { _allGames = GameLibraryStore.Load(); }
            catch { }
        }

        OpenAllGamesOverlay(initialFocusGameId: returnGameId, preserveFilterState: true, playSound: false);
    }

    // ---- 「全部游戏」视图内手柄/键盘导航 ----

    private void HandleAllGamesGamepad(GamepadButtons buttons)
    {
        if (buttons.HasFlag(GamepadButtons.LeftShoulder) || buttons.HasFlag(GamepadButtons.RightShoulder))
        {
            _allGamesFilterFavorites = !_allGamesFilterFavorites;
            UpdateAllGamesHeaderTabVisuals();
            RebuildAllGamesGrid(preserveSelection: false);
            UpdateAllGamesBackdrop();
            PlayUiSound(UiSoundKind.Select);
            return;
        }

        if (buttons.HasFlag(GamepadButtons.Menu)) { PlayUiSound(UiSoundKind.Confirm); OnSettingsClicked(this, new RoutedEventArgs()); return; }
        if (buttons.HasFlag(GamepadButtons.X)) { PlayUiSound(UiSoundKind.Confirm); _ = OpenAddGameMenuAsync(); return; }
        if (buttons.HasFlag(GamepadButtons.Y))
        {
            PlayUiSound(AllGamesSearchHost.Visibility == Visibility.Visible ? UiSoundKind.Back : UiSoundKind.Select);
            ToggleAllGamesSearchBar();
            return;
        }

        if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
        {
            if (AllGamesSearchHost.Visibility == Visibility.Visible)
            {
                PlayUiSound(UiSoundKind.Back);
                CloseAllGamesSearchBar();
            }
            else
            {
                CloseAllGamesOverlay();
            }
            return;
        }

        if (_allGamesFocusInHeader)
        {
            if (buttons.HasFlag(GamepadButtons.DPadLeft))
            {
                _allGamesHeaderFocusIndex = (_allGamesHeaderFocusIndex - 1 + _allGamesHeaderButtons.Count) % _allGamesHeaderButtons.Count;
                UpdateAllGamesFocusVisuals(scrollIntoView: false);
                PlayUiSound(UiSoundKind.Move);
            }
            else if (buttons.HasFlag(GamepadButtons.DPadRight))
            {
                _allGamesHeaderFocusIndex = (_allGamesHeaderFocusIndex + 1) % _allGamesHeaderButtons.Count;
                UpdateAllGamesFocusVisuals(scrollIntoView: false);
                PlayUiSound(UiSoundKind.Move);
            }
            else if (buttons.HasFlag(GamepadButtons.DPadDown) && _allGamesCards.Count > 0)
            {
                _allGamesFocusInHeader = false;
                _allGamesFocusIndex = Math.Clamp(_allGamesFocusIndex, 0, _allGamesCards.Count - 1);
                UpdateAllGamesFocusVisuals(scrollIntoView: true);
                PlayUiSound(UiSoundKind.Move);
            }
            else if (buttons.HasFlag(GamepadButtons.A))
            {
                PlayUiSound(UiSoundKind.Confirm);
                ActivateAllGamesHeaderButton(_allGamesHeaderButtons[_allGamesHeaderFocusIndex]);
            }
            return;
        }

        if (_allGamesCards.Count == 0)
        {
            _allGamesFocusInHeader = true;
            UpdateAllGamesFocusVisuals(scrollIntoView: false);
            return;
        }

        RecalculateAllGamesColumns();
        var prevIndex = _allGamesFocusIndex;

        if (buttons.HasFlag(GamepadButtons.DPadLeft))
        {
            if (_allGamesFocusIndex > 0)
                _allGamesFocusIndex--;
        }
        else if (buttons.HasFlag(GamepadButtons.DPadRight))
        {
            if (_allGamesFocusIndex < _allGamesCards.Count - 1)
                _allGamesFocusIndex++;
        }
        else if (buttons.HasFlag(GamepadButtons.DPadDown))
        {
            var next = _allGamesFocusIndex + _allGamesColumns;
            if (next < _allGamesCards.Count)
            {
                _allGamesFocusIndex = next;
            }
            else
            {
                var currentRow = _allGamesFocusIndex / _allGamesColumns;
                var lastRow = (_allGamesCards.Count - 1) / _allGamesColumns;
                if (currentRow < lastRow)
                    _allGamesFocusIndex = _allGamesCards.Count - 1;
            }
        }
        else if (buttons.HasFlag(GamepadButtons.DPadUp))
        {
            if (_allGamesFocusIndex >= _allGamesColumns)
            {
                _allGamesFocusIndex -= _allGamesColumns;
            }
            else
            {
                _allGamesFocusInHeader = true;
                UpdateAllGamesFocusVisuals(scrollIntoView: false);
                PlayUiSound(UiSoundKind.Move);
                return;
            }
        }
        else if (buttons.HasFlag(GamepadButtons.A))
        {
            if (_allGamesFocusIndex >= 0 && _allGamesFocusIndex < _allGamesCards.Count)
            {
                PlayUiSound(UiSoundKind.Confirm);
                OpenGameFromAllGames(_allGamesCards[_allGamesFocusIndex].Game);
            }
            return;
        }

        if (_allGamesFocusIndex != prevIndex)
        {
            _allGamesFocusedGameId = _allGamesCards[_allGamesFocusIndex].Game.Id;
            UpdateAllGamesFocusVisuals(scrollIntoView: true);
            UpdateAllGamesBackdrop();
            PlayUiSound(UiSoundKind.Move);
        }
    }

    private void ActivateAllGamesHeaderButton(Button btn)
    {
        if (ReferenceEquals(btn, AllGamesBackButton)) CloseAllGamesOverlay();
        else if (ReferenceEquals(btn, AllGamesTabAllButton)) OnAllGamesFilterTabClicked(btn, new RoutedEventArgs());
        else if (ReferenceEquals(btn, AllGamesTabFavButton)) OnAllGamesFilterTabClicked(btn, new RoutedEventArgs());
        else if (ReferenceEquals(btn, AllGamesSortButton)) OnAllGamesSortClicked(btn, new RoutedEventArgs());
        else if (ReferenceEquals(btn, AllGamesSearchIconButton)) ToggleAllGamesSearchBar();
        else if (ReferenceEquals(btn, AllGamesAddIconButton)) _ = OpenAddGameMenuAsync();
    }

    // ---- 「全部游戏」顶栏与按钮事件 ----

    private void UpdateAllGamesHeaderTabVisuals()
    {
        var isAll = !_allGamesFilterFavorites;
        AllGamesTabFavIcon.Glyph = isAll ? "\uEB51" : "\uEB52";

        if (IsSwitchTheme)
        {
            AllGamesTabAllIndicator.Opacity = 0;
            AllGamesTabFavIndicator.Opacity = 0;
            if (IsSwitchLightSurfaceActive)
            {
                AllGamesTabAllIcon.Foreground = isAll ? SwitchLightTitleBrush : SwitchLightMutedInkBrush;
                AllGamesTabFavIcon.Foreground = !isAll ? SwitchFavIndicatorBrush : SwitchLightMutedInkBrush;
            }
            else
            {
                AllGamesTabAllIcon.Foreground = isAll ? SwitchTabGamesActiveInk : SwitchDarkMutedInkBrush;
                AllGamesTabFavIcon.Foreground = !isAll ? SwitchTabFavActiveInk : SwitchDarkMutedInkBrush;
            }
            AllGamesTabAllButton.Background = isAll
                ? (IsSwitchLightSurfaceActive ? SwitchLightActiveTabBg : SwitchDarkActiveTabBg)
                : ClearBrush;
            AllGamesTabFavButton.Background = !isAll
                ? (IsSwitchLightSurfaceActive ? SwitchLightActiveTabBg : SwitchDarkActiveTabBg)
                : ClearBrush;
            return;
        }

        var inactiveIconBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xE6, 0xF0, 0xFF));
        AllGamesTabAllIcon.Foreground = isAll ? PureWhiteBrush : inactiveIconBrush;
        AllGamesTabFavIcon.Foreground = !isAll ? HeartPinkBrush : inactiveIconBrush;
        AllGamesTabAllIndicator.Opacity = isAll ? 1.0 : 0.0;
        AllGamesTabFavIndicator.Opacity = !isAll ? 1.0 : 0.0;
        AllGamesTabAllButton.Background = ClearBrush;
        AllGamesTabFavButton.Background = ClearBrush;
    }

    private void UpdateAllGamesSortLabel()
    {
        var (glyph, label) = _allGamesSortMode switch
        {
            AllGamesSortMode.Name => ("\uE8CB", "名称排序"),
            AllGamesSortMode.Playtime => ("\uE916", "游玩时长"),
            _ => ("\uE81C", "最近游玩")
        };
        AllGamesSortIcon.Glyph = glyph;
        ToolTipService.SetToolTip(AllGamesSortButton, $"排序：{label}（点击切换）");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AllGamesSortButton, $"排序：{label}");
    }

    private void OnOpenAllGamesClicked(object sender, RoutedEventArgs e) => OpenAllGamesOverlay();

    private void OnCloseAllGamesClicked(object sender, RoutedEventArgs e) => CloseAllGamesOverlay();

    private void OnBackToAllGamesClicked(object sender, RoutedEventArgs e)
    {
        PlayUiSound(UiSoundKind.Back);
        ReturnFromLibraryDetailToAllGames();
    }

    private void OnAllGamesFilterTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        _allGamesFilterFavorites = tag == "Favorites";
        UpdateAllGamesHeaderTabVisuals();
        RebuildAllGamesGrid(preserveSelection: false);
        UpdateAllGamesBackdrop();
        PlayUiSound(UiSoundKind.Select);
    }

    private void OnAllGamesSortClicked(object sender, RoutedEventArgs e)
    {
        _allGamesSortMode = _allGamesSortMode switch
        {
            AllGamesSortMode.RecentlyPlayed => AllGamesSortMode.Name,
            AllGamesSortMode.Name => AllGamesSortMode.Playtime,
            _ => AllGamesSortMode.RecentlyPlayed
        };
        UpdateAllGamesSortLabel();
        RebuildAllGamesGrid(preserveSelection: true);
        UpdateAllGamesBackdrop();
        PlayUiSound(UiSoundKind.Select);
        var sortName = _allGamesSortMode switch
        {
            AllGamesSortMode.Name => "名称排序",
            AllGamesSortMode.Playtime => "游玩时长",
            _ => "最近游玩"
        };
        ShowToast($"排序：{sortName}");
    }

    private void OnAllGamesSearchIconClicked(object sender, RoutedEventArgs e) => ToggleAllGamesSearchBar();

    private void ToggleAllGamesSearchBar()
    {
        if (AllGamesSearchHost.Visibility == Visibility.Visible)
        {
            CloseAllGamesSearchBar();
        }
        else
        {
            AllGamesSearchHost.Visibility = Visibility.Visible;
            AllGamesSearchBox.Focus(FocusState.Programmatic);
        }
    }

    private void CloseAllGamesSearchBar()
    {
        AllGamesSearchBox.Text = "";
        AllGamesSearchHost.Visibility = Visibility.Collapsed;
        RebuildAllGamesGrid(preserveSelection: true);
        UpdateAllGamesBackdrop();
        Focus(FocusState.Programmatic);
    }

    private void OnAllGamesClearSearchClicked(object sender, RoutedEventArgs e) => CloseAllGamesSearchBar();

    private void OnAllGamesSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_allGamesOpen) return;
        RebuildAllGamesGrid(preserveSelection: false);
        UpdateAllGamesBackdrop();
    }
}
