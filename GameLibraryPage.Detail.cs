using System.Numerics;
using System.Runtime.CompilerServices;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private const double NavigationCardScale = 0.60;
    private const double SelectedLabelHeight = 52;
    private sealed record RestBorder(Brush? BorderBrush, Thickness BorderThickness);
    private static readonly ConditionalWeakTable<Control, RestBorder> RestControlBorders = new();
    private static readonly Windows.UI.ViewManagement.UISettings UiSettings = new();

    private DetailSection[] _detailSections = [];
    private readonly Dictionary<string, DetailSection> _detailSectionPool = new(StringComparer.OrdinalIgnoreCase);
    private Models.GameLibraryEntry? _builtGame;
    private bool _pendingRevealDetailGlow;
    private int _detailSection;
    private int _detailBuildSeq;
    private int _viewTransitionSeq;
    private int _detailTransitionSeq;
    private int _detailNavHighlightSeq;
    private (Models.TileTheme Theme, bool Light, LauncherAppearance.HintPalette Palette, bool ToastActive, bool ToastWarning)? _lastDetailBottomBarThemeKey;
    private SolidColorBrush? _navInkBrush;
    private SolidColorBrush? _navInnerBorderBrush;
    private bool _detailViewTransitionActive;
    private bool _detailCardTransitionActive;
    private bool IsDetailTransitionActive => _detailViewTransitionActive || _detailCardTransitionActive;
    private Storyboard? _detailNavigationMotion;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _detailNavRetractTimer;
    private SelectionGlow? _detailGlow;
    private Control? _detailCursor;
    private Slider? _activeGlowSlider;
    private bool _detailCursorOnNavBar;
    private bool _detailNavExpanded;
    private bool _detailNavHovered;
    private long _detailNavProtectUntilMs;
    private long _lastComboClosedTickMs;
    private long _detailNavSwipedAt = long.MinValue;

    private sealed class DetailSection(
        string id,
        string title,
        Windows.UI.Color accent,
        ScrollViewer view,
        Button navigationCard,
        Grid cardFace,
        Border topRibbon,
        Border topGlow,
        Border innerFrame,
        Border sheen,
        FontIcon watermark,
        StackPanel cardTitle,
        Border iconBadge,
        FontIcon titleIcon,
        Border accentPip,
        TextBlock titleLabel,
        CompositeTransform motion)
    {
        public string Id { get; } = id;
        public string Title { get; } = title;
        public Windows.UI.Color Accent { get; } = accent;
        public ScrollViewer View { get; } = view;
        public Button NavigationCard { get; } = navigationCard;
        public Grid CardFace { get; } = cardFace;
        public Border TopRibbon { get; } = topRibbon;
        public Border TopGlow { get; } = topGlow;
        public Border InnerFrame { get; } = innerFrame;
        public Border Sheen { get; } = sheen;
        public FontIcon Watermark { get; } = watermark;
        public StackPanel CardTitle { get; } = cardTitle;
        public Border IconBadge { get; } = iconBadge;
        public FontIcon TitleIcon { get; } = titleIcon;
        public Border AccentPip { get; } = accentPip;
        public TextBlock TitleLabel { get; } = titleLabel;
        public CompositeTransform Motion { get; } = motion;
        public bool IsHovered { get; set; }
        public bool IsBuilt { get; set; }
        public Control? PrimaryFocusTarget { get; set; }
        public List<List<(Control Control, double X, double Y)>>? CachedNavRows { get; set; }
        public double CachedNavWidth { get; set; }
        public double CachedNavHeight { get; set; }
        public long CachedNavAtMs { get; set; }
        public (Models.TileTheme Theme, uint TopRgb, uint BottomRgb, bool Selected, bool Hovered, bool CursorOnNav)? NavBrushState { get; set; }
    }

    private string CurrentDetailCardId =>
        _detailSection >= 0 && _detailSection < _detailSections.Length
            ? _detailSections[_detailSection].Id
            : "";

    private int FindDetailSectionIndex(string cardId) =>
        Array.FindIndex(_detailSections, s => string.Equals(s.Id, cardId, StringComparison.OrdinalIgnoreCase));

    private void InitializeDetailSections()
    {
        FocusRing.Attach(DetailPages);
        _detailGlow = SelectionGlow.Attach(GameView, SelectionGlow.GlowProfile.Full, themeBrush: LauncherPageTheme.Accent, adjustTargetBorder: false);
        _detailGlow?.SetPageStyle(SettingsService.Current.EffectiveTileTheme);
        PreviousDetailCard.IsTabStop = false;
        NextDetailCard.IsTabStop = false;
        SyncDetailSections();
        DetailNavigation.SizeChanged += (_, _) => LayoutDetailNavigation();
        DetailCenterDock.ManipulationCompleted += (_, e) =>
        {
            var distance = e.Cumulative.Translation.X;
            if (Math.Abs(distance) < 34) return;
            _detailNavSwipedAt = Environment.TickCount64;
            SwitchCard(distance < 0 ? 1 : -1);
        };
        DetailCenterDock.PointerWheelChanged += (_, e) =>
        {
            var pointer = e.GetCurrentPoint(DetailCenterDock).Properties;
            if (!pointer.IsHorizontalMouseWheel || pointer.MouseWheelDelta == 0) return;
            SwitchCard(Math.Sign(pointer.MouseWheelDelta));
            e.Handled = true;
        };
        DetailPages.SizeChanged += (_, e) =>
            DetailPages.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        DetailCenterDock.SizeChanged += (_, e) =>
            DetailCenterDock.Clip = new RectangleGeometry { Rect = new Rect(-6, -16, e.NewSize.Width + 12, e.NewSize.Height + 16) };

        ElementCompositionPreview.SetIsTranslationEnabled(LibraryView, true);
        ElementCompositionPreview.SetIsTranslationEnabled(GameView, true);
        ElementCompositionPreview.SetIsTranslationEnabled(DetailNavigation, true);
        ElementCompositionPreview.SetIsTranslationEnabled(DetailActionHintBar, true);

        _detailNavRetractTimer = DispatcherQueue.CreateTimer();
        _detailNavRetractTimer.Interval = TimeSpan.FromMilliseconds(2600);
        _detailNavRetractTimer.IsRepeating = false;
        _detailNavRetractTimer.Tick += (_, _) =>
        {
            if (_detailNavExpanded && !_detailCursorOnNavBar && !_detailNavHovered)
                SetDetailNavExpanded(false, animate: true);
        };
        ApplyDetailBottomBarTheme();
        SetDetailNavExpanded(false, animate: false);
    }

    /// <summary>按当前卡包配置同步详情页导航卡片；按卡片 ID 池化复用 ScrollViewer 与扇形导航视觉树，避免切换联网/运行状态时反复销毁重建。</summary>
    private bool SyncDetailSections()
    {
        // 在全屏模式游戏库中呼出卡包时隐藏「详情」卡片（全屏游戏库本身即详情页）；
        // 联网/反作弊游戏自动隐藏「存档」与「修改器」卡片（用不上）；
        // 游戏运行中自动隐藏「MOD」卡片（避免运行期文件锁定或修改无法热生效）。
        var activeCards = GameLibraryCardCatalog.ResolveActiveCards(
            SettingsService.Current.GameLibraryCardPack,
            hideOverview: _hideOverviewCard,
            hideOnlineIncompatible: _hideOnlineCards,
            hideMod: _heroGameRunning);
        var unchanged = _detailSections.Length == activeCards.Count;
        if (unchanged)
        {
            for (var i = 0; i < activeCards.Count; i++)
            {
                if (!string.Equals(_detailSections[i].Id, activeCards[i].Id, StringComparison.OrdinalIgnoreCase))
                {
                    unchanged = false;
                    break;
                }
            }
        }
        if (unchanged) return false;

        var prevCardId = CurrentDetailCardId;
        _detailNavigationMotion?.Stop();
        _detailNavigationMotion = null;
        DetailPages.Children.Clear();
        DetailNavigation.Children.Clear();

        var list = new DetailSection[activeCards.Count];
        for (var i = 0; i < activeCards.Count; i++)
        {
            var card = activeCards[i];
            if (!_detailSectionPool.TryGetValue(card.Id, out var section))
            {
                section = CreateDetailSection(card);
                _detailSectionPool[card.Id] = section;
            }
            section.IsHovered = false;
            section.View.Visibility = Visibility.Collapsed;
            section.View.IsHitTestVisible = false;
            DetailPages.Children.Add(section.View);
            DetailNavigation.Children.Add(section.NavigationCard);
            list[i] = section;
        }
        _detailSections = list;
        var keptIdx = !string.IsNullOrEmpty(prevCardId) ? FindDetailSectionIndex(prevCardId) : -1;
        _detailSection = keptIdx >= 0 ? keptIdx : 0;

        var canCycle = _detailSections.Length > 1;
        PreviousDetailCard.IsEnabled = canCycle;
        NextDetailCard.IsEnabled = canCycle;
        PreviousDetailCard.Opacity = canCycle ? 1.0 : 0.35;
        NextDetailCard.Opacity = canCycle ? 1.0 : 0.35;
        return true;
    }

    private DetailSection CreateDetailSection(GameLibraryCardDefinition card)
    {
        var title = card.Title;
        var glyph = card.Glyph;
        var accent = card.Accent;
        var view = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BringIntoViewOnFocusChange = false,
            Visibility = Visibility.Collapsed
        };
        view.ViewChanged += (_, e) =>
        {
            if (!e.IsIntermediate
                && !IsDetailTransitionActive
                && Environment.TickCount64 >= _detailNavProtectUntilMs
                && view.VerticalOffset > 8
                && _detailNavExpanded && !_detailCursorOnNavBar)
                SetDetailNavExpanded(false, animate: true);
        };
        view.PointerPressed += (_, _) =>
        {
            if (_detailNavExpanded)
                SetDetailNavExpanded(false, animate: true);
        };
        AutomationProperties.SetName(view, title);
        ElementCompositionPreview.SetIsTranslationEnabled(view, true);

        var whiteInk = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFC));
        var accentBrush = new SolidColorBrush(accent);

        var cardFace = new Grid { IsHitTestVisible = false };

        // 1) 顶部主题色柔和氛围光晕
        var topGlow = new Border
        {
            Height = 28,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x42, accent.R, accent.G, accent.B), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, accent.R, accent.G, accent.B), Offset = 1 }
                }
            }
        };
        cardFace.Children.Add(topGlow);

        // 2) 斜向实体覆膜光泽
        var sheen = new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0.85, 0.55),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Offset = 0.52 }
                }
            }
        };
        cardFace.Children.Add(sheen);

        // 3) 右下角淡雅大号水印（呼应卡包收藏卡质感）
        var watermark = new FontIcon
        {
            Glyph = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 34,
            Foreground = whiteInk,
            Opacity = 0.08,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -4, -6),
            IsHitTestVisible = false
        };
        cardFace.Children.Add(watermark);

        // 4) 细腻内描边，提升立体卡面层次
        var innerFrame = new Border
        {
            Margin = new Thickness(2.5),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false
        };
        cardFace.Children.Add(innerFrame);

        // 5) 顶部专属彩光灯带（叠放扇形时一眼区分每张卡）
        var topRibbon = new Border
        {
            Height = 2.5,
            Margin = new Thickness(7, 0, 7, 0),
            CornerRadius = new CornerRadius(1.25),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x24, accent.R, accent.G, accent.B), Offset = 0 },
                    new GradientStop { Color = accent, Offset = 0.5 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x24, accent.R, accent.G, accent.B), Offset = 1 }
                }
            }
        };
        cardFace.Children.Add(topRibbon);

        // 6) 卡头标题行：专属色标图标胶囊（选中/宽卡）或极简色条（窄露边）+ 清晰标题
        var titleIcon = new FontIcon
        {
            Glyph = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 9.5,
            Foreground = accentBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconBadge = new Border
        {
            Width = 17,
            Height = 17,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x34, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x88, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = titleIcon
        };
        var accentPip = new Border
        {
            Width = 3,
            Height = 10,
            CornerRadius = new CornerRadius(1.5),
            Background = accentBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = whiteInk,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(7, 8, 7, 0)
        };
        titleRow.Children.Add(iconBadge);
        titleRow.Children.Add(accentPip);
        titleRow.Children.Add(titleText);
        cardFace.Children.Add(titleRow);

        var motion = new CompositeTransform();
        var navigationCard = new Button
        {
            Content = cardFace,
            Height = FanCardStyle.Height * NavigationCardScale,
            MinWidth = 0,
            Padding = new Thickness(0),
            Style = (Style)Resources["DetailNavigationCardStyle"],
            CornerRadius = new CornerRadius(FanCardStyle.CornerRadius),
            RenderTransform = motion,
            RenderTransformOrigin = new Point(0.5, 1),
            IsTabStop = false
        };
        AutomationProperties.SetName(navigationCard, title);
        var section = new DetailSection(
            card.Id, title, accent, view, navigationCard, cardFace,
            topRibbon, topGlow, innerFrame, sheen, watermark,
            titleRow, iconBadge, titleIcon, accentPip, titleText, motion);

        navigationCard.PointerEntered += (_, _) =>
        {
            section.IsHovered = true;
            _detailNavHovered = true;
            _detailNavRetractTimer?.Stop();
            LayoutDetailNavigation(animate: true);
        };
        navigationCard.PointerExited += (_, _) =>
        {
            section.IsHovered = false;
            _detailNavHovered = _detailSections.Any(s => s.IsHovered);
            if (_detailNavExpanded && !_detailNavHovered && !_detailCursorOnNavBar)
                _detailNavRetractTimer?.Start();
            LayoutDetailNavigation(animate: true);
        };
        navigationCard.Click += (_, _) =>
        {
            if (_detailNavSwipedAt != long.MinValue && Environment.TickCount64 - _detailNavSwipedAt < 160) return;
            ShowDetailNavigationTemporarily();
            var idx = Array.IndexOf(_detailSections, section);
            if (idx >= 0) SwitchDetailSection(idx, focusContent: true);
        };
        return section;
    }

    private void RefreshDetailContent()
    {
        if (_game is not { } game) return;
        SyncDetailSections();
        _builtGame = game;
        var buildSeq = ++_detailBuildSeq;
        _pendingOverviewLoads = null;
        CancelNewsFetch();
        CancelAchievementsFetch();
        CancelMediaFetch();
        CancelInstallSizeFetch();
        CancelSaveListFetch();
        RestoreDetailCursorVisual();
        _detailCursor = null;
        _detailCursorOnNavBar = false;
        _heroStatusDot = null;
        _heroStatusText = null;
        _heroActionButton = null;
        _heroCloseButton = null;
        _heroCloseColumn = null;
        _heroActionGlyph = null;
        _heroActionLabel = null;
        _heroCloseGlyph = null;
        _heroCloseLabel = null;
        _activePerformanceControl?.SetActive(false);
        _activePerformanceControl = null;
        // 必须在释放 section.View.Content 前将复用性能控件从原父 Panel 摘除，
        // 否则 WinUI 卸载子树后 control.Parent 变空但原生集合仍持有引用，二次 Add 会抛 COMException(0x800F1000)。
        DetachCachedPerformanceControl();
        _detailGlow?.SetPageStyle(SettingsService.Current.EffectiveTileTheme);
        _detailGlow?.Hide();

        foreach (var section in _detailSectionPool.Values)
        {
            section.IsBuilt = false;
            section.PrimaryFocusTarget = null;
            section.CachedNavRows = null;
            section.View.Content = null;
        }

        if (_detailSections.Length > 0)
        {
            _detailSection = Math.Clamp(_detailSection, 0, _detailSections.Length - 1);
            // 首帧仅同步构建当前可见的 1 张卡片，其余卡片在滑入落定后分帧预热或切卡时按需构建，
            // 把呼出首帧的 UI 树构建耗时降低 80%+。
            EnsureDetailSectionBuilt(_detailSection, game);
        }

        ShowDetailSection();
        if (_deferSummonWork || _prewarmingGameDetail)
        {
            _pendingRevealDetailGlow = true;
        }
        else
        {
            FocusDetailContent();
            ScheduleWarmRemainingDetailSections(buildSeq);
        }
    }

    private void EnsureDetailSectionBuilt(int index, Models.GameLibraryEntry? gameOverride = null)
    {
        var game = gameOverride ?? _game;
        if (game is null || index < 0 || index >= _detailSections.Length) return;
        var section = _detailSections[index];
        if (section.IsBuilt && section.View.Content is not null) return;

        // 底部留白随内容滚动，让最后一张卡片能完整滚到悬浮扇形导航上方。
        var body = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(0, 0, 0, DetailNavigation.Height + 24)
        };
        Control? primary = section.Id switch
        {
            GameLibraryCardIds.Overview => BuildOverview(body, game),
            GameLibraryCardIds.Save => BuildSaveSection(body, game),
            GameLibraryCardIds.Performance => BuildPerformanceSection(body, game),
            GameLibraryCardIds.Trainer => BuildTrainerSection(body, game),
            GameLibraryCardIds.OptiScaler => BuildOptiSection(body, game),
            GameLibraryCardIds.Display => BuildDisplaySection(body, game),
            GameLibraryCardIds.GamepadMap => BuildGamepadMapSection(body, game),
            GameLibraryCardIds.Mod => BuildModSection(body, game),
            _ => null
        };
        section.PrimaryFocusTarget = primary;
        section.IsBuilt = true;
        section.CachedNavRows = null;
        section.View.Content = body;
        var currentTheme = SettingsService.Current.EffectiveTileTheme;
        GameThemeVisuals.ApplyPanelDetailsTo(body, currentTheme);
        GameThemeVisuals.ApplyTypography(body, currentTheme);
        section.View.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void ScheduleWarmRemainingDetailSections(int buildSeq)
    {
        if (_game is null || _detailSections.Length <= 1) return;
        var targetGameId = _game.Id;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (buildSeq != _detailBuildSeq || _game?.Id != targetGameId || !IsLoaded || _deferSummonWork)
                return;
            if (App.Main is not { IsShown: true } main || !main.IsCurrentPage(this))
                return;
            try
            {
                // 每次空闲只预热 1 张未建卡片，避免把后台帧拉长导致操作掉帧。
                for (var offset = 1; offset < _detailSections.Length; offset++)
                {
                    var idx = (_detailSection + offset) % _detailSections.Length;
                    if (!_detailSections[idx].IsBuilt)
                    {
                        EnsureDetailSectionBuilt(idx);
                        ScheduleWarmRemainingDetailSections(buildSeq);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLog.Write("[卡包] 后台预热卡片异常：" + ex);
            }
        });
    }

    private const double DetailContentMaxWidth = 720;

    private static StackPanel CreateDetailContentStack(bool subView = false, double topOverlap = -40) => new()
    {
        Spacing = 12,
        MaxWidth = DetailContentMaxWidth,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Padding = subView ? new Thickness(16, 14, 16, 0) : new Thickness(16, 0, 16, 0),
        Margin = subView ? default : new Thickness(0, topOverlap, 0, 0)
    };

    private static Grid CreateSubViewHeaderBar(string title, string glyph, Action onBack,
        out Button backButton, FrameworkElement? rightAction = null, string? subtitle = null)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var controlRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var iconRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (rightAction is not null)
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        backButton = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            MinHeight = 36,
            Padding = new Thickness(10, 6, 12, 6),
            CornerRadius = controlRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE72B", FontSize = 12, Foreground = LauncherPageTheme.Ink, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "返回", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink, VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        AutomationProperties.SetName(backButton, $"返回（退出{title}）");
        backButton.Click += (_, _) => onBack();
        row.Children.Add(backButton);

        var center = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        center.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        center.Children.Add(new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = iconRadius,
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 12,
                Foreground = LauncherPageTheme.Accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        var titleStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 10.5,
                Foreground = LauncherPageTheme.MutedInk,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            });
        }
        Grid.SetColumn(titleStack, 1);
        center.Children.Add(titleStack);
        Grid.SetColumn(center, 1);
        row.Children.Add(center);

        if (rightAction is not null)
        {
            Grid.SetColumn(rightAction, 2);
            row.Children.Add(rightAction);
        }
        return row;
    }

    private Control BuildSaveSection(StackPanel body, Models.GameLibraryEntry game)
    {
        if (_saveSettingsOpen)
        {
            var settingsContent = CreateDetailContentStack(subView: true);
            var settingsPrimary = BuildSaveSettingsPage(settingsContent, game);
            body.Children.Add(settingsContent);
            return settingsPrimary;
        }

        body.Children.Add(BuildCompactHeroStrip(game));
        var content = CreateDetailContentStack();
        var primary = BuildSaveCard(content, game, game.Profile);
        body.Children.Add(content);
        return primary;
    }

    private void RebuildSaveSectionOnly(bool focusContent = true)
    {
        var saveIndex = FindDetailSectionIndex(GameLibraryCardIds.Save);
        if (_game is not { } game || saveIndex < 0) return;
        RestoreDetailCursorVisual();
        _detailCursor = null;
        _detailCursorOnNavBar = false;

        var section = _detailSections[saveIndex];
        if (!section.IsBuilt && _detailSection != saveIndex) return;
        var body = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(0, 0, 0, DetailNavigation.Height + 24)
        };
        section.PrimaryFocusTarget = BuildSaveSection(body, game);
        section.IsBuilt = true;
        section.CachedNavRows = null;
        section.View.Content = body;
        var currentTheme = SettingsService.Current.EffectiveTileTheme;
        GameThemeVisuals.ApplyPanelDetailsTo(body, currentTheme);
        GameThemeVisuals.ApplyTypography(body, currentTheme);
        section.View.ChangeView(null, 0, null, disableAnimation: true);
        if (focusContent && _detailSection == saveIndex) FocusDetailContent();
    }

    private Control BuildPerformanceSection(StackPanel body, Models.GameLibraryEntry game)
    {
        body.Children.Add(BuildCompactHeroStrip(game));
        var content = CreateDetailContentStack();
        var primary = BuildPerformanceCard(content, game, game.Profile);
        body.Children.Add(content);
        return primary;
    }

    private void SwitchDetailSection(int index, bool focusContent = true, int direction = 0)
    {
        if (_game is null || _dialog is not null || IsModWebModalOpen || _detailSections.Length == 0 || index < 0 || index >= _detailSections.Length || index == _detailSection) return;
        var departing = _detailSections[_detailSection];
        if (CurrentDetailCardId == GameLibraryCardIds.Save && _saveSettingsOpen)
        {
            _activeSaveSettingsControl?.CancelPendingOperations();
            _activeSaveSettingsControl = null;
            _saveSettingsOpen = false;
            departing.IsBuilt = false;
            departing.CachedNavRows = null;
        }
        if (CurrentDetailCardId == GameLibraryCardIds.OptiScaler && _optiSettingsOpen)
        {
            _optiSettingsOpen = false;
            departing.IsBuilt = false;
            departing.CachedNavRows = null;
        }
        if (CurrentDetailCardId == GameLibraryCardIds.Display && _displayLosslessSettingsOpen)
        {
            _displayLosslessSettingsOpen = false;
            departing.IsBuilt = false;
            departing.CachedNavRows = null;
        }
        if (CurrentDetailCardId == GameLibraryCardIds.GamepadMap && _gamepadMapEditorOpen)
        {
            StopGamepadMapCapture();
            _gamepadMapEditorOpen = false;
            departing.IsBuilt = false;
            departing.CachedNavRows = null;
        }
        if (CurrentDetailCardId == GameLibraryCardIds.Mod && IsModInSubView)
        {
            CancelModOperations();
            CancelModTranslations();
            _modBrowseLoading = false;
            _modDetailLoading = false;
            _modSubView = ModSubView.Manage;
            departing.IsBuilt = false;
            departing.CachedNavRows = null;
        }
        var previousIndex = _detailSection;
        var dir = direction != 0 ? Math.Sign(direction) : (index > previousIndex ? 1 : -1);
        RestoreDetailCursorVisual();
        _detailGlow?.Hide();
        _detailSection = index;
        EnsureDetailSectionBuilt(_detailSection);
        if (_game is { } currentGame && !string.IsNullOrEmpty(CurrentDetailCardId))
            LastDetailCardByGame[currentGame.Id] = CurrentDetailCardId;
        _detailCursor = null;
        if (focusContent)
        {
            _detailCursorOnNavBar = false;
            if (_detailSections[_detailSection].View.VerticalOffset > 0.5)
                _detailSections[_detailSection].View.ChangeView(null, 0, null, disableAnimation: true);
        }
        ShowDetailSection(animate: true, previousIndex: previousIndex, direction: dir);
        if (focusContent) FocusDetailContent();
        else if (_detailCursorOnNavBar) HighlightDetailNavBar(relayout: false);
    }

    private void ShowDetailSection(bool animate = false, int previousIndex = -1, int direction = 0)
    {
        if (_detailSections.Length == 0) return;
        _detailSection = Math.Clamp(_detailSection, 0, _detailSections.Length - 1);
        var seq = ++_detailTransitionSeq;
        var canAnimate = animate && previousIndex >= 0 && previousIndex < _detailSections.Length
            && previousIndex != _detailSection
            && UiSettings.AnimationsEnabled;

        for (var index = 0; index < _detailSections.Length; index++)
        {
            var section = _detailSections[index];
            var selected = index == _detailSection;
            AutomationProperties.SetItemStatus(section.NavigationCard, selected ? "当前页" : "");
            if (!canAnimate)
            {
                section.View.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                section.View.IsHitTestVisible = selected;
                Canvas.SetZIndex(section.View, selected ? 1 : 0);
                ResetCardVisual(section.View);
            }
            else if (index != previousIndex && index != _detailSection)
            {
                section.View.Visibility = Visibility.Collapsed;
                section.View.IsHitTestVisible = false;
                Canvas.SetZIndex(section.View, 0);
                ResetCardVisual(section.View);
            }
        }

        if (canAnimate)
            AnimateDetailSectionDeckSwitch(previousIndex, _detailSection, direction, seq);
        else
            _detailCardTransitionActive = false;

        LayoutDetailNavigation(animate);
        if (_deferSummonWork || _prewarmingGameDetail)
            _pendingDetailSectionActivate = true;
        else
            ActivateCurrentDetailSection();
        UpdateLibraryStatusVisibility();
    }

    private void ActivateCurrentDetailSection()
    {
        _pendingDetailSectionActivate = false;
        var currentId = CurrentDetailCardId;
        if (currentId == GameLibraryCardIds.Overview)
            OnOverviewSectionActivated();
        if (currentId == GameLibraryCardIds.Save)
            OnSaveSectionActivated();
        _activePerformanceControl?.SetActive(currentId == GameLibraryCardIds.Performance);
        if (currentId == GameLibraryCardIds.Trainer)
            OnTrainerSectionActivated();
        else
            StopTrainerMonitor();
        if (currentId == GameLibraryCardIds.OptiScaler)
            OnOptiSectionActivated();
        else
            StopOptiMonitor();
        if (currentId == GameLibraryCardIds.Display)
            OnDisplaySectionActivated();
        if (currentId == GameLibraryCardIds.Mod)
            OnModSectionActivated();
    }

    private void AnimateDetailSectionDeckSwitch(int previousIndex, int nextIndex, int direction, int seq)
    {
        var oldView = _detailSections[previousIndex].View;
        var newView = _detailSections[nextIndex].View;
        var dir = direction != 0 ? Math.Sign(direction) : (nextIndex > previousIndex ? 1 : -1);

        _detailCardTransitionActive = true;
        _detailGlow?.Hide();

        oldView.Visibility = Visibility.Visible;
        oldView.IsHitTestVisible = false;
        Canvas.SetZIndex(oldView, 0);

        newView.Visibility = Visibility.Visible;
        newView.IsHitTestVisible = true;
        Canvas.SetZIndex(newView, 1);

        try
        {
            var width = (float)(DetailPages.ActualWidth > 0 ? DetailPages.ActualWidth : (ActualWidth > 0 ? ActualWidth : 440));
            var height = (float)(DetailPages.ActualHeight > 0 ? DetailPages.ActualHeight : (ActualHeight > 0 ? ActualHeight : 680));
            var center = new Vector3(width * 0.5f, height * 0.68f, 0f);
            var slideOutX = Math.Clamp(width * 0.24f, 76f, 136f);
            var slideInX = Math.Clamp(width * 0.36f, 116f, 200f);

            var oldVisual = ElementCompositionPreview.GetElementVisual(oldView);
            var newVisual = ElementCompositionPreview.GetElementVisual(newView);
            var compositor = newVisual.Compositor;

            var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.30f, 1.0f));
            var easeOutSoft = compositor.CreateCubicBezierEasingFunction(new Vector2(0.30f, 0.0f), new Vector2(0.70f, 1.0f));

            oldVisual.CenterPoint = center;
            oldVisual.RotationAxis = new Vector3(0f, 0f, 1f);
            newVisual.CenterPoint = center;
            newVisual.RotationAxis = new Vector3(0f, 0f, 1f);

            var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);

            // 旧卡片向侧后方轻倾退回卡堆
            var oldMove = compositor.CreateVector3KeyFrameAnimation();
            oldMove.Duration = TimeSpan.FromMilliseconds(230);
            oldMove.InsertKeyFrame(0f, Vector3.Zero);
            oldMove.InsertKeyFrame(1f, new Vector3(-dir * slideOutX, 14f, 0f), easeOutSoft);

            var oldScale = compositor.CreateVector3KeyFrameAnimation();
            oldScale.Duration = TimeSpan.FromMilliseconds(230);
            oldScale.InsertKeyFrame(0f, Vector3.One);
            oldScale.InsertKeyFrame(1f, new Vector3(0.92f, 0.92f, 1f), easeOutSoft);

            var oldRotate = compositor.CreateScalarKeyFrameAnimation();
            oldRotate.Duration = TimeSpan.FromMilliseconds(230);
            oldRotate.InsertKeyFrame(0f, 0f);
            oldRotate.InsertKeyFrame(1f, -dir * 3.4f, easeOutSoft);

            var oldFade = compositor.CreateScalarKeyFrameAnimation();
            oldFade.Duration = TimeSpan.FromMilliseconds(200);
            oldFade.InsertKeyFrame(0f, 1f);
            oldFade.InsertKeyFrame(1f, 0f, easeOutSoft);

            oldVisual.StartAnimation("Translation", oldMove);
            oldVisual.StartAnimation("Scale", oldScale);
            oldVisual.StartAnimation("RotationAngleInDegrees", oldRotate);
            oldVisual.StartAnimation("Opacity", oldFade);

            // 新卡片如抽卡般从侧方滑入、抬升并摆正
            var newMove = compositor.CreateVector3KeyFrameAnimation();
            newMove.Duration = TimeSpan.FromMilliseconds(290);
            newMove.InsertKeyFrame(0f, new Vector3(dir * slideInX, 20f, 0f));
            newMove.InsertKeyFrame(1f, Vector3.Zero, easeOut);

            var newScale = compositor.CreateVector3KeyFrameAnimation();
            newScale.Duration = TimeSpan.FromMilliseconds(290);
            newScale.InsertKeyFrame(0f, new Vector3(0.93f, 0.93f, 1f));
            newScale.InsertKeyFrame(1f, Vector3.One, easeOut);

            var newRotate = compositor.CreateScalarKeyFrameAnimation();
            newRotate.Duration = TimeSpan.FromMilliseconds(290);
            newRotate.InsertKeyFrame(0f, dir * 4.0f);
            newRotate.InsertKeyFrame(1f, 0f, easeOut);

            var newFade = compositor.CreateScalarKeyFrameAnimation();
            newFade.Duration = TimeSpan.FromMilliseconds(220);
            newFade.InsertKeyFrame(0f, 0f);
            newFade.InsertKeyFrame(1f, 1f, easeOut);

            newVisual.StartAnimation("Translation", newMove);
            newVisual.StartAnimation("Scale", newScale);
            newVisual.StartAnimation("RotationAngleInDegrees", newRotate);
            newVisual.StartAnimation("Opacity", newFade);

            batch.Completed += (_, _) =>
            {
                if (seq != _detailTransitionSeq) return;
                _detailCardTransitionActive = false;
                if (previousIndex < _detailSections.Length && _detailSection != previousIndex)
                {
                    oldView.Visibility = Visibility.Collapsed;
                    oldView.IsHitTestVisible = true;
                    ResetCardVisual(oldView);
                }
                ResetCardVisual(newView);
                RevealDetailGlowAfterTransition();
            };
            batch.End();
        }
        catch
        {
            _detailCardTransitionActive = false;
            oldView.Visibility = Visibility.Collapsed;
            oldView.IsHitTestVisible = true;
            ResetCardVisual(oldView);
            ResetCardVisual(newView);
            RevealDetailGlowAfterTransition();
        }
    }

    private void AnimateEnterDetailView(bool animate = true)
    {
        var seq = ++_viewTransitionSeq;
        GameView.Visibility = Visibility.Visible;
        GameView.IsHitTestVisible = true;
        LibraryView.IsHitTestVisible = false;

        if (!animate || !UiSettings.AnimationsEnabled)
        {
            _detailViewTransitionActive = false;
            LibraryView.Visibility = Visibility.Collapsed;
            ResetCardVisual(LibraryView);
            ResetCardVisual(GameView);
            RevealDetailGlowAfterTransition();
            return;
        }

        _detailViewTransitionActive = true;
        _detailGlow?.Hide();

        try
        {
            var width = (float)(ActualWidth > 0 ? ActualWidth : 440);
            var height = (float)(ActualHeight > 0 ? ActualHeight : 760);
            var center = new Vector3(width * 0.5f, height * 0.58f, 0f);

            var libVisual = ElementCompositionPreview.GetElementVisual(LibraryView);
            var gameVisual = ElementCompositionPreview.GetElementVisual(GameView);
            var compositor = gameVisual.Compositor;

            var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.30f, 1.0f));
            var easeIn = compositor.CreateCubicBezierEasingFunction(new Vector2(0.32f, 0.0f), new Vector2(0.68f, 1.0f));

            libVisual.CenterPoint = center;
            gameVisual.CenterPoint = center;

            var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);

            // 主页作为底牌轻退缩放淡出
            var libMove = compositor.CreateVector3KeyFrameAnimation();
            libMove.Duration = TimeSpan.FromMilliseconds(200);
            libMove.InsertKeyFrame(0f, Vector3.Zero);
            libMove.InsertKeyFrame(1f, new Vector3(0f, -14f, 0f), easeIn);

            var libScale = compositor.CreateVector3KeyFrameAnimation();
            libScale.Duration = TimeSpan.FromMilliseconds(200);
            libScale.InsertKeyFrame(0f, Vector3.One);
            libScale.InsertKeyFrame(1f, new Vector3(0.955f, 0.955f, 1f), easeIn);

            var libFade = compositor.CreateScalarKeyFrameAnimation();
            libFade.Duration = TimeSpan.FromMilliseconds(180);
            libFade.InsertKeyFrame(0f, 1f);
            libFade.InsertKeyFrame(1f, 0f, easeIn);

            libVisual.StartAnimation("Translation", libMove);
            libVisual.StartAnimation("Scale", libScale);
            libVisual.StartAnimation("Opacity", libFade);

            // 详情页如实体卡片般由下向上浮起展开
            var gameMove = compositor.CreateVector3KeyFrameAnimation();
            gameMove.Duration = TimeSpan.FromMilliseconds(290);
            gameMove.InsertKeyFrame(0f, new Vector3(0f, 48f, 0f));
            gameMove.InsertKeyFrame(1f, Vector3.Zero, easeOut);

            var gameScale = compositor.CreateVector3KeyFrameAnimation();
            gameScale.Duration = TimeSpan.FromMilliseconds(290);
            gameScale.InsertKeyFrame(0f, new Vector3(0.93f, 0.93f, 1f));
            gameScale.InsertKeyFrame(1f, Vector3.One, easeOut);

            var gameFade = compositor.CreateScalarKeyFrameAnimation();
            gameFade.Duration = TimeSpan.FromMilliseconds(220);
            gameFade.InsertKeyFrame(0f, 0f);
            gameFade.InsertKeyFrame(1f, 1f, easeOut);

            gameVisual.StartAnimation("Translation", gameMove);
            gameVisual.StartAnimation("Scale", gameScale);
            gameVisual.StartAnimation("Opacity", gameFade);

            batch.Completed += (_, _) =>
            {
                if (seq != _viewTransitionSeq || _game is null) return;
                _detailViewTransitionActive = false;
                LibraryView.Visibility = Visibility.Collapsed;
                ResetCardVisual(LibraryView);
                ResetCardVisual(GameView);
                RevealDetailGlowAfterTransition();
            };
            batch.End();
        }
        catch
        {
            _detailViewTransitionActive = false;
            LibraryView.Visibility = Visibility.Collapsed;
            ResetCardVisual(LibraryView);
            ResetCardVisual(GameView);
            RevealDetailGlowAfterTransition();
        }
    }

    private void AnimateExitDetailView(Action onFinished)
    {
        var seq = ++_viewTransitionSeq;
        LibraryNavigation.Visibility = Visibility.Visible;
        LibraryView.Visibility = Visibility.Visible;
        LibraryView.IsHitTestVisible = true;
        GameView.IsHitTestVisible = false;

        if (!UiSettings.AnimationsEnabled || GameView.Visibility != Visibility.Visible)
        {
            GameView.Visibility = Visibility.Collapsed;
            ResetCardVisual(GameView);
            ResetCardVisual(LibraryView);
            onFinished();
            return;
        }

        try
        {
            var width = (float)(ActualWidth > 0 ? ActualWidth : 440);
            var height = (float)(ActualHeight > 0 ? ActualHeight : 760);
            var center = new Vector3(width * 0.5f, height * 0.58f, 0f);

            var libVisual = ElementCompositionPreview.GetElementVisual(LibraryView);
            var gameVisual = ElementCompositionPreview.GetElementVisual(GameView);
            var compositor = gameVisual.Compositor;

            var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 1.0f), new Vector2(0.32f, 1.0f));
            var easeIn = compositor.CreateCubicBezierEasingFunction(new Vector2(0.40f, 0.0f), new Vector2(0.75f, 1.0f));

            libVisual.CenterPoint = center;
            gameVisual.CenterPoint = center;

            var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);

            // 详情卡片顺滑向下收起退场
            var gameMove = compositor.CreateVector3KeyFrameAnimation();
            gameMove.Duration = TimeSpan.FromMilliseconds(210);
            gameMove.InsertKeyFrame(0f, Vector3.Zero);
            gameMove.InsertKeyFrame(1f, new Vector3(0f, 42f, 0f), easeIn);

            var gameScale = compositor.CreateVector3KeyFrameAnimation();
            gameScale.Duration = TimeSpan.FromMilliseconds(210);
            gameScale.InsertKeyFrame(0f, Vector3.One);
            gameScale.InsertKeyFrame(1f, new Vector3(0.94f, 0.94f, 1f), easeIn);

            var gameFade = compositor.CreateScalarKeyFrameAnimation();
            gameFade.Duration = TimeSpan.FromMilliseconds(180);
            gameFade.InsertKeyFrame(0f, 1f);
            gameFade.InsertKeyFrame(1f, 0f, easeIn);

            gameVisual.StartAnimation("Translation", gameMove);
            gameVisual.StartAnimation("Scale", gameScale);
            gameVisual.StartAnimation("Opacity", gameFade);

            // 主页由后方柔和浮回前景
            var libMove = compositor.CreateVector3KeyFrameAnimation();
            libMove.Duration = TimeSpan.FromMilliseconds(250);
            libMove.InsertKeyFrame(0f, new Vector3(0f, -14f, 0f));
            libMove.InsertKeyFrame(1f, Vector3.Zero, easeOut);

            var libScale = compositor.CreateVector3KeyFrameAnimation();
            libScale.Duration = TimeSpan.FromMilliseconds(250);
            libScale.InsertKeyFrame(0f, new Vector3(0.965f, 0.965f, 1f));
            libScale.InsertKeyFrame(1f, Vector3.One, easeOut);

            var libFade = compositor.CreateScalarKeyFrameAnimation();
            libFade.Duration = TimeSpan.FromMilliseconds(220);
            libFade.InsertKeyFrame(0f, 0f);
            libFade.InsertKeyFrame(1f, 1f, easeOut);

            libVisual.StartAnimation("Translation", libMove);
            libVisual.StartAnimation("Scale", libScale);
            libVisual.StartAnimation("Opacity", libFade);

            batch.Completed += (_, _) =>
            {
                if (seq != _viewTransitionSeq || _game is not null) return;
                GameView.Visibility = Visibility.Collapsed;
                ResetCardVisual(GameView);
                ResetCardVisual(LibraryView);
                onFinished();
            };
            batch.End();
        }
        catch
        {
            GameView.Visibility = Visibility.Collapsed;
            ResetCardVisual(GameView);
            ResetCardVisual(LibraryView);
            onFinished();
        }
    }

    private static void ResetCardVisual(UIElement element)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            visual.StopAnimation("Translation");
            visual.StopAnimation("Scale");
            visual.StopAnimation("RotationAngleInDegrees");
            visual.StopAnimation("Opacity");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Scale = Vector3.One;
            visual.RotationAngleInDegrees = 0f;
            visual.Opacity = 1f;
        }
        catch { }
    }

    private void LayoutDetailNavigation(bool animate = false)
    {
        var width = DetailNavigation.ActualWidth;
        var count = _detailSections.Length;
        if (width <= 0 || count == 0) return;
        var height = DetailNavigation.ActualHeight;
        var cardHeight = FanCardStyle.Height * NavigationCardScale;

        // 保持紧凑而富有层次的扇形手牌排布：选中卡居中抬升展示专属图标胶囊，左右邻卡轻斜露边并带色标
        const double edgePad = 8.0;
        var usable = Math.Max(120.0, width - edgePad * 2);
        var slotWidth = usable / count;
        var showSideIcons = slotWidth >= 82 && count <= 4;
        var compactTitle = slotWidth < 62;
        var cardWidth = count switch
        {
            1 => Math.Clamp(usable * 0.38, 100, 128),
            2 => Math.Clamp(usable * 0.36, 92, 116),
            3 => Math.Clamp(usable * 0.32, 84, 108),
            _ => Math.Clamp(slotWidth * 1.12, 68, 96)
        };
        var intervals = Math.Max(0, count - 1);
        var desiredSpacing = showSideIcons
            ? Math.Min(cardWidth * 0.78, 70.0)
            : Math.Min(cardWidth * 0.78, 56.0);
        var spacing = intervals > 0
            ? Math.Max(0, Math.Min((usable - cardWidth) / intervals, desiredSpacing))
            : 0;
        var totalSpan = cardWidth + spacing * intervals;
        var firstLeft = edgePad + Math.Max(0, (usable - totalSpan) / 2);
        var center = (count - 1) / 2.0;

        var titleInset = compactTitle ? 5 : 7;
        var restTop = height - (showSideIcons ? 39 : 41);
        var hotScale = count >= 4 ? 1.11 : 1.14;
        var tiltStep = count >= 4 ? Math.Min(2.1, 6.4 / count) : FanCardStyle.Tilt;
        var pushMax = count >= 4 ? Math.Min(16.0, Math.Max(5.0, (cardWidth - spacing) * 0.72)) : FanCardStyle.Push * NavigationCardScale;
        // 顶部留出 14px 空间让选中卡与顶部彩光完整抬起，底部齐平裁切营造插袋质感
        var clipRect = new Rect(-6, -14, width + 12, height + 14);
        if (DetailNavigation.Clip is RectangleGeometry existingClip)
        {
            if (existingClip.Rect != clipRect) existingClip.Rect = clipRect;
        }
        else
        {
            DetailNavigation.Clip = new RectangleGeometry { Rect = clipRect };
        }

        var settings = SettingsService.Current;
        var theme = settings.EffectiveTileTheme;
        var palette = LauncherAppearance.HomeHints(settings);
        var lightTheme = LauncherAppearance.UsesLightPages(theme);
        var navInkColor = lightTheme ? palette.Ink : Windows.UI.Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFC);
        var navInnerBorderColor = lightTheme
            ? Windows.UI.Color.FromArgb(0x36, palette.Ink.R, palette.Ink.G, palette.Ink.B)
            : Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
        var navInk = _navInkBrush ??= new SolidColorBrush(navInkColor);
        if (navInk.Color != navInkColor) navInk.Color = navInkColor;
        var navInnerBorder = _navInnerBorderBrush ??= new SolidColorBrush(navInnerBorderColor);
        if (navInnerBorder.Color != navInnerBorderColor) navInnerBorder.Color = navInnerBorderColor;
        var cardRadius = theme switch
        {
            Models.TileTheme.Cyberpunk or Models.TileTheme.PixelArcade or Models.TileTheme.RetroCrt => 0.0,
            Models.TileTheme.MechaWorkshop => 2.0,
            Models.TileTheme.NightVoyage => 3.0,
            Models.TileTheme.PopComic or Models.TileTheme.CrimsonObsidian => 4.0,
            Models.TileTheme.BigScreenXbox => 8.0,
            Models.TileTheme.AuroraEmerald => 10.0,
            Models.TileTheme.BigScreenPlayStation or Models.TileTheme.BigScreenSwitch => 12.0,
            _ => 11.0
        };
        var innerRadius = new CornerRadius(Math.Max(0, cardRadius - 2.5));
        var badgeRadius = new CornerRadius(theme is Models.TileTheme.Cyberpunk or Models.TileTheme.PixelArcade or Models.TileTheme.RetroCrt ? 0 : 5);
        var hintFont = GameThemeVisuals.HintFont(theme);

        ApplyDetailBottomBarTheme();
        var board = animate && UiSettings.AnimationsEnabled ? new Storyboard() : null;
        for (var index = 0; index < _detailSections.Length; index++)
        {
            var section = _detailSections[index];
            var card = section.NavigationCard;
            var difference = index - _detailSection;
            var selected = difference == 0;
            var hovered = !selected && section.IsHovered;
            var side = Math.Sign(difference);
            var scale = selected ? hotScale : (hovered ? 1.035 : 1.0);
            var angle = selected ? 0 : (hovered ? (index - center) * tiltStep * 0.45 : (index - center) * tiltStep);
            var dropRatio = center > 0 ? Math.Pow(Math.Abs(index - center) / center, 2) : 0;
            var cardTop = restTop + dropRatio * (FanCardStyle.EdgeDrop * 0.16);
            var cardLeft = firstLeft + index * spacing;
            var tiltOverhang = cardHeight * Math.Abs(Math.Sin(angle * Math.PI / 180));
            var edgeRoom = side < 0 ? cardLeft : width - cardLeft - cardWidth;
            var rawPush = side * Math.Max(0, 3 - Math.Abs(difference)) / 3.0 * pushMax;
            var push = side * Math.Min(Math.Abs(rawPush), Math.Max(0, edgeRoom - tiltOverhang - 2));
            var lift = selected
                ? height - SelectedLabelHeight - cardTop + card.Height * (scale - 1)
                : (hovered ? -5.0 : 0.0);

            card.CornerRadius = new CornerRadius(cardRadius);
            section.CardFace.CornerRadius = new CornerRadius(cardRadius);
            section.Sheen.CornerRadius = new CornerRadius(cardRadius);
            section.InnerFrame.CornerRadius = innerRadius;
            section.InnerFrame.BorderBrush = navInnerBorder;
            section.IconBadge.CornerRadius = badgeRadius;

            section.TitleLabel.Foreground = navInk;
            section.Watermark.Foreground = navInk;
            section.TitleLabel.FontFamily = hintFont;
            section.TitleLabel.FontSize = selected ? (compactTitle ? 11.5 : 12) : (compactTitle ? 10.5 : 11);
            section.TitleLabel.FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold;
            section.TitleLabel.Opacity = selected ? 1.0 : (hovered ? 0.96 : 0.80);

            card.Width = cardWidth;
            section.CardTitle.Margin = new Thickness(titleInset, selected ? 8 : 7, titleInset, 0);
            section.CardTitle.Spacing = selected ? 5 : 4;
            Canvas.SetLeft(card, cardLeft);
            Canvas.SetTop(card, cardTop);
            // 以当前选中卡为最高层，悬停卡略微提层，其余向两侧逐级递减，确保每张卡露出的标题不被邻卡遮挡
            Canvas.SetZIndex(card, selected ? count + 4 : (hovered ? count + 2 : count + 1 - Math.Abs(difference)));

            section.CardTitle.Visibility = Visibility.Visible;
            section.CardTitle.HorizontalAlignment = selected
                ? HorizontalAlignment.Center
                : (side > 0 ? HorizontalAlignment.Right : HorizontalAlignment.Left);

            // 选中卡始终显示精致色标图标胶囊；未选中窄卡在空间充裕时显示竖向专属色条，7-8 张卡极窄露边时隐藏色条避免挡字
            bool showBadge = selected || showSideIcons;
            bool showPip = !showBadge && !(count >= 6 && slotWidth < 56);
            section.IconBadge.Visibility = showBadge ? Visibility.Visible : Visibility.Collapsed;
            section.AccentPip.Visibility = showPip ? Visibility.Visible : Visibility.Collapsed;
            section.AccentPip.Opacity = hovered ? 1.0 : 0.85;

            // 专属卡片氛围渐变 + 顶光 + 磨砂描边（融合当前主题底色，状态未变化时跳过重复创建 Brush）
            var topRgb = ((uint)palette.Top.R << 16) | ((uint)palette.Top.G << 8) | palette.Top.B;
            var bottomRgb = ((uint)palette.Bottom.R << 16) | ((uint)palette.Bottom.G << 8) | palette.Bottom.B;
            var brushState = (theme, topRgb, bottomRgb, selected, hovered, selected && _detailCursorOnNavBar);
            if (section.NavBrushState != brushState)
            {
                section.NavBrushState = brushState;
                card.Background = BuildDetailNavCardFill(section.Accent, palette, lightTheme, selected, hovered);
                card.BorderThickness = new Thickness(theme == Models.TileTheme.PopComic ? 2.0 : 1.5);
                if (selected && _detailCursorOnNavBar)
                {
                    card.BorderBrush = LauncherPageTheme.Accent;
                }
                else
                {
                    card.BorderBrush = BuildDetailNavCardBorder(section.Accent, palette, theme, lightTheme, selected, hovered);
                }
            }
            section.TopRibbon.Opacity = selected ? 1.0 : (hovered ? 0.88 : 0.56);
            section.TopRibbon.Height = selected ? 2.5 : 2.0;
            section.TopGlow.Opacity = selected ? (lightTheme ? 0.55 : 1.0) : (hovered ? 0.48 : 0.28);
            section.Sheen.Opacity = selected ? 1.0 : (hovered ? 0.72 : 0.42);
            section.Watermark.Opacity = selected ? (lightTheme ? 0.08 : 0.11) : 0.04;
            section.InnerFrame.Opacity = selected ? 1.0 : (hovered ? 0.75 : 0.48);

            var motion = section.Motion;
            AddNavigationMotion(board, motion, nameof(motion.ScaleX), motion.ScaleX, scale);
            AddNavigationMotion(board, motion, nameof(motion.ScaleY), motion.ScaleY, scale);
            AddNavigationMotion(board, motion, nameof(motion.Rotation), motion.Rotation, angle);
            AddNavigationMotion(board, motion, nameof(motion.TranslateX), motion.TranslateX, push);
            AddNavigationMotion(board, motion, nameof(motion.TranslateY), motion.TranslateY, lift);
            motion.ScaleX = motion.ScaleY = scale;
            motion.Rotation = angle;
            motion.TranslateX = push;
            motion.TranslateY = lift;
        }
        _detailNavigationMotion?.Stop();
        _detailNavigationMotion = board;
        if (board?.Children.Count > 0) board.Begin();
    }

    /// <summary>生成 100% 不透明的实体卡面渐变：融合当前主题底色与卡片专属色晕。</summary>
    private static LinearGradientBrush BuildDetailNavCardFill(
        Windows.UI.Color accent,
        LauncherAppearance.HintPalette palette,
        bool lightTheme,
        bool selected,
        bool hovered)
    {
        static Windows.UI.Color Blend(Windows.UI.Color baseColor, Windows.UI.Color tint, double mix) => Windows.UI.Color.FromArgb(
            0xFF,
            (byte)Math.Clamp(baseColor.R * (1 - mix) + tint.R * mix, 0, 255),
            (byte)Math.Clamp(baseColor.G * (1 - mix) + tint.G * mix, 0, 255),
            (byte)Math.Clamp(baseColor.B * (1 - mix) + tint.B * mix, 0, 255));

        var baseTop = Windows.UI.Color.FromArgb(0xFF, palette.Top.R, palette.Top.G, palette.Top.B);
        var baseBottom = Windows.UI.Color.FromArgb(0xFF, palette.Bottom.R, palette.Bottom.G, palette.Bottom.B);
        var baseMid = Blend(baseTop, baseBottom, 0.55);

        if (lightTheme)
        {
            double topMix = selected ? 0.16 : (hovered ? 0.10 : 0.05);
            double midMix = selected ? 0.08 : (hovered ? 0.04 : 0.02);
            var liftedTop = selected ? Blend(baseTop, Microsoft.UI.Colors.White, 0.35) : baseTop;
            return new LinearGradientBrush
            {
                StartPoint = new Point(0.12, 0),
                EndPoint = new Point(0.88, 1),
                GradientStops =
                {
                    new GradientStop { Color = Blend(liftedTop, accent, topMix), Offset = 0 },
                    new GradientStop { Color = Blend(baseMid, accent, midMix), Offset = 0.56 },
                    new GradientStop { Color = baseBottom, Offset = 1 }
                }
            };
        }

        double darkTopMix = selected ? 0.34 : (hovered ? 0.22 : 0.12);
        double darkMidMix = selected ? 0.18 : (hovered ? 0.11 : 0.05);
        var topSurface = selected ? Blend(baseTop, Microsoft.UI.Colors.White, 0.08) : baseTop;
        return new LinearGradientBrush
        {
            StartPoint = new Point(0.12, 0),
            EndPoint = new Point(0.88, 1),
            GradientStops =
            {
                new GradientStop { Color = Blend(topSurface, accent, darkTopMix), Offset = 0 },
                new GradientStop { Color = Blend(baseMid, accent, darkMidMix), Offset = 0.56 },
                new GradientStop { Color = baseBottom, Offset = 1 }
            }
        };
    }

    /// <summary>生成斜向高光描边：融合当前主题边色与卡片专属色。</summary>
    private static Brush BuildDetailNavCardBorder(
        Windows.UI.Color accent,
        LauncherAppearance.HintPalette palette,
        Models.TileTheme theme,
        bool lightTheme,
        bool selected,
        bool hovered)
    {
        if (theme == Models.TileTheme.PopComic)
            return new SolidColorBrush(selected ? PopComicVisuals.PopRed : PopComicVisuals.Ink);
        if (theme == Models.TileTheme.RetroCrt)
            return new SolidColorBrush(selected ? RetroCrtVisuals.Phosphor : RetroCrtVisuals.Wire);

        var head = lightTheme
            ? Windows.UI.Color.FromArgb(selected ? (byte)0xD8 : (hovered ? (byte)0x9E : (byte)0x7A), palette.Edge.R, palette.Edge.G, palette.Edge.B)
            : Windows.UI.Color.FromArgb(selected ? (byte)0xDC : (hovered ? (byte)0x90 : (byte)0x56), palette.Accent.R, palette.Accent.G, palette.Accent.B);
        var tail = Windows.UI.Color.FromArgb(selected ? (byte)0xD0 : (hovered ? (byte)0x84 : (byte)0x48), accent.R, accent.G, accent.B);
        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = head, Offset = 0 },
                new GradientStop { Color = tail, Offset = 1 }
            }
        };
    }

    private static void AddNavigationMotion(Storyboard? board, CompositeTransform target, string property, double from, double to)
    {
        if (board is null || Math.Abs(from - to) < 0.01) return;
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromMilliseconds(FanCardStyle.SelectionMilliseconds),
            FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        board.Children.Add(animation);
    }

    private void ApplyDetailBottomBarTheme()
    {
        var settings = SettingsService.Current;
        var theme = settings.EffectiveTileTheme;
        var light = LauncherAppearance.UsesLightPages(theme);
        var palette = LauncherAppearance.HomeHints(settings);
        var key = (theme, light, palette, _statusToastActive, _statusIsWarning);
        if (_lastDetailBottomBarThemeKey == key) return;
        _lastDetailBottomBarThemeKey = key;

        var barFill = BuildOpaqueThemedSurfaceBrush(palette, light);
        var barBorder = DetailBottomBarNormalBorder(theme);
        var barBorderThickness = new Thickness(theme == Models.TileTheme.PopComic ? 2 : 1);
        var barRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var triggerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 7));
        var keycapRadius = new CornerRadius(ThemeKeycapRadius(theme));
        var hintFont = GameThemeVisuals.HintFont(theme);

        PreviousDetailCard.Background = barFill;
        PreviousDetailCard.BorderBrush = barBorder;
        PreviousDetailCard.BorderThickness = barBorderThickness;
        PreviousDetailCard.Foreground = LauncherPageTheme.Ink;
        PreviousDetailCard.CornerRadius = triggerRadius;
        PreviousDetailCard.FontFamily = hintFont;
        if (PreviousDetailLabel is not null)
        {
            PreviousDetailLabel.Foreground = LauncherPageTheme.Ink;
            PreviousDetailLabel.FontFamily = hintFont;
        }
        if (PreviousDetailArrow is not null) PreviousDetailArrow.Foreground = LauncherPageTheme.Ink;

        NextDetailCard.Background = barFill;
        NextDetailCard.BorderBrush = barBorder;
        NextDetailCard.BorderThickness = barBorderThickness;
        NextDetailCard.Foreground = LauncherPageTheme.Ink;
        NextDetailCard.CornerRadius = triggerRadius;
        NextDetailCard.FontFamily = hintFont;
        if (NextDetailLabel is not null)
        {
            NextDetailLabel.Foreground = LauncherPageTheme.Ink;
            NextDetailLabel.FontFamily = hintFont;
        }
        if (NextDetailArrow is not null) NextDetailArrow.Foreground = LauncherPageTheme.Ink;

        DetailActionHintBar.Background = barFill;
        DetailActionHintBar.BorderBrush = _statusToastActive
            ? (_statusIsWarning ? LauncherPageTheme.Warning : LauncherPageTheme.AccentBorder)
            : barBorder;
        DetailActionHintBar.BorderThickness = barBorderThickness;
        DetailActionHintBar.CornerRadius = barRadius;
        if (DetailHintTopSheen is not null)
        {
            DetailHintTopSheen.Visibility = light || theme is Models.TileTheme.PixelArcade ? Visibility.Collapsed : Visibility.Visible;
            DetailHintTopSheen.Background = BuildThemedTopSheenBrush(theme);
        }

        DetailHintKeyA.CornerRadius = keycapRadius;
        DetailHintKeyB.CornerRadius = keycapRadius;
        if (DetailHintKeyHome is not null) DetailHintKeyHome.CornerRadius = keycapRadius;
        DetailHintKeyTextA.FontFamily = hintFont;
        DetailHintKeyTextB.FontFamily = hintFont;
        DetailHintPrimaryAction.Foreground = LauncherPageTheme.Ink;
        DetailHintPrimaryAction.FontFamily = hintFont;
        DetailHintLabelB.Foreground = LauncherPageTheme.Ink;
        DetailHintLabelB.FontFamily = hintFont;
        if (DetailHintLabelHome is not null)
        {
            DetailHintLabelHome.Foreground = LauncherPageTheme.Ink;
            DetailHintLabelHome.FontFamily = hintFont;
        }
        if (DetailHintToastText is not null)
        {
            DetailHintToastText.Foreground = LauncherPageTheme.Ink;
            DetailHintToastText.FontFamily = hintFont;
        }
    }

    private void ShowDetailNavigationTemporarily()
    {
        _detailNavProtectUntilMs = Environment.TickCount64 + 650;
        SetDetailNavExpanded(true, animate: true, autoRetract: true);
    }

    /// <summary>
    /// 仅在左右 LT/RT 之间的中间区域平滑切换「扇形卡片」与「A/B 操作提示条」：
    /// 使用 WinUI GPU Composition Translation + Opacity 动画，保证弹出与缩回双向均有流畅过渡。
    /// </summary>
    private void SetDetailNavExpanded(bool expanded, bool animate = true, bool autoRetract = false)
    {
        if (expanded) _restoreDetailNavAfterToast = false;
        _detailNavRetractTimer?.Stop();
        if (expanded && autoRetract && !_detailCursorOnNavBar && !_detailNavHovered)
            _detailNavRetractTimer?.Start();

        var stateChanged = expanded != _detailNavExpanded;
        _detailNavExpanded = expanded;
        if (!expanded)
        {
            _detailNavHovered = false;
            foreach (var s in _detailSections) s.IsHovered = false;
        }
        DetailNavigation.IsHitTestVisible = expanded;
        DetailActionHintBar.IsHitTestVisible = !expanded;

        var navTargetY = expanded ? 0f : 60f;
        var navTargetOpacity = expanded ? 1f : 0f;
        var hintTargetY = expanded ? 36f : 0f;
        var hintTargetOpacity = expanded ? 0f : 1f;

        try
        {
            var navVisual = ElementCompositionPreview.GetElementVisual(DetailNavigation);
            var hintVisual = ElementCompositionPreview.GetElementVisual(DetailActionHintBar);

            if (!animate || !stateChanged || !UiSettings.AnimationsEnabled)
            {
                navVisual.StopAnimation("Translation");
                navVisual.StopAnimation("Opacity");
                hintVisual.StopAnimation("Translation");
                hintVisual.StopAnimation("Opacity");
                navVisual.Properties.InsertVector3("Translation", new Vector3(0f, navTargetY, 0f));
                navVisual.Opacity = navTargetOpacity;
                hintVisual.Properties.InsertVector3("Translation", new Vector3(0f, hintTargetY, 0f));
                hintVisual.Opacity = hintTargetOpacity;
                return;
            }

            var compositor = navVisual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));

            void AnimateSlideFade(Microsoft.UI.Composition.Visual visual, float y, float opacity, int ms)
            {
                var move = compositor.CreateVector3KeyFrameAnimation();
                move.Duration = TimeSpan.FromMilliseconds(ms);
                move.InsertKeyFrame(1.0f, new Vector3(0f, y, 0f), ease);

                var fade = compositor.CreateScalarKeyFrameAnimation();
                fade.Duration = TimeSpan.FromMilliseconds(ms);
                fade.InsertKeyFrame(1.0f, opacity, ease);

                visual.StartAnimation("Translation", move);
                visual.StartAnimation("Opacity", fade);
            }

            if (expanded)
            {
                // 提示条先快速滑出，扇形卡片紧随弹起
                AnimateSlideFade(hintVisual, hintTargetY, hintTargetOpacity, 180);
                AnimateSlideFade(navVisual, navTargetY, navTargetOpacity, 260);
            }
            else
            {
                // 扇形卡片平滑缩回下方，A/B 提示条自然滑入
                AnimateSlideFade(navVisual, navTargetY, navTargetOpacity, 240);
                AnimateSlideFade(hintVisual, hintTargetY, hintTargetOpacity, 240);
            }
        }
        catch { }
    }

    private void UpdateDetailActionHint(Control? target)
    {
        var label = target switch
        {
            Slider => "左右调节",
            RadioButton => "选择",
            ToggleButton => "切换",
            ToggleSwitch => "切换",
            ComboBox => "选择",
            TextBox => "编辑",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("刷新", StringComparison.Ordinal) => "刷新状态",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("开关", StringComparison.Ordinal) => "切换",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("一键注入", StringComparison.Ordinal) => "一键注入",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("已注入", StringComparison.Ordinal) => "重新注入",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && (name.Contains("超分引擎", StringComparison.Ordinal)
                    || name.Contains("帧生成倍数", StringComparison.Ordinal)
                    || name.Contains("帧率", StringComparison.Ordinal)) => "切换",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("一键存档", StringComparison.Ordinal) => "存档",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("还原", StringComparison.Ordinal) => "还原",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("删除", StringComparison.Ordinal) => "删除",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("触发修改器", StringComparison.Ordinal) => "触发热键",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("自动获取修改器", StringComparison.Ordinal) => "获取修改器",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("启动修改器", StringComparison.Ordinal) => "启动",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("关闭修改器", StringComparison.Ordinal) => "关闭",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("关闭游戏", StringComparison.Ordinal) => "关闭",
            Button button when AutomationProperties.GetName(button) == "暂停游戏" => "暂停",
            Button button when AutomationProperties.GetName(button) == "恢复游戏" => "恢复",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("开始游戏", StringComparison.Ordinal) => "启动",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && (name.Contains("编辑键位映射", StringComparison.Ordinal)
                    || name.Contains("配置键位映射", StringComparison.Ordinal)
                    || name.Contains("改键", StringComparison.Ordinal)) => "编辑映射",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("生效方式", StringComparison.Ordinal) => "切换",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("取消", StringComparison.Ordinal)
                && name.Contains("录入", StringComparison.Ordinal) => "取消录入",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("录入", StringComparison.Ordinal) => "录入",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("绑定输出", StringComparison.Ordinal) => "绑定",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("完成映射编辑", StringComparison.Ordinal) => "完成",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && (name.Contains("浏览 N 网 MOD", StringComparison.Ordinal)
                    || name.Contains("查看 MOD 详情", StringComparison.Ordinal)) => "浏览",
            Button button when AutomationProperties.GetName(button) is { Length: > 0 } name
                && name.Contains("下载", StringComparison.Ordinal) => "下载",
            _ => "打开"
        };
        DetailHintPrimaryAction.Text = label;
        UpdateDetailBackHint();
    }

    private bool IsDetailInSubView =>
        _game is not null && (
            (CurrentDetailCardId == GameLibraryCardIds.Save && _saveSettingsOpen)
            || (CurrentDetailCardId == GameLibraryCardIds.OptiScaler && _optiSettingsOpen)
            || (CurrentDetailCardId == GameLibraryCardIds.Display && _displayLosslessSettingsOpen)
            || (CurrentDetailCardId == GameLibraryCardIds.GamepadMap && _gamepadMapEditorOpen)
            || (CurrentDetailCardId == GameLibraryCardIds.Mod && IsModInSubView));

    private void UpdateDetailBackHint()
    {
        var dismissDirect = _game is not null && (_heroGameRunning || IsBigScreenMode);
        if (DetailHintLabelB is not null)
            DetailHintLabelB.Text = dismissDirect && !IsDetailInSubView ? "隐藏" : "返回";
        if (DetailHintHomeGroup is not null)
            DetailHintHomeGroup.Visibility = dismissDirect ? Visibility.Collapsed : Visibility.Visible;
        if (DetailActionHintBar is not null)
            AutomationProperties.SetName(DetailActionHintBar,
                dismissDirect ? "当前页面操作提示，点击可隐藏卡包" : "当前页面操作提示，点击可返回主页");
    }

    private static SolidColorBrush DetailBottomBarNormalBorder(Models.TileTheme theme) =>
        theme is Models.TileTheme.Cyberpunk or Models.TileTheme.BlackGold or Models.TileTheme.RetroCrt or Models.TileTheme.PopComic
            or Models.TileTheme.CrimsonObsidian or Models.TileTheme.AuroraEmerald
            or Models.TileTheme.BigScreenPlayStation or Models.TileTheme.BigScreenXbox
            ? LauncherPageTheme.AccentBorder
            : LauncherPageTheme.Border;

    private void UpdateLibraryStatusVisibility()
    {
        var active = _statusToastActive && _statusMessage.Length > 0;
        var showingDetails = _game is not null;
        var glyph = _statusIsWarning ? "\uE7BA" : (_statusIsSuccess ? "\uE73E" : "\uE946");
        var iconBrush = _statusIsWarning ? LauncherPageTheme.Warning : LauncherPageTheme.Accent;
        var theme = SettingsService.Current.EffectiveTileTheme;
        var normalBorder = DetailBottomBarNormalBorder(theme);
        var toastBorder = _statusIsWarning ? LauncherPageTheme.Warning : LauncherPageTheme.AccentBorder;

        var showHomeToast = active && !showingDetails;
        if (LibraryHintKeysPanel is not null && LibraryHintToastPanel is not null)
        {
            LibraryHintKeysPanel.Visibility = showHomeToast ? Visibility.Collapsed : Visibility.Visible;
            LibraryHintToastPanel.Visibility = showHomeToast ? Visibility.Visible : Visibility.Collapsed;
            if (showHomeToast)
            {
                LibraryHintToastIcon.Glyph = glyph;
                LibraryHintToastIcon.Foreground = iconBrush;
                LibraryHintToastText.Text = _statusMessage;
            }
            if (LibraryHintBar is not null)
            {
                LibraryHintBar.BorderBrush = showHomeToast ? toastBorder : normalBorder;
                LibraryHintBar.Visibility = !showingDetails ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        var showDetailToast = active && showingDetails;
        if (DetailHintKeysPanel is not null && DetailHintToastPanel is not null)
        {
            DetailHintKeysPanel.Visibility = showDetailToast ? Visibility.Collapsed : Visibility.Visible;
            DetailHintToastPanel.Visibility = showDetailToast ? Visibility.Visible : Visibility.Collapsed;
            if (showDetailToast)
            {
                DetailHintToastIcon.Glyph = glyph;
                DetailHintToastIcon.Foreground = iconBrush;
                DetailHintToastText.Text = _statusMessage;
            }
            if (DetailActionHintBar is not null)
                DetailActionHintBar.BorderBrush = showDetailToast ? toastBorder : normalBorder;
        }
    }

    private void FocusDetailContent()
    {
        if (_detailSections.Length == 0) return;
        if (_deferSummonWork || _prewarmingGameDetail)
        {
            _pendingRevealDetailGlow = true;
            return;
        }
        var section = _detailSections[_detailSection];
        if (section.View.Content is not StackPanel body) return;
        if (section.View.VerticalOffset > 0.5)
            section.View.ChangeView(null, 0, null, disableAnimation: true);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_game is null || _deferSummonWork || _prewarmingGameDetail || _detailSections.Length == 0 || !ReferenceEquals(_detailSections[_detailSection], section) || !ReferenceEquals(section.View.Content, body)) return;
            var target = ResolveFirstDetailControl(section, body);
            if (target is not null) SetDetailCursor(target, scrollIntoView: true, isFirstRow: true);
        });
    }

    private static Control? ResolveFirstDetailControl(DetailSection section, StackPanel body)
    {
        if (section.PrimaryFocusTarget is { IsEnabled: true, Visibility: Visibility.Visible } primary)
            return primary;
        var rows = BuildDetailNavRows(body);
        if (rows.Count > 0 && rows[0].Count > 0)
            return rows[0][0].Control;
        return CollectDetailControls(body).FirstOrDefault();
    }

    /// <summary>切卡或进入详情页的合成动画落定后，再将选中光晕精准吸附到当前控件，杜绝动画中途漂移错位。</summary>
    private void RevealDetailGlowAfterTransition()
    {
        if (_game is null || IsDetailTransitionActive || _dialog is not null) return;
        if (_deferSummonWork || _prewarmingGameDetail)
        {
            _pendingRevealDetailGlow = true;
            return;
        }
        _pendingRevealDetailGlow = false;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            if (_game is null || _deferSummonWork || _prewarmingGameDetail || IsDetailTransitionActive || _dialog is not null || _detailSections.Length == 0) return;
            var activeSection = _detailSections[_detailSection];
            activeSection.View.UpdateLayout();
            if (_detailCursorOnNavBar)
            {
                LayoutDetailNavigation();
                _detailGlow?.Show(activeSection.NavigationCard);
                return;
            }
            if (_detailCursor is { IsLoaded: true, Visibility: Visibility.Visible } cursor)
            {
                ApplyDetailGlowVisual(cursor);
                return;
            }
            FocusDetailContent();
        });
    }

    /// <summary>详情页二维行感知手柄导航：支持跨行/同行到达主按钮、简介外链、横向单行新闻轨道与底部扇形卡片。</summary>
    private bool HandleDetailGamepad(GamepadButtons buttons)
    {
        if (IsModWebModalOpen)
        {
            if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
                CloseModWebModal(cancelled: true, userInitiated: true);
            return true;
        }
        if (_detailSections.Length == 0) return false;
        var section = _detailSections[_detailSection];
        if (section.View.Content is not StackPanel body) return false;

        // 正在展开的 ComboBox 下拉框优先拦截所有按键（方向上下切选项、A 确认收起、B 仅收起不退页）
        if (FindOpenComboBox(body) is { } openCombo)
            return HandleOpenComboGamepad(openCombo, buttons, inDialog: false);
        if (_modCategoryFlyoutOpen)
        {
            HandleModCategoryFlyoutGamepad(buttons);
            return true;
        }

        // 光标位于底部扇形导航卡片栏时：左右切页，上键回到本页最末一行控件，A 键进入当前页内容
        if (_detailCursorOnNavBar)
        {
            if (buttons.HasFlag(GamepadButtons.DPadLeft))
            {
                if (_detailSections.Length > 1)
                    SwitchDetailSection((_detailSection - 1 + _detailSections.Length) % _detailSections.Length, focusContent: false, direction: -1);
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.DPadRight))
            {
                if (_detailSections.Length > 1)
                    SwitchDetailSection((_detailSection + 1) % _detailSections.Length, focusContent: false, direction: 1);
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.A))
            {
                _detailCursorOnNavBar = false;
                SetDetailNavExpanded(false, animate: true);
                LayoutDetailNavigation();
                FocusDetailContent();
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.DPadUp))
            {
                _detailCursorOnNavBar = false;
                SetDetailNavExpanded(false, animate: true);
                LayoutDetailNavigation();
                var rows = BuildDetailNavRows(body);
                if (rows.Count > 0) SetDetailCursor(rows[^1][0].Control, scrollIntoView: true, isLastRow: true);
                return true;
            }
            return true;
        }

        if (buttons.HasFlag(GamepadButtons.A))
        {
            section.CachedNavRows = null;
            if (_detailNavExpanded) SetDetailNavExpanded(false, animate: true);
            var active = _detailCursor ?? (FocusManager.GetFocusedElement(XamlRoot) as Control);
            if (active is RadioButton radio)
            {
                if (radio.IsEnabled) radio.IsChecked = true;
                return true;
            }
            if (active is ToggleButton toggle)
            {
                if (toggle.IsEnabled) toggle.IsChecked = toggle.IsChecked != true;
                return true;
            }
            if (active is ToggleSwitch toggleSwitch)
            {
                if (toggleSwitch.IsEnabled)
                {
                    toggleSwitch.IsOn = !toggleSwitch.IsOn;
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
                }
                return true;
            }
            if (active is ComboBox combo)
            {
                combo.IsDropDownOpen = !combo.IsDropDownOpen;
                return true;
            }
            if (active is Slider { IsEnabled: true, Tag: Action sliderConfirm })
            {
                sliderConfirm();
                return true;
            }
            if (active is ButtonBase button && Invoke(button)) return true;
            if (active is TextBox textBox)
            {
                textBox.Focus(FocusState.Keyboard);
                return true;
            }
            if (active is PasswordBox passwordBox)
            {
                passwordBox.Focus(FocusState.Keyboard);
                return true;
            }
            return true;
        }

        var rowsList = GetOrBuildDetailNavRows(section, body);
        if (rowsList.Count == 0) return false;

        var (ri, ci) = LocateDetailCursor(rowsList);
        if (ri < 0)
        {
            if (_detailNavExpanded) SetDetailNavExpanded(false, animate: true);
            SetDetailCursor(rowsList[0][0].Control, scrollIntoView: true, isFirstRow: true);
            return true;
        }

        if (buttons.HasFlag(GamepadButtons.DPadUp))
        {
            if (_detailNavExpanded) SetDetailNavExpanded(false, animate: true);
            if (ri == 0)
            {
                section.View.ChangeView(null, 0, null);
                return true;
            }
            var targetRow = rowsList[ri - 1];
            SetDetailCursor(NearestInRow(targetRow, rowsList[ri][ci].X), scrollIntoView: true, isFirstRow: ri - 1 == 0);
            return true;
        }
        if (buttons.HasFlag(GamepadButtons.DPadDown))
        {
            if (ri == rowsList.Count - 1)
            {
                _detailCursorOnNavBar = true;
                SetDetailNavExpanded(true, animate: true, autoRetract: false);
                HighlightDetailNavBar();
                return true;
            }
            if (_detailNavExpanded) SetDetailNavExpanded(false, animate: true);
            var targetRow = rowsList[ri + 1];
            SetDetailCursor(NearestInRow(targetRow, rowsList[ri][ci].X), scrollIntoView: true, isLastRow: ri + 1 == rowsList.Count - 1);
            return true;
        }
        if (buttons.HasFlag(GamepadButtons.DPadLeft))
        {
            if (_detailNavExpanded) SetDetailNavExpanded(false, animate: true);
            if (_detailCursor is Slider slider)
            {
                StepDetailSlider(slider, -1);
                return true;
            }
            if (ci > 0) SetDetailCursor(rowsList[ri][ci - 1].Control, scrollIntoView: true, isFirstRow: ri == 0, isLastRow: ri == rowsList.Count - 1);
            return true;
        }
        if (buttons.HasFlag(GamepadButtons.DPadRight))
        {
            if (_detailNavExpanded) SetDetailNavExpanded(false, animate: true);
            if (_detailCursor is Slider slider)
            {
                StepDetailSlider(slider, 1);
                return true;
            }
            if (ci + 1 < rowsList[ri].Count) SetDetailCursor(rowsList[ri][ci + 1].Control, scrollIntoView: true, isFirstRow: ri == 0, isLastRow: ri == rowsList.Count - 1);
            return true;
        }
        return false;
    }

    private ComboBox? FindOpenComboBox(DependencyObject? preferredRoot = null)
    {
        if (XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is ComboBox { IsDropDownOpen: true } focusedCombo)
            return focusedCombo;
        if (_dialog is not null && _dialogCursor is ComboBox { IsDropDownOpen: true } dialogCombo)
            return dialogCombo;
        if (_dialog is null && _detailCursor is ComboBox { IsDropDownOpen: true } detailCombo)
            return detailCombo;

        DependencyObject? root = preferredRoot;
        if (root is null)
        {
            if (_dialog is not null)
                root = (DependencyObject?)_dialogBackgroundHost ?? _dialog;
            else if (_game is not null && _detailSections.Length > 0 && _detailSection >= 0 && _detailSection < _detailSections.Length)
                root = _detailSections[_detailSection].View.Content as DependencyObject;
            else
                root = this;
        }
        return FindOpenComboBoxRecursive(root);
    }

    private static ComboBox? FindOpenComboBoxRecursive(DependencyObject? node)
    {
        if (node is null) return null;
        if (node is UIElement { Visibility: Visibility.Collapsed }) return null;
        if (node is ComboBox combo)
            return combo.IsDropDownOpen ? combo : null;
        if (node is ScrollViewer sv)
            return FindOpenComboBoxRecursive(sv.Content as DependencyObject);
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var found = FindOpenComboBoxRecursive(VisualTreeHelper.GetChild(node, i));
            if (found is not null) return found;
        }
        return null;
    }

    private bool TryCloseOpenComboBox(DependencyObject? preferredRoot = null)
    {
        var openCombo = FindOpenComboBox(preferredRoot);
        if (openCombo is null) return false;
        CloseOpenComboAndRestoreFocus(openCombo, inDialog: _dialog is not null);
        return true;
    }

    private void AttachComboCloseGuard(ComboBox combo)
    {
        combo.DropDownClosed += (_, _) => _lastComboClosedTickMs = Environment.TickCount64;
    }

    private void CloseOpenComboAndRestoreFocus(ComboBox openCombo, bool inDialog)
    {
        _lastComboClosedTickMs = Environment.TickCount64;
        openCombo.IsDropDownOpen = false;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (inDialog && _dialog is not null && openCombo.IsLoaded)
                SetDialogCursor(openCombo, scrollIntoView: false);
            else if (!inDialog && _game is not null && openCombo.IsLoaded)
                SetDetailCursor(openCombo, scrollIntoView: false);
        });
    }

    private bool HandleOpenComboGamepad(ComboBox openCombo, GamepadButtons buttons, bool inDialog)
    {
        if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
        {
            CloseOpenComboAndRestoreFocus(openCombo, inDialog);
            return true;
        }
        if (buttons.HasFlag(GamepadButtons.A))
        {
            CloseOpenComboAndRestoreFocus(openCombo, inDialog);
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            return true;
        }
        if (buttons.HasFlag(GamepadButtons.DPadUp) || buttons.HasFlag(GamepadButtons.DPadDown))
        {
            if (openCombo.Items.Count > 0)
            {
                var step = buttons.HasFlag(GamepadButtons.DPadDown) ? 1 : -1;
                var current = openCombo.SelectedIndex < 0 ? 0 : openCombo.SelectedIndex;
                var next = Math.Clamp(current + step, 0, openCombo.Items.Count - 1);
                if (next != openCombo.SelectedIndex)
                    openCombo.SelectedIndex = next;
            }
            return true;
        }
        // 吞掉左右/肩键/其他按键，避免下拉框展开期间背后页面误切卡或误触发
        return true;
    }

    private void StepDetailSlider(Slider slider, int delta)
    {
        if (CurrentDetailCardId == GameLibraryCardIds.Performance && _activePerformanceControl is not null)
        {
            _activePerformanceControl.StepSlider(slider, delta);
            return;
        }
        if (CurrentDetailCardId == GameLibraryCardIds.Display && _displaySliderSteppers.TryGetValue(slider, out var stepper))
        {
            stepper(delta);
            return;
        }
        if (!slider.IsEnabled) return;
        var step = slider.StepFrequency > 0 ? slider.StepFrequency : (slider.SmallChange > 0 ? slider.SmallChange : 1.0);
        var next = Math.Clamp(Math.Round((slider.Value + delta * step) / step) * step, slider.Minimum, slider.Maximum);
        if (Math.Abs(next - slider.Value) > 0.0001)
        {
            slider.Value = next;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
        }
    }

    private void HighlightDetailNavBar(bool relayout = true)
    {
        var seq = ++_detailNavHighlightSeq;
        RestoreDetailCursorVisual();
        _detailCursor = null;
        FocusRing.HideCurrent(XamlRoot);
        if (relayout) LayoutDetailNavigation();
        if (IsDetailTransitionActive)
        {
            _detailGlow?.Hide();
            return;
        }
        var activeCard = _detailSections[_detailSection].NavigationCard;
        _detailGlow?.Show(activeCard);
        _ = Task.Delay(275).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
        {
            if (seq == _detailNavHighlightSeq && _detailCursorOnNavBar && _game is not null && !IsDetailTransitionActive)
                _detailGlow?.Refresh();
        }));
    }

    private void RestoreDetailCursorVisual()
    {
        _detailGlow?.Hide();
        if (_activeGlowSlider is not null)
        {
            _activeGlowSlider.ValueChanged -= OnActiveGlowSliderValueChanged;
            _activeGlowSlider = null;
        }
        SetHighlightedSaveCard(null);
        SetHighlightedMapRuleCard(null);
        if (_detailCursor is { } previous)
        {
            if (previous is not Slider)
            {
                AnimateFocusScale(previous, focused: false);
                if (RestControlBorders.TryGetValue(previous, out var rest))
                {
                    previous.BorderBrush = rest.BorderBrush;
                    previous.BorderThickness = rest.BorderThickness;
                }
            }
        }
        _activePerformanceControl?.SyncDualSelection(null);
    }

    private void OnActiveGlowSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!ReferenceEquals(_detailCursor, sender) || _detailCursorOnNavBar) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (ReferenceEquals(_detailCursor, sender) && !_detailCursorOnNavBar)
                _detailGlow?.Refresh();
        });
    }

    private static Thumb? FindSliderThumb(DependencyObject root)
    {
        if (root is Slider slider) slider.ApplyTemplate();
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Thumb thumb) return thumb;
            var nested = FindSliderThumb(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void SetDetailCursor(Control target, bool scrollIntoView, bool isFirstRow = false, bool isLastRow = false)
    {
        RestoreDetailCursorVisual();
        _detailCursorOnNavBar = false;
        _detailCursor = target;
        SyncHighlightedSaveCardFor(target);
        SyncHighlightedMapRuleCardFor(target);
        _activePerformanceControl?.SyncDualSelection(target);

        if (target is not Slider && !RestControlBorders.TryGetValue(target, out _))
            RestControlBorders.Add(target, new RestBorder(target.BorderBrush, target.BorderThickness));

        target.Focus(FocusState.Programmatic);
        if (target is not TextBox) FocusRing.HideCurrent(XamlRoot);

        var view = _detailSections[_detailSection].View;
        var scrolled = false;
        if (scrollIntoView)
        {
            ScrollHorizontalParentIntoView(target);
            var beforeOffset = view.VerticalOffset;
            if (isFirstRow)
            {
                if (beforeOffset > 0.5)
                {
                    view.ChangeView(null, 0, null, disableAnimation: true);
                    scrolled = true;
                }
            }
            else if (isLastRow)
            {
                var bottomOffset = Math.Max(0, view.ScrollableHeight);
                if (Math.Abs(bottomOffset - beforeOffset) > 0.5)
                {
                    view.ChangeView(null, bottomOffset, null, disableAnimation: true);
                    scrolled = true;
                }
            }
            else
            {
                SelectionGlow.ScrollIntoView(view, target, topMargin: 16, bottomMargin: DetailNavigation.Height + 20);
                // 滚动变更可能异步生效，先检查目标是否处于视口外以决定是否延后 1 帧亮光晕
                if (view.ViewportHeight > 0 && target.ActualHeight > 0 && target.IsLoaded && view.IsLoaded)
                {
                    try
                    {
                        var top = target.TransformToVisual(view).TransformPoint(new Point(0, 0)).Y;
                        scrolled = top < 16 || top + target.ActualHeight > view.ViewportHeight - (DetailNavigation.Height + 20);
                    }
                    catch { }
                }
            }
        }

        _detailGlow?.SetPageStyle(SettingsService.Current.EffectiveTileTheme);
        UpdateDetailActionHint(target);

        if (target is Slider slider)
        {
            _activeGlowSlider = slider;
            slider.ValueChanged += OnActiveGlowSliderValueChanged;
        }
        else
        {
            target.BorderBrush = LauncherPageTheme.Accent;
            if (target is HyperlinkButton)
                target.CornerRadius = new CornerRadius(6);
        }

        // 卡片切页或入场动画进行期间隐藏外部光晕层，待卡片完全落定后再精准贴合，防止选中框悬空位移
        if (IsDetailTransitionActive)
        {
            _detailGlow?.Hide();
            return;
        }

        if (scrolled)
        {
            _detailGlow?.Hide();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                if (ReferenceEquals(_detailCursor, target) && !_detailCursorOnNavBar && !IsDetailTransitionActive)
                    ApplyDetailGlowVisual(target);
            });
            return;
        }

        ApplyDetailGlowVisual(target);
    }

    private void ApplyDetailGlowVisual(Control target)
    {
        if (IsDetailTransitionActive || !ReferenceEquals(_detailCursor, target) || _detailCursorOnNavBar) return;
        _detailGlow?.SetPageStyle(SettingsService.Current.EffectiveTileTheme);

        if (target is Slider slider)
        {
            var thumb = FindSliderThumb(slider);
            if (thumb is not null)
            {
                var radius = Math.Max(10, Math.Max(thumb.ActualWidth, thumb.ActualHeight) / 2.0);
                _detailGlow?.Show(thumb, radius);
            }

            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!ReferenceEquals(_detailCursor, slider) || _detailCursorOnNavBar || IsDetailTransitionActive) return;
                var latestThumb = FindSliderThumb(slider);
                if (latestThumb is not null)
                {
                    var radius = Math.Max(10, Math.Max(latestThumb.ActualWidth, latestThumb.ActualHeight) / 2.0);
                    _detailGlow?.Show(latestThumb, radius);
                    _detailGlow?.Refresh();
                }
            });
            return;
        }

        _detailGlow?.Show(target);
        AnimateFocusScale(target, focused: true);

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (ReferenceEquals(_detailCursor, target) && !_detailCursorOnNavBar && !IsDetailTransitionActive)
                _detailGlow?.Refresh();
        });
    }

    /// <summary>GPU Composition 聚焦选中微动画（仅作用于紧凑按钮，大尺寸卡片保持 1:1 避免整页忽大忽小）。</summary>
    private static void AnimateFocusScale(UIElement element, bool focused, bool pulse = false)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            if (element is FrameworkElement fe && fe.ActualWidth > 0 && fe.ActualHeight > 0)
            {
                if (!pulse && (fe.ActualWidth > 200 || fe.ActualHeight > 80))
                {
                    if (visual.Scale != Vector3.One) visual.Scale = Vector3.One;
                    return;
                }
                visual.CenterPoint = new Vector3((float)(fe.ActualWidth / 2.0), (float)(fe.ActualHeight / 2.0), 0f);
            }
            if (!focused && !pulse && visual.Scale == Vector3.One) return;
            var compositor = visual.Compositor;
            var anim = compositor.CreateVector3KeyFrameAnimation();
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
            if (pulse)
            {
                anim.Duration = TimeSpan.FromMilliseconds(320);
                anim.InsertKeyFrame(0.00f, new Vector3(0.985f, 0.985f, 1f));
                anim.InsertKeyFrame(0.45f, new Vector3(1.022f, 1.022f, 1f), ease);
                anim.InsertKeyFrame(1.00f, new Vector3(1.010f, 1.010f, 1f), ease);
            }
            else if (focused)
            {
                anim.Duration = TimeSpan.FromMilliseconds(160);
                anim.InsertKeyFrame(0.55f, new Vector3(1.016f, 1.016f, 1f), ease);
                anim.InsertKeyFrame(1.00f, new Vector3(1.008f, 1.008f, 1f), ease);
            }
            else
            {
                anim.Duration = TimeSpan.FromMilliseconds(130);
                anim.InsertKeyFrame(1.00f, Vector3.One, ease);
            }
            visual.StartAnimation("Scale", anim);
        }
        catch { }
    }

    /// <summary>如果控件位于横向滚动容器（例如单行新闻轨道）内，自动将它平滑滚入水平可视区。</summary>
    private static void ScrollHorizontalParentIntoView(FrameworkElement target)
    {
        ScrollViewer? horizontal = null;
        for (var parent = VisualTreeHelper.GetParent(target); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollViewer sv && sv.HorizontalScrollMode != ScrollMode.Disabled)
            {
                horizontal = sv;
                break;
            }
        }
        if (horizontal is null || horizontal.ViewportWidth <= 0 || target.ActualWidth <= 0) return;
        try
        {
            var left = target.TransformToVisual(horizontal).TransformPoint(new Point(0, 0)).X;
            const double margin = 16;
            var delta = left < margin
                ? left - margin
                : Math.Max(0, left + target.ActualWidth - horizontal.ViewportWidth + margin);
            var next = Math.Clamp(horizontal.HorizontalOffset + delta, 0, horizontal.ScrollableWidth);
            if (Math.Abs(next - horizontal.HorizontalOffset) > 0.5)
                horizontal.ChangeView(next, null, null, disableAnimation: false);
        }
        catch { }
    }

    private static List<List<(Control Control, double X, double Y)>> GetOrBuildDetailNavRows(DetailSection section, StackPanel body)
    {
        var now = Environment.TickCount64;
        var w = body.ActualWidth;
        var h = body.ActualHeight;
        if (section.CachedNavRows is { Count: > 0 } cached
            && now - section.CachedNavAtMs <= 350
            && Math.Abs(section.CachedNavWidth - w) < 0.5
            && Math.Abs(section.CachedNavHeight - h) < 0.5)
        {
            return cached;
        }
        var built = BuildDetailNavRows(body);
        section.CachedNavRows = built;
        section.CachedNavWidth = w;
        section.CachedNavHeight = h;
        section.CachedNavAtMs = now;
        return built;
    }

    private static List<List<(Control Control, double X, double Y)>> BuildDetailNavRows(StackPanel body)
    {
        var controls = CollectDetailControls(body);
        var points = new List<(Control Control, double X, double Y)>();
        foreach (var control in controls)
        {
            if (control.ActualWidth <= 0 || control.ActualHeight <= 0) continue;
            try
            {
                var rect = control.TransformToVisual(body)
                    .TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
                points.Add((control, rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
            }
            catch { }
        }
        points.Sort((a, b) => a.Y.CompareTo(b.Y));

        var rows = new List<List<(Control Control, double X, double Y)>>();
        const double tolerance = 32;
        for (var i = 0; i < points.Count;)
        {
            var rowY = points[i].Y;
            var row = new List<(Control Control, double X, double Y)>();
            while (i < points.Count && points[i].Y - rowY <= tolerance) row.Add(points[i++]);
            row.Sort((a, b) => a.X.CompareTo(b.X));
            rows.Add(row);
        }
        return rows;
    }

    private (int Row, int Col) LocateDetailCursor(List<List<(Control Control, double X, double Y)>> rows)
    {
        var current = _detailCursor ?? (FocusManager.GetFocusedElement(XamlRoot) as Control);
        if (current is null) return (-1, -1);
        for (var r = 0; r < rows.Count; r++)
            for (var c = 0; c < rows[r].Count; c++)
                if (ReferenceEquals(rows[r][c].Control, current)) return (r, c);
        return (-1, -1);
    }

    private static Control NearestInRow(List<(Control Control, double X, double Y)> row, double targetX)
    {
        var best = row[0];
        var bestDist = Math.Abs(best.X - targetX);
        foreach (var item in row)
        {
            var dist = Math.Abs(item.X - targetX);
            if (dist < bestDist) { bestDist = dist; best = item; }
        }
        return best.Control;
    }

    private static List<Control> CollectDetailControls(DependencyObject root)
    {
        var list = new List<Control>();
        CollectRecursive(root, list);
        return list;

        static void CollectRecursive(DependencyObject node, List<Control> output)
        {
            if (node is UIElement { Visibility: Visibility.Collapsed }) return;
            if (node is FrameworkElement { Tag: "SkipDetailGamepadNav" }) return;
            if (node is ScrollViewer sv)
            {
                if (sv.Content is DependencyObject content) CollectRecursive(content, output);
                return;
            }
            if (node is ButtonBase or ComboBox or TextBox or PasswordBox or Slider or ToggleSwitch)
            {
                if (node is Control { IsEnabled: true, Visibility: Visibility.Visible } ctl)
                    output.Add(ctl);
                return;
            }
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
                CollectRecursive(VisualTreeHelper.GetChild(node, i), output);
        }
    }

    private void BeginCloseDetailContent()
    {
        _detailTransitionSeq++;
        ++_onlineProbeSeq;
        _builtGame = null;
        _pendingOverviewLoads = null;
        _pendingRevealDetailGlow = false;
        _detailViewTransitionActive = false;
        _detailCardTransitionActive = false;
        CancelNewsFetch();
        CancelAchievementsFetch();
        CancelMediaFetch();
        CancelInstallSizeFetch();
        ResetSaveViewState();
        ResetTrainerViewState();
        ResetOptiViewState();
        ResetDisplayViewState();
        ResetGamepadMapViewState();
        ResetModViewState();
        _activePerformanceControl?.SetActive(false);
        _activePerformanceControl = null;
        StopDetailRunStateMonitor();
        _heroStatusDot = null;
        _heroStatusText = null;
        _heroActionButton = null;
        _heroCloseButton = null;
        _heroCloseColumn = null;
        _heroActionGlyph = null;
        _heroActionLabel = null;
        _heroCloseGlyph = null;
        _heroCloseLabel = null;
        _heroGameRunning = false;
        _launchGraceUntilMs = 0;
        RestoreDetailCursorVisual();
        _detailCursor = null;
        _detailCursorOnNavBar = false;
        _detailGlow?.Hide();
        _detailNavigationMotion?.Stop();
        _detailNavigationMotion = null;
        _detailNavRetractTimer?.Stop();
        _restoreDetailNavAfterToast = false;
    }

    private void FinalizeClearDetailContent()
    {
        ++_detailBuildSeq;
        DetachCachedPerformanceControl();
        SetDetailNavExpanded(false, animate: false);
        foreach (var section in _detailSectionPool.Values)
        {
            section.IsBuilt = false;
            section.CachedNavRows = null;
            section.PrimaryFocusTarget = null;
            section.View.Content = null;
            section.View.Visibility = Visibility.Collapsed;
            section.View.IsHitTestVisible = true;
            ResetCardVisual(section.View);
        }
    }

    private void ClearDetailContent()
    {
        BeginCloseDetailContent();
        FinalizeClearDetailContent();
    }
}
