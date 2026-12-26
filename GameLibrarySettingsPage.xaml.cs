using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using System.Numerics;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace GameLocker;

/// <summary>
/// 仓库设置：呼出与停靠、卡包和单排可用卡片。
/// 可以横向浏览卡片、拖入或移出卡包，也可以用手柄选卡、加入和调序。
/// </summary>
public sealed partial class GameLibrarySettingsPage : Page, ISettingsGamepad
{
    private const double SummonTwoColMinWidth = 560;
    private const double DragStartThreshold = 7.0;
    private const string LockedCardPrompt = "群友专属，加群获取";
    private static readonly SolidColorBrush ClearBrush = new(Microsoft.UI.Colors.Transparent);
    private static readonly SolidColorBrush PocketRestStroke = new(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));
    private Brush _themedPocketRestStroke = PocketRestStroke;

    private enum NavItemKind
    {
        InlineRow,
        AccentButton,
        SubtleButton,
        SegmentRadio,
        RecordButton,
        PackCard,
        PoolCard
    }

    private enum NavZone
    {
        Top,
        CardPack,
        CardPool
    }

    private enum DragSource
    {
        None,
        Pack,
        Pool
    }

    private readonly record struct NavItem(
        Control Control,
        NavItemKind Kind,
        NavZone Zone,
        Action Activate,
        string? CardId = null,
        Brush? IdleBorder = null);

    private sealed class PackFanSlot(
        string cardId,
        Button button,
        CompositeTransform transform,
        Border removeBadge,
        Border reorderBadge,
        Brush idleBorder)
    {
        public string CardId { get; } = cardId;
        public Button Button { get; } = button;
        public CompositeTransform Transform { get; } = transform;
        public Border RemoveBadge { get; } = removeBadge;
        public Border ReorderBadge { get; } = reorderBadge;
        public Brush IdleBorder { get; } = idleBorder;
        public bool IsHovered { get; set; }
    }

    private sealed class PoolCardSlot(
        string cardId,
        Color accent,
        Button button,
        CompositeTransform transform,
        Border topShimmer,
        Border actionPill,
        Border cardInner,
        Brush idleBorder)
    {
        public string CardId { get; } = cardId;
        public Color Accent { get; } = accent;
        public Button Button { get; } = button;
        public CompositeTransform Transform { get; } = transform;
        public Border TopShimmer { get; } = topShimmer;
        public Border ActionPill { get; } = actionPill;
        public Border CardInner { get; } = cardInner;
        public Brush IdleBorder { get; } = idleBorder;
    }

    private readonly DispatcherTimer _captureTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly List<NavItem> _staticItems = [];
    private readonly List<NavItem> _items = [];
    private readonly List<PackFanSlot> _packSlots = [];
    private readonly List<PoolCardSlot> _poolSlots = [];
    private int _index;
    private double _poolCardWidth = 114;
    private double _poolCardHeight = 144;
    private bool _ready;
    private bool _refreshing;
    private bool _busy;
    private bool _waitingForRelease;
    private bool _gamepadConflict;
    private bool _stackCardAssembly;
    private double _showcaseColumnWidth;
    private GamepadButtons _combo;
    private int _liveKeyMods;
    private long _captureStartedAtMs;
    private SelectionGlow? _glow;

    // 手柄/键盘卡包内排序态
    private string? _reorderingCardId;

    // 触屏/鼠标拖拽态
    private DragSource _dragSource = DragSource.None;
    private string? _dragCardId;
    private uint _dragPointerId;
    private int _cardPointerGesture;
    private bool _cardPointerActionPending;
    private UIElement? _dragCaptureControl;
    private Point _dragStartPoint;
    private bool _isDragging;
    private bool _lockedDragPrompted;
    private bool _dragOverPack;
    private bool _dragOutsidePack;
    private Border? _dragRemoveBadge;
    private int _dragOriginPackIndex = -1;
    private int _dragCurrentPackIndex = -1;
    private int _dragInsertIndex = -1;
    private List<string>? _dragPreviewOrder;
    private Border? _dragGhost;
    private TextBlock? _dragGhostHint;

    public GameLibrarySettingsPage()
    {
        InitializeComponent();
        FocusRing.Attach(this);
        PreviewKeyDown += OnCapturePreviewKeyDown;
        PreviewKeyUp += OnCapturePreviewKeyUp;
        InitializeCardGallery();
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, themeBrush: LauncherPageTheme.Accent);

        RegisterStaticNavItem(EnabledRow, NavItemKind.InlineRow, () => ToggleSwitch(EnabledToggle));
        RegisterStaticNavItem(PauseRow, NavItemKind.InlineRow, ToggleGamePause);
        RegisterStaticNavItem(OpenButton, NavItemKind.AccentButton, OpenLibrary);
        RegisterStaticNavItem(EdgeRow, NavItemKind.InlineRow, () => ToggleSwitch(EdgeToggle));
        RegisterStaticNavItem(AutoSide, NavItemKind.SegmentRadio, () => SaveSide(GameLibrarySide.Automatic));
        RegisterStaticNavItem(LeftSide, NavItemKind.SegmentRadio, () => SaveSide(GameLibrarySide.Left));
        RegisterStaticNavItem(RightSide, NavItemKind.SegmentRadio, () => SaveSide(GameLibrarySide.Right));
        RegisterStaticNavItem(RecordPadButton, NavItemKind.RecordButton, BeginCapture);
        RegisterStaticNavItem(ClawAuthorize, NavItemKind.SubtleButton, AuthorizeClaw);
        RegisterStaticNavItem(ClearPadButton, NavItemKind.SubtleButton, ClearGamepadCombo);

        _captureTimer.Interval = TimeSpan.FromSeconds(8);
        _captureTimer.Tick += (_, _) => EndCapture("录制超时，原快捷键已保留。");
        MasterCard.SizeChanged += (_, args) =>
        {
            // 按卡片自身宽度收起快捷按钮文字，保留标题和开关。
            OpenButtonText.Text = args.NewSize.Width >= 330 ? "打开卡包" : "打开";
            OpenButtonText.Visibility = args.NewSize.Width >= 290 ? Visibility.Visible : Visibility.Collapsed;
        };
        ContentScroll.SizeChanged += (_, _) => LayoutCards();
        PackFanCanvas.SizeChanged += (_, _) => LayoutPackFanCards();
        PackPocketFront.SizeChanged += (_, _) => UpdatePackPocketGeometry();
        Loaded += (_, _) =>
        {
            Refresh();
            LayoutCards();
            UpdatePackPocketGeometry();
            LayoutPackFanCards();
            EnsureValidCursor();
            Focus(FocusState.Programmatic);
            FocusCurrent();
        };
    }

    private void RegisterStaticNavItem(Control control, NavItemKind kind, Action activate)
    {
        control.IsTabStop = false;
        control.AllowFocusOnInteraction = false;
        _staticItems.Add(new NavItem(control, kind, NavZone.Top, activate));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = true;
        _reorderingCardId = null;
        ConsumedBack = false;
        CancelActiveDrag();
        Refresh();
        LayoutCards();
        UpdatePackPocketGeometry();
        LayoutPackFanCards();
        EnsureValidCursor();
        Focus(FocusState.Programmatic);
        FocusCurrent();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        CancelPauseDialog();
        EndCapture();
        _reorderingCardId = null;
        ConsumedBack = false;
        StopGalleryAnimation();
        CancelActiveDrag();
        _ready = false;
        _glow?.Hide();
        base.OnNavigatedFrom(e);
    }

    /// <summary>绘制磨砂卡包前景袋身的 U 形指槽轮廓、底部氛围微光、斜向光泽与高光口沿。</summary>
    private void UpdatePackPocketGeometry()
    {
        if (PackPocketFront is null) return;
        var w = PackPocketFront.ActualWidth;
        var h = PackPocketFront.ActualHeight;
        if (w < 60 || h < 50) return;

        PackPocketShape.Data = BuildPocketGeometry(w, h, inset: 0.75);
        PackPocketTint.Data = BuildPocketGeometry(w, h, inset: 1.5);
        PackPocketSheen.Data = BuildPocketGeometry(w, h, inset: 1.5);
        PackPocketInnerFrame.Data = BuildPocketGeometry(w, h, inset: 5.5);
        PackPocketInnerLip.Data = BuildPocketTopLipGeometry(w, inset: 1.6);

        var accent = LauncherPageTheme.Accent.Color;
        PackPocketTint.Fill = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.12),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(0x00, accent.R, accent.G, accent.B), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(0x98, accent.R, accent.G, accent.B), Offset = 1 }
            }
        };
        PackPocketSheen.Fill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0.85, 0.75),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF), Offset = 0.36 },
                new GradientStop { Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Offset = 0.68 }
            }
        };
    }

    private void ApplyCardAssemblyTheme()
    {
        var settings = SettingsService.Current;
        var theme = settings.TileTheme;
        var palette = LauncherAppearance.HomeHints(settings);
        var light = LauncherAppearance.UsesLightPages(theme);
        var accent = LauncherPageTheme.Accent.Color;
        var stageRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 14));
        var innerRadius = new CornerRadius(Math.Max(0, stageRadius.TopLeft - 1));
        var stageBorderThickness = new Thickness(theme == TileTheme.PopComic ? 2 : 1);

        static Color MixColor(Color a, Color b, double t) => Color.FromArgb(
            0xFF,
            (byte)Math.Clamp(a.R * (1 - t) + b.R * t, 0, 255),
            (byte)Math.Clamp(a.G * (1 - t) + b.G * t, 0, 255),
            (byte)Math.Clamp(a.B * (1 - t) + b.B * t, 0, 255));

        var baseTop = Color.FromArgb(0xFF, palette.Top.R, palette.Top.G, palette.Top.B);
        var baseBottom = Color.FromArgb(0xFF, palette.Bottom.R, palette.Bottom.G, palette.Bottom.B);
        var stageMid = MixColor(baseTop, baseBottom, 0.56);
        var stageDeep = light ? MixColor(baseBottom, palette.Edge, 0.14) : MixColor(baseBottom, Microsoft.UI.Colors.Black, 0.24);

        var stageBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(light ? (byte)0xF2 : (byte)0xEC, baseTop.R, baseTop.G, baseTop.B), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(light ? (byte)0xF6 : (byte)0xF4, stageMid.R, stageMid.G, stageMid.B), Offset = 0.56 },
                new GradientStop { Color = Color.FromArgb(light ? (byte)0xFA : (byte)0xF8, stageDeep.R, stageDeep.G, stageDeep.B), Offset = 1 }
            }
        };

        if (PackStageCard is not null)
        {
            PackStageCard.Background = stageBrush;
            PackStageCard.CornerRadius = stageRadius;
            PackStageCard.BorderThickness = stageBorderThickness;
        }
        if (PackStageGlow is not null) PackStageGlow.CornerRadius = innerRadius;

        if (PoolShowcaseCard is not null)
        {
            PoolShowcaseCard.Background = stageBrush;
            PoolShowcaseCard.CornerRadius = stageRadius;
            PoolShowcaseCard.BorderThickness = stageBorderThickness;
        }

        if (PoolTrayBody is not null)
        {
            PoolTrayBody.BorderBrush = new SolidColorBrush(WithAlpha(palette.Edge, light ? (byte)0x8C : (byte)0x6E));
            var trayTop = light ? MixColor(baseBottom, palette.Edge, 0.18) : MixColor(baseTop, palette.Edge, 0.14);
            var trayBottom = light ? MixColor(baseBottom, palette.Edge, 0.32) : MixColor(baseBottom, Microsoft.UI.Colors.Black, 0.36);
            PoolTrayBody.Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xDC, trayTop.R, trayTop.G, trayTop.B), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xF2, trayBottom.R, trayBottom.G, trayBottom.B), Offset = 1 }
                }
            };
        }

        // 实体卡包背壁与前景袋身同步融入当前主题色系（浅色主题呈现温润纸革/银雾袋身，深色主题呈现对应主题装甲/曜石/终端质感）
        var pocketTop = light ? MixColor(baseTop, Microsoft.UI.Colors.White, 0.25) : MixColor(baseTop, Microsoft.UI.Colors.White, 0.10);
        var pocketMid = light ? MixColor(baseBottom, palette.Edge, 0.10) : stageMid;
        var pocketBottom = light ? MixColor(baseBottom, palette.Edge, 0.24) : stageDeep;

        if (PackBackShell is not null)
        {
            PackBackShell.CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 14));
            PackBackShell.BorderBrush = new SolidColorBrush(WithAlpha(palette.Edge, light ? (byte)0x96 : (byte)0x62));
            var shellTop = light ? MixColor(baseBottom, palette.Edge, 0.26) : MixColor(baseBottom, Microsoft.UI.Colors.Black, 0.44);
            var shellBottom = light ? MixColor(baseBottom, palette.Edge, 0.14) : MixColor(baseBottom, Microsoft.UI.Colors.Black, 0.26);
            PackBackShell.Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xF2, shellTop.R, shellTop.G, shellTop.B), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xF8, shellBottom.R, shellBottom.G, shellBottom.B), Offset = 1 }
                }
            };
        }

        _themedPocketRestStroke = new SolidColorBrush(theme == TileTheme.PopComic
            ? PopComicVisuals.Ink
            : WithAlpha(theme is TileTheme.BlackGold or TileTheme.Cyberpunk or TileTheme.RetroCrt
                or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald ? palette.Accent : palette.Edge, light ? (byte)0xB8 : (byte)0x8C));

        if (PackPocketShape is not null)
        {
            PackPocketShape.Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0.08, 0),
                EndPoint = new Point(0.92, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xF8, pocketTop.R, pocketTop.G, pocketTop.B), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xFA, pocketMid.R, pocketMid.G, pocketMid.B), Offset = 0.52 },
                    new GradientStop { Color = Color.FromArgb(0xFC, pocketBottom.R, pocketBottom.G, pocketBottom.B), Offset = 1 }
                }
            };
            PackPocketShape.Stroke = _themedPocketRestStroke;
            PackPocketShape.StrokeThickness = theme == TileTheme.PopComic ? 2.0 : 1.25;
        }
        if (PackPocketInnerFrame is not null)
            PackPocketInnerFrame.Stroke = new SolidColorBrush(WithAlpha(light ? palette.Ink : Microsoft.UI.Colors.White, light ? (byte)0x22 : (byte)0x24));
        if (PackPocketInnerLip is not null)
            PackPocketInnerLip.Stroke = new SolidColorBrush(WithAlpha(theme is TileTheme.BlackGold or TileTheme.Cyberpunk or TileTheme.RetroCrt
                or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald ? accent : (light ? palette.Edge : Microsoft.UI.Colors.White), light ? (byte)0x94 : (byte)0x76));

        if (PackBadgeIcon is not null)
        {
            PackBadgeIcon.CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 7));
            PackBadgeIcon.Background = LauncherPageTheme.AccentTint;
            PackBadgeIcon.BorderBrush = LauncherPageTheme.AccentBorder;
        }
        if (PackLogo is not null) PackLogo.Foreground = LauncherPageTheme.Accent;
        if (PackTitleText is not null)
        {
            PackTitleText.Foreground = LauncherPageTheme.Ink;
            PackTitleText.FontFamily = GameThemeVisuals.HeadingFont(theme);
        }
        if (PackCountText is not null) PackCountText.Foreground = LauncherPageTheme.MutedInk;
        if (PackFooterHint is not null) PackFooterHint.Foreground = LauncherPageTheme.MutedInk;

        var subtleBg = LauncherPageTheme.Surface;
        var subtleBorder = new SolidColorBrush(WithAlpha(palette.Edge, light ? (byte)0x68 : (byte)0x48));
        if (PackStageHintPill is not null) { PackStageHintPill.Background = subtleBg; PackStageHintPill.BorderBrush = subtleBorder; }
        if (PoolCountPill is not null) { PoolCountPill.Background = subtleBg; PoolCountPill.BorderBrush = subtleBorder; }

        if (PackStageFloorLine is not null)
        {
            PackStageFloorLine.Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = WithAlpha(accent, 0x00), Offset = 0 },
                    new GradientStop { Color = WithAlpha(accent, light ? (byte)0x84 : (byte)0xA4), Offset = 0.5 },
                    new GradientStop { Color = WithAlpha(accent, 0x00), Offset = 1 }
                }
            };
        }

        UpdatePackStageGlow(accent, intensity: 0x28);
        ResetPoolEmptyVisual();
    }

    private void UpdatePackStageGlow(Color tint, byte intensity)
    {
        if (PackStageGlow is null) return;
        PackStageGlow.Background = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.56),
            GradientOrigin = new Point(0.5, 0.48),
            RadiusX = 0.52,
            RadiusY = 0.68,
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(intensity, tint.R, tint.G, tint.B), Offset = 0 },
                new GradientStop { Color = Color.FromArgb((byte)(intensity / 3), tint.R, tint.G, tint.B), Offset = 0.52 },
                new GradientStop { Color = Color.FromArgb(0x00, tint.R, tint.G, tint.B), Offset = 1 }
            }
        };
    }

    private static PathGeometry BuildPocketGeometry(double width, double height, double inset)
    {
        var left = inset;
        var top = inset;
        var right = Math.Max(left + 20, width - inset);
        var bottom = Math.Max(top + 20, height - inset);
        var w = right - left;
        var cx = left + w / 2.0;

        var topCorner = Math.Min(7.0, w * 0.08);
        var bottomCorner = Math.Min(12.0, w * 0.12);
        var notchHalf = Math.Clamp(w * 0.21, 18.0, 40.0);
        var notchDepth = Math.Clamp(w * 0.085, 12, 24);
        var notchLeft = cx - notchHalf;
        var notchRight = cx + notchHalf;

        var figure = new PathFigure { StartPoint = new Point(left, top + topCorner), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(left + topCorner, top),
            Size = new Size(topCorner, topCorner),
            SweepDirection = SweepDirection.Clockwise
        });
        figure.Segments.Add(new LineSegment { Point = new Point(notchLeft, top) });
        figure.Segments.Add(new BezierSegment
        {
            Point1 = new Point(notchLeft + notchHalf * 0.34, top),
            Point2 = new Point(cx - notchHalf * 0.52, top + notchDepth),
            Point3 = new Point(cx, top + notchDepth)
        });
        figure.Segments.Add(new BezierSegment
        {
            Point1 = new Point(cx + notchHalf * 0.52, top + notchDepth),
            Point2 = new Point(notchRight - notchHalf * 0.34, top),
            Point3 = new Point(notchRight, top)
        });
        figure.Segments.Add(new LineSegment { Point = new Point(right - topCorner, top) });
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(right, top + topCorner),
            Size = new Size(topCorner, topCorner),
            SweepDirection = SweepDirection.Clockwise
        });
        figure.Segments.Add(new LineSegment { Point = new Point(right, bottom - bottomCorner) });
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(right - bottomCorner, bottom),
            Size = new Size(bottomCorner, bottomCorner),
            SweepDirection = SweepDirection.Clockwise
        });
        figure.Segments.Add(new LineSegment { Point = new Point(left + bottomCorner, bottom) });
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(left, bottom - bottomCorner),
            Size = new Size(bottomCorner, bottomCorner),
            SweepDirection = SweepDirection.Clockwise
        });

        var geo = new PathGeometry();
        geo.Figures.Add(figure);
        return geo;
    }

    /// <summary>仅勾勒卡包开口 U 形边缘的一条细微内描线，简约有层次。</summary>
    private static PathGeometry BuildPocketTopLipGeometry(double width, double inset)
    {
        var left = inset + 6;
        var right = Math.Max(left + 20, width - inset - 6);
        var top = inset;
        var w = width - inset * 2;
        var cx = width / 2.0;
        var notchHalf = Math.Clamp(w * 0.21, 18.0, 40.0);
        var notchDepth = Math.Clamp(w * 0.085, 12, 24) - 0.5;
        var notchLeft = cx - notchHalf;
        var notchRight = cx + notchHalf;

        var figure = new PathFigure { StartPoint = new Point(left, top), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new LineSegment { Point = new Point(notchLeft, top) });
        figure.Segments.Add(new BezierSegment
        {
            Point1 = new Point(notchLeft + notchHalf * 0.34, top),
            Point2 = new Point(cx - notchHalf * 0.52, top + notchDepth),
            Point3 = new Point(cx, top + notchDepth)
        });
        figure.Segments.Add(new BezierSegment
        {
            Point1 = new Point(cx + notchHalf * 0.52, top + notchDepth),
            Point2 = new Point(notchRight - notchHalf * 0.34, top),
            Point3 = new Point(notchRight, top)
        });
        figure.Segments.Add(new LineSegment { Point = new Point(right, top) });

        var geo = new PathGeometry();
        geo.Figures.Add(figure);
        return geo;
    }

    private static void LayoutCardPair(Grid grid, Border left, Border right, bool twoColumns)
    {
        grid.RowSpacing = twoColumns ? 0 : 8;
        Grid.SetColumnSpan(left, twoColumns ? 1 : 2);
        Grid.SetRow(right, twoColumns ? 0 : 1);
        Grid.SetColumn(right, twoColumns ? 1 : 0);
        Grid.SetColumnSpan(right, twoColumns ? 1 : 2);
    }

    /// <summary>按可用宽度调整设置列数和展台卡片大小。</summary>
    private void LayoutCards()
    {
        if (SummonGrid is null || ContentScroll is null) return;
        var avail = ContentScroll.ViewportWidth;
        if (avail <= 0) return;

        var summonTwo = avail >= SummonTwoColMinWidth;
        LayoutCardPair(MasterGrid, MasterCard, PauseCard, summonTwo);
        LayoutCardPair(SummonGrid, EdgeCard, GamepadCard, summonTwo);

        var usable = Math.Max(1, ContentScroll.ActualWidth - ContentScroll.Padding.Left - ContentScroll.Padding.Right);
        // 大窗口（Win 开始菜单模式 / 居中模式 / 全屏）采用左右结构，侧边栏等其他模式采用上下结构
        var preferSideBySide = SettingsService.Current.StartMenuMode || App.Main?.IsWideOverlay == true;
        var stacked = !preferSideBySide || usable < 520;
        LayoutCardAssembly(usable, stacked);
    }

    private void LayoutCardAssembly(double usable, bool stacked)
    {
        _stackCardAssembly = stacked;
        CardAssemblyGrid.ColumnSpacing = stacked ? 0 : 12;
        CardAssemblyGrid.RowSpacing = stacked ? 12 : 0;

        double leftColWidth;
        double rightColWidth;
        if (stacked)
        {
            AssemblyLeftCol.Width = new GridLength(1, GridUnitType.Star);
            AssemblyRightCol.Width = new GridLength(0);
            Grid.SetRow(PackStageCard, 0);
            Grid.SetColumn(PackStageCard, 0);
            Grid.SetColumnSpan(PackStageCard, 2);
            PackStageCard.VerticalAlignment = VerticalAlignment.Top;

            Grid.SetRow(PoolShowcaseCard, 1);
            Grid.SetColumn(PoolShowcaseCard, 0);
            Grid.SetColumnSpan(PoolShowcaseCard, 2);
            PoolShowcaseCard.VerticalAlignment = VerticalAlignment.Top;

            leftColWidth = usable;
            rightColWidth = usable;
        }
        else
        {
            leftColWidth = Math.Round(Math.Clamp(usable * 0.55, 340, 560));
            rightColWidth = Math.Max(220, usable - leftColWidth - 12);
            AssemblyLeftCol.Width = new GridLength(leftColWidth, GridUnitType.Pixel);
            AssemblyRightCol.Width = new GridLength(1, GridUnitType.Star);

            Grid.SetRow(PackStageCard, 0);
            Grid.SetColumn(PackStageCard, 0);
            Grid.SetColumnSpan(PackStageCard, 1);
            PackStageCard.VerticalAlignment = VerticalAlignment.Stretch;

            Grid.SetRow(PoolShowcaseCard, 0);
            Grid.SetColumn(PoolShowcaseCard, 1);
            Grid.SetColumnSpan(PoolShowcaseCard, 1);
            PoolShowcaseCard.VerticalAlignment = VerticalAlignment.Stretch;
        }
        _showcaseColumnWidth = rightColWidth;

        if (AssemblySectionHint is not null)
        {
            AssemblySectionHint.Text = stacked
                ? "上方卡包拖动调序或拖出 · 下方点按或上拖装入"
                : "左侧卡包拖动调序或拖出 · 右侧点按或拖入";
        }
        if (PoolEmptySubtitle is not null)
        {
            PoolEmptySubtitle.Text = stacked
                ? "从上方卡包拖出卡片即可放回展示台"
                : "从左侧卡包拖出卡片即可放回展示台";
        }
        if (PackStageHintPill is not null)
        {
            PackStageHintPill.Visibility = (stacked ? usable >= 360 : leftColWidth >= 306)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        PackContainer.Margin = new Thickness(0);
        var packInnerWidth = Math.Max(220, leftColWidth - 14);
        // 让设置页的实体卡包横向充分舒展拉长，方便直观预览与拖拽 6~7 张卡
        var packWidth = stacked
            ? Math.Min(packInnerWidth, Math.Clamp(usable * 0.90, 290, 560))
            : Math.Min(packInnerWidth, Math.Clamp(packInnerWidth * 0.97, 300, 520));
        packWidth = Math.Max(220, packWidth);
        PackContainer.Width = packWidth;
        PackContainer.Height = Math.Round(Math.Clamp(packWidth * 0.22 + 124, 186, 218));
        PackFanCanvas.Height = Math.Round(PackContainer.Height * 0.70);
        PackPocketFront.Height = Math.Round(PackContainer.Height * 0.50);
        if (PackDropShadow is not null) PackDropShadow.Width = Math.Round(packWidth * 0.92);
        if (PackStageFloorLine is not null) PackStageFloorLine.MaxWidth = Math.Round(packWidth * 0.96);

        var logoSize = Math.Clamp(packWidth * 0.085, 24, 32);
        PackBadgeIcon.Width = PackBadgeIcon.Height = logoSize;
        PackLogo.FontSize = logoSize * 0.50;
        PackBadgeIcon.Visibility = packWidth < 140 ? Visibility.Collapsed : Visibility.Visible;
        PackTitleText.FontSize = Math.Clamp(packWidth * 0.042, 13, 16);
        PackCountText.FontSize = Math.Clamp(packWidth * 0.032, 10.5, 12.5);
        PackFooterHint.FontSize = Math.Clamp(packWidth * 0.028, 9.5, 10.8);

        var poolInnerWidth = Math.Max(180, rightColWidth - 26);
        var gap = Math.Clamp(poolInnerWidth * 0.030, 10, 18);
        var targetWidth = stacked
            ? Math.Min(poolInnerWidth * 0.44, Math.Clamp(poolInnerWidth * 0.24 + 26, 108, 134))
            : Math.Min(poolInnerWidth * 0.42, Math.Clamp(poolInnerWidth * 0.27 + 16, 108, 134));
        var targetHeight = Math.Round(Math.Clamp(targetWidth * 1.24, 140, 162));

        _galleryGap = gap;
        _poolCardWidth = targetWidth;
        _poolCardHeight = targetHeight;
        ApplyPoolCardDimensions();
        UpdateGalleryShowcaseChrome();

        LayoutPackFanCards();
        UpdatePackPocketGeometry();
        _glow?.Refresh();
    }

    private void Refresh()
    {
        var settings = SettingsService.Current;
        _refreshing = true;
        try
        {
            var cardBorder = LauncherPageTheme.MaterialCardEdge ?? LauncherPageTheme.Border;
            MasterCard.BorderBrush = cardBorder;
            PauseCard.BorderBrush = cardBorder;
            EdgeCard.BorderBrush = cardBorder;
            GamepadCard.BorderBrush = cardBorder;
            PackStageCard.BorderBrush = cardBorder;
            PoolShowcaseCard.BorderBrush = cardBorder;
            ApplyCardAssemblyTheme();

            var position = App.Main?.GameLibraryDockPosition
                ?? GameLibrarySummonSettings.ResolveSide(settings.GameLibraryDockSide, settings.SidebarSide);
            var side = GameLibrarySummonSettings.SideName(position.Side);

            EnabledToggle.IsOn = settings.GameLibraryEnabled;
            EnabledDesc.Text = settings.GameLibraryEnabled ? $"停靠在{side}" : "管理游戏与快捷卡片";
            OpenButton.Visibility = settings.GameLibraryEnabled ? Visibility.Visible : Visibility.Collapsed;

            EdgeToggle.IsOn = settings.GameLibraryEdgeSummon;
            PauseToggle.IsOn = settings.PauseGameOnSummon;
            AutoSide.IsChecked = settings.GameLibraryDockSide == GameLibrarySide.Automatic;
            LeftSide.IsChecked = settings.GameLibraryDockSide == GameLibrarySide.Left;
            RightSide.IsChecked = settings.GameLibraryDockSide == GameLibrarySide.Right;
            UpdateSideVisuals();

            UpdateShortcutUi();

            EdgeText.Text = position.Conflict
                ? $"边缘冲突，请改为{side}或自动"
                : settings.GameLibraryEnabled && settings.GameLibraryEdgeSummon && App.Main?.GameLibraryEdgeAvailable == false
                    ? $"{side}边缘暂不可用，重开可重试"
                    : "从屏幕边缘向内滑动唤起";
            EdgeText.Foreground = position.Conflict ? LauncherPageTheme.Warning : LauncherPageTheme.MutedInk;

            RebuildCardPackSection(settings);
        }
        finally { _refreshing = false; }

        LayoutCards();
        EnsureValidCursor();
        if (_ready && IsLoaded && _items.Count > 0) UpdateCursor(_items[_index].Control);
    }

    private void RebuildCardPackSection(AppSettings settings)
    {
        var activeCards = GameLibraryCardCatalog.ResolveActiveCards(settings.GameLibraryCardPack);
        var orderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < activeCards.Count; i++) orderMap[activeCards[i].Id] = i + 1;

        if (_reorderingCardId is not null && !orderMap.ContainsKey(_reorderingCardId))
            _reorderingCardId = null;

        var canRemove = activeCards.Count > 1;
        PackCountText.Text = $"已装 {activeCards.Count} 张";
        if (PackStageCountBadge is not null)
            PackStageCountBadge.Text = $"{activeCards.Count} / {GameLibraryCardCatalog.PackableCount}";
        UpdatePackFooterText(canRemove);

        if (PackSlotPips is not null)
        {
            PackSlotPips.Children.Clear();
            foreach (var card in activeCards)
            {
                PackSlotPips.Children.Add(new Border
                {
                    Width = 7,
                    Height = 4,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(card.Accent),
                    Opacity = 0.92
                });
            }
        }

        PackFanCanvas.Children.Clear();
        _packSlots.Clear();
        for (var i = 0; i < activeCards.Count; i++)
        {
            var slot = CreatePackFanSlot(activeCards[i], canRemove);
            PackFanCanvas.Children.Add(slot.Button);
            _packSlots.Add(slot);
        }
        LayoutPackFanCards();

        StopGalleryAnimation();
        var selectedCard = _poolSlots.Count > 0 ? _poolSlots[Math.Clamp(_galleryIndex, 0, _poolSlots.Count - 1)].CardId : null;
        _poolSlots.Clear();
        PoolCardsPanel.Children.Clear();
        foreach (var card in GameLibraryCardCatalog.All)
        {
            if (orderMap.ContainsKey(card.Id)) continue;
            var slot = CreatePoolCardSlot(card);
            _poolSlots.Add(slot);
            PoolCardsPanel.Children.Add(slot.Button);
        }
        var selectedIndex = selectedCard is null ? -1 : _poolSlots.FindIndex(slot => slot.CardId == selectedCard);
        _galleryIndex = selectedIndex >= 0 ? selectedIndex : Math.Clamp(_galleryIndex, 0, Math.Max(0, _poolSlots.Count - 1));
        _galleryPosition = _galleryIndex;
        _galleryTarget = _galleryIndex;
        _galleryLastSwipeDir = 0;

        var hasPool = _poolSlots.Count > 0;
        PoolCardsPanel.Visibility = hasPool ? Visibility.Visible : Visibility.Collapsed;
        PoolCardTray.Visibility = hasPool ? Visibility.Visible : Visibility.Collapsed;
        PoolEmptyDropZone.Visibility = hasPool ? Visibility.Collapsed : Visibility.Visible;
        RebuildGalleryDots();
        ApplyPoolCardDimensions();
        UpdateGallerySelection();

        // 重建顶部设置、卡包与卡片区的手柄导航顺序
        _items.Clear();
        _items.AddRange(_staticItems);
        foreach (var slot in _packSlots)
        {
            var id = slot.CardId;
            _items.Add(new NavItem(slot.Button, NavItemKind.PackCard, NavZone.CardPack,
                () => ToggleReorderMode(id), id, slot.IdleBorder));
        }
        foreach (var slot in _poolSlots)
        {
            var id = slot.CardId;
            _items.Add(new NavItem(slot.Button, NavItemKind.PoolCard, NavZone.CardPool,
                () => AddCardToPack(id), id, slot.IdleBorder));
        }
    }

    private void UpdatePackFooterText(bool canRemove)
    {
        if (_reorderingCardId is not null)
        {
            const string text = "◀ ▶ 调序 · A 确认 · X 移出";
            PackFooterHint.Text = text;
            PackFooterHint.Foreground = LauncherPageTheme.Accent;
            if (PackStageHintText is not null)
            {
                PackStageHintText.Text = text;
                PackStageHintText.Foreground = LauncherPageTheme.Accent;
            }
        }
        else
        {
            var text = canRemove ? "拖动调序 · 拖出移出" : "至少保留 1 张卡片";
            PackFooterHint.Text = text;
            PackFooterHint.Foreground = LauncherPageTheme.MutedInk;
            if (PackStageHintText is not null)
            {
                PackStageHintText.Text = text;
                PackStageHintText.Foreground = LauncherPageTheme.MutedInk;
            }
        }
    }

    /// <summary>按顺序排布卡包内扇形卡片；支持拖拽实时腾位与手柄选中上抽。</summary>
    private void LayoutPackFanCards()
    {
        if (PackFanCanvas is null || _packSlots.Count == 0) return;
        var width = PackFanCanvas.ActualWidth;
        if (width <= 0)
            width = PackContainer.Width - 8;

        var orderedSlots = GetDisplayOrderedPackSlots();
        var hidingDraggedOut = _isDragging && _dragSource == DragSource.Pack && _dragOutsidePack;
        var visibleCount = hidingDraggedOut ? Math.Max(0, orderedSlots.Count - 1) : orderedSlots.Count;
        var previewExtraSlot = _isDragging && _dragSource == DragSource.Pool && _dragOverPack && _dragInsertIndex >= 0;
        var visualCount = Math.Max(1, previewExtraSlot ? visibleCount + 1 : visibleCount);

        var widthRatio = visualCount switch { <= 2 => 0.34, <= 4 => 0.30, _ => 0.27 };
        var cardWidth = Math.Clamp(width * widthRatio, 58, 126);
        var cardHeight = Math.Round(cardWidth * 1.32);
        var center = (visualCount - 1) / 2.0;
        var maxTilt = visualCount switch { 1 => 0.0, 2 => 3.5, 3 => 5.0, _ => 6.0 };
        var usable = Math.Max(cardWidth, width - 16);
        var intervals = Math.Max(0, visualCount - 1);
        var spacing = intervals > 0 ? Math.Clamp((usable - cardWidth) / intervals, 10, cardWidth * 0.88) : 0;
        var totalSpan = cardWidth + spacing * intervals;
        var firstLeft = (width - totalSpan) / 2.0;
        var restTop = Math.Clamp(PackContainer.Height * 0.11, 16, 28);

        var focusedControl = _ready && _index >= 0 && _index < _items.Count ? _items[_index].Control : null;

        var placedIndex = 0;
        for (var i = 0; i < orderedSlots.Count; i++)
        {
            var slot = orderedSlots[i];
            var isDraggedSelf = _isDragging && _dragSource == DragSource.Pack &&
                string.Equals(slot.CardId, _dragCardId, StringComparison.OrdinalIgnoreCase);

            // 拖离卡片时原地彻底隐藏（Opacity=0 保持指针捕获不中断）
            if (isDraggedSelf)
            {
                slot.Button.Opacity = 0;
                slot.ReorderBadge.Visibility = Visibility.Collapsed;
                slot.RemoveBadge.Opacity = 0;
                slot.RemoveBadge.IsHitTestVisible = false;
                if (!hidingDraggedOut) placedIndex++;
                continue;
            }

            var visualIndex = previewExtraSlot && placedIndex >= _dragInsertIndex ? placedIndex + 1 : placedIndex;
            placedIndex++;

            var isReordering = string.Equals(slot.CardId, _reorderingCardId, StringComparison.OrdinalIgnoreCase);
            var isFocused = ReferenceEquals(slot.Button, focusedControl);
            var active = isReordering || slot.IsHovered || isFocused;

            var offsetNorm = center > 0 ? (visualIndex - center) / center : 0.0;
            var angle = active ? 0.0 : offsetNorm * maxTilt;
            var arcDrop = offsetNorm * offsetNorm * (visualCount <= 2 ? 2.5 : 5.5);
            var lift = isReordering ? -20.0 : active ? -15.0 : 0.0;
            var scale = isReordering ? 1.07 : active ? 1.04 : 1.0;

            slot.Button.Width = cardWidth;
            slot.Button.Height = cardHeight;
            slot.Button.Opacity = 1.0;
            Canvas.SetLeft(slot.Button, firstLeft + visualIndex * spacing);
            Canvas.SetTop(slot.Button, restTop + arcDrop);
            Canvas.SetZIndex(slot.Button, isReordering ? 80 : active ? 60 : 10 + i);

            slot.Transform.Rotation = angle;
            slot.Transform.TranslateY = lift;
            slot.Transform.ScaleX = scale;
            slot.Transform.ScaleY = scale;

            slot.ReorderBadge.Visibility = isReordering ? Visibility.Visible : Visibility.Collapsed;
            slot.RemoveBadge.Opacity = !isReordering && slot.IsHovered ? 0.94 : 0.0;
            slot.RemoveBadge.IsHitTestVisible = slot.RemoveBadge.Opacity > 0.5;
        }
    }

    private List<PackFanSlot> GetDisplayOrderedPackSlots()
    {
        if (!_isDragging || _dragSource != DragSource.Pack || _dragPreviewOrder is null)
            return _packSlots;

        var byId = new Dictionary<string, PackFanSlot>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in _packSlots) byId[slot.CardId] = slot;

        var ordered = new List<PackFanSlot>(_packSlots.Count);
        foreach (var id in _dragPreviewOrder)
            if (byId.TryGetValue(id, out var slot)) ordered.Add(slot);
        foreach (var slot in _packSlots)
            if (!ordered.Contains(slot)) ordered.Add(slot);
        return ordered;
    }

    private void ApplyPoolCardDimensions()
    {
        if (PoolCardsPanel is null) return;
        foreach (var slot in _poolSlots)
        {
            slot.Button.Width = _poolCardWidth;
            slot.Button.Height = _poolCardHeight;
        }
        var cardStageHeight = Math.Round(Math.Clamp(_poolCardHeight * 1.15 + 26, 184, 214));
        if (!_stackCardAssembly)
        {
            var packSynced = Math.Round(Math.Max(186, PackContainer.Height + 6));
            PoolStage.Height = Math.Max(cardStageHeight, packSynced);
        }
        else
        {
            PoolStage.Height = _poolSlots.Count > 0 ? cardStageHeight : 118;
        }
        LayoutCardGallery();
    }

    /// <summary>生成融合当前主题底色与卡片专属色晕的质感卡面渐变。</summary>
    private static LinearGradientBrush CreateAtmosphericCardBrush(Color accent, bool inPack)
    {
        var settings = SettingsService.Current;
        var palette = LauncherAppearance.HomeHints(settings);
        var light = LauncherAppearance.UsesLightPages(settings.TileTheme);
        var mix = inPack ? 0.26 : 0.19;

        Color Blend(Color baseColor, double m) => Color.FromArgb(
            0xF6,
            (byte)Math.Clamp(baseColor.R * (1 - m) + accent.R * m, 0, 255),
            (byte)Math.Clamp(baseColor.G * (1 - m) + accent.G * m, 0, 255),
            (byte)Math.Clamp(baseColor.B * (1 - m) + accent.B * m, 0, 255));

        // 实体卡片自身维持深色高反差收藏卡面，但底色向当前主题靠拢（不再一刀切灰炭色）
        var topBase = light ? Color.FromArgb(0xFF, 0x2B, 0x33, 0x42) : Color.FromArgb(0xFF, palette.Top.R, palette.Top.G, palette.Top.B);
        var bottomBase = light ? Color.FromArgb(0xFF, 0x1A, 0x21, 0x2E) : Color.FromArgb(0xFF, palette.Bottom.R, palette.Bottom.G, palette.Bottom.B);
        var midBase = Color.FromArgb(0xFF,
            (byte)((topBase.R + bottomBase.R) / 2),
            (byte)((topBase.G + bottomBase.G) / 2),
            (byte)((topBase.B + bottomBase.B) / 2));

        return new LinearGradientBrush
        {
            StartPoint = new Point(0.08, 0),
            EndPoint = new Point(0.92, 1),
            GradientStops =
            {
                new GradientStop { Color = Blend(topBase, mix * 0.45), Offset = 0 },
                new GradientStop { Color = Blend(midBase, mix * 0.65), Offset = 0.52 },
                new GradientStop { Color = Blend(bottomBase, mix), Offset = 1 }
            }
        };
    }

    /// <summary>生成卡片外缘的细腻斜向磨砂高光描边。</summary>
    private static LinearGradientBrush CreateFrostedBorderBrush(Color accent, bool inPack) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 1),
        GradientStops =
        {
            new GradientStop { Color = Color.FromArgb(inPack ? (byte)0x52 : (byte)0x3E, 0xFF, 0xFF, 0xFF), Offset = 0 },
            new GradientStop { Color = WithAlpha(accent, inPack ? (byte)0x66 : (byte)0x30), Offset = 1 }
        }
    };

    private PackFanSlot CreatePackFanSlot(GameLibraryCardDefinition card, bool canRemove)
    {
        var accentBrush = new SolidColorBrush(card.Accent);
        var idleBorder = CreateFrostedBorderBrush(card.Accent, inPack: true);
        var whiteInk = new SolidColorBrush(Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFC));

        var face = new Grid { CornerRadius = new CornerRadius(8) };

        // 顶部柔和主题彩条（6 张卡叠放时每张卡的色标一目了然）
        face.Children.Add(new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.25),
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = WithAlpha(card.Accent, 0x22), Offset = 0 },
                    new GradientStop { Color = card.Accent, Offset = 0.45 },
                    new GradientStop { Color = WithAlpha(card.Accent, 0x18), Offset = 1 }
                }
            }
        });

        // 左上角细腻覆膜反光
        face.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0.85, 0.55),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Offset = 0.52 }
                }
            }
        });

        // 右下角大号极淡水印（呼应主页抽屉卡质感）
        face.Children.Add(new FontIcon
        {
            Glyph = card.Glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 44,
            Foreground = whiteInk,
            Opacity = 0.08,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -6, -8),
            IsHitTestVisible = false
        });

        // 细腻内框线
        face.Children.Add(new Border
        {
            Margin = new Thickness(3.5),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false
        });

        var content = new Grid { Padding = new Thickness(6, 7, 5, 6) };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 露在卡包口正上方的卡头（精致色标图标胶囊 + 清晰白字卡名 + 悬停删除 pip）
        var topRow = new Grid { ColumnSpacing = 5 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        topRow.Children.Add(new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(WithAlpha(card.Accent, 0x2E)),
            BorderBrush = new SolidColorBrush(WithAlpha(card.Accent, 0x7A)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = new FontIcon
            {
                Glyph = card.Glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 10,
                Foreground = accentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        var title = new TextBlock
        {
            Text = card.Title,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = whiteInk,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false
        };
        Grid.SetColumn(title, 1);
        topRow.Children.Add(title);

        var removeBadge = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0x90, 0x10, 0x13, 0x1A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Opacity = 0,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = "\uE711",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 7.5,
                Foreground = whiteInk,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(removeBadge, 2);
        topRow.Children.Add(removeBadge);
        content.Children.Add(topRow);

        // 手柄排序中提示胶囊
        var reorderBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 2, 6, 2),
            Background = LauncherPageTheme.Accent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "◀ 排序 ▶",
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.OnAccent
            }
        };
        Grid.SetRow(reorderBadge, 1);
        content.Children.Add(reorderBadge);

        face.Children.Add(content);

        var transform = new CompositeTransform();
        var button = new Button
        {
            Style = (Style)Resources["PackFanCardButtonStyle"],
            Background = CreateAtmosphericCardBrush(card.Accent, inPack: true),
            BorderBrush = idleBorder,
            Content = face,
            RenderTransform = transform,
            RenderTransformOrigin = new Point(0.5, 1),
            ManipulationMode = ManipulationModes.None,
            Tag = card.Id
        };
        AutomationProperties.SetName(button, $"卡包中的卡片：{card.Title}，拖动可排序，按 A 排序，按 X 移出");
        ToolTipService.SetToolTip(button, canRemove ? $"左右拖动排序，拖出卡包或按 X 移出「{card.Title}」" : "卡包中至少保留 1 张卡片");

        var slot = new PackFanSlot(card.Id, button, transform, removeBadge, reorderBadge, idleBorder);
        button.PointerEntered += (_, _) =>
        {
            slot.IsHovered = true;
            LayoutPackFanCards();
        };
        button.PointerExited += (_, _) =>
        {
            slot.IsHovered = false;
            LayoutPackFanCards();
        };
        button.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, e) => OnCardPointerPressed(button, card.Id, DragSource.Pack, e, removeBadge)), handledEventsToo: true);
        button.AddHandler(UIElement.PointerMovedEvent,
            new PointerEventHandler((_, e) => OnCardPointerMoved(e)), handledEventsToo: true);
        button.AddHandler(UIElement.PointerReleasedEvent,
            new PointerEventHandler((_, e) => OnCardPointerReleased(e)), handledEventsToo: true);
        button.AddHandler(UIElement.PointerCanceledEvent,
            new PointerEventHandler((_, e) => OnCardPointerInterrupted(button, e)), handledEventsToo: true);
        button.PointerCaptureLost += (_, e) => OnCardPointerInterrupted(button, e);
        return slot;
    }

    private PoolCardSlot CreatePoolCardSlot(GameLibraryCardDefinition card)
    {
        var isLocked = GameLibraryCardCatalog.IsCardLocked(card);
        Brush outline = isLocked
            ? new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF))
            : CreateFrostedBorderBrush(card.Accent, inPack: true);
        var accentBrush = new SolidColorBrush(card.Accent);
        var lockedAccent = Color.FromArgb(0xFF, 0xE2, 0xE8, 0xF0);
        var lockedAccentBrush = new SolidColorBrush(lockedAccent);
        var ink = new SolidColorBrush(Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFC));
        var muted = new SolidColorBrush(Color.FromArgb(0xC2, 0xD4, 0xDE, 0xEC));

        var cardSurface = new Grid { CornerRadius = new CornerRadius(11) };

        // 柔和径向氛围底光
        cardSurface.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(11),
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.22),
                GradientOrigin = new Point(0.5, 0.16),
                RadiusX = 0.72,
                RadiusY = 0.62,
                GradientStops =
                {
                    new GradientStop { Color = WithAlpha(card.Accent, isLocked ? (byte)0x14 : (byte)0x2A), Offset = 0 },
                    new GradientStop { Color = WithAlpha(card.Accent, 0x00), Offset = 1 }
                }
            }
        });

        // 细腻斜向覆膜反光
        cardSurface.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(11),
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0.85, 0.55),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(isLocked ? (byte)0x12 : (byte)0x20, 0xFF, 0xFF, 0xFF), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Offset = 0.50 }
                }
            }
        });

        // 右下角大号低透明度水印，呼应展示卡片质感
        cardSurface.Children.Add(new FontIcon
        {
            Glyph = isLocked ? "\uE72E" : card.Glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 52,
            Foreground = ink,
            Opacity = isLocked ? 0.08 : 0.07,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -6, -8),
            IsHitTestVisible = false
        });

        // 细腻内框描线
        cardSurface.Children.Add(new Border
        {
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false
        });

        // 顶部主题色微光沿（居中主卡时更亮）
        var topShimmer = new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.25),
            Margin = new Thickness(18, 0, 18, 0),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = WithAlpha(isLocked ? lockedAccent : card.Accent, 0x00), Offset = 0 },
                    new GradientStop { Color = isLocked ? WithAlpha(lockedAccent, 0x88) : card.Accent, Offset = 0.5 },
                    new GradientStop { Color = WithAlpha(isLocked ? lockedAccent : card.Accent, 0x00), Offset = 1 }
                }
            }
        };
        cardSurface.Children.Add(topShimmer);

        var badge = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = isLocked ? 0.52 : 1.0,
            Background = new SolidColorBrush(WithAlpha(card.Accent, isLocked ? (byte)0x18 : (byte)0x28)),
            BorderBrush = new SolidColorBrush(WithAlpha(card.Accent, isLocked ? (byte)0x48 : (byte)0x7A)),
            BorderThickness = new Thickness(1),
            Child = new FontIcon
            {
                Glyph = card.Glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 17,
                Foreground = accentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        Border actionPill;
        if (isLocked)
        {
            actionPill = new Border
            {
                Padding = new Thickness(7, 2.5, 7, 2.5),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x0F, 0x14, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children =
                    {
                        new FontIcon
                        {
                            Glyph = "\uE72E",
                            FontFamily = new FontFamily("Segoe MDL2 Assets"),
                            FontSize = 9.5,
                            Foreground = lockedAccentBrush,
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = "群友专属",
                            FontSize = 9.2,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = lockedAccentBrush,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
        }
        else
        {
            actionPill = new Border
            {
                Padding = new Thickness(8, 2, 8, 2),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = new SolidColorBrush(WithAlpha(card.Accent, card.ComingSoon ? (byte)0x1E : (byte)0x2C)),
                BorderBrush = new SolidColorBrush(WithAlpha(card.Accent, card.ComingSoon ? (byte)0x55 : (byte)0x70)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = card.ComingSoon ? "敬请期待" : "+ 装入卡包",
                    FontSize = 9.2,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accentBrush
                }
            };
        }

        var innerGrid = new Grid
        {
            RowSpacing = 4,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        innerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        innerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        innerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(badge, 0);
        innerGrid.Children.Add(badge);

        var textStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = isLocked ? 0.56 : 1.0,
            Children =
            {
                new TextBlock
                {
                    Text = card.Title,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ink,
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                new TextBlock
                {
                    Text = card.Description,
                    FontSize = 9.2,
                    LineHeight = 12,
                    Foreground = muted,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.WrapWholeWords,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 2
                }
            }
        };
        Grid.SetRow(textStack, 1);
        innerGrid.Children.Add(textStack);

        Grid.SetRow(actionPill, 2);
        innerGrid.Children.Add(actionPill);

        var cardInner = new Border
        {
            Padding = new Thickness(8, 10, 8, 8),
            Child = innerGrid
        };
        if (isLocked)
        {
            // 锁定态半透明暗色覆层垫在内容下方，确保「群友专属」与「未解锁」胶囊清晰可读
            cardSurface.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromArgb(0x52, 0x0A, 0x0E, 0x16)),
                IsHitTestVisible = false
            });
        }
        cardSurface.Children.Add(cardInner);

        if (isLocked)
        {
            // 右上角「未解锁」锁胶囊（与看板娘衣橱锁定风格一致）
            cardSurface.Children.Add(new Border
            {
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(7),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 7, 7, 0),
                Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x0F, 0x14, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 3,
                    Children =
                    {
                        new FontIcon
                        {
                            Glyph = "\uE72E",
                            FontFamily = new FontFamily("Segoe MDL2 Assets"),
                            FontSize = 9,
                            Foreground = lockedAccentBrush,
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = "未解锁",
                            FontSize = 8.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = lockedAccentBrush,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            });
        }
        else if (card.ComingSoon)
        {
            cardSurface.Children.Add(new Border
            {
                Padding = new Thickness(5, 1.5, 5, 1.5),
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 7, 7, 0),
                Background = new SolidColorBrush(WithAlpha(card.Accent, 0x30)),
                BorderBrush = new SolidColorBrush(WithAlpha(card.Accent, 0x85)),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = "预告",
                    FontSize = 8.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = accentBrush
                }
            });
        }

        var transform = new CompositeTransform();
        var button = new Button
        {
            Style = (Style)Resources["PoolCardButtonStyle"],
            Width = _poolCardWidth,
            Height = _poolCardHeight,
            Background = CreateAtmosphericCardBrush(card.Accent, inPack: !isLocked),
            BorderBrush = outline,
            CornerRadius = new CornerRadius(12),
            Content = cardSurface,
            RenderTransform = transform,
            RenderTransformOrigin = new Point(0.5, 0.5),
            Tag = card.Id
        };
        AutomationProperties.SetName(button, isLocked
            ? $"「{card.Title}」未解锁，{LockedCardPrompt}"
            : card.ComingSoon
                ? $"「{card.Title}」近期上线，敬请期待"
                : $"将「{card.Title}」加入卡包");
        AutomationProperties.SetHelpText(button, card.Description);
        button.Click += (_, _) =>
        {
            if (_dragSource == DragSource.None && Environment.TickCount64 - _galleryPointerReleasedAt >= 150)
                QueueCardPointerAction(() => AddCardToPack(card.Id));
        };
        return new PoolCardSlot(card.Id, card.Accent, button, transform, topShimmer, actionPill, cardInner, outline);
    }

    // ---- 触屏 / 鼠标统一拖拽引擎（拖入卡包、卡包内排序、拖出移出） ----

    private void OnCardPointerPressed(UIElement control, string? cardId, DragSource source, PointerRoutedEventArgs e,
        Border? removeBadge = null)
    {
        if (_busy || IsCapturing || _cardPointerActionPending || _dragSource != DragSource.None) return;
        var point = e.GetCurrentPoint(PageRoot);
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
            return;

        CancelActiveDrag();
        _reorderingCardId = null;

        _dragSource = source;
        _dragCardId = cardId;
        _dragRemoveBadge = removeBadge is { IsHitTestVisible: true } && GetBoundsInRoot(removeBadge).Contains(point.Position)
            ? removeBadge : null;
        _dragPointerId = e.Pointer.PointerId;
        _cardPointerGesture++;
        _dragCaptureControl = control;
        _dragStartPoint = point.Position;
        _isDragging = false;
        _lockedDragPrompted = false;
        _dragOverPack = false;
        _dragOutsidePack = false;
        _dragInsertIndex = -1;

        if (source == DragSource.Pack)
        {
            _dragPreviewOrder = GameLibraryCardCatalog.ResolveActiveIds(SettingsService.Current.GameLibraryCardPack);
            _dragOriginPackIndex = _dragPreviewOrder.FindIndex(id => string.Equals(id, cardId, StringComparison.OrdinalIgnoreCase));
            _dragCurrentPackIndex = _dragOriginPackIndex;
        }
        else
        {
            _dragPreviewOrder = null;
            _dragOriginPackIndex = -1;
            _dragCurrentPackIndex = -1;
        }

        control.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnCardPointerMoved(PointerRoutedEventArgs e)
    {
        if (_dragSource == DragSource.None || _dragRemoveBadge is not null || e.Pointer.PointerId != _dragPointerId) return;
        var pos = e.GetCurrentPoint(PageRoot).Position;
        var dx = pos.X - _dragStartPoint.X;
        var dy = pos.Y - _dragStartPoint.Y;

        if (!_isDragging && !_swipingGallery)
        {
            if (dx * dx + dy * dy < DragStartThreshold * DragStartThreshold) return;
            if (_dragSource == DragSource.Pool && _poolSlots.Count > 1 && (Math.Abs(dx) > Math.Abs(dy) || _dragCardId is null))
                _swipingGallery = true;
        }
        if (_swipingGallery)
        {
            if (_dragSource == DragSource.Pool && _dragCardId is not null
                && GameLibraryCardCatalog.IsCardLocked(_dragCardId)
                && (GetBoundsInRoot(PackContainer).Contains(pos) || GetBoundsInRoot(PackStageCard).Contains(pos)))
            {
                if (!_lockedDragPrompted)
                {
                    _lockedDragPrompted = true;
                    NotifyLockedCard();
                }
                e.Handled = true;
                return;
            }
            if (_poolSlots.Count > 1) PanGallery(dx);
            e.Handled = true;
            return;
        }

        if (!_isDragging && _dragCardId is not null)
        {
            if (_dragSource == DragSource.Pool && GameLibraryCardCatalog.IsCardLocked(_dragCardId))
            {
                if (!_lockedDragPrompted)
                {
                    _lockedDragPrompted = true;
                    NotifyLockedCard();
                }
                e.Handled = true;
                return;
            }
            if (_dragSource == DragSource.Pool && GameLibraryCardCatalog.Find(_dragCardId)?.ComingSoon == true)
            {
                e.Handled = true;
                return;
            }
            _isDragging = true;
            if (_dragSource == DragSource.Pool) LayoutCardGallery();
            CreateDragGhost(_dragCardId);
            LayoutPackFanCards();
        }

        UpdateDragGhostPosition(pos);
        UpdateDragTargetState(pos);
        e.Handled = true;
    }

    private void OnCardPointerReleased(PointerRoutedEventArgs e)
    {
        if (_dragSource == DragSource.None || e.Pointer.PointerId != _dragPointerId) return;
        e.Handled = true;
        if (_dragSource == DragSource.Pool) _galleryPointerReleasedAt = Environment.TickCount64;
        var release = e.GetCurrentPoint(PageRoot).Position;
        if (_dragRemoveBadge is { } removeBadge && _dragCardId is { } removedCard)
        {
            var releasedOnBadge = GetBoundsInRoot(removeBadge).Contains(release);
            CancelActiveDrag(releaseCapture: false);
            if (releasedOnBadge) QueueCardPointerAction(() => RemoveCardFromPack(removedCard, fromPackZone: true));
            return;
        }
        var dx = release.X - _dragStartPoint.X;
        var dy = release.Y - _dragStartPoint.Y;
        var swipeThreshold = Math.Min(30, GalleryStepSpacing * 0.22);
        if (_dragSource == DragSource.Pool && _dragCardId is { } lockedMovingCard
            && dx * dx + dy * dy >= DragStartThreshold * DragStartThreshold
            && GameLibraryCardCatalog.IsCardLocked(lockedMovingCard)
            && (!_swipingGallery || GetBoundsInRoot(PackContainer).Contains(release) || GetBoundsInRoot(PackStageCard).Contains(release)))
        {
            var shouldPrompt = !_lockedDragPrompted;
            CancelActiveDrag(releaseCapture: false);
            if (shouldPrompt) QueueCardPointerAction(NotifyLockedCard);
            return;
        }
        if (_dragSource == DragSource.Pool && _dragCardId is { } movingCard
            && !_swipingGallery && (_isDragging || Math.Abs(dy) > Math.Abs(dx) || !_stackCardAssembly)
            && dx * dx + dy * dy >= DragStartThreshold * DragStartThreshold
            && (GetBoundsInRoot(PackContainer).Contains(release) || GetBoundsInRoot(PackStageCard).Contains(release)))
        {
            var target = ComputeInsertionIndex(GetBoundsInRoot(PackFanCanvas), release.X, _packSlots.Count);
            CancelActiveDrag(releaseCapture: false);
            QueueCardPointerAction(() => InsertOrMoveCardInPack(movingCard, target));
            return;
        }
        if (_dragSource == DragSource.Pool && (_swipingGallery ||
            (!_isDragging && Math.Abs(dx) >= DragStartThreshold && Math.Abs(dx) > Math.Abs(dy))))
        {
            var draggedPos = _galleryPosition;
            var startPos = _galleryDragStartPos;
            CancelActiveDrag(resetGallery: false, releaseCapture: false);
            if (_poolSlots.Count > 1 && Math.Abs(dx) >= swipeThreshold)
            {
                var movedCards = Math.Abs(draggedPos - startPos);
                var steps = Math.Max(1, (int)Math.Round(movedCards));
                var targetPos = Math.Round(startPos) + (dx < 0 ? steps : -steps);
                QueueCardPointerAction(() =>
                {
                    PlaySelectSound();
                    SnapGalleryToPosition(targetPos);
                });
            }
            else
            {
                SnapGalleryToPosition(Math.Round(startPos));
            }
            return;
        }
        var source = _dragSource;
        var cardId = _dragCardId;
        var wasDragging = _isDragging;
        var overPack = _dragOverPack;
        var outsidePack = _dragOutsidePack;
        var insertIndex = _dragInsertIndex;
        var originIndex = _dragOriginPackIndex;
        var currentIndex = _dragCurrentPackIndex;
        var previewOrder = _dragPreviewOrder is null ? null : new List<string>(_dragPreviewOrder);
        var control = _dragCaptureControl;

        CancelActiveDrag(releaseCapture: false);
        if (cardId is null) return;

        if (source == DragSource.Pool)
        {
            if (wasDragging)
            {
                if (overPack)
                    QueueCardPointerAction(() => InsertOrMoveCardInPack(cardId, insertIndex));
            }
            else if (dx * dx + dy * dy < DragStartThreshold * DragStartThreshold)
            {
                var tappedIdx = _poolSlots.FindIndex(s => string.Equals(s.CardId, cardId, StringComparison.OrdinalIgnoreCase));
                if (tappedIdx >= 0 && tappedIdx != _galleryIndex)
                {
                    var tappedLocked = GameLibraryCardCatalog.IsCardLocked(cardId);
                    QueueCardPointerAction(() =>
                    {
                        SelectGalleryCardByShortestPath(tappedIdx);
                        if (tappedLocked) NotifyLockedCard();
                    });
                }
                else
                {
                    QueueCardPointerAction(() => AddCardToPack(cardId));
                }
            }
            return;
        }

        if (source == DragSource.Pack)
        {
            if (wasDragging)
            {
                if (outsidePack)
                {
                    QueueCardPointerAction(() => RemoveCardFromPack(cardId, fromPackZone: true));
                }
                else if (previewOrder is not null && currentIndex != originIndex)
                {
                    QueueCardPointerAction(() =>
                    {
                        if (SaveSettings(s => s.GameLibraryCardPack = previewOrder))
                            PlaySelectSound();
                        FocusPackCard(cardId);
                    });
                }
            }
            else if (control is Control cardControl)
            {
                QueueCardPointerAction(() => SelectControl(cardControl));
            }
        }
    }

    private void OnCardPointerInterrupted(UIElement control, PointerRoutedEventArgs e)
    {
        if (_dragCaptureControl != control || _dragPointerId != e.Pointer.PointerId) return;
        var gesture = _cardPointerGesture;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_dragCaptureControl == control && _cardPointerGesture == gesture)
                CancelActiveDrag(releaseCapture: false);
        });
    }

    private void QueueCardPointerAction(Action action)
    {
        if (_cardPointerActionPending) return;
        // Let WinUI finish routing the input before changing focus or rebuilding captured controls.
        _cardPointerActionPending = DispatcherQueue.TryEnqueue(() =>
        {
            _cardPointerActionPending = false;
            if (_ready && IsLoaded) action();
        });
    }

    private void CreateDragGhost(string cardId)
    {
        DragOverlayCanvas.Children.Clear();
        var def = GameLibraryCardCatalog.Find(cardId);
        if (def is null) return;

        var whiteInk = new SolidColorBrush(Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFC));
        var accentBrush = new SolidColorBrush(def.Accent);
        var ghostSurface = new Grid { CornerRadius = new CornerRadius(10) };

        ghostSurface.Children.Add(new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.25),
            Margin = new Thickness(14, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = accentBrush
        });

        var body = new StackPanel
        {
            Padding = new Thickness(8, 12, 8, 8),
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        body.Children.Add(new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(WithAlpha(def.Accent, 0x2C)),
            BorderBrush = new SolidColorBrush(WithAlpha(def.Accent, 0x72)),
            BorderThickness = new Thickness(1),
            Child = new FontIcon
            {
                Glyph = def.Glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 16,
                Foreground = accentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        body.Children.Add(new TextBlock
        {
            Text = def.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = whiteInk,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        _dragGhostHint = new TextBlock
        {
            Text = "",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Accent,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        body.Children.Add(new Border
        {
            Padding = new Thickness(7, 1.5, 7, 1.5),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(0x36, 0x0A, 0x0E, 0x16)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _dragGhostHint
        });
        ghostSurface.Children.Add(body);

        _dragGhost = new Border
        {
            Width = 100,
            Height = 130,
            CornerRadius = new CornerRadius(12),
            Background = CreateAtmosphericCardBrush(def.Accent, inPack: true),
            BorderBrush = LauncherPageTheme.Accent,
            BorderThickness = new Thickness(1.8),
            Opacity = 0.96,
            RenderTransform = new CompositeTransform { Rotation = 2.5 },
            RenderTransformOrigin = new Point(0.5, 0.5),
            Child = ghostSurface
        };
        DragOverlayCanvas.Children.Add(_dragGhost);
    }

    private void UpdateDragGhostPosition(Point pagePoint)
    {
        if (_dragGhost is null) return;
        Canvas.SetLeft(_dragGhost, pagePoint.X - _dragGhost.Width / 2.0);
        Canvas.SetTop(_dragGhost, pagePoint.Y - _dragGhost.Height / 2.0);
    }

    private void UpdateDragTargetState(Point pagePoint)
    {
        var packRect = GetBoundsInRoot(PackContainer);
        var fanRect = GetBoundsInRoot(PackFanCanvas);

        if (_dragSource == DragSource.Pool)
        {
            var hitRect = ExpandRect(packRect, 18, 18);
            var stageRect = GetBoundsInRoot(PackStageCard);
            var isOver = hitRect.Contains(pagePoint) || stageRect.Contains(pagePoint);
            var insertIdx = isOver ? ComputeInsertionIndex(fanRect, pagePoint.X, _packSlots.Count) : -1;

            var changed = isOver != _dragOverPack || insertIdx != _dragInsertIndex;
            _dragOverPack = isOver;
            _dragInsertIndex = insertIdx;

            PackPocketShape.Stroke = isOver ? LauncherPageTheme.Accent : _themedPocketRestStroke;
            PackPocketShape.StrokeThickness = isOver ? 1.8 : (SettingsService.Current.TileTheme == TileTheme.PopComic ? 2.0 : 1.25);
            UpdatePackStageGlow(LauncherPageTheme.Accent.Color, isOver ? (byte)0x46 : (byte)0x28);

            if (_dragGhostHint is not null)
                _dragGhostHint.Text = isOver ? $"放入第 {insertIdx + 1} 位" : (_stackCardAssembly ? "向上拖入卡包" : "拖入左侧卡包");
            if (_dragGhost is not null)
                _dragGhost.BorderBrush = isOver ? LauncherPageTheme.Accent : PocketRestStroke;

            var hintText = isOver ? $"松手放入第 {insertIdx + 1} 位" : "拖动调序 · 拖出移出";
            PackFooterHint.Text = hintText;
            PackFooterHint.Foreground = isOver
                ? LauncherPageTheme.Accent
                : new SolidColorBrush(Color.FromArgb(0xB8, 0xE4, 0xEB, 0xF5));
            if (PackStageHintText is not null)
            {
                PackStageHintText.Text = hintText;
                PackStageHintText.Foreground = isOver ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
            }
            if (changed) LayoutPackFanCards();
            return;
        }

        if (_dragSource == DragSource.Pack && _dragPreviewOrder is not null && _dragCardId is not null)
        {
            var reorderZone = ExpandRect(packRect, 36, 46);
            var outside = !reorderZone.Contains(pagePoint);
            var outsideChanged = outside != _dragOutsidePack;
            _dragOutsidePack = outside;
            var canRemove = _dragPreviewOrder.Count > 1;

            if (outside)
            {
                if (outsideChanged) LayoutPackFanCards();
                PackPocketShape.Stroke = LauncherPageTheme.Warning;
                PackPocketShape.StrokeThickness = 1.6;
                UpdatePackStageGlow(LauncherPageTheme.Warning.Color, 0x3C);
                if (_dragGhost is not null) _dragGhost.BorderBrush = LauncherPageTheme.Warning;
                if (_dragGhostHint is not null)
                {
                    _dragGhostHint.Text = canRemove ? "松手移出卡包" : "至少保留 1 张";
                    _dragGhostHint.Foreground = LauncherPageTheme.Warning;
                }
                var removeText = canRemove ? "松手移出卡包" : "至少保留 1 张卡片";
                PackFooterHint.Text = removeText;
                PackFooterHint.Foreground = LauncherPageTheme.Warning;
                if (PackStageHintText is not null)
                {
                    PackStageHintText.Text = removeText;
                    PackStageHintText.Foreground = LauncherPageTheme.Warning;
                }
                if (PoolEmptyDropZone.Visibility == Visibility.Visible)
                {
                    PoolEmptyTitle.Text = canRemove ? "松手放回展示台" : "至少保留 1 张";
                    PoolEmptyDropZone.BorderBrush = LauncherPageTheme.Warning;
                    PoolEmptyDropZone.Background = new SolidColorBrush(WithAlpha(LauncherPageTheme.Warning.Color, 0x1E));
                }
                return;
            }

            if (outsideChanged)
            {
                ResetPoolEmptyVisual();
                LayoutPackFanCards();
            }

            var targetIdx = ComputeSlotIndex(fanRect, pagePoint.X, _dragPreviewOrder.Count);
            if (targetIdx != _dragCurrentPackIndex && _dragCurrentPackIndex >= 0 && _dragCurrentPackIndex < _dragPreviewOrder.Count)
            {
                var moved = _dragPreviewOrder[_dragCurrentPackIndex];
                _dragPreviewOrder.RemoveAt(_dragCurrentPackIndex);
                _dragPreviewOrder.Insert(targetIdx, moved);
                _dragCurrentPackIndex = targetIdx;
                LayoutPackFanCards();
            }

            PackPocketShape.Stroke = LauncherPageTheme.Accent;
            PackPocketShape.StrokeThickness = 1.6;
            UpdatePackStageGlow(LauncherPageTheme.Accent.Color, 0x3E);
            if (_dragGhost is not null) _dragGhost.BorderBrush = LauncherPageTheme.Accent;
            if (_dragGhostHint is not null)
            {
                _dragGhostHint.Text = $"第 {_dragCurrentPackIndex + 1} 位";
                _dragGhostHint.Foreground = LauncherPageTheme.Accent;
            }
            var posText = $"松手放到第 {_dragCurrentPackIndex + 1} 位";
            PackFooterHint.Text = posText;
            PackFooterHint.Foreground = LauncherPageTheme.Accent;
            if (PackStageHintText is not null)
            {
                PackStageHintText.Text = posText;
                PackStageHintText.Foreground = LauncherPageTheme.Accent;
            }
        }
    }

    private Rect GetBoundsInRoot(FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return Rect.Empty;
        try
        {
            return element.TransformToVisual(PageRoot)
                .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }
        catch { return Rect.Empty; }
    }

    private static Rect ExpandRect(Rect rect, double padX, double padY) =>
        rect.IsEmpty ? Rect.Empty : new Rect(rect.X - padX, rect.Y - padY, rect.Width + padX * 2, rect.Height + padY * 2);

    private static int ComputeInsertionIndex(Rect fanRect, double pointerX, int count)
    {
        if (count <= 0 || fanRect.Width <= 0) return 0;
        var ratio = Math.Clamp((pointerX - fanRect.X) / fanRect.Width, 0.0, 1.0);
        return Math.Clamp((int)Math.Round(ratio * count), 0, count);
    }

    private static int ComputeSlotIndex(Rect fanRect, double pointerX, int count)
    {
        if (count <= 1 || fanRect.Width <= 0) return 0;
        var ratio = Math.Clamp((pointerX - fanRect.X) / fanRect.Width, 0.0, 0.999);
        return Math.Clamp((int)Math.Floor(ratio * count), 0, count - 1);
    }

    private void ResetPoolEmptyVisual()
    {
        if (PoolEmptyTitle is not null) PoolEmptyTitle.Text = "卡片已全部装入";
        if (PoolEmptyDropZone is not null)
        {
            var light = LauncherAppearance.UsesLightPages(SettingsService.Current.TileTheme);
            PoolEmptyDropZone.Background = new SolidColorBrush(light
                ? Color.FromArgb(0x12, 0x10, 0x18, 0x28)
                : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            PoolEmptyDropZone.BorderBrush = new SolidColorBrush(light
                ? Color.FromArgb(0x24, 0x10, 0x18, 0x28)
                : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        }
    }

    private void CancelActiveDrag(bool resetGallery = true, bool releaseCapture = true)
    {
        var control = _dragCaptureControl;
        var wasGallery = _dragSource == DragSource.Pool;
        _dragCaptureControl = null;
        _dragSource = DragSource.None;
        _dragCardId = null;
        _dragRemoveBadge = null;
        _isDragging = false;
        _lockedDragPrompted = false;
        _swipingGallery = false;
        _dragOverPack = false;
        _dragOutsidePack = false;
        _dragOriginPackIndex = -1;
        _dragCurrentPackIndex = -1;
        _dragInsertIndex = -1;
        _dragPreviewOrder = null;
        _dragGhost = null;
        _dragGhostHint = null;
        if (releaseCapture) control?.ReleasePointerCaptures();
        if (wasGallery && resetGallery)
        {
            if (_poolSlots.Count > 0)
            {
                _galleryPosition = _galleryIndex;
                _galleryTarget = _galleryIndex;
            }
            LayoutCardGallery();
        }
        DragOverlayCanvas?.Children.Clear();

        if (PackPocketShape is not null)
        {
            PackPocketShape.Stroke = _themedPocketRestStroke;
            PackPocketShape.StrokeThickness = SettingsService.Current.TileTheme == TileTheme.PopComic ? 2.0 : 1.25;
        }
        UpdatePackStageGlow(LauncherPageTheme.Accent.Color, 0x28);
        ResetPoolEmptyVisual();
        if (PackFooterHint is not null)
            UpdatePackFooterText(_packSlots.Count > 1);
        LayoutPackFanCards();
    }

    // ---- 卡包数据操作（加入、插入、调序、移出） ----

    private void NotifyLockedCard()
    {
        SetNotice(LockedCardPrompt);
        FloatingToastService.Show(LockedCardPrompt, warning: true);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
    }

    private void AddCardToPack(string cardId)
    {
        if (_busy || IsCapturing) return;
        if (GameLibraryCardCatalog.IsCardLocked(cardId))
        {
            NotifyLockedCard();
            return;
        }
        if (GameLibraryCardCatalog.Find(cardId) is { ComingSoon: true } comingCard)
        {
            SetNotice($"「{comingCard.Title}」卡片近期上线，敬请期待，暂不能加入卡包。");
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            return;
        }
        var oldPoolIdx = _poolSlots.FindIndex(s => string.Equals(s.CardId, cardId, StringComparison.OrdinalIgnoreCase));
        var current = GameLibraryCardCatalog.ResolveActiveIds(SettingsService.Current.GameLibraryCardPack);
        if (current.Exists(id => string.Equals(id, cardId, StringComparison.OrdinalIgnoreCase)))
        {
            FocusPackCard(cardId);
            return;
        }
        current.Add(cardId);
        if (SaveSettings(s => s.GameLibraryCardPack = current))
            PlaySelectSound();

        if (_poolSlots.Count > 0 && oldPoolIdx >= 0)
            SelectControl(_poolSlots[Math.Min(oldPoolIdx, _poolSlots.Count - 1)].Button);
        else
            FocusPackCard(cardId);
    }

    private void InsertOrMoveCardInPack(string cardId, int insertIndex)
    {
        if (_busy || IsCapturing) return;
        if (GameLibraryCardCatalog.IsCardLocked(cardId))
        {
            NotifyLockedCard();
            return;
        }
        if (GameLibraryCardCatalog.Find(cardId) is { ComingSoon: true } comingCard)
        {
            SetNotice($"「{comingCard.Title}」卡片近期上线，敬请期待，暂不能加入卡包。");
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            return;
        }
        var current = GameLibraryCardCatalog.ResolveActiveIds(SettingsService.Current.GameLibraryCardPack);
        var existing = current.FindIndex(id => string.Equals(id, cardId, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            current.RemoveAt(existing);
            if (existing < insertIndex) insertIndex--;
        }
        var target = insertIndex < 0 ? current.Count : Math.Clamp(insertIndex, 0, current.Count);
        current.Insert(target, cardId);
        if (SaveSettings(s => s.GameLibraryCardPack = current))
            PlaySelectSound();
        FocusPackCard(cardId);
    }

    private void RemoveCardFromPack(string cardId, bool fromPackZone)
    {
        if (_busy || IsCapturing) return;
        var current = GameLibraryCardCatalog.ResolveActiveIds(SettingsService.Current.GameLibraryCardPack);
        var idx = current.FindIndex(id => string.Equals(id, cardId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        if (current.Count <= 1)
        {
            SetNotice("卡包中至少保留 1 张卡片，避免游戏页无内容可显示。");
            if (fromPackZone) FocusPackSlot(0);
            else FocusPoolCard(cardId);
            return;
        }

        if (string.Equals(_reorderingCardId, cardId, StringComparison.OrdinalIgnoreCase))
            _reorderingCardId = null;

        current.RemoveAt(idx);
        if (SaveSettings(s => s.GameLibraryCardPack = current))
            PlaySelectSound();

        if (fromPackZone) FocusPackSlot(Math.Min(idx, _packSlots.Count - 1));
        else FocusPoolCard(cardId);
    }

    private void ToggleReorderMode(string cardId)
    {
        if (_busy || IsCapturing) return;
        if (string.Equals(_reorderingCardId, cardId, StringComparison.OrdinalIgnoreCase))
        {
            ExitReorderMode(playSound: true);
            return;
        }
        if (_packSlots.Count <= 1)
        {
            SetNotice("当前只有 1 张卡片，添加更多卡片后即可调整顺序。");
            return;
        }
        SetNotice(null);
        _reorderingCardId = cardId;
        PlaySelectSound();
        UpdatePackFooterText(_packSlots.Count > 1);
        FocusPackCard(cardId);
    }

    private void ExitReorderMode(bool playSound)
    {
        var cardId = _reorderingCardId;
        _reorderingCardId = null;
        if (playSound) PlaySelectSound();
        UpdatePackFooterText(_packSlots.Count > 1);
        if (cardId is not null) FocusPackCard(cardId);
        else FocusCurrent();
    }

    private void MoveReorderingCard(int delta)
    {
        if (_reorderingCardId is null || _busy || IsCapturing) return;
        var current = GameLibraryCardCatalog.ResolveActiveIds(SettingsService.Current.GameLibraryCardPack);
        var idx = current.FindIndex(id => string.Equals(id, _reorderingCardId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) { ExitReorderMode(playSound: false); return; }

        var next = idx + delta;
        if (next < 0 || next >= current.Count) return;

        (current[idx], current[next]) = (current[next], current[idx]);
        var keepId = _reorderingCardId;
        if (SaveSettings(s => s.GameLibraryCardPack = current))
            PlaySelectSound();
        _reorderingCardId = keepId;
        UpdatePackFooterText(_packSlots.Count > 1);
        FocusPackCard(keepId);
    }

    private void FocusPackSlot(int slotIndex)
    {
        if (slotIndex >= 0 && slotIndex < _packSlots.Count)
            SelectControl(_packSlots[slotIndex].Button);
    }

    private void FocusPackCard(string cardId)
    {
        foreach (var slot in _packSlots)
        {
            if (string.Equals(slot.CardId, cardId, StringComparison.OrdinalIgnoreCase))
            {
                SelectControl(slot.Button);
                return;
            }
        }
    }

    private void FocusPoolCard(string cardId)
    {
        foreach (var slot in _poolSlots)
        {
            if (string.Equals(slot.CardId, cardId, StringComparison.OrdinalIgnoreCase))
            {
                SelectControl(slot.Button);
                return;
            }
        }
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    // ---- 基础仓库设置逻辑 ----

    private void UpdateGamepadSummary(AppSettings settings)
    {
        var handheldId = settings.EffectiveGameLibraryHandheldButton;
        if (!string.IsNullOrWhiteSpace(handheldId))
        {
            _gamepadConflict = string.Equals(handheldId, settings.LauncherHandheldButton, StringComparison.OrdinalIgnoreCase);
            GamepadText.Text = HandheldButtonService.Describe(handheldId);
            GamepadText.Foreground = _gamepadConflict ? LauncherPageTheme.Warning : LauncherPageTheme.Ink;
            GamepadHintText.Text = _gamepadConflict ? "与主窗口快捷键冲突，请重录" : "按下掌机专用键即刻呼出 · 点键帽重录";
            GamepadHintText.Foreground = _gamepadConflict ? LauncherPageTheme.Warning : LauncherPageTheme.MutedInk;
            return;
        }
        var combo = settings.GameLibrarySummonCombo;
        var hasPad = combo != GamepadButtons.None;
        var padConflict = GameLibrarySummonSettings.GamepadConflict(combo, settings.SummonCombo,
            settings.DockSummonCombo, settings.FullscreenCombo);
        if (settings.GameLibraryKey != 0)
        {
            _gamepadConflict = padConflict || settings.GetKeyboardShortcuts(includeDisabled: true)
                .Match(new(settings.GameLibraryKey, settings.GameLibraryMods), ShortcutAction.Library) != null;
            GamepadText.Text = KeySendService.Describe(settings.GameLibraryKey, settings.GameLibraryMods);
            GamepadText.Foreground = _gamepadConflict ? LauncherPageTheme.Warning : LauncherPageTheme.Ink;
            GamepadHintText.Text = _gamepadConflict ? "与其他快捷键冲突，请重录"
                : hasPad ? $"也可长按 {GamepadService.Describe(combo)} 呼出"
                : settings.GameLibraryMods == 0 ? "短按即刻呼出，长按保留原功能 · 点键帽重录"
                : "按下即刻呼出 · 点键帽重录";
            GamepadHintText.Foreground = _gamepadConflict ? LauncherPageTheme.Warning : LauncherPageTheme.MutedInk;
            return;
        }
        if (!hasPad)
        {
            _gamepadConflict = false;
            GamepadText.Text = "录制";
            GamepadText.Foreground = LauncherPageTheme.Ink;
            GamepadHintText.Text = "支持手柄组合键、键盘与掌机专用键";
            GamepadHintText.Foreground = LauncherPageTheme.MutedInk;
            return;
        }

        _gamepadConflict = padConflict;
        GamepadText.Text = GamepadService.Describe(settings.GameLibrarySummonCombo);
        GamepadText.Foreground = _gamepadConflict ? LauncherPageTheme.Warning : LauncherPageTheme.Ink;
        GamepadHintText.Text = _gamepadConflict ? "与现有组合键冲突，请重录" : "长按 1 秒呼出 · 点键帽重录";
        GamepadHintText.Foreground = _gamepadConflict ? LauncherPageTheme.Warning : LauncherPageTheme.MutedInk;
    }

    private void UpdateSideVisuals()
    {
        foreach (var radio in new[] { AutoSide, LeftSide, RightSide })
        {
            var selected = radio.IsChecked == true;
            radio.Background = selected ? LauncherPageTheme.AccentTint : ClearBrush;
            radio.Foreground = selected ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk;
            radio.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void OnEnabledRowClick(object sender, RoutedEventArgs e)
    {
        SelectControl(EnabledRow);
        ToggleSwitch(EnabledToggle);
    }

    private void OnEdgeRowClick(object sender, RoutedEventArgs e)
    {
        SelectControl(EdgeRow);
        ToggleSwitch(EdgeToggle);
    }

    internal void UpdateShortcutUi()
    {
        var settings = SettingsService.Current;
        var handheldId = settings.EffectiveGameLibraryHandheldButton;
        var hasBinding = !string.IsNullOrWhiteSpace(handheldId) || settings.GameLibraryKey != 0 || settings.GameLibrarySummonCombo != GamepadButtons.None;
        var canClear = !IsCapturing && hasBinding;
        ClearPadButton.Visibility = canClear ? Visibility.Visible : Visibility.Collapsed;
        ClearPadButton.IsEnabled = canClear;

        var usesClawHelper = MsiClawButton.Supported && HandheldButtonService.IsMsiClawButton(handheldId);
        var isRight = HandheldButtonService.IsMsiClawRight(handheldId);
        var enabled = usesClawHelper && (settings.GameLibraryEnabled || settings.XboxBigScreenMode);
        var state = App.Main?.ClawButtonStatus ?? MsiClawButton.State.Off;
        var denied = enabled && state is MsiClawButton.State.Denied or MsiClawButton.State.Failed or MsiClawButton.State.Missing;
        ClawAuthorize.Content = state == MsiClawButton.State.Denied ? "授权" : "重试";
        ClawAuthorize.Visibility = denied ? Visibility.Visible : Visibility.Collapsed;
        ClawAuthorize.IsEnabled = denied && !_busy;
        if (!IsCapturing) UpdateGamepadSummary(settings);
        if (state is MsiClawButton.State.RestoreFailed or MsiClawButton.State.Restoring)
        {
            GamepadHintText.Text = state == MsiClawButton.State.Restoring ? "正在恢复原厂功能…" : "原厂功能未恢复，请重启设备";
            GamepadHintText.Foreground = LauncherPageTheme.Warning;
            return;
        }
        var isStaleMsiHid = MsiClawButton.Supported && HandheldButtonService.IsMsiVendorHidId(handheldId);
        if (isStaleMsiHid && !IsCapturing)
        {
            GamepadHintText.Text = "检测到旧版误录的微星传感信号，请点击「录制」重新按 Claw 左键";
            GamepadHintText.Foreground = LauncherPageTheme.Warning;
            return;
        }
        if (!usesClawHelper || IsCapturing) return;
        GamepadHintText.Text = !enabled ? "开启游戏卡包后生效" : state switch
        {
            MsiClawButton.State.Listening => isRight
                ? "已接管右侧 Claw 键，短按即刻呼出（保留长按功能）"
                : "已接管左侧 Claw 键，按下即刻呼出",
            MsiClawButton.State.Denied => "需要管理员授权才能接管 Claw 键",
            MsiClawButton.State.Failed => "接管失败，请检查 MSI Center M 后重试",
            MsiClawButton.State.Missing => "未找到 MSI_Event，请检查微星驱动",
            MsiClawButton.State.Interrupted => "按键监听中断，正在重试",
            _ => "正在连接微星按键…"
        };
        GamepadHintText.Foreground = denied ? LauncherPageTheme.Warning : LauncherPageTheme.MutedInk;
        if (!denied && _ready && _index < _items.Count && _index >= 0 && _items[_index].Control == ClawAuthorize)
            SelectControl(RecordPadButton);
    }

    private void OnClawAuthorizeClick(object sender, RoutedEventArgs e) => AuthorizeClaw();

    private void AuthorizeClaw()
    {
        if (_busy || IsCapturing || !ClawAuthorize.IsEnabled || App.Main is not { } main) return;
        main.SyncClawButton(retry: true);
    }

    private ContentDialog? _pauseDialog;
    private ContentDialogResult? _pauseChoice;
    internal bool IsPauseDialogOpen => _pauseDialog is not null;

    internal void CancelPauseDialog()
    {
        if (_pauseDialog is null) return;
        _pauseChoice = ContentDialogResult.None;
        _pauseDialog.Hide();
    }

    private void HandlePauseChoice(GamepadButtons buttons)
    {
        if (_pauseDialog is not { } dialog || _pauseChoice is not null) return;
        if ((buttons & (GamepadButtons.B | GamepadButtons.View)) != 0) CancelPauseDialog();
        else if (buttons == GamepadButtons.A)
        {
            _pauseChoice = ContentDialogResult.Primary;
            dialog.Hide();
        }
    }

    private void OnPauseDialogKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || !ReferenceEquals(sender, _pauseDialog)) return;
        var choice = e.Key switch
        {
            VirtualKey.A => GamepadButtons.A,
            VirtualKey.B or VirtualKey.Escape => GamepadButtons.B,
            _ => GamepadButtons.None
        };
        if (choice == GamepadButtons.None) return;
        e.Handled = true;
        HandlePauseChoice(choice);
    }

    private void OnPauseRowClick(object sender, RoutedEventArgs e)
    {
        SelectControl(PauseRow);
        ToggleGamePause();
    }

    private async void ToggleGamePause()
    {
        if (!_ready || _busy || IsCapturing || XamlRoot is null) return;
        var enable = !SettingsService.Current.PauseGameOnSummon;
        if (enable)
        {
            var dialog = GameLibraryPage.CreateWarningDialog(XamlRoot,
                title: "开启游戏暂停？",
                subtitle: "单机自动暂停 · 联网游戏仅聚焦面板",
                message: "从单机游戏呼出主页或卡包时会自动暂停进程；识别到联网或反作弊游戏（如鸣潮、原神、竞技网游及实时联机连接）时自动保持运行，仅将焦点切到面板。",
                detailNote: "单机游戏暂停后点击「恢复游戏」或退回卡包即可继续。极少数冷门联网游戏如未能自动识别，建议先关闭此功能以免断线。",
                badgeText: "自动区分单机 / 联网",
                primary: "确认开启",
                onChoice: HandlePauseChoice);
            if (!await ConfirmWarningAsync(dialog)) return;
        }
        if (!SaveSettings(settings => settings.PauseGameOnSummon = enable)) return;
        if (!enable && ForegroundWatcherService.AutomaticPause is { FromDetail: false }) App.Main?.ReleasePanelPause();
        PlaySelectSound();
    }

    private async Task<bool> ConfirmWarningAsync(ContentDialog dialog)
    {
        dialog.PreviewKeyDown += OnPauseDialogKeyDown;
        _busy = true;
        _pauseChoice = null;
        _pauseDialog = dialog;
        _glow?.Hide();
        try
        {
            var result = await dialog.ShowAsync();
            return _ready && App.Main?.IsCurrentPage(this) == true &&
                (_pauseChoice ?? result) == ContentDialogResult.Primary;
        }
        catch (Exception error) { SetNotice($"无法显示风险提示。{error.Message}"); return false; }
        finally
        {
            dialog.PreviewKeyDown -= OnPauseDialogKeyDown;
            _pauseDialog = null;
            _busy = false;
            if (_ready) FocusCurrent();
        }
    }

    private void ToggleSwitch(ToggleSwitch toggle)
    {
        if (_busy || IsCapturing) return;
        toggle.IsOn = !toggle.IsOn;
    }

    private async void EnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_refreshing || _items.Count == 0 || App.Main is not { } main) return;
        if (_busy) { Refresh(); return; }
        _busy = true;
        SetNotice(null);
        try
        {
            await main.SetGameLibraryEnabledAsync(EnabledToggle.IsOn);
            PlaySelectSound();
        }
        catch (Exception error) { SetNotice($"保存失败。{error.Message}"); }
        finally { _busy = false; Refresh(); }
    }

    private async void EdgeChanged(object sender, RoutedEventArgs e)
    {
        if (_refreshing || _items.Count == 0 || App.Main is not { } main) return;
        if (_busy) { Refresh(); return; }
        if (EdgeToggle.IsOn && main.GameLibraryDockPosition.Conflict)
        {
            SetNotice("所选边缘与主窗口冲突，请先选择另一侧或自动。");
            Refresh();
            return;
        }
        _busy = true;
        SetNotice(null);
        try
        {
            if (!await main.SetGameLibraryEdgeGestureEnabledAsync(EdgeToggle.IsOn))
                SetNotice(main.EdgeGesturePolicyError ?? "边缘呼出设置暂时无法更新，请稍后重试。");
            else
                PlaySelectSound();
        }
        catch (Exception error) { SetNotice($"保存失败。{error.Message}"); }
        finally { _busy = false; Refresh(); }
    }

    private void SideClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Control control) SelectControl(control);
        SaveSide(ReferenceEquals(sender, LeftSide) ? GameLibrarySide.Left
            : ReferenceEquals(sender, RightSide) ? GameLibrarySide.Right : GameLibrarySide.Automatic);
    }

    private void SaveSide(GameLibrarySide side)
    {
        var available = App.Main?.IsGameLibrarySideAvailable(side)
            ?? !GameLibrarySummonSettings.ResolveSide(side, SettingsService.Current.SidebarSide).Conflict;
        if (!available)
        {
            SetNotice("该侧已被主窗口占用，请选择另一侧或自动。");
            Refresh();
            return;
        }
        if (SaveSettings(settings => settings.GameLibraryDockSide = side))
        {
            App.Main?.SyncEdgeGesture();
            PlaySelectSound();
        }
    }

    private void OpenLibraryClicked(object sender, RoutedEventArgs e)
    {
        SelectControl(OpenButton);
        OpenLibrary();
    }

    private void OpenLibrary() => App.Main?.SummonGameLibrary();

    private void RecordGamepadClicked(object sender, RoutedEventArgs e)
    {
        SelectControl(RecordPadButton);
        BeginCapture();
    }

    private void ClearGamepadClicked(object sender, RoutedEventArgs e)
    {
        SelectControl(ClearPadButton);
        ClearGamepadCombo();
    }

    private void ClearGamepadCombo()
    {
        if (SaveSettings(s =>
        {
            s.GameLibrarySummonCombo = GamepadButtons.None;
            s.GameLibraryKey = 0;
            s.GameLibraryMods = 0;
            s.GameLibraryHandheldButton = "";
            s.GameLibraryClawTakeover = false;
        }))
        {
            App.Main?.SyncGameLibraryGamepad();
            PlaySelectSound();
        }
        SelectControl(RecordPadButton);
    }

    private void BeginCapture()
    {
        if (_busy) return;
        if (IsCapturing) { EndCapture(); return; }
        _reorderingCardId = null;
        IsCapturing = true;
        _combo = GamepadButtons.None;
        _liveKeyMods = 0;
        _captureStartedAtMs = Environment.TickCount64;
        _waitingForRelease = (App.Main?.Gamepad.Current ?? GamepadButtons.None) != GamepadButtons.None;
        App.Main?.KeyboardHook.BeginCapture(
            (vk, mods) => DispatcherQueue.TryEnqueue(() => OnCapturedKeyboardShortcut(vk, mods)),
            () => DispatcherQueue.TryEnqueue(() => EndCapture()),
            preview => DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsCapturing) return;
                GamepadText.Text = string.IsNullOrEmpty(preview) ? "等待按键…" : preview;
            }));
        OnScreenKeyboard.SetKeyCaptureCallback((vk, mods) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsCapturing) return;
                if (vk == 0x1B) EndCapture();
                else OnCapturedKeyboardShortcut(vk, mods);
            }));
        App.Main?.HandheldButtons.BeginCapture(
            id => DispatcherQueue.TryEnqueue(() => OnCapturedHandheldButton(id)));
        SetNotice(null);
        ClearPadButton.Visibility = Visibility.Collapsed;
        ClearPadButton.IsEnabled = false;
        ClawAuthorize.Visibility = Visibility.Collapsed;
        ClawAuthorize.IsEnabled = false;
        GamepadText.Text = "等待按键…";
        GamepadText.Foreground = LauncherPageTheme.Accent;
        GamepadHintText.Text = "请按掌机专用键、键盘键或手柄双键（Esc 取消）";
        GamepadHintText.Foreground = LauncherPageTheme.Accent;
        RecordPadButton.BorderBrush = LauncherPageTheme.Accent;
        _captureTimer.Start();
        Focus(FocusState.Programmatic);
    }

    private void EndCapture(string? message = null)
    {
        if (!IsCapturing) return;
        _captureTimer.Stop();
        IsCapturing = false;
        _liveKeyMods = 0;
        OnScreenKeyboard.SetKeyCaptureCallback(null);
        App.Main?.KeyboardHook.EndCapture();
        App.Main?.HandheldButtons.EndCapture();
        App.Main?.KeyboardHook.SetSuspended(false);
        Refresh();
        if (message is not null) SetNotice(message);
        SelectControl(RecordPadButton);
    }

    /// <summary>录制态 XAML 隧道兜底：防止全局钩子不可用或中文输入法 (VK_PROCESSKEY) 导致无法录制键盘按键。</summary>
    private void OnCapturePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsCapturing) return;
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            EndCapture();
            return;
        }
        var rawVk = (int)e.Key;
        if (MsiClawButton.Supported && rawVk == 0xFF && _liveKeyMods == 0)
        {
            e.Handled = true;
            return;
        }
        if (!KeySendService.TryResolveCaptureKey(rawVk, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out var extraMods))
            return;
        if (e.KeyStatus.WasKeyDown && vk is 0x0D or 0x20 && Environment.TickCount64 - _captureStartedAtMs < 400)
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;
        var mod = KeySendService.ModFlag(vk);
        if (mod != 0)
        {
            _liveKeyMods |= mod;
            UpdateCaptureModifierPreview();
            return;
        }
        OnCapturedKeyboardShortcut(vk, _liveKeyMods | extraMods);
    }

    private void OnCapturePreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!IsCapturing) return;
        if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out _))
            return;
        var mod = KeySendService.ModFlag(vk);
        if (mod != 0)
        {
            _liveKeyMods &= ~mod;
            UpdateCaptureModifierPreview();
            e.Handled = true;
        }
    }

    private void UpdateCaptureModifierPreview()
    {
        if (!IsCapturing) return;
        var parts = new List<string>(4);
        if ((_liveKeyMods & KeySendService.ModCtrl) != 0) parts.Add("Ctrl");
        if ((_liveKeyMods & KeySendService.ModShift) != 0) parts.Add("Shift");
        if ((_liveKeyMods & KeySendService.ModAlt) != 0) parts.Add("Alt");
        if ((_liveKeyMods & KeySendService.ModWin) != 0) parts.Add("Win");
        GamepadText.Text = parts.Count > 0 ? string.Join("+", parts) + " + …" : "等待按键…";
    }

    private void OnCapturedKeyboardShortcut(int vk, int mods)
    {
        if (!IsCapturing) return;
        EndCapture();
        if (vk == 0x47 && (mods & KeySendService.ModWin) != 0)
            App.Main?.KeyboardHook.ArmOemGuard(0, includeGameBar: true);
        var settings = SettingsService.Current;
        if (settings.GetKeyboardShortcuts(includeDisabled: true).Match(new(vk, mods), ShortcutAction.Library) != null)
        {
            SetNotice("该按键与主窗口、底栏或全屏快捷键冲突，请换一个按键。");
            return;
        }
        if (SaveSettings(s =>
        {
            s.GameLibraryKey = vk;
            s.GameLibraryMods = mods;
            s.GameLibraryHandheldButton = "";
            s.GameLibraryClawTakeover = false;
        }))
        {
            App.Main?.SyncGameLibraryGamepad();
            PlaySelectSound();
        }
    }

    private async void OnCapturedHandheldButton(string id)
    {
        if (!IsCapturing || !HandheldButtonService.IsValidId(id)) return;
        EndCapture();
        var isMsiRight = HandheldButtonService.IsMsiClawRight(id);
        App.Main?.KeyboardHook.ArmOemGuard(0, includeGameBar: isMsiRight);
        var settings = SettingsService.Current;
        if (string.Equals(settings.LauncherHandheldButton, id, StringComparison.OrdinalIgnoreCase))
        {
            SetNotice("该掌机专用键已绑定为主窗口呼出键，请换一个按键。");
            return;
        }
        if (MsiClawButton.Supported && HandheldButtonService.IsMsiClawButton(id)
            && !HandheldButtonService.IsMsiClawButton(settings.EffectiveGameLibraryHandheldButton)
            && !HandheldButtonService.IsMsiClawButton(settings.LauncherHandheldButton)
            && XamlRoot is not null)
        {
            var dialog = GameLibraryPage.CreateWarningDialog(XamlRoot,
                title: isMsiRight ? "绑定 MSI Claw 右侧按键？" : "绑定 MSI Claw 左侧按键？",
                subtitle: "用微星专用按键呼出或收起游戏卡包",
                message: isMsiRight
                    ? "需要管理员授权监听微星右侧按键，短按呼出卡包并自动抑制原厂快捷面板，保留右侧长按与 MSI Center M 原厂功能。"
                    : "需要管理员授权。接管期间将暂时关闭 MSI Center M 及原厂按键后台，右侧快捷设置可能不可用。",
                detailNote: "清除或改绑其他快捷键、关闭卡包或退出 GameLocker 后会自动恢复原厂任务和服务。",
                badgeText: "需管理员授权",
                primary: "确认绑定",
                onChoice: HandlePauseChoice);
            if (!await ConfirmWarningAsync(dialog)) return;
        }
        if (SaveSettings(s =>
        {
            s.GameLibraryHandheldButton = id;
            s.GameLibraryClawTakeover = false;
            s.GameLibraryKey = 0;
            s.GameLibraryMods = 0;
            s.GameLibrarySummonCombo = GamepadButtons.None;
        }))
        {
            App.Main?.SyncGameLibraryGamepad();
            if (MsiClawButton.Supported && HandheldButtonService.IsMsiClawButton(id))
                App.Main?.SyncClawButton(retry: true);
            PlaySelectSound();
        }
    }

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        if (IsCapturing)
        {
            e.Handled = true;
            return;
        }
        if (!_ready || _busy) return;

        if (_reorderingCardId is not null)
        {
            switch (e.Key)
            {
                case VirtualKey.Left: MoveReorderingCard(-1); e.Handled = true; return;
                case VirtualKey.Right: MoveReorderingCard(1); e.Handled = true; return;
                case VirtualKey.Enter:
                case VirtualKey.Space:
                    ExitReorderMode(playSound: true);
                    e.Handled = true;
                    return;
                case VirtualKey.Escape:
                    ExitReorderMode(playSound: false);
                    e.Handled = true;
                    return;
                case VirtualKey.Delete:
                case VirtualKey.Back:
                    var id = _reorderingCardId;
                    ExitReorderMode(playSound: false);
                    RemoveCardFromPack(id, fromPackZone: true);
                    e.Handled = true;
                    return;
            }
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Up: MoveRow(-1); e.Handled = true; break;
            case VirtualKey.Down: MoveRow(1); e.Handled = true; break;
            case VirtualKey.Left: MoveCol(-1); e.Handled = true; break;
            case VirtualKey.Right: MoveCol(1); e.Handled = true; break;
            case VirtualKey.Enter:
            case VirtualKey.Space:
                ActivateCurrent();
                e.Handled = true;
                break;
            case VirtualKey.Delete:
            case VirtualKey.Back:
                HandleDeleteShortcut();
                e.Handled = true;
                break;
        }
    }

    private void SaveCombo(GamepadButtons combo)
    {
        var settings = SettingsService.Current;
        if (combo != GamepadButtons.None && BitOperations.PopCount((uint)combo) < 2)
        {
            SetNotice("手柄组合键至少需要两个按键。");
            return;
        }
        if (GameLibrarySummonSettings.GamepadConflict(combo, settings.SummonCombo, settings.DockSummonCombo, settings.FullscreenCombo))
        {
            SetNotice("该组合与主窗口、底栏、全屏或抽屉键冲突，请重新录制。");
            return;
        }
        if (SaveSettings(s =>
        {
            s.GameLibrarySummonCombo = combo;
            s.GameLibraryHandheldButton = "";
            s.GameLibraryClawTakeover = false;
        }))
        {
            App.Main?.SyncGameLibraryGamepad();
            PlaySelectSound();
        }
    }

    private bool SaveSettings(Action<AppSettings> edit)
    {
        if (_busy || IsCapturing) { Refresh(); return false; }
        var settings = SettingsService.Current;
        var previousPack = settings.GameLibraryCardPack is null ? null : new List<string>(settings.GameLibraryCardPack);
        var previous = (settings.GameLibraryDockSide, settings.GameLibrarySummonCombo, settings.GameLibraryKey,
            settings.GameLibraryMods, settings.GameLibraryHandheldButton, previousPack, settings.PauseGameOnSummon,
            settings.GameLibraryClawTakeover);
        try { SettingsService.Update(edit); SetNotice(null); return true; }
        catch (Exception error)
        {
            (settings.GameLibraryDockSide, settings.GameLibrarySummonCombo, settings.GameLibraryKey,
                settings.GameLibraryMods, settings.GameLibraryHandheldButton, settings.GameLibraryCardPack,
                settings.PauseGameOnSummon, settings.GameLibraryClawTakeover) = previous;
            SetNotice($"保存失败。{error.Message}");
            return false;
        }
        finally { Refresh(); }
    }

    // ---- ISettingsGamepad 实现 ----

    public bool IsCapturing { get; private set; }
    public bool ConsumedBack { get; private set; }

    public void CaptureButtons(GamepadButtons pressed)
    {
        if (!IsCapturing || _waitingForRelease) return;
        var current = App.Main?.Gamepad.Current ?? pressed;
        if (BitOperations.PopCount((uint)current) >= BitOperations.PopCount((uint)_combo)) _combo = current;
        GamepadText.Text = GamepadService.Describe(_combo);
    }

    public void NotifyAllReleased()
    {
        if (!IsCapturing) return;
        if (_waitingForRelease) { _waitingForRelease = false; return; }
        if (_combo == GamepadButtons.None) return;
        var combo = _combo;
        EndCapture();
        SaveCombo(combo);
    }

    public void HandleGamepad(GamepadButtons buttons)
    {
        ConsumedBack = false;
        if (_pauseDialog is not null)
        {
            ConsumedBack = true;
            HandlePauseChoice(buttons);
            return;
        }
        if (!_ready || _busy || IsCapturing || XamlRoot is null) return;
        EnsureValidCursor();

        // 排序态：方向左右移动卡位，A 确认，B 结束排序（不退出设置页），X 移出卡包
        if (_reorderingCardId is not null)
        {
            if (buttons.HasFlag(GamepadButtons.DPadLeft)) MoveReorderingCard(-1);
            else if (buttons.HasFlag(GamepadButtons.DPadRight)) MoveReorderingCard(1);
            else if (buttons.HasFlag(GamepadButtons.A)) ExitReorderMode(playSound: true);
            else if (buttons.HasFlag(GamepadButtons.B))
            {
                ConsumedBack = true;
                ExitReorderMode(playSound: false);
            }
            else if (buttons.HasFlag(GamepadButtons.X))
            {
                var id = _reorderingCardId;
                ExitReorderMode(playSound: false);
                RemoveCardFromPack(id, fromPackZone: true);
            }
            return;
        }

        if (buttons.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (buttons.HasFlag(GamepadButtons.DPadLeft)) MoveCol(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadRight)) MoveCol(1);
        else if (buttons.HasFlag(GamepadButtons.A)) ActivateCurrent();
        else if (buttons.HasFlag(GamepadButtons.X)) HandleDeleteShortcut();
    }

    private void HandleDeleteShortcut()
    {
        EnsureValidCursor();
        if (_items.Count == 0) return;
        var item = _items[_index];
        if (item.CardId is null) return;
        if (item.Zone == NavZone.CardPack)
            RemoveCardFromPack(item.CardId, fromPackZone: true);
        else if (item.Zone == NavZone.CardPool)
            RemoveCardFromPack(item.CardId, fromPackZone: false);
    }

    private void ActivateCurrent()
    {
        EnsureValidCursor();
        if (_items.Count > 0 && CanFocus(_items[_index].Control)) _items[_index].Activate();
    }

    // ---- 二维分区导航 ----

    private List<List<(int idx, double x, double y)>> BuildZoneRows(NavZone? filterZone = null)
    {
        var rows = new List<List<(int idx, double x, double y)>>();
        var points = new List<(int idx, double x, double y)>();
        for (var i = 0; i < _items.Count; i++)
        {
            if (filterZone is { } zone && _items[i].Zone != zone) continue;
            if (!CanFocus(_items[i].Control)) continue;
            if (!TryCenter(_items[i].Control, out var x, out var y)) continue;
            points.Add((i, x, y));
        }
        points.Sort((a, b) => a.y.CompareTo(b.y));

        const double tol = 28;
        for (var k = 0; k < points.Count;)
        {
            var rowY = points[k].y;
            var row = new List<(int idx, double x, double y)>();
            while (k < points.Count && points[k].y - rowY <= tol) row.Add(points[k++]);
            row.Sort((a, b) => a.x.CompareTo(b.x));
            rows.Add(row);
        }
        return rows;
    }

    private static (int row, int col) LocateInRows(List<List<(int idx, double x, double y)>> rows, int index)
    {
        for (var r = 0; r < rows.Count; r++)
            for (var c = 0; c < rows[r].Count; c++)
                if (rows[r][c].idx == index) return (r, c);
        return (-1, -1);
    }

    private static (int idx, double x, double y) PickClosestX(List<(int idx, double x, double y)> row, double targetX)
    {
        var best = row[0];
        var bestDist = Math.Abs(row[0].x - targetX);
        foreach (var item in row)
        {
            var dist = Math.Abs(item.x - targetX);
            if (dist < bestDist) { bestDist = dist; best = item; }
        }
        return best;
    }

    private List<int> CollectPackIndices()
    {
        var indices = new List<int>(_packSlots.Count);
        for (var i = 0; i < _items.Count; i++)
            if (_items[i].Zone == NavZone.CardPack && CanFocus(_items[i].Control))
                indices.Add(i);
        return indices;
    }

    private void MoveRow(int delta)
    {
        if (_items.Count == 0) return;
        var item = _items[_index];
        var rows = BuildZoneRows(NavZone.Top);
        var currentX = TryCenter(item.Control, out var x, out _) ? x : 0;

        if (item.Zone == NavZone.CardPool)
        {
            if (delta < 0)
            {
                if (_stackCardAssembly)
                    FocusPackSlot(_packSlots.Count / 2);
                else if (rows.Count > 0)
                    SelectControl(_items[PickClosestX(rows[^1], currentX).idx].Control);
            }
            return;
        }

        if (item.Zone == NavZone.CardPack)
        {
            if (delta > 0)
            {
                if (_stackCardAssembly && _poolSlots.Count > 0)
                    SelectGalleryCard(_galleryIndex);
            }
            else if (rows.Count > 0)
            {
                SelectControl(_items[PickClosestX(rows[^1], currentX).idx].Control);
            }
            return;
        }

        var (row, _) = LocateInRows(rows, _index);
        if (row < 0) { MoveLinear(delta); return; }
        var target = row + delta;
        if (target >= 0 && target < rows.Count)
        {
            SelectControl(_items[PickClosestX(rows[target], currentX).idx].Control);
        }
        else if (target == rows.Count)
        {
            if (!_stackCardAssembly && _poolSlots.Count > 0 && TryCenter(PoolShowcaseCard, out var poolX, out _)
                && TryCenter(PackStageCard, out var packX, out _)
                && Math.Abs(currentX - poolX) < Math.Abs(currentX - packX))
            {
                SelectGalleryCard(_galleryIndex);
            }
            else
            {
                FocusPackSlot(_packSlots.Count / 2);
            }
        }
    }

    private void MoveCol(int delta)
    {
        if (_items.Count == 0) return;
        var item = _items[_index];
        if (item.Zone == NavZone.CardPool)
        {
            if (!_stackCardAssembly && _poolSlots.Count <= 1 && delta < 0)
                FocusPackSlot(Math.Max(0, _packSlots.Count - 1));
            else
                BrowseGallery(delta);
            return;
        }
        if (item.Zone == NavZone.CardPack)
        {
            var pack = CollectPackIndices();
            var index = pack.IndexOf(_index) + delta;
            if (index >= 0 && index < pack.Count) SelectControl(_items[pack[index]].Control);
            else if (!_stackCardAssembly && index == pack.Count && delta > 0 && _poolSlots.Count > 0)
                SelectGalleryCard(_galleryIndex);
            return;
        }

        var rows = BuildZoneRows(NavZone.Top);
        var (row, column) = LocateInRows(rows, _index);
        if (row < 0) { MoveLinear(delta); return; }
        var target = column + delta;
        if (target >= 0 && target < rows[row].Count)
            SelectControl(_items[rows[row][target].idx].Control);
    }

    private void MoveLinear(int delta)
    {
        var next = _index + delta;
        while (next >= 0 && next < _items.Count && !CanFocus(_items[next].Control)) next += delta;
        if (next < 0 || next >= _items.Count) return;
        _index = next;
        FocusCurrent();
    }

    private bool TryCenter(FrameworkElement control, out double x, out double y)
    {
        x = y = 0;
        if (control.ActualWidth <= 0 || control.ActualHeight <= 0) return false;
        try
        {
            var rect = control.TransformToVisual(ContentScroll)
                .TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
            x = rect.X + rect.Width / 2;
            y = rect.Y + rect.Height / 2;
            return true;
        }
        catch { return false; }
    }

    private void SelectControl(Control control)
    {
        var idx = _items.FindIndex(item => ReferenceEquals(item.Control, control));
        if (idx < 0 || !CanFocus(_items[idx].Control)) return;
        _index = idx;
        var galleryIndex = _poolSlots.FindIndex(slot => ReferenceEquals(slot.Button, control));
        if (galleryIndex >= 0 && galleryIndex != _galleryIndex)
        {
            _galleryIndex = galleryIndex;
            if (!_galleryAnimating)
            {
                _galleryPosition = galleryIndex;
                _galleryTarget = galleryIndex;
            }
            UpdateGallerySelection();
            LayoutCardGallery();
        }
        FocusCurrent();
    }

    private void EnsureValidCursor()
    {
        if (_index >= 0 && _index < _items.Count && CanFocus(_items[_index].Control)) return;
        for (var i = 0; i < _items.Count; i++)
            if (CanFocus(_items[i].Control)) { _index = i; return; }
        _index = 0;
    }

    private void FocusCurrent()
    {
        EnsureValidCursor();
        if (_items.Count == 0) return;
        var control = _items[_index].Control;
        FocusRing.HideCurrent(XamlRoot);
        UpdateCursor(control);
        EnsureVisible(control);
        if (control.ActualWidth <= 0)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_ready && _items.Count > 0 && ReferenceEquals(_items[_index].Control, control))
                {
                    LayoutPackFanCards();
                    if (_items[_index].Zone != NavZone.CardPool) _glow?.Show(control);
                    EnsureVisible(control);
                }
            });
        }
    }

    private void UpdateCursor(Control? cursor)
    {
        NavZone? activeZone = null;
        foreach (var item in _items)
        {
            var on = ReferenceEquals(item.Control, cursor);
            if (on) activeZone = item.Zone;
            var reordering = item.Kind == NavItemKind.PackCard &&
                string.Equals(item.CardId, _reorderingCardId, StringComparison.OrdinalIgnoreCase);

            item.Control.BorderBrush = item.Kind switch
            {
                NavItemKind.InlineRow => on ? LauncherPageTheme.Accent : ClearBrush,
                NavItemKind.AccentButton => on ? LauncherPageTheme.Accent : LauncherPageTheme.AccentBorder,
                NavItemKind.SubtleButton => on ? LauncherPageTheme.Accent : LauncherPageTheme.Border,
                NavItemKind.PackCard => on || reordering ? LauncherPageTheme.Accent : (item.IdleBorder ?? PocketRestStroke),
                NavItemKind.PoolCard => on ? LauncherPageTheme.Accent
                    : (_poolSlots.Count > 0 && ReferenceEquals(_poolSlots[Math.Clamp(_galleryIndex, 0, _poolSlots.Count - 1)].Button, item.Control)) ? LauncherPageTheme.AccentBorder
                    : item.IdleBorder ?? PocketRestStroke,
                NavItemKind.RecordButton => on || IsCapturing
                    ? LauncherPageTheme.Accent
                    : _gamepadConflict ? LauncherPageTheme.Warning : LauncherPageTheme.AccentBorder,
                NavItemKind.SegmentRadio => on
                    ? LauncherPageTheme.Accent
                    : item.Control is RadioButton { IsChecked: true } ? LauncherPageTheme.AccentBorder : ClearBrush,
                _ => on ? LauncherPageTheme.Accent : ClearBrush
            };

            if (item.Kind is NavItemKind.PackCard or NavItemKind.PoolCard)
                item.Control.BorderThickness = new Thickness(reordering ? 2.0 : on ? 1.5 : 1.0);
        }

        UpdateHeaderHints(activeZone);
        LayoutPackFanCards();

        if (cursor is not null && activeZone != NavZone.CardPool) _glow?.Show(cursor);
        else _glow?.Hide();
    }

    private void UpdateHeaderHints(NavZone? activeZone)
    {
        if (LibraryHeader is null) return;
        LibraryHeader.Hints = _reorderingCardId is not null
            ? "DPAD:调序|A:确认|X:移出|B:完成"
            : activeZone switch
            {
                NavZone.CardPack => "DPAD:选择|A:排序|X:移出|B:返回",
                NavZone.CardPool => "DPAD:选择|A:加入卡包|B:返回",
                _ => "DPAD:选择|A:切换|B:返回"
            };
    }

    private void EnsureVisible(Control control)
    {
        try
        {
            if (_items.Count > 0 && ReferenceEquals(control, _items[0].Control))
            {
                ContentScroll.ChangeView(null, 0, null);
                return;
            }
            SelectionGlow.ScrollIntoView(ContentScroll, control, topMargin: 44);
        }
        catch { }
    }

    private static bool CanFocus(Control control) => control.IsEnabled && control.Visibility == Visibility.Visible;

    private static void PlaySelectSound()
    {
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void SetNotice(string? message)
    {
        Notice.Text = message ?? "";
        NoticeBanner.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }
}
