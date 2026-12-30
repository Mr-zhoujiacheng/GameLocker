using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

public sealed partial class MainPage
{
    // ==================== 磁贴抽屉（方案2：极简底部拉手 + 模态扇形手牌 + 展开大卡）====================
    // 常态：主页底部仅保留约 28 DIP 的紧凑胶囊拉手（设置中可隐藏），零遮挡、零悬停炸屏。
    // 呼出：触屏点拉手或底边上划；手柄右摇杆明确竖推 ~150ms。
    // 阶段1（扇形手牌）：暗色遮罩上从底边浮起扇形手牌；触屏单击卡牌直接展开，手柄 ←→/LB/RB/LT/RT 选牌、A 展开。
    // 阶段2（展开大卡）：卡牌放大成大卡展示内层磁贴（支持纵向滚动与 LT/RT 直接换卡）；B 回手牌，RS↓/遮罩/下滑关闭。

    private const double DrawerBottomGestureBand = 44;

    private const double DrawerFanHeight = 240;
    private const double DrawerFanTilt = FanCardStyle.Tilt;
    private const double DrawerFanEdgeDrop = FanCardStyle.EdgeDrop;
    private const double DrawerFanLift = 60;
    private const double DrawerFanRestTop = DrawerFanHeight - FanCardStyle.ExposedHeight;
    private const double DrawerFanHotScale = FanCardStyle.HotScale;
    private const double DrawerCardHeight = FanCardStyle.Height;

    // 随窗口宽度/高度自适应缩放后的实时扇形几何参数（侧边栏窄窗自动缩小）
    private double _drawerFanScale = 1.0;
    private double _drawerFanHeight = DrawerFanHeight;
    private double _drawerFanRestTop = DrawerFanRestTop;
    private double _drawerFanLift = DrawerFanLift;
    private double _drawerFanEdgeDrop = DrawerFanEdgeDrop;
    private double _drawerCardHeight = DrawerCardHeight;

    /// <summary>抽屉模态浮层是否打开（true = 正在手牌层或大卡展开层）</summary>
    private bool _inDrawer;
    /// <summary>当前是否处于阶段 2（卡牌已展开成大卡）；false = 阶段 1（扇形手牌）</summary>
    private bool _drawerExpanded;
    /// <summary>抽屉管理模式（L3 或点“管理”开启：展示新增/改名/排序/删除与内层磁贴角标）</summary>
    private bool _drawerEditing;
    /// <summary>当前选中的卡牌（抽屉）下标；运行时记忆上次位置</summary>
    private int _drawerIndex;
    /// <summary>当前抽屉宿主项（WidgetKind.Drawer）</summary>
    private LaunchItem? _drawerOwner;
    /// <summary>当前抽屉内层磁贴画布引用（与 UpdateSelectionHalo 共用）</summary>
    private Canvas? _drawerInnerCanvas;
    /// <summary>当前抽屉内层磁贴元素（与当前 DrawerPage.Items 对齐；管理模式下末位追加添加磁贴）</summary>
    private readonly List<Border> _drawerInnerTiles = [];
    /// <summary>内层磁贴手柄焦点下标（-1 = 在手牌层或空抽屉）</summary>
    private int _drawerFocusPos = -1;
    /// <summary>管理模式追加在内层末位的“添加磁贴”（Tag 留空）</summary>
    private Border? _drawerAddTile;
    /// <summary>拖拽磁贴/外部文件时指针是否悬停在抽屉落点上</summary>
    private bool _dragOverDrawer;
    /// <summary>开关动画版本号（防止快速连按时旧 Completed 回调误折叠）</summary>
    private int _drawerAnimVersion;
    /// <summary>抽屉改名遮罩是否打开</summary>
    private bool _renaming;
    /// <summary>「全部应用」卸载确认弹窗是否打开</summary>
    private bool _uninstallConfirmOpen;
    /// <summary>待卸载确认的应用条目</summary>
    private DrawerAllAppEntry? _pendingUninstallApp;
    /// <summary>已校验过图标有效性的应用目标集合（避免重复解码比对）</summary>
    private readonly HashSet<string> _verifiedAllAppIcons = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>居中大卡上次已挂接的主题装饰框标识（避免重复重建视觉树）</summary>
    private (TileTheme Theme, double Radius)? _drawerSheetChromeKey;
    /// <summary>「全部应用」卡片当前选中的分类</summary>
    private AllAppsCategory _drawerAllAppsCategory = AllAppsCategory.All;
    /// <summary>「全部应用」当前可用分类列表</summary>
    private List<AllAppsCategory> _drawerAllAppsCategories = [AllAppsCategory.All];
    /// <summary>「全部应用」分类标签视觉缓存（切换分类时原地更新样式并顺滑滚动，不重置滚动偏移）</summary>
    private readonly List<(AllAppsCategory Category, Border Tab, TextBlock Label, Border Indicator)> _drawerAllAppsTabs = [];
    /// <summary>「全部应用」分类条当前缓存的构造键（分类集合 + 主题）</summary>
    private string? _drawerAllAppsTabsKey;
    /// <summary>「全部应用」后台扫描中标记</summary>
    private bool _drawerAllAppsLoading;
    /// <summary>「全部应用」渲染版本号（切换分类/关抽屉时丢弃过期的异步图标回填）</summary>
    private int _drawerAllAppsRenderVersion;

    private bool DrawerHasAllApps => SettingsService.Current.DrawerShowAllApps;
    private int UserDrawerCount => _drawerOwner?.Drawers?.Count ?? 0;
    private int TotalDrawerCardCount => UserDrawerCount + (DrawerHasAllApps ? 1 : 0);
    private bool IsAllAppsCardIndex(int idx) => DrawerHasAllApps && idx == UserDrawerCount;
    private bool IsViewingAllApps => _inDrawer && _drawerExpanded && IsAllAppsCardIndex(_drawerIndex);

    private readonly record struct DrawerCardVisual(
        TileTheme Theme,
        double Radius,
        double BadgeRadius,
        Color Top,
        Color Mid,
        Color Bottom,
        Color Ink,
        Color Accent,
        Color Edge,
        FontFamily HeadingFont,
        FontFamily BodyFont,
        bool IsLight);

    /// <summary>按当前 10 套主题与可选自定义色解析抽屉卡面完整视觉参数（手牌、居中大卡、底边条共用同一套主题语言）。</summary>
    private static DrawerCardVisual ResolveDrawerCardVisual()
    {
        var settings = SettingsService.Current;
        var theme = settings.TileTheme;
        var palette = LauncherAppearance.HomeHints(settings);
        var radius = GameThemeVisuals.PanelCornerRadius(theme, 12);
        var badgeRadius = Math.Max(0, Math.Min(6, radius - 4));
        var headingFont = GameThemeVisuals.HeadingFont(theme);
        var bodyFont = GameThemeVisuals.HintFont(theme);

        if (DrawerColorSetting is { } custom)
        {
            var tone = TileStyle.DrawerAccentFor(custom);
            var stops = FanCardStyle.Gradient(tone, transparent: false);
            var top = stops[0].Color;
            var mid = stops[1].Color;
            var bottom = stops[2].Color;
            // 自定义深色卡片上优先沿用当前主题的鲜明强调色并校验高对比度，确保标题图标、加号等清晰醒目、绝不与卡片同色
            var vividAccent = LiftReadableDrawerAccent(palette.Accent, top, isLight: false, minContrast: 6.2);
            var edge = Color.FromArgb(0xC8,
                (byte)Math.Min(255, (tone.R + vividAccent.R) / 2 + 24),
                (byte)Math.Min(255, (tone.G + vividAccent.G) / 2 + 24),
                (byte)Math.Min(255, (tone.B + vividAccent.B) / 2 + 24));
            return new(theme, radius, badgeRadius, top, mid, bottom, Microsoft.UI.Colors.White, vividAccent, edge, headingFont, bodyFont, false);
        }

        // 默认跟随当前主题：取不透明主题卡面底色，保证深浅 10 套主题（含暖纸、银雾、波普漫画、黑金、赛博、像素、荧光终端、机甲）原汁原味
        Color Opaque(Color c) => Color.FromArgb(0xFF, c.R, c.G, c.B);
        var t = Opaque(palette.Top);
        var b = Opaque(palette.Bottom);
        var m = Color.FromArgb(0xFF,
            (byte)((t.R * 45 + b.R * 55) / 100),
            (byte)((t.G * 45 + b.G * 55) / 100),
            (byte)((t.B * 45 + b.B * 55) / 100));
        var isLight = palette.Ink.R < 128;
        var accent = LiftReadableDrawerAccent(palette.Accent, t, isLight, minContrast: 5.5);
        return new(theme, radius, badgeRadius, t, m, b, palette.Ink, accent, palette.Edge, headingFont, bodyFont, isLight);
    }

    /// <summary>确保抽屉卡片上的图标强调色相对卡面底色有足够明暗对比，不会与卡片同色看不清。</summary>
    private static Color LiftReadableDrawerAccent(Color accent, Color surface, bool isLight, double minContrast = 5.5)
    {
        static double Lum(Color c)
        {
            static double Lin(byte ch)
            {
                var v = ch / 255.0;
                return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }
        static double Ratio(Color a, Color b)
        {
            var la = Lum(a);
            var lb = Lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        var current = Color.FromArgb(0xFF, accent.R, accent.G, accent.B);
        if (Ratio(current, surface) >= minContrast) return current;

        var target = isLight ? Color.FromArgb(0xFF, 20, 26, 36) : Microsoft.UI.Colors.White;
        for (var step = 1; step <= 10; step++)
        {
            var t = step * 0.10;
            var candidate = Color.FromArgb(0xFF,
                (byte)Math.Round(current.R + (target.R - current.R) * t),
                (byte)Math.Round(current.G + (target.G - current.G) * t),
                (byte)Math.Round(current.B + (target.B - current.B) * t));
            if (Ratio(candidate, surface) >= minContrast) return candidate;
        }
        return target;
    }

    private static LinearGradientBrush BuildCardGradient(DrawerCardVisual v) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(0, 1),
        GradientStops =
        {
            new GradientStop { Color = v.Top, Offset = 0 },
            new GradientStop { Color = v.Mid, Offset = 0.55 },
            new GradientStop { Color = v.Bottom, Offset = 1 }
        }
    };

    private static LinearGradientBrush BuildHorizontalFade(Color color, byte peakAlpha) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 0),
        GradientStops =
        {
            new GradientStop { Color = Color.FromArgb(0x00, color.R, color.G, color.B), Offset = 0 },
            new GradientStop { Color = Color.FromArgb(peakAlpha, color.R, color.G, color.B), Offset = 0.5 },
            new GradientStop { Color = Color.FromArgb(0x00, color.R, color.G, color.B), Offset = 1 }
        }
    };

    // ---- 扇形手牌状态 ----
    private readonly List<Border> _drawerCards = [];
    private Border? _drawerAddCard;
    private bool _drawerAddCardHover;
    private int _drawerFanHover = -1;
    private bool _drawerGamepadFocus;
    private bool _fanEntrancePending;
    private long _fanEntranceUntil;
    private double _lastFanAvailWidth;
    private int _drawerLastHot = -1;
    private readonly Dictionary<(DependencyObject Target, string Property), double> _drawerFanGoals = [];
    private bool _drawerCardDragging;
    private bool _drawerCardPressing;
    private int _drawerCardPressedIndex = -1;
    private double _drawerCardStartX;
    private uint _drawerCardPointerId;
    private long _drawerCardTapBlockedUntil;

    private static Color? DrawerColorSetting => TileStyle.ParseTileColor(SettingsService.Current.DrawerColor);

    /// <summary>抽屉模态面板是否打开</summary>
    public bool IsDrawerOpen => _inDrawer;

    /// <summary>抽屉触屏手势是否可用（总开关开启且存在抽屉宿主，不受“隐藏底部拉手”限制）</summary>
    public bool DrawerSwipeActive =>
        SettingsService.Current.DrawerEnabled && (_drawerOwner ?? DrawerService.FindDrawer(_items.ToList()))?.Drawers is { Count: > 0 };

    /// <summary>主页底部极简拉手是否可见（仅 7 DIP，完全落在已有 10 DIP 底边行内，不占用磁贴区高度）</summary>
    internal bool DrawerHandleVisible =>
        SettingsService.Current.DrawerEnabled
        && !SettingsService.Current.DrawerAutoHide
        && (_drawerOwner ?? DrawerService.FindDrawer(_items.ToList()))?.Drawers is { Count: > 0 };

    /// <summary>抽屉收起时的底边上划感应区顶边（相对窗口顶部的 DIP）</summary>
    public double DrawerGestureZoneTop
    {
        get
        {
            var root = (FrameworkElement)Content;
            return Math.Max(0, root.ActualHeight - DrawerBottomGestureBand);
        }
    }

    /// <summary>抽屉打开时，判断该起点的触摸是否允许向下滑收起（手牌层随时允许；展开大卡时仅标题区或列表在顶部允许）</summary>
    public bool CanSwipeCloseDrawer(Point pointInRoot)
    {
        if (!_inDrawer || DrawerOverlay.Visibility != Visibility.Visible) return false;
        if (!_drawerExpanded) return true;
        try
        {
            var root = (FrameworkElement)Content;
            var sheetRect = DrawerSheet.TransformToVisual(root)
                .TransformBounds(new Rect(0, 0, DrawerSheet.ActualWidth, DrawerSheet.ActualHeight));
            if (pointInRoot.Y < sheetRect.Y) return true;

            var scrollRect = DrawerContentScroll.TransformToVisual(root)
                .TransformBounds(new Rect(0, 0, DrawerContentScroll.ActualWidth, DrawerContentScroll.ActualHeight));
            var inContent = pointInRoot.Y >= scrollRect.Y && pointInRoot.Y <= scrollRect.Y + scrollRect.Height;
            if (!inContent) return true;
            return DrawerContentScroll.VerticalOffset <= 4;
        }
        catch { return true; }
    }

    /// <summary>初始化抽屉拉手、手牌舞台与展开大卡事件（MainPage 构造时调用一次）</summary>
    private void InitDrawer()
    {
        _drawerInnerCanvas = DrawerInnerCanvas;
        DrawerSheet.Translation = new System.Numerics.Vector3(0, 0, 32);
        DrawerSheet.RenderTransformOrigin = new Point(0.5, 0.5);

        // 底部边缘微露条（参考系统底栏收起态）：单击呼出扇形手牌；鼠标悬停仅微微提亮上浮 1.5px
        DrawerHandle.Tapped += (_, e) =>
        {
            e.Handled = true;
            OpenDrawer(fromGamepad: false);
        };
        DrawerHandle.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
            {
                DrawerPeekBar.Opacity = 1.0;
                DrawerPeekShift.Y = -1.5;
            }
        };
        DrawerHandle.PointerExited += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !_dragOverDrawer)
            {
                DrawerPeekBar.Opacity = 0.85;
                DrawerPeekShift.Y = 0;
            }
        };
        DrawerPeekBar.Opacity = 0.85;

        // 暗色遮罩：点击空白直接关闭回主页
        DrawerMask.Tapped += (_, e) =>
        {
            e.Handled = true;
            CloseDrawer();
        };

        // 扇形手牌画布：仅在模态打开时响应，带 X+Y 双轴边界判定（不误弹）
        DrawerFanCanvas.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        DrawerFanCanvas.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !_drawerCardDragging)
                SetDrawerFanHover(IndexAtFanPoint(e.GetCurrentPoint(DrawerFanCanvas).Position));
        };
        DrawerFanCanvas.PointerMoved += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !_drawerCardDragging)
                SetDrawerFanHover(IndexAtFanPoint(e.GetCurrentPoint(DrawerFanCanvas).Position));
        };
        DrawerFanCanvas.PointerExited += (_, _) =>
        {
            if (!_drawerCardDragging) SetDrawerFanHover(-1);
        };
        DrawerFanCanvas.SizeChanged += (_, _) =>
        {
            if (!_inDrawer || _drawerExpanded || _drawerCardDragging || _drawerOwner is null) return;
            var curW = DrawerFanCanvas.ActualWidth;
            if (curW <= 8) return;
            // 刚播入场弹出动画时，若画布宽度与入场计算一致则不打断；只有窗口真的改变宽窄才重排
            if (Environment.TickCount64 < _fanEntranceUntil && Math.Abs(curW - _lastFanAvailWidth) <= 2) return;
            LayoutDrawerFan(_drawerOwner, entrance: false);
        };
        DrawerFanCanvas.PointerWheelChanged += (_, e) =>
        {
            var delta = e.GetCurrentPoint(DrawerFanCanvas).Properties.MouseWheelDelta;
            if (delta == 0) return;
            _drawerGamepadFocus = true;
            CycleDrawer(delta > 0 ? -1 : 1);
            e.Handled = true;
        };
        DrawerFanCanvas.Tapped += (_, e) =>
        {
            // 点到手牌画布上卡牌之外的透明空白：直接关闭抽屉
            if (_drawerCardDragging || Environment.TickCount64 < _drawerCardTapBlockedUntil) return;
            var pt = e.GetPosition(DrawerFanCanvas);
            if (IndexAtFanPoint(pt) < 0 && !PointInAddCard(pt))
            {
                e.Handled = true;
                CloseDrawer();
            }
        };

        // 展开大卡标题行：双击标题改名（系统「全部应用」卡不支持改名）；轻点 X 关闭回到手牌
        DrawerSheetTitleArea.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            if (!IsViewingAllApps) BeginRenameDrawerTab();
        };
        AttachDrawerPillHover(DrawerBackToFanBtn);
        DrawerBackToFanBtn.Tapped += (_, e) => { e.Handled = true; BackToDrawerFan(fromGamepad: false); };

        // 全部应用分类条：左右 LB / RB 键帽点击切分类 + 鼠标滚轮横向滚动
        AttachDrawerPillHover(DrawerAllAppsPrevCatBtn);
        DrawerAllAppsPrevCatBtn.Tapped += (_, e) => { e.Handled = true; CycleAllAppsCategory(-1); };
        AttachDrawerPillHover(DrawerAllAppsNextCatBtn);
        DrawerAllAppsNextCatBtn.Tapped += (_, e) => { e.Handled = true; CycleAllAppsCategory(1); };
        DrawerAllAppsCategoryScroll.PointerWheelChanged += (_, e) =>
        {
            var delta = e.GetCurrentPoint(DrawerAllAppsCategoryScroll).Properties.MouseWheelDelta;
            if (delta == 0 || DrawerAllAppsCategoryScroll.ScrollableWidth <= 1) return;
            var target = Math.Clamp(DrawerAllAppsCategoryScroll.HorizontalOffset - delta * 0.65, 0, DrawerAllAppsCategoryScroll.ScrollableWidth);
            DrawerAllAppsCategoryScroll.ChangeView(target, null, null, false);
            e.Handled = true;
        };
        DrawerAllAppsCategoryScroll.SizeChanged += (_, _) =>
        {
            if (IsViewingAllApps) SyncAllAppsCategoryScroll(animate: false);
        };

        // 管理条按钮（仅 L3 管理模式展开）
        AttachDrawerPillHover(DrawerBtnAddTile);
        DrawerBtnAddTile.Tapped += (_, e) => { e.Handled = true; BeginAddIntoDrawer(); };
        AttachDrawerPillHover(DrawerBtnAddTab);
        DrawerBtnAddTab.Tapped += (_, e) => { e.Handled = true; AddDrawerTab(); };
        AttachDrawerPillHover(DrawerBtnRename);
        DrawerBtnRename.Tapped += (_, e) => { e.Handled = true; BeginRenameDrawerTab(); };
        AttachDrawerPillHover(DrawerBtnMoveLeft);
        DrawerBtnMoveLeft.Tapped += (_, e) => { e.Handled = true; ShiftDrawerTab(-1); };
        AttachDrawerPillHover(DrawerBtnMoveRight);
        DrawerBtnMoveRight.Tapped += (_, e) => { e.Handled = true; ShiftDrawerTab(1); };
        AttachDrawerPillHover(DrawerBtnDeleteTab);
        DrawerBtnDeleteTab.Tapped += (_, e) => { e.Handled = true; DeleteCurrentDrawerTab(); };
    }

    private static void AttachDrawerPillHover(Border pill)
    {
        pill.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) pill.Opacity = 0.82;
        };
        pill.PointerExited += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) pill.Opacity = 1.0;
        };
    }

    /// <summary>按窗口形态设定底边微露条宽度、手牌区宽度与居中竖向大卡尺寸</summary>
    public void ApplyDrawerWidth() => ApplyDrawerWidth(relayout: true);

    private void ApplyDrawerWidth(bool relayout)
    {
        var root = (FrameworkElement)Content;
        var w = root.ActualWidth;
        var h = root.ActualHeight;
        if (w <= 0) return;

        // 底边预留条随窗口宽舒展（参考系统底栏比例，窄窗也能优雅适配）
        var peekW = Math.Min(Math.Max(120, w - 48), Math.Clamp(Math.Round(w * 0.36), 170, 280));
        DrawerPeekBar.Width = peekW;
        DrawerHandle.Width = Math.Min(w, peekW + 36);

        // 居中大卡：保证足够宽以一排同时容纳 4 个 1×1 磁贴（4*Unit + 3*Gap + 内外留白），并同步加大高度
        var cardMinH = h > 0 ? Math.Clamp(Math.Round(h * 0.74), 420, 680) : 520;
        var cardMaxH = h > 0 ? Math.Max(cardMinH, Math.Round(h * 0.86)) : 700;
        DrawerSheet.MinHeight = cardMinH;
        DrawerSheet.MaxHeight = cardMaxH;
        DrawerContentScroll.MaxHeight = Math.Max(220, cardMaxH - (IsViewingAllApps ? 148 : 110));

        var fourColMinW = Math.Ceiling(4 * Unit + 3 * Gap + 52);
        var cardW = Math.Clamp(Math.Max(fourColMinW, Math.Round(cardMinH * 0.80)), Math.Max(432, fourColMinW), 500);
        var sheetMargin = w < 460 ? 16 : w < 540 ? 24 : 36;
        DrawerSheet.HorizontalAlignment = HorizontalAlignment.Center;
        DrawerSheet.Width = Math.Min(cardW, Math.Max(260, w - sheetMargin));

        if (App.Main?.IsWideOverlay == true)
        {
            DrawerFanStage.HorizontalAlignment = HorizontalAlignment.Center;
            DrawerFanStage.Width = Math.Min(Math.Round(w * 0.88), Math.Max(320, w));
        }
        else
        {
            DrawerFanStage.HorizontalAlignment = HorizontalAlignment.Stretch;
            DrawerFanStage.Width = double.NaN;
        }

        if (relayout && _inDrawer && _drawerOwner is not null)
        {
            if (_drawerExpanded)
            {
                if (IsAllAppsCardIndex(_drawerIndex)) LayoutAllAppsContent();
                else LayoutDrawerContent(_drawerOwner);
                UpdateDrawerSelection();
            }
            else if (!_drawerCardDragging)
            {
                LayoutDrawerFan(_drawerOwner, entrance: false);
            }
        }
    }

    /// <summary>同步底边微露条、手牌与居中大卡的 10 主题视觉</summary>
    private void ApplyDrawerTheme(bool relayoutFan = true)
    {
        UpdateDrawerPeekVisual();
        // card:false 仅同步深浅主题与字体，主题装饰框由 DrawerSheetThemeChrome 精细控制
        LauncherPageTheme.ApplyPopup(DrawerOverlay, card: false);
        ApplyDrawerSheetSurface();
        UpdateDrawerManageVisuals();
        UpdateHomePageNavigationPlacement();
        if (relayoutFan && _inDrawer && !_drawerExpanded && _drawerOwner is not null && !_drawerCardDragging)
            LayoutDrawerFan(_drawerOwner, entrance: false);
    }

    /// <summary>底边微露条配色（参考系统底栏收起态并融入当前主题色、圆角与强调色高光）</summary>
    private void UpdateDrawerPeekVisual()
    {
        var v = ResolveDrawerCardVisual();
        var active = _dragOverDrawer || (_moving && _marked.Count > 0);
        var radius = GameThemeVisuals.UsesSquareWindowCorners(v.Theme) ? 0 : Math.Min(7, v.Radius);

        DrawerPeekBar.CornerRadius = new CornerRadius(radius, radius, 0, 0);
        DrawerPeekSheen.CornerRadius = new CornerRadius(radius, radius, 0, 0);
        DrawerPeekSheen.Background = BuildHorizontalFade(active ? Microsoft.UI.Colors.White : v.Accent, active ? (byte)0xB0 : (byte)0x88);

        if (active)
        {
            DrawerPeekBar.Background = new SolidColorBrush(Color.FromArgb(0xEC, v.Accent.R, v.Accent.G, v.Accent.B));
            DrawerPeekBar.Opacity = 1.0;
            DrawerPeekShift.Y = -2;
        }
        else
        {
            DrawerPeekBar.Background = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0xC8 : (byte)0xCC, v.Top.R, v.Top.G, v.Top.B));
            DrawerPeekBar.Opacity = 0.88;
            DrawerPeekShift.Y = 0;
        }
    }

    /// <summary>居中展开大卡表面：完整应用当前主题的卡面渐变、圆角、专属装饰框、标题字体、徽章与水印</summary>
    private void ApplyDrawerSheetSurface()
    {
        var v = ResolveDrawerCardVisual();
        var ink = new SolidColorBrush(v.Ink);
        var accentBrush = new SolidColorBrush(v.Accent);
        var innerRadius = Math.Max(0, v.Radius - 4);

        DrawerSheet.CornerRadius = new CornerRadius(v.Radius);
        DrawerSheet.Background = BuildCardGradient(v);
        DrawerSheet.BorderBrush = _dragOverDrawer && _inDrawer
            ? new SolidColorBrush(TileStyle.HomeFocusColor)
            : new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0xCC : (byte)0x88, v.Edge.R, v.Edge.G, v.Edge.B));
        DrawerSheet.BorderThickness = new Thickness(_dragOverDrawer && _inDrawer ? 2 : (v.Theme == TileTheme.PopComic ? 2 : 1.5));

        DrawerSheetSheen.CornerRadius = new CornerRadius(v.Radius, v.Radius, 0, 0);
        DrawerSheetSheen.Background = BuildHorizontalFade(v.Accent, v.IsLight ? (byte)0x7A : (byte)0x8E);

        DrawerSheetInnerFrame.CornerRadius = new CornerRadius(innerRadius);
        DrawerSheetInnerFrame.BorderBrush = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x26 : (byte)0x22, v.Edge.R, v.Edge.G, v.Edge.B));

        DrawerSheetDivider.Background = BuildHorizontalFade(v.Edge, v.IsLight ? (byte)0x5C : (byte)0x55);

        // 挂接当前主题专属装饰框（黑金金冠、机甲铆钉、赛博角标、像素机台、波普漫画线、荧光终端等）
        var chromeKey = (v.Theme, v.Radius);
        if (_drawerSheetChromeKey != chromeKey)
        {
            _drawerSheetChromeKey = chromeKey;
            DrawerSheetThemeChrome.Children.Clear();
            DrawerSheetThemeChrome.Children.Add(GameThemeVisuals.CreateDrawerChrome(v.Theme, v.Radius));
        }

        // 标题区徽章、字体与文字（徽章底色与图标明暗分离，确保图标锐利清晰）
        DrawerSheetIconBadge.CornerRadius = new CornerRadius(v.BadgeRadius);
        DrawerSheetIconBadge.Background = new SolidColorBrush(v.IsLight
            ? Color.FromArgb(0x16, v.Accent.R, v.Accent.G, v.Accent.B)
            : Color.FromArgb(0x38, 0x05, 0x08, 0x0C));
        DrawerSheetIconBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, v.Accent.R, v.Accent.G, v.Accent.B));
        DrawerSheetIcon.Foreground = accentBrush;

        DrawerSheetTitle.Foreground = ink;
        DrawerSheetTitle.FontFamily = v.HeadingFont;

        DrawerSheetCountBadge.CornerRadius = new CornerRadius(v.BadgeRadius);
        DrawerSheetCountBadge.Background = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x18 : (byte)0x22, v.Accent.R, v.Accent.G, v.Accent.B));
        DrawerSheetCountBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x48, v.Accent.R, v.Accent.G, v.Accent.B));
        DrawerSheetCount.Foreground = v.IsLight ? accentBrush : ink;
        DrawerSheetCount.FontFamily = v.BodyFont;

        DrawerSheetWatermark.Foreground = v.IsLight ? accentBrush : ink;
        DrawerSheetWatermark.Opacity = v.IsLight ? 0.06 : 0.05;
        DrawerSheetSerial.Foreground = ink;
        DrawerSheetSerial.FontFamily = v.BodyFont;

        // 关闭按钮：使用清晰的 X 图标 + 与卡片区分的按钮底色与高对比前景色
        DrawerBackToFanBtn.CornerRadius = new CornerRadius(v.BadgeRadius);
        DrawerBackToFanBtn.Background = new SolidColorBrush(v.IsLight
            ? Color.FromArgb(0x16, v.Ink.R, v.Ink.G, v.Ink.B)
            : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        DrawerBackToFanBtn.BorderBrush = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x42 : (byte)0x48, v.Edge.R, v.Edge.G, v.Edge.B));
        DrawerBackToFanIcon.Foreground = ink;

        // 全部应用分类条左右 LB / RB 键帽与细分隔线配色（参考小组件页风格）
        var keycapRadius = new CornerRadius(Math.Max(0, Math.Min(5, v.BadgeRadius)));
        var keycapBg = new SolidColorBrush(v.IsLight
            ? Color.FromArgb(0x16, v.Ink.R, v.Ink.G, v.Ink.B)
            : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        var keycapBorder = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x42 : (byte)0x48, v.Edge.R, v.Edge.G, v.Edge.B));
        foreach (var (btn, txt) in new[] { (DrawerAllAppsPrevCatBtn, DrawerAllAppsPrevCatText), (DrawerAllAppsNextCatBtn, DrawerAllAppsNextCatText) })
        {
            btn.CornerRadius = keycapRadius;
            btn.Background = keycapBg;
            btn.BorderBrush = keycapBorder;
            txt.Foreground = ink;
            txt.Opacity = 0.86;
            txt.FontFamily = v.BodyFont;
        }
        DrawerAllAppsCategoryRule.Background = BuildHorizontalFade(v.Edge, v.IsLight ? (byte)0x66 : (byte)0x5C);

        // 内层磁贴凹槽容器：与外层卡片形成明确明暗分区，确保内层磁贴/图标轮廓与色彩清晰可见
        DrawerContentWell.CornerRadius = new CornerRadius(Math.Max(0, v.Radius - 4));
        DrawerContentWell.Background = new SolidColorBrush(v.IsLight
            ? Color.FromArgb(0x1E, v.Ink.R, v.Ink.G, v.Ink.B)
            : Color.FromArgb(0x78, 0x05, 0x07, 0x0C));
        DrawerContentWell.BorderBrush = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x34 : (byte)0x2E, v.Edge.R, v.Edge.G, v.Edge.B));
        if (IsViewingAllApps && DrawerAllAppsService.Cached is { } cachedApps)
            BuildAllAppsCategoryBar(cachedApps);
    }

    /// <summary>抽屉设置（开关/隐藏拉手/全部应用卡片/颜色）变更后即时生效</summary>
    public void ApplyDrawerSettings()
    {
        var s = SettingsService.Current;
        if (s.DrawerEnabled && DrawerService.EnsureHost(_items, App.Main?.CurrentHomePage ?? 0))
            ConfigService.Save(_items.ToList());

        if (!s.DrawerEnabled && _inDrawer)
            CloseDrawer(animate: false);

        if (s.DrawerEnabled && s.DrawerShowAllApps && DrawerAllAppsService.Cached is null)
            EnsureAllAppsLoadedAsync();

        RenderDrawerPanel();
        ApplyDrawerTheme();
        UpdateSelection();
    }

    /// <summary>刷新抽屉状态：更新拉手可见性；模态打开时按当前阶段重绘扇形手牌或展开大卡</summary>
    private void RenderDrawerPanel()
    {
        if (_lpTile is { } pressed && _drawerInnerTiles.Contains(pressed)) CancelLongPress();
        CancelPendingTap();
        if (_drawerCardDragging) return;

        var owner = SettingsService.Current.DrawerEnabled ? DrawerService.FindDrawer(_items.ToList()) : null;
        if (owner?.Drawers is not { Count: > 0 })
        {
            _drawerOwner = null;
            _drawerInnerTiles.Clear();
            _drawerAddTile = null;
            _drawerCards.Clear();
            _drawerAddCard = null;
            DrawerInnerCanvas.Children.Clear();
            DrawerFanCanvas.Children.Clear();
            DrawerHandle.Visibility = Visibility.Collapsed;
            DrawerOverlay.Visibility = Visibility.Collapsed;
            _inDrawer = false;
            _drawerExpanded = false;
            _drawerEditing = false;
            _drawerFocusPos = -1;
            UpdateHomePageNavigationPlacement();
            return;
        }

        _drawerOwner = owner;
        var cardCount = TotalDrawerCardCount;
        var maxIdx = _drawerExpanded ? cardCount - 1 : cardCount;
        _drawerIndex = Math.Clamp(_drawerIndex, 0, Math.Max(0, maxIdx));
        if (_drawerExpanded && IsAllAppsCardIndex(_drawerIndex)) _drawerEditing = false;

        DrawerHandle.Visibility = DrawerHandleVisible && !_inDrawer ? Visibility.Visible : Visibility.Collapsed;
        UpdateDrawerPeekVisual();
        UpdateHomePageNavigationPlacement();

        if (!_inDrawer)
        {
            DrawerOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        DrawerOverlay.Visibility = Visibility.Visible;
        ApplyDrawerWidth(relayout: false);
        UpdateDrawerManageVisuals();

        if (_drawerExpanded)
        {
            DrawerFanStage.Visibility = Visibility.Collapsed;
            DrawerSheet.Visibility = Visibility.Visible;
            ApplyDrawerSheetSurface();
            UpdateDrawerSheetHeader(owner);
            if (IsAllAppsCardIndex(_drawerIndex)) LayoutAllAppsContent();
            else LayoutDrawerContent(owner);
        }
        else
        {
            DrawerSheet.Visibility = Visibility.Collapsed;
            DrawerFanStage.Visibility = Visibility.Visible;
            var entrance = _fanEntrancePending;
            _fanEntrancePending = false;
            LayoutDrawerFan(owner, entrance);
        }
    }

    private void UpdateHomePageNavigationPlacement()
    {
        if (HomePageNavigation is null) return;
        HomePageNavigation.Margin = DrawerHandleVisible
            ? new Thickness(0, 0, 0, 16)
            : new Thickness(0, 0, 0, 14);
    }

    private void UpdateDrawerSheetHeader(LaunchItem owner)
    {
        var drawers = owner.Drawers ?? [];
        if (drawers.Count == 0) return;
        var totalCards = drawers.Count + (DrawerHasAllApps ? 1 : 0);
        if (IsAllAppsCardIndex(_drawerIndex))
        {
            DrawerSheetIcon.Glyph = "\uE71D";
            DrawerSheetWatermark.Glyph = "\uE71D";
            DrawerSheetTitle.Text = "全部应用";
            var cached = DrawerAllAppsService.Cached;
            if (cached is null)
            {
                DrawerSheetCount.Text = "扫描中";
            }
            else
            {
                var shown = DrawerAllAppsService.Filter(cached, _drawerAllAppsCategory).Count;
                DrawerSheetCount.Text = shown == 0 ? "空" : $"{shown} 项";
            }
            DrawerSheetSerial.Text = $"{_drawerIndex + 1:D2} / {totalCards:D2}";
            return;
        }

        DrawerSheetIcon.Glyph = "\uE8F1";
        DrawerSheetWatermark.Glyph = "\uE8F1";
        var idx = Math.Clamp(_drawerIndex, 0, drawers.Count - 1);
        var page = drawers[idx];
        DrawerSheetTitle.Text = string.IsNullOrWhiteSpace(page.Name) ? "未命名卡牌" : page.Name;
        DrawerSheetCount.Text = page.Items.Count == 0 ? "空" : $"{page.Items.Count} 项";
        DrawerSheetSerial.Text = $"{idx + 1:D2} / {totalCards:D2}";
    }

    // ---- 开关与两阶段切换 ----

    /// <summary>呼出抽屉：打开模态暗色遮罩，从底边优雅浮起扇形手牌</summary>
    public void OpenDrawer(bool fromGamepad = false)
    {
        if (!SettingsService.Current.DrawerEnabled) return;
        if (_choiceOpen || _renaming || _uninstallConfirmOpen || _powerOpen || _perfOpen || _dlOpen || _wallpaperOpen || _fileTransferOpen || _searchOpen)
            return;

        var owner = _drawerOwner ?? DrawerService.FindDrawer(_items.ToList());
        if (owner?.Drawers is not { Count: > 0 })
        {
            if (DrawerService.EnsureHost(_items, _page))
            {
                ConfigService.Save(_items.ToList());
                owner = DrawerService.FindDrawer(_items.ToList());
            }
            if (owner?.Drawers is not { Count: > 0 }) return;
        }

        if (_inDrawer)
        {
            if (fromGamepad && !_drawerExpanded)
            {
                _drawerGamepadFocus = true;
                ApplyDrawerFanState();
            }
            return;
        }

        _drawerOwner = owner;
        var totalCards = TotalDrawerCardCount;
        _drawerIndex = Math.Clamp(_drawerIndex, 0, Math.Max(0, totalCards - 1));
        _inDrawer = true;
        _drawerExpanded = false;
        _drawerEditing = false;
        _drawerFocusPos = -1;
        _drawerFanHover = -1;
        _drawerAddCardHover = false;
        _drawerGamepadFocus = fromGamepad || (_moving && _marked.Count > 0);
        _fanEntrancePending = true;

        if (DrawerHasAllApps && DrawerAllAppsService.Cached is null)
            EnsureAllAppsLoadedAsync();

        HideHomeGamepadHelp();
        ApplyDrawerTheme(relayoutFan: false);
        RenderDrawerPanel();
        UpdateSelection(scrollToSelection: false);
        AnimateDrawerMaskIn();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
    }

    /// <summary>关闭整个抽屉模态层，直接回到主页</summary>
    public void CloseDrawer(bool animate = true)
    {
        if (!_inDrawer) return;
        ++_drawerAllAppsRenderVersion;
        _inDrawer = false;
        _drawerExpanded = false;
        _drawerEditing = false;
        _drawerFocusPos = -1;
        _drawerFanHover = -1;
        _drawerAddCardHover = false;
        _drawerGamepadFocus = false;
        _dragOverDrawer = false;

        var version = ++_drawerAnimVersion;
        if (!animate)
        {
            DrawerOverlay.Visibility = Visibility.Collapsed;
            DrawerMask.Opacity = 0;
            DrawerFanSlide.Y = 0;
            DrawerSheetSlide.Y = 0;
            DrawerSheetScale.ScaleX = DrawerSheetScale.ScaleY = 1;
            DrawerSheet.Opacity = 1;
            DrawerHandle.Visibility = DrawerHandleVisible ? Visibility.Visible : Visibility.Collapsed;
            UpdateSelection(scrollToSelection: false);
            return;
        }

        var sb = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(150), EasingFunction = ease };
        Storyboard.SetTarget(fade, DrawerMask);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);

        if (DrawerSheet.Visibility == Visibility.Visible)
        {
            var slide = new DoubleAnimation { To = 42, Duration = TimeSpan.FromMilliseconds(160), EasingFunction = ease };
            var scaleX = new DoubleAnimation { To = 0.92, Duration = TimeSpan.FromMilliseconds(160), EasingFunction = ease };
            var scaleY = new DoubleAnimation { To = 0.92, Duration = TimeSpan.FromMilliseconds(160), EasingFunction = ease };
            var sheetFade = new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(150), EasingFunction = ease };
            Storyboard.SetTarget(slide, DrawerSheetSlide);
            Storyboard.SetTargetProperty(slide, "Y");
            Storyboard.SetTarget(scaleX, DrawerSheetScale);
            Storyboard.SetTargetProperty(scaleX, "ScaleX");
            Storyboard.SetTarget(scaleY, DrawerSheetScale);
            Storyboard.SetTargetProperty(scaleY, "ScaleY");
            Storyboard.SetTarget(sheetFade, DrawerSheet);
            Storyboard.SetTargetProperty(sheetFade, "Opacity");
            sb.Children.Add(slide);
            sb.Children.Add(scaleX);
            sb.Children.Add(scaleY);
            sb.Children.Add(sheetFade);
        }
        else
        {
            var slide = new DoubleAnimation { To = _drawerFanHeight + 24, Duration = TimeSpan.FromMilliseconds(160), EasingFunction = ease };
            Storyboard.SetTarget(slide, DrawerFanSlide);
            Storyboard.SetTargetProperty(slide, "Y");
            sb.Children.Add(slide);
        }

        sb.Completed += (_, _) =>
        {
            if (version != _drawerAnimVersion || _inDrawer) return;
            DrawerOverlay.Visibility = Visibility.Collapsed;
            DrawerMask.Opacity = 0;
            DrawerFanSlide.Y = 0;
            DrawerSheetSlide.Y = 0;
            DrawerSheetScale.ScaleX = DrawerSheetScale.ScaleY = 1;
            DrawerSheet.Opacity = 1;
            DrawerHandle.Visibility = DrawerHandleVisible ? Visibility.Visible : Visibility.Collapsed;
            UpdateDrawerPeekVisual();
        };
        sb.Begin();

        UpdateSelection(scrollToSelection: false);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Back);
    }

    private void AnimateDrawerMaskIn()
    {
        var version = ++_drawerAnimVersion;
        DrawerFanSlide.Y = 0;
        DrawerSheetSlide.Y = 0;
        DrawerSheetScale.ScaleX = DrawerSheetScale.ScaleY = 1;
        DrawerSheet.Opacity = 1;
        DrawerMask.Opacity = 0;
        var sb = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, DrawerMask);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);
        sb.Completed += (_, _) =>
        {
            if (version == _drawerAnimVersion && _inDrawer) DrawerMask.Opacity = 1;
        };
        sb.Begin();
    }

    /// <summary>选中卡牌展开成居中大卡：先播放“抽牌上飞 + 其余卡牌淡退”的起手动画，再无缝衔接大卡居中弹出</summary>
    private void OpenDrawerCard(int idx, bool fromGamepad = false)
    {
        var owner = _drawerOwner ?? DrawerService.FindDrawer(_items.ToList());
        if (owner?.Drawers is not { Count: > 0 } ds) return;
        _drawerOwner = owner;
        var cardCount = TotalDrawerCardCount;
        _drawerIndex = Math.Clamp(idx, 0, cardCount - 1);

        // 主页编辑模式带入已标记磁贴时，点选普通卡牌直接移入该卡
        if (_moving && _marked.Count > 0)
        {
            if (IsAllAppsCardIndex(_drawerIndex))
            {
                ShowToast("「全部应用」为系统应用列表，请移入普通抽屉卡牌", ToastKind.Warning);
                return;
            }
            MoveMarkedIntoDrawer(_drawerIndex);
            return;
        }
        if (IsAllAppsCardIndex(_drawerIndex)) _drawerEditing = false;

        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);

        var version = ++_drawerAnimVersion;
        void ShowCenteredSheet()
        {
            if (version != _drawerAnimVersion || !_inDrawer) return;
            _drawerExpanded = true;
            _drawerGamepadFocus = fromGamepad;
            _drawerFanHover = -1;
            _drawerAddCardHover = false;
            RenderDrawerPanel();
            _drawerFocusPos = _drawerInnerTiles.Count > 0 ? 0 : -1;
            UpdateSelection(scrollToSelection: false);
            AnimateDrawerSheetIn(version);
        }

        // 若手牌正在显示且命中对应卡牌，先播一段约 125ms 的“抽牌飞起”动画再切到居中大卡
        if (!_drawerExpanded && DrawerFanStage.Visibility == Visibility.Visible && _drawerIndex < _drawerCards.Count)
        {
            var sb = new Storyboard();
            var pickEase = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            const int drawMs = 125;

            void AddAnim(DependencyObject target, string prop, double to, int ms, EasingFunctionBase ease)
            {
                var a = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = ease };
                Storyboard.SetTarget(a, target);
                Storyboard.SetTargetProperty(a, prop);
                sb.Children.Add(a);
            }

            for (var i = 0; i < _drawerCards.Count; i++)
            {
                var card = _drawerCards[i];
                if (card.RenderTransform is not TransformGroup { Children: [ScaleTransform s, RotateTransform r, TranslateTransform m] })
                    continue;
                if (i == _drawerIndex)
                {
                    Canvas.SetZIndex(card, 1200);
                    AddAnim(s, "ScaleX", 1.24, drawMs, pickEase);
                    AddAnim(s, "ScaleY", 1.24, drawMs, pickEase);
                    AddAnim(r, "Angle", 0, drawMs, pickEase);
                    AddAnim(m, "Y", m.Y - Math.Round(68 * _drawerFanScale), drawMs, pickEase);
                    AddAnim(card, "Opacity", 0.15, drawMs, pickEase);
                }
                else
                {
                    AddAnim(m, "Y", m.Y + Math.Round(46 * _drawerFanScale), drawMs, fadeEase);
                    AddAnim(card, "Opacity", 0, drawMs, fadeEase);
                }
            }
            if (_drawerAddCard is { } add && add.RenderTransform is TransformGroup { Children: [_, _, TranslateTransform addMove] })
            {
                AddAnim(addMove, "Y", addMove.Y + Math.Round(46 * _drawerFanScale), drawMs, fadeEase);
                AddAnim(add, "Opacity", 0, drawMs, fadeEase);
            }

            sb.Completed += (_, _) => ShowCenteredSheet();
            sb.Begin();
            return;
        }

        _inDrawer = true;
        ShowCenteredSheet();
    }

    /// <summary>居中大卡平滑缩回，再无缝恢复底边扇形手牌（“收起”按钮 / 手柄 B）</summary>
    private void BackToDrawerFan(bool fromGamepad = true)
    {
        if (!_inDrawer || !_drawerExpanded) return;
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Back);

        var version = ++_drawerAnimVersion;
        var sb = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        const int outMs = 135;

        void AddAnim(DependencyObject target, string prop, double to)
        {
            var a = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(outMs), EasingFunction = ease };
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, prop);
            sb.Children.Add(a);
        }
        AddAnim(DrawerSheet, "Opacity", 0);
        AddAnim(DrawerSheetScale, "ScaleX", 0.90);
        AddAnim(DrawerSheetScale, "ScaleY", 0.90);
        AddAnim(DrawerSheetSlide, "Y", 48);

        sb.Completed += (_, _) =>
        {
            if (version != _drawerAnimVersion || !_inDrawer) return;
            DrawerSheet.Opacity = 1;
            DrawerSheetScale.ScaleX = DrawerSheetScale.ScaleY = 1;
            DrawerSheetSlide.Y = 0;
            _drawerExpanded = false;
            _drawerFocusPos = -1;
            _drawerGamepadFocus = fromGamepad;
            _drawerFanHover = -1;
            _drawerAddCardHover = false;
            _fanEntrancePending = true;
            RenderDrawerPanel();
            UpdateSelection(scrollToSelection: false);
        };
        sb.Begin();
    }

    /// <summary>居中大卡弹出动画：从略低、略小处丝滑上浮放大至窗口正中，衔接前面的抽牌动作</summary>
    private void AnimateDrawerSheetIn(int version)
    {
        DrawerSheet.Opacity = 0;
        DrawerSheetScale.ScaleX = DrawerSheetScale.ScaleY = 0.86;
        DrawerSheetSlide.Y = 74;

        var sb = new Storyboard();
        var moveEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var settleEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.14 };
        void Add(DependencyObject target, string prop, double to, int ms, EasingFunctionBase ease)
        {
            var anim = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = ease };
            Storyboard.SetTarget(anim, target);
            Storyboard.SetTargetProperty(anim, prop);
            sb.Children.Add(anim);
        }
        Add(DrawerSheet, "Opacity", 1, 180, moveEase);
        Add(DrawerSheetScale, "ScaleX", 1, 260, settleEase);
        Add(DrawerSheetScale, "ScaleY", 1, 260, settleEase);
        Add(DrawerSheetSlide, "Y", 0, 260, settleEase);
        sb.Completed += (_, _) =>
        {
            if (version != _drawerAnimVersion || !_inDrawer || !_drawerExpanded) return;
            DrawerSheet.Opacity = 1;
            DrawerSheetScale.ScaleX = DrawerSheetScale.ScaleY = 1;
            DrawerSheetSlide.Y = 0;
        };
        sb.Begin();
    }

    // ==================== 阶段 1：扇形手牌构建与动画 ====================

    private void LayoutDrawerFan(LaunchItem item, bool entrance)
    {
        var canvas = DrawerFanCanvas;
        canvas.Children.Clear();
        _drawerCards.Clear();
        _drawerAddCard = null;
        _drawerAddCardHover = false;

        var drawers = item.Drawers ?? [];
        if (drawers.Count == 0) return;

        var accent = DrawerColorSetting ?? TileStyle.AccentFor(item);
        var rootEl = (FrameworkElement)Content;
        var rootW = rootEl.ActualWidth;
        var rootH = rootEl.ActualHeight;
        var avail = canvas.ActualWidth > 8
            ? canvas.ActualWidth
            : (!double.IsNaN(DrawerFanStage.Width) && DrawerFanStage.Width > 8
                ? DrawerFanStage.Width
                : Math.Max(280, rootW - 16));

        var userCount = drawers.Count;
        var hasAllApps = DrawerHasAllApps;
        var cardCount = userCount + (hasAllApps ? 1 : 0);
        var slots = cardCount + 1; // 呼出态末尾带一张“+ 添加卡牌”，无需在牌堆上方堆额外控件
        var scale = FanCardStyle.ScaleForViewport(avail, rootH, slots);
        _drawerFanScale = scale;
        _drawerCardHeight = Math.Round(DrawerCardHeight * scale);
        _drawerFanLift = Math.Round(DrawerFanLift * scale);
        _drawerFanEdgeDrop = Math.Round(DrawerFanEdgeDrop * scale);
        var exposed = Math.Round(FanCardStyle.ExposedHeight * scale);
        _drawerFanHeight = Math.Max(Math.Round(DrawerFanHeight * scale), exposed + _drawerFanLift + 36);
        _drawerFanRestTop = _drawerFanHeight - exposed;
        canvas.Height = _drawerFanHeight;

        _lastFanAvailWidth = avail;
        var cardW = FanCardStyle.CardWidth(avail, scale);
        var track = FanCardStyle.Arrange(avail, cardW, _drawerCardHeight, slots, scale);

        canvas.Clip = new RectangleGeometry { Rect = new Rect(0, 0, Math.Max(1, avail), _drawerFanHeight) };

        for (var i = 0; i < userCount; i++)
        {
            var idx = i;
            var card = BuildDrawerCard(drawers[i], idx, cardW, _drawerCardHeight, accent);
            Canvas.SetLeft(card, track.Left(idx));
            Canvas.SetTop(card, _drawerFanRestTop + track.Drop(idx, _drawerFanEdgeDrop));
            card.RenderTransformOrigin = new Point(0.5, 1);
            var group = new TransformGroup();
            group.Children.Add(new ScaleTransform());
            group.Children.Add(new RotateTransform());
            group.Children.Add(new TranslateTransform());
            card.RenderTransform = group;
            AttachDrawerCardInput(card, idx, canvas);
            canvas.Children.Add(card);
            _drawerCards.Add(card);
        }

        if (hasAllApps)
        {
            var allAppsIdx = userCount;
            var allAppsCard = BuildAllAppsFanCard(allAppsIdx, cardW, _drawerCardHeight);
            Canvas.SetLeft(allAppsCard, track.Left(allAppsIdx));
            Canvas.SetTop(allAppsCard, _drawerFanRestTop + track.Drop(allAppsIdx, _drawerFanEdgeDrop));
            allAppsCard.RenderTransformOrigin = new Point(0.5, 1);
            var allGroup = new TransformGroup();
            allGroup.Children.Add(new ScaleTransform());
            allGroup.Children.Add(new RotateTransform());
            allGroup.Children.Add(new TranslateTransform());
            allAppsCard.RenderTransform = allGroup;
            AttachDrawerCardInput(allAppsCard, allAppsIdx, canvas);
            canvas.Children.Add(allAppsCard);
            _drawerCards.Add(allAppsCard);
        }

        var addCard = BuildDrawerAddCard(cardW, _drawerCardHeight);
        Canvas.SetLeft(addCard, track.Left(cardCount));
        Canvas.SetTop(addCard, _drawerFanRestTop + track.Drop(cardCount, _drawerFanEdgeDrop));
        addCard.RenderTransformOrigin = new Point(0.5, 1);
        var addGroup = new TransformGroup();
        addGroup.Children.Add(new ScaleTransform());
        addGroup.Children.Add(new RotateTransform());
        addGroup.Children.Add(new TranslateTransform());
        addCard.RenderTransform = addGroup;
        AttachDrawerAddCardInput(addCard);
        canvas.Children.Add(addCard);
        _drawerAddCard = addCard;

        _drawerFanGoals.Clear();
        _drawerLastHot = -1;
        if (entrance)
        {
            _fanEntranceUntil = Environment.TickCount64 + 340 + slots * 24;
            foreach (var card in _drawerCards) SeedFanEntrance(card);
            if (_drawerAddCard is { } add) SeedFanEntrance(add);
            ApplyDrawerFanState(animate: true, entrance: true);
        }
        else
        {
            ApplyDrawerFanState(animate: false, entrance: false);
        }
    }

    private void SeedFanEntrance(Border card)
    {
        if (card.RenderTransform is not TransformGroup { Children: [ScaleTransform scale, RotateTransform rotate, TranslateTransform move] })
            return;
        scale.ScaleX = scale.ScaleY = 0.78;
        rotate.Angle = 0;
        move.X = 0;
        move.Y = Math.Round(_drawerFanHeight * 0.68 + 28);
        card.Opacity = 0;
    }

    private void ApplyDrawerFanState(bool animate = true, bool entrance = false)
    {
        var n = _drawerCards.Count;
        if (n == 0) return;
        var slots = _drawerAddCard is not null ? n + 1 : n;
        var mid = (slots - 1) / 2.0;

        var hotIndex = _drawerFanHover >= 0
            ? _drawerFanHover
            : (_drawerGamepadFocus && _inDrawer && !_drawerExpanded && _drawerIndex < n ? _drawerIndex : -1);
        var lastHot = _drawerLastHot;

        var sb = new Storyboard();
        var moveEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var liftEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = entrance ? 0.34 : 0.26 };

        void Anim(DependencyObject target, string property, double to, EasingFunctionBase ease, int delayMs = 0, int durationMs = 0)
        {
            var key = (target, property);
            if (animate && !entrance && _drawerFanGoals.TryGetValue(key, out var goal) && Math.Abs(goal - to) < 0.01) return;
            _drawerFanGoals[key] = to;
            if (!animate)
            {
                SetFanValue(target, property, to);
                return;
            }
            var ms = durationMs > 0 ? durationMs : (entrance ? 270 : FanCardStyle.SelectionMilliseconds);
            var anim = new DoubleAnimation
            {
                To = to,
                BeginTime = delayMs > 0 ? TimeSpan.FromMilliseconds(delayMs) : TimeSpan.Zero,
                Duration = TimeSpan.FromMilliseconds(ms),
                EasingFunction = ease
            };
            Storyboard.SetTarget(anim, target);
            Storyboard.SetTargetProperty(anim, property);
            sb.Children.Add(anim);
        }

        void AnimOpacity(Border card, double to, int delayMs)
        {
            if (!animate)
            {
                card.Opacity = to;
                return;
            }
            if (!entrance)
            {
                card.Opacity = to;
                return;
            }
            var fade = new DoubleAnimation
            {
                To = to,
                BeginTime = delayMs > 0 ? TimeSpan.FromMilliseconds(delayMs) : TimeSpan.Zero,
                Duration = TimeSpan.FromMilliseconds(170),
                EasingFunction = moveEase
            };
            Storyboard.SetTarget(fade, card);
            Storyboard.SetTargetProperty(fade, "Opacity");
            sb.Children.Add(fade);
        }

        var v = ResolveDrawerCardVisual();
        var restBorder = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0xB0 : (byte)0x72, v.Edge.R, v.Edge.G, v.Edge.B));
        var hotBorder = new SolidColorBrush(Color.FromArgb(0xF5, v.Accent.R, v.Accent.G, v.Accent.B));

        for (var i = 0; i < n; i++)
        {
            var card = _drawerCards[i];
            if (card.RenderTransform is not TransformGroup { Children: [ScaleTransform scale, RotateTransform rotate, TranslateTransform move] })
                continue;
            var hot = i == hotIndex;
            var delay = entrance ? i * 24 : 0;
            var restY = mid > 0 ? Math.Pow(Math.Abs(i - mid) / mid, 2) * _drawerFanEdgeDrop : 0;
            var push = FanCardStyle.NeighborPush(i, hotIndex, _drawerFanScale);
            EasingFunctionBase ease = (hot || entrance) ? liftEase : moveEase;
            Anim(scale, "ScaleX", hot ? DrawerFanHotScale : 1, ease, delay);
            Anim(scale, "ScaleY", hot ? DrawerFanHotScale : 1, ease, delay);
            Anim(rotate, "Angle", hot ? 0 : (i - mid) * DrawerFanTilt, moveEase, delay);
            Anim(move, "X", push, moveEase, delay);
            Anim(move, "Y", hot ? -_drawerFanLift - restY : 0, ease, delay);
            AnimOpacity(card, 1, delay);
            card.BorderThickness = new Thickness(hot ? 2.5 : (v.Theme == TileTheme.PopComic ? 2 : 1.5));
            card.BorderBrush = hot ? hotBorder : restBorder;
            Canvas.SetZIndex(card, hot ? 1000
                : i == lastHot ? 999
                : (int)Math.Max(1, slots - Math.Ceiling(Math.Abs(i - mid))));
        }

        if (_drawerAddCard is { } add
            && add.RenderTransform is TransformGroup { Children: [ScaleTransform addScale, RotateTransform addRotate, TranslateTransform addMove] })
        {
            var hotAdd = _drawerAddCardHover || (_drawerGamepadFocus && _drawerFanHover < 0 && _inDrawer && !_drawerExpanded && _drawerIndex >= n);
            var delay = entrance ? n * 24 : 0;
            var addRestY = mid > 0 ? Math.Pow(Math.Abs(n - mid) / mid, 2) * _drawerFanEdgeDrop : 0;
            Anim(addScale, "ScaleX", hotAdd ? DrawerFanHotScale : 1, liftEase, delay);
            Anim(addScale, "ScaleY", hotAdd ? DrawerFanHotScale : 1, liftEase, delay);
            Anim(addRotate, "Angle", (n - mid) * DrawerFanTilt, moveEase, delay);
            Anim(addMove, "X", 0, moveEase, delay);
            Anim(addMove, "Y", hotAdd ? -_drawerFanLift - addRestY : 0, liftEase, delay);
            AnimOpacity(add, hotAdd ? 1 : 0.88, delay);
            add.BorderBrush = hotAdd ? hotBorder : restBorder;
            Canvas.SetZIndex(add, hotAdd ? 1001 : (int)Math.Max(1, slots - Math.Ceiling(Math.Abs(n - mid))));
        }

        if (hotIndex >= 0) _drawerLastHot = hotIndex;
        if (sb.Children.Count > 0) sb.Begin();
    }

    private static void SetFanValue(DependencyObject target, string property, double value)
    {
        switch (target)
        {
            case ScaleTransform scale when property == "ScaleX": scale.ScaleX = value; break;
            case ScaleTransform scale when property == "ScaleY": scale.ScaleY = value; break;
            case RotateTransform rotate when property == "Angle": rotate.Angle = value; break;
            case TranslateTransform move when property == "X": move.X = value; break;
            case TranslateTransform move when property == "Y": move.Y = value; break;
        }
    }

    /// <summary>双轴命中判定（检查 X 与 Y）：指针在卡牌上方透明空白区时返回 -1，彻底杜绝提前乱弹</summary>
    private int IndexAtFanPoint(Point p)
    {
        var minY = _drawerFanHover >= 0 || _drawerGamepadFocus
            ? _drawerFanRestTop - _drawerFanLift - 12
            : _drawerFanRestTop - 8;
        if (p.Y < minY) return -1;
        return IndexAtFanX(p.X);
    }

    private int IndexAtFanX(double x)
    {
        if (_drawerAddCard is { } add)
        {
            var addLeft = Canvas.GetLeft(add);
            if (!double.IsNaN(addLeft) && x >= addLeft - 6) return -1;
        }
        var best = -1;
        var bestDist = double.MaxValue;
        for (var i = 0; i < _drawerCards.Count; i++)
        {
            var card = _drawerCards[i];
            var center = Canvas.GetLeft(card) + card.Width / 2;
            var dist = Math.Abs(x - center);
            if (dist < bestDist) { bestDist = dist; best = i; }
        }
        return bestDist <= Math.Max(46, (_drawerCards.FirstOrDefault()?.Width ?? 200) * 0.52) ? best : -1;
    }

    private bool PointInAddCard(Point p)
    {
        if (_drawerAddCard is not { } add) return false;
        var left = Canvas.GetLeft(add);
        var top = Canvas.GetTop(add);
        return !double.IsNaN(left) && p.X >= left - 6 && p.X <= left + add.Width + 6 && p.Y >= top - _drawerFanLift;
    }

    private void SetDrawerFanHover(int idx)
    {
        var wasGamepad = _drawerGamepadFocus;
        _drawerGamepadFocus = false;
        if (_drawerFanHover == idx)
        {
            if (wasGamepad) ApplyDrawerFanState();
            return;
        }
        _drawerFanHover = idx;
        if (idx >= 0) _drawerIndex = idx;
        ApplyDrawerFanState();
    }

    private Border BuildDrawerCard(DrawerPage page, int idx, double w, double h, Color _)
    {
        var v = ResolveDrawerCardVisual();
        var ink = new SolidColorBrush(v.Ink);
        var accentBrush = new SolidColorBrush(v.Accent);

        var card = new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(v.Radius),
            Background = BuildCardGradient(v),
            BorderThickness = new Thickness(v.Theme == TileTheme.PopComic ? 2 : 1.5),
            BorderBrush = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0xB0 : (byte)0x72, v.Edge.R, v.Edge.G, v.Edge.B)),
            Tag = idx
        };

        var compact = w < 140;
        var ultraCompact = w < 112;
        var body = new Grid
        {
            Padding = ultraCompact ? new Thickness(7, 8, 7, 7) : compact ? new Thickness(9, 10, 9, 9) : new Thickness(13, 12, 13, 11),
            IsHitTestVisible = false
        };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBadge = new Border
        {
            Width = ultraCompact ? 16 : compact ? 18 : 22,
            Height = ultraCompact ? 16 : compact ? 18 : 22,
            CornerRadius = new CornerRadius(v.BadgeRadius),
            Background = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x22 : (byte)0x2C, v.Accent.R, v.Accent.G, v.Accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, v.Accent.R, v.Accent.G, v.Accent.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, ultraCompact ? 4 : compact ? 5 : 7, 0),
            Child = new FontIcon
            {
                Glyph = "\uE8F1",
                FontSize = ultraCompact ? 9 : compact ? 10 : 11.5,
                Foreground = accentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        title.Children.Add(iconBadge);

        var name = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(page.Name) ? "未命名卡牌" : page.Name,
            FontSize = ultraCompact ? 11 : compact ? 12.5 : 14.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = v.HeadingFont,
            Foreground = ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(name, 1);
        title.Children.Add(name);

        if (!compact)
        {
            var countBadge = new Border
            {
                CornerRadius = new CornerRadius(v.BadgeRadius),
                Padding = new Thickness(5, 1, 5, 1),
                Background = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x16 : (byte)0x20, v.Accent.R, v.Accent.G, v.Accent.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, v.Accent.R, v.Accent.G, v.Accent.B)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = page.Items.Count == 0 ? "空" : $"{page.Items.Count}",
                    FontSize = 10,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    FontFamily = v.BodyFont,
                    Foreground = v.IsLight ? accentBrush : ink,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(countBadge, 2);
            title.Children.Add(countBadge);
        }
        body.Children.Add(title);

        var divider = new Border
        {
            Height = 1,
            Margin = ultraCompact ? new Thickness(0, 5, 0, 5) : new Thickness(0, 7, 0, 7),
            Background = BuildHorizontalFade(v.Edge, v.IsLight ? (byte)0x50 : (byte)0x48)
        };
        Grid.SetRow(divider, 1);
        body.Children.Add(divider);

        var maxPreview = ultraCompact ? 2 : compact ? 3 : 4;
        var preview = new StackPanel { Spacing = ultraCompact ? 1.5 : 2.5 };
        var previewIndex = 0;
        foreach (var sub in page.Items.Take(maxPreview))
        {
            preview.Children.Add(new TextBlock
            {
                Text = "· " + (string.IsNullOrWhiteSpace(sub.Name) ? "未命名" : sub.Name),
                FontSize = ultraCompact ? 9.5 : compact ? 10 : 11.5,
                FontFamily = v.BodyFont,
                Opacity = Math.Max(0.28, 0.88 - previewIndex * 0.19),
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            previewIndex++;
        }
        if (page.Items.Count == 0)
            preview.Children.Add(new TextBlock
            {
                Text = ultraCompact ? "空卡牌" : "空卡牌 · 点击展开",
                FontSize = ultraCompact ? 9 : compact ? 9.5 : 11,
                FontFamily = v.BodyFont,
                Opacity = 0.62,
                Foreground = ink
            });
        else if (page.Items.Count > maxPreview)
            preview.Children.Add(new TextBlock
            {
                Text = $"等 {page.Items.Count} 项…",
                FontSize = ultraCompact ? 9 : 10.5,
                FontFamily = v.BodyFont,
                Opacity = 0.42,
                Foreground = ink
            });
        Grid.SetRow(preview, 2);
        body.Children.Add(preview);

        var sheen = new Border
        {
            Height = 2,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(v.Radius, v.Radius, 0, 0),
            Background = BuildHorizontalFade(v.Accent, v.IsLight ? (byte)0x70 : (byte)0x84),
            IsHitTestVisible = false
        };
        var innerFrame = new Border
        {
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(Math.Max(0, v.Radius - 3)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x20 : (byte)0x1C, v.Edge.R, v.Edge.G, v.Edge.B)),
            IsHitTestVisible = false
        };
        var themeChrome = GameThemeVisuals.CreateDrawerChrome(v.Theme, v.Radius);

        var watermark = new FontIcon
        {
            Glyph = "\uE8F1",
            FontSize = Math.Max(26, Math.Round(46 * _drawerFanScale)),
            Opacity = v.IsLight ? 0.08 : 0.07,
            Foreground = v.IsLight ? accentBrush : ink,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, Math.Round(34 * _drawerFanScale), 8, 0),
            IsHitTestVisible = false
        };

        var rootGrid = new Grid();
        rootGrid.Children.Add(sheen);
        rootGrid.Children.Add(innerFrame);
        rootGrid.Children.Add(themeChrome);
        rootGrid.Children.Add(body);
        rootGrid.Children.Add(watermark);

        // 管理模式在卡牌右上角附带删除/改名快捷小徽标，方便触屏直接操作
        if (_drawerEditing)
        {
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 6, 0)
            };
            var renameBtn = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x16, 0x1A, 0x24)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = new FontIcon
                {
                    Glyph = "\uE8AC",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            renameBtn.Tapped += (_, e) =>
            {
                e.Handled = true;
                _drawerIndex = idx;
                BeginRenameDrawerTab();
            };
            actions.Children.Add(renameBtn);

            if ((_drawerOwner?.Drawers?.Count ?? 0) > 1)
            {
                var delBtn = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(0xD8, 0xD8, 0x3B, 0x3B)),
                    Child = new FontIcon
                    {
                        Glyph = "\uE711",
                        FontSize = 10,
                        Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                delBtn.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    _drawerIndex = idx;
                    DeleteCurrentDrawerTab();
                };
                actions.Children.Add(delBtn);
            }
            rootGrid.Children.Add(actions);
        }

        card.Child = rootGrid;
        return card;
    }

    /// <summary>卡牌触屏/鼠标交互：单击直接展开大卡（告别二段点击）；水平拖动在卡牌间滑览（管理模式=拖动排序）</summary>
    private void AttachDrawerCardInput(Border card, int idx, Canvas canvas)
    {
        card.PointerPressed += (_, e) =>
        {
            if (_drawerCardDragging) return;
            _drawerCardPressing = true;
            _drawerCardPressedIndex = idx;
            _drawerCardPointerId = e.Pointer.PointerId;
            _drawerCardStartX = e.GetCurrentPoint(canvas).Position.X;
            card.CapturePointer(e.Pointer);
        };

        card.PointerMoved += (_, e) =>
        {
            if (!_drawerCardPressing || e.Pointer.PointerId != _drawerCardPointerId) return;
            var x = e.GetCurrentPoint(canvas).Position.X;
            if (!_drawerCardDragging && Math.Abs(x - _drawerCardStartX) < 12) return;
            _drawerCardDragging = true;
            _drawerCardTapBlockedUntil = Environment.TickCount64 + 420;
            SetDrawerFanHover(IndexAtFanX(x));
        };

        card.PointerReleased += (_, e) =>
        {
            if (e.Pointer.PointerId != _drawerCardPointerId) return;
            var dragging = _drawerCardDragging;
            var from = _drawerCardPressedIndex;
            var endX = e.GetCurrentPoint(canvas).Position.X;
            _drawerCardDragging = false;
            _drawerCardPressing = false;
            _drawerCardPressedIndex = -1;
            card.ReleasePointerCapture(e.Pointer);
            if (!dragging) return;
            if (_drawerEditing && from >= 0) ReorderDrawerCard(from, endX);
            else
            {
                _drawerFanHover = Math.Max(0, _drawerIndex);
                ApplyDrawerFanState();
            }
        };

        card.PointerCaptureLost += (_, _) =>
        {
            _drawerCardPressing = false;
            if (!_drawerCardDragging) return;
            _drawerCardDragging = false;
            _drawerCardPressedIndex = -1;
            SetDrawerFanHover(-1);
        };

        card.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (_drawerCardDragging || Environment.TickCount64 < _drawerCardTapBlockedUntil) return;
            OpenDrawerCard(idx, fromGamepad: false);
        };
    }

    private Border BuildDrawerAddCard(double w, double h)
    {
        var v = ResolveDrawerCardVisual();
        var ink = new SolidColorBrush(v.Ink);
        var accent = new SolidColorBrush(v.Accent);
        var compactAdd = w < 130;
        var addIconBox = compactAdd ? 28 : 36;
        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = compactAdd ? 5 : 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, Math.Round(24 * _drawerFanScale), 0, 0),
            IsHitTestVisible = false
        };
        stack.Children.Add(new Border
        {
            Width = addIconBox,
            Height = addIconBox,
            CornerRadius = new CornerRadius(Math.Max(0, v.BadgeRadius + 2)),
            Background = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x20 : (byte)0x28, v.Accent.R, v.Accent.G, v.Accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, v.Accent.R, v.Accent.G, v.Accent.B)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = "\uE710",
                FontSize = compactAdd ? 14 : 17,
                Foreground = accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        stack.Children.Add(new TextBlock
        {
            Text = compactAdd ? "添加" : "添加卡牌",
            FontSize = compactAdd ? 10.5 : 12,
            FontFamily = v.HeadingFont,
            Opacity = 0.82,
            Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var content = new Grid();
        content.Children.Add(GameThemeVisuals.CreateDrawerChrome(v.Theme, v.Radius));
        content.Children.Add(stack);
        return new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(v.Radius),
            Background = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0xE8 : (byte)0xDC, v.Bottom.R, v.Bottom.G, v.Bottom.B)),
            BorderThickness = new Thickness(v.Theme == TileTheme.PopComic ? 2 : 1.5),
            BorderBrush = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0xA0 : (byte)0x66, v.Edge.R, v.Edge.G, v.Edge.B)),
            Child = content
        };
    }

    private void AttachDrawerAddCardInput(Border card)
    {
        card.PointerEntered += (_, _) => { _drawerAddCardHover = true; ApplyDrawerFanState(); };
        card.PointerExited += (_, _) => { _drawerAddCardHover = false; ApplyDrawerFanState(); };
        card.Tapped += (_, e) =>
        {
            e.Handled = true;
            _drawerAddCardHover = false;
            AddDrawerTab();
        };
        card.DoubleTapped += (_, e) => e.Handled = true;
    }

    /// <summary>构建扇形手牌里的「全部应用」系统卡片：与普通手牌共用主题材质，自带分类预览。</summary>
    private Border BuildAllAppsFanCard(int idx, double w, double h)
    {
        var v = ResolveDrawerCardVisual();
        var ink = new SolidColorBrush(v.Ink);
        var accentBrush = new SolidColorBrush(v.Accent);

        var card = new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(v.Radius),
            Background = BuildCardGradient(v),
            BorderThickness = new Thickness(v.Theme == TileTheme.PopComic ? 2 : 1.5),
            BorderBrush = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0xB0 : (byte)0x72, v.Edge.R, v.Edge.G, v.Edge.B)),
            Tag = idx
        };

        var compact = w < 140;
        var ultraCompact = w < 112;
        var body = new Grid
        {
            Padding = ultraCompact ? new Thickness(7, 8, 7, 7) : compact ? new Thickness(9, 10, 9, 9) : new Thickness(13, 12, 13, 11),
            IsHitTestVisible = false
        };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBadge = new Border
        {
            Width = ultraCompact ? 16 : compact ? 18 : 22,
            Height = ultraCompact ? 16 : compact ? 18 : 22,
            CornerRadius = new CornerRadius(v.BadgeRadius),
            Background = new SolidColorBrush(v.IsLight
                ? Color.FromArgb(0x16, v.Accent.R, v.Accent.G, v.Accent.B)
                : Color.FromArgb(0x38, 0x05, 0x08, 0x0C)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, v.Accent.R, v.Accent.G, v.Accent.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, ultraCompact ? 4 : compact ? 5 : 7, 0),
            Child = new FontIcon
            {
                Glyph = "\uE71D",
                FontSize = ultraCompact ? 9 : compact ? 10 : 11.5,
                Foreground = accentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        title.Children.Add(iconBadge);

        var name = new TextBlock
        {
            Text = "全部应用",
            FontSize = ultraCompact ? 11 : compact ? 12.5 : 14.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = v.HeadingFont,
            Foreground = ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(name, 1);
        title.Children.Add(name);

        var cached = DrawerAllAppsService.Cached;
        if (!compact)
        {
            var countBadge = new Border
            {
                CornerRadius = new CornerRadius(v.BadgeRadius),
                Padding = new Thickness(5, 1, 5, 1),
                Background = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x16 : (byte)0x20, v.Accent.R, v.Accent.G, v.Accent.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, v.Accent.R, v.Accent.G, v.Accent.B)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = cached is null ? "应用" : $"{cached.Count}",
                    FontSize = 10,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    FontFamily = v.BodyFont,
                    Foreground = v.IsLight ? accentBrush : ink,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(countBadge, 2);
            title.Children.Add(countBadge);
        }
        body.Children.Add(title);

        var divider = new Border
        {
            Height = 1,
            Margin = ultraCompact ? new Thickness(0, 5, 0, 5) : new Thickness(0, 7, 0, 7),
            Background = BuildHorizontalFade(v.Edge, v.IsLight ? (byte)0x50 : (byte)0x48)
        };
        Grid.SetRow(divider, 1);
        body.Children.Add(divider);

        var preview = new StackPanel { Spacing = ultraCompact ? 1.5 : 2.5 };
        var maxPreview = ultraCompact ? 2 : compact ? 3 : 4;
        if (cached is { Count: > 0 })
        {
            var cats = DrawerAllAppsService.AvailableCategories(cached).Where(c => c != AllAppsCategory.All).Take(maxPreview).ToList();
            for (var i = 0; i < cats.Count; i++)
            {
                var catCount = cached.Count(a => a.Category == cats[i]);
                preview.Children.Add(new TextBlock
                {
                    Text = $"· {DrawerAllAppsService.CategoryLabel(cats[i])} ({catCount})",
                    FontSize = ultraCompact ? 9.5 : compact ? 10 : 11.5,
                    FontFamily = v.BodyFont,
                    Opacity = Math.Max(0.32, 0.88 - i * 0.17),
                    Foreground = ink,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
        }
        else
        {
            preview.Children.Add(new TextBlock
            {
                Text = ultraCompact ? "已安装软件" : "按分类浏览全部应用",
                FontSize = ultraCompact ? 9 : compact ? 9.5 : 11,
                FontFamily = v.BodyFont,
                Opacity = 0.72,
                Foreground = ink
            });
            preview.Children.Add(new TextBlock
            {
                Text = "· 游戏 · 系统 · 网络 · 工具",
                FontSize = ultraCompact ? 9 : compact ? 9.5 : 10.5,
                FontFamily = v.BodyFont,
                Opacity = 0.48,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetRow(preview, 2);
        body.Children.Add(preview);

        var sheen = new Border
        {
            Height = 2,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(v.Radius, v.Radius, 0, 0),
            Background = BuildHorizontalFade(v.Accent, v.IsLight ? (byte)0x70 : (byte)0x84),
            IsHitTestVisible = false
        };
        var innerFrame = new Border
        {
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(Math.Max(0, v.Radius - 3)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x20 : (byte)0x1C, v.Edge.R, v.Edge.G, v.Edge.B)),
            IsHitTestVisible = false
        };
        var themeChrome = GameThemeVisuals.CreateDrawerChrome(v.Theme, v.Radius);
        var watermark = new FontIcon
        {
            Glyph = "\uE71D",
            FontSize = Math.Max(26, Math.Round(46 * _drawerFanScale)),
            Opacity = v.IsLight ? 0.08 : 0.07,
            Foreground = v.IsLight ? accentBrush : ink,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, Math.Round(34 * _drawerFanScale), 8, 0),
            IsHitTestVisible = false
        };

        var rootGrid = new Grid();
        rootGrid.Children.Add(sheen);
        rootGrid.Children.Add(innerFrame);
        rootGrid.Children.Add(themeChrome);
        rootGrid.Children.Add(body);
        rootGrid.Children.Add(watermark);
        card.Child = rootGrid;
        return card;
    }

    private void ReorderDrawerCard(int from, double endX)
    {
        var owner = _drawerOwner ?? DrawerService.FindDrawer(_items.ToList());
        if (owner?.Drawers is not { Count: > 0 } ds) return;
        if (from >= ds.Count)
        {
            SetDrawerFanHover(from);
            return;
        }
        var to = Math.Clamp(IndexAtFanX(endX), -1, ds.Count - 1);
        if (to < 0 || to == from)
        {
            SetDrawerFanHover(to);
            return;
        }
        var page = ds[from];
        ds.RemoveAt(from);
        ds.Insert(to, page);
        _drawerIndex = to;
        PersistLayout();
        RenderDrawerPanel();
        SetDrawerFanHover(to);
        ShowToast($"已调整「{page.Name}」的位置");
    }

    // ==================== 阶段 2：展开大卡与管理 ====================

    private void ToggleDrawerEditing(bool fromBack = false)
    {
        if (!_inDrawer || IsViewingAllApps) return;
        _drawerEditing = !_drawerEditing;
        RenderDrawerPanel();
        if (_drawerExpanded)
        {
            if (_drawerFocusPos >= _drawerInnerTiles.Count) _drawerFocusPos = _drawerInnerTiles.Count - 1;
            else if (_drawerFocusPos < 0 && _drawerInnerTiles.Count > 0) _drawerFocusPos = 0;
            UpdateDrawerSelection();
        }
        if (SettingsService.Current.UiSoundEnabled)
            UiSound.Play(fromBack || !_drawerEditing ? UiSoundKind.Back : UiSoundKind.Select);
    }

    private void UpdateDrawerManageVisuals()
    {
        var viewingAllApps = IsViewingAllApps;
        DrawerAllAppsCategoryPanel.Visibility = viewingAllApps ? Visibility.Visible : Visibility.Collapsed;
        DrawerManageScroll.Visibility = _drawerExpanded && _drawerEditing && !viewingAllApps ? Visibility.Visible : Visibility.Collapsed;

        var count = _drawerOwner?.Drawers?.Count ?? 0;
        var canReorder = count > 1;
        DrawerBtnMoveLeft.Visibility = canReorder ? Visibility.Visible : Visibility.Collapsed;
        DrawerBtnMoveRight.Visibility = canReorder ? Visibility.Visible : Visibility.Collapsed;
        DrawerBtnMoveLeft.Opacity = _drawerIndex > 0 ? 1.0 : 0.38;
        DrawerBtnMoveRight.Opacity = _drawerIndex < count - 1 ? 1.0 : 0.38;
        DrawerBtnDeleteTab.Opacity = count > 1 ? 1.0 : 0.45;
    }

    // ---- 「全部应用」卡片内容、分类条与异步图标加载 ----

    private async void EnsureAllAppsLoadedAsync()
    {
        if (_drawerAllAppsLoading) return;
        _drawerAllAppsLoading = true;
        try
        {
            await DrawerAllAppsService.GetAllAppsAsync();
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[抽屉全部应用] 扫描失败: {ex.Message}");
        }
        finally
        {
            _drawerAllAppsLoading = false;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_inDrawer || _drawerOwner is null) return;
            if (IsViewingAllApps)
            {
                UpdateDrawerSheetHeader(_drawerOwner);
                LayoutAllAppsContent();
                _drawerFocusPos = _drawerInnerTiles.Count > 0 ? 0 : -1;
                UpdateDrawerSelection(animateHalo: false);
            }
            else if (!_drawerExpanded && !_drawerCardDragging)
            {
                LayoutDrawerFan(_drawerOwner, entrance: false);
            }
        });
    }

    private void BuildAllAppsCategoryBar(IReadOnlyList<DrawerAllAppEntry> allApps, bool forceRebuild = false)
    {
        var categories = DrawerAllAppsService.AvailableCategories(allApps);
        _drawerAllAppsCategories = categories;
        if (!_drawerAllAppsCategories.Contains(_drawerAllAppsCategory))
            _drawerAllAppsCategory = AllAppsCategory.All;

        var multiCat = _drawerAllAppsCategories.Count > 1;
        DrawerAllAppsPrevCatBtn.Visibility = multiCat ? Visibility.Visible : Visibility.Collapsed;
        DrawerAllAppsNextCatBtn.Visibility = multiCat ? Visibility.Visible : Visibility.Collapsed;

        var v = ResolveDrawerCardVisual();
        var key = $"{v.Theme}|{v.IsLight}|{v.Accent}|{string.Join(',', categories)}";
        if (forceRebuild || _drawerAllAppsTabsKey != key || _drawerAllAppsTabs.Count != categories.Count)
        {
            _drawerAllAppsTabsKey = key;
            DrawerAllAppsCategoryBar.Children.Clear();
            _drawerAllAppsTabs.Clear();

            var sharp = v.Theme is TileTheme.PixelArcade or TileTheme.RetroCrt or TileTheme.Cyberpunk;
            foreach (var cat in _drawerAllAppsCategories)
            {
                var category = cat;
                var label = DrawerAllAppsService.CategoryLabel(category);

                // 参考小组件页的无框清爽下划线标签：选中态亮字 + 底部 2.5px 主题强调色细指示条
                var labelText = new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    FontFamily = v.BodyFont,
                    Foreground = new SolidColorBrush(v.Ink),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var indicator = new Border
                {
                    Width = 18,
                    Height = 2.5,
                    CornerRadius = new CornerRadius(sharp ? 0 : 1.25),
                    Background = new SolidColorBrush(v.Accent),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 3, 0, 0)
                };
                var stack = new StackPanel
                {
                    Spacing = 0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                stack.Children.Add(labelText);
                stack.Children.Add(indicator);

                var tab = new Border
                {
                    Height = 30,
                    Padding = new Thickness(7, 0, 7, 0),
                    CornerRadius = new CornerRadius(Math.Max(0, v.BadgeRadius)),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Child = stack
                };
                tab.PointerEntered += (_, e) =>
                {
                    if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && _drawerAllAppsCategory != category)
                        labelText.Opacity = 0.92;
                };
                tab.PointerExited += (_, e) =>
                {
                    if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && _drawerAllAppsCategory != category)
                        labelText.Opacity = 0.65;
                };
                tab.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    SelectAllAppsCategory(category);
                };
                DrawerAllAppsCategoryBar.Children.Add(tab);
                _drawerAllAppsTabs.Add((category, tab, labelText, indicator));
            }
        }

        UpdateAllAppsCategoryTabStyles();
        SyncAllAppsCategoryScroll(animate: !forceRebuild);
    }

    private void UpdateAllAppsCategoryTabStyles()
    {
        foreach (var (category, _, labelText, indicator) in _drawerAllAppsTabs)
        {
            var active = category == _drawerAllAppsCategory;
            labelText.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            labelText.Opacity = active ? 1.0 : 0.65;
            indicator.Opacity = active ? 1.0 : 0.0;
        }
    }

    /// <summary>根据可用宽度自适应居中/左对齐，并将当前选中分类平滑滚动至可视区内（避免最边缘被裁切或遮挡）。</summary>
    private void SyncAllAppsCategoryScroll(bool animate)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (!IsViewingAllApps || _drawerAllAppsTabs.Count == 0) return;
                DrawerAllAppsCategoryScroll.UpdateLayout();
                var viewportW = DrawerAllAppsCategoryScroll.ViewportWidth;
                var extentW = DrawerAllAppsCategoryBar.ActualWidth;
                if (viewportW <= 1) return;

                var fits = extentW <= viewportW + 1;
                var wantAlign = fits ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                if (DrawerAllAppsCategoryBar.HorizontalAlignment != wantAlign)
                {
                    DrawerAllAppsCategoryBar.HorizontalAlignment = wantAlign;
                    DrawerAllAppsCategoryScroll.HorizontalContentAlignment = wantAlign;
                    DrawerAllAppsCategoryScroll.UpdateLayout();
                }

                if (fits)
                {
                    if (DrawerAllAppsCategoryScroll.HorizontalOffset > 0.5)
                        DrawerAllAppsCategoryScroll.ChangeView(0, null, null, disableAnimation: true);
                    return;
                }

                var active = _drawerAllAppsTabs.FirstOrDefault(t => t.Category == _drawerAllAppsCategory);
                if (active.Tab is null) return;

                var left = active.Tab.TransformToVisual(DrawerAllAppsCategoryBar).TransformPoint(new Point(0, 0)).X;
                var right = left + active.Tab.ActualWidth;
                var maxScroll = Math.Max(0, extentW - viewportW);
                var centerOffset = Math.Clamp(left + active.Tab.ActualWidth / 2 - viewportW / 2, 0, maxScroll);
                var curOffset = DrawerAllAppsCategoryScroll.HorizontalOffset;
                // 若选中标签接近或超出左右边缘则居中滚动；若已在舒适区中央也平滑微调保证边缘标签完整露出
                if (left < curOffset + 12 || right > curOffset + viewportW - 12 || Math.Abs(centerOffset - curOffset) > 4)
                    DrawerAllAppsCategoryScroll.ChangeView(centerOffset, null, null, disableAnimation: !animate);
            }
            catch { }
        });
    }

    private void SelectAllAppsCategory(AllAppsCategory category)
    {
        if (_drawerAllAppsCategory == category) return;
        _drawerAllAppsCategory = category;
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
        if (_drawerOwner is not null) UpdateDrawerSheetHeader(_drawerOwner);
        LayoutAllAppsContent();
        DrawerContentScroll.ChangeView(null, 0, null, true);
        _drawerFocusPos = _drawerInnerTiles.Count > 0 ? 0 : -1;
        UpdateDrawerSelection(animateHalo: false);
    }

    private void CycleAllAppsCategory(int dir)
    {
        if (_drawerAllAppsCategories.Count <= 1) return;
        var cur = _drawerAllAppsCategories.IndexOf(_drawerAllAppsCategory);
        if (cur < 0) cur = 0;
        var next = ((cur + dir) % _drawerAllAppsCategories.Count + _drawerAllAppsCategories.Count) % _drawerAllAppsCategories.Count;
        SelectAllAppsCategory(_drawerAllAppsCategories[next]);
    }

    private void LayoutAllAppsContent()
    {
        var version = ++_drawerAllAppsRenderVersion;
        var canvas = DrawerInnerCanvas;
        _drawerInnerCanvas = canvas;
        canvas.Children.Clear();
        _drawerInnerTiles.Clear();
        _drawerAddTile = null;

        var rootW = ((FrameworkElement)Content).ActualWidth;
        var panelW = !double.IsNaN(DrawerSheet.Width) && DrawerSheet.Width > 0
            ? DrawerSheet.Width
            : DrawerSheet.ActualWidth > 0 ? DrawerSheet.ActualWidth : Math.Max(280, rootW - 44);
        var contentW = Math.Max(Unit, panelW - 46);
        var drawerVisual = ResolveDrawerCardVisual();

        var allApps = DrawerAllAppsService.Cached;
        if (allApps is null)
        {
            DrawerAllAppsCategoryBar.Children.Clear();
            _drawerAllAppsTabs.Clear();
            _drawerAllAppsTabsKey = null;
            var emptyH = Math.Max(Unit + 16, DrawerSheet.MinHeight > 160 ? DrawerSheet.MinHeight - 168 : 220);
            canvas.Width = contentW;
            canvas.Height = emptyH;
            var loading = new StackPanel
            {
                Width = contentW,
                Spacing = 12,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            loading.Children.Add(new ProgressRing
            {
                IsActive = true,
                Width = 28,
                Height = 28,
                Foreground = new SolidColorBrush(drawerVisual.Accent),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            loading.Children.Add(new TextBlock
            {
                Text = "正在扫描已安装应用…",
                FontSize = 13,
                FontFamily = drawerVisual.BodyFont,
                Foreground = new SolidColorBrush(drawerVisual.Ink),
                Opacity = 0.82,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            Canvas.SetLeft(loading, 0);
            Canvas.SetTop(loading, Math.Max(8, emptyH / 2 - 32));
            canvas.Children.Add(loading);
            EnsureAllAppsLoadedAsync();
            return;
        }

        BuildAllAppsCategoryBar(allApps);
        var filtered = DrawerAllAppsService.Filter(allApps, _drawerAllAppsCategory);
        if (_drawerOwner is not null) UpdateDrawerSheetHeader(_drawerOwner);

        var (cols, unit) = ComputeDrawerGridMetrics(contentW, Gap);
        var pitch = unit + Gap;

        if (filtered.Count == 0)
        {
            var emptyH = Math.Max(unit + 16, DrawerSheet.MinHeight > 160 ? DrawerSheet.MinHeight - 168 : 220);
            canvas.Width = contentW;
            canvas.Height = emptyH;
            var emptyText = new TextBlock
            {
                Width = contentW,
                Text = "该分类下暂无应用",
                FontSize = 13,
                FontFamily = drawerVisual.BodyFont,
                Foreground = new SolidColorBrush(drawerVisual.Ink),
                Opacity = 0.72,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center
            };
            Canvas.SetLeft(emptyText, 0);
            Canvas.SetTop(emptyText, Math.Max(8, emptyH / 2 - 12));
            canvas.Children.Add(emptyText);
            return;
        }

        var usedCols = Math.Min(cols, filtered.Count);
        var usedW = usedCols * pitch - Gap;
        var offsetX = Math.Max(0, (contentW - usedW) / 2);

        var pendingIcons = new List<(DrawerAllAppEntry Entry, Image Img, FontIcon Glyph)>();
        var cachedToVerify = new List<DrawerAllAppEntry>();
        var curY = 0.0;

        void PlaceAppTile(DrawerAllAppEntry entry, int colIndex, double yPos)
        {
            var k = _drawerInnerTiles.Count;
            var accent = TileStyle.Accents[Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(entry.Name)) % TileStyle.Accents.Length];
            var tile = TileStyle.BuildDrawerAppTile(entry, unit, unit, accent, drawerVisual.IsLight, out var iconImg, out var glyphIcon);
            tile.Tag = entry;
            Canvas.SetLeft(tile, offsetX + colIndex * pitch);
            Canvas.SetTop(tile, yPos);

            var kk = k;
            tile.Tapped += (_, e) =>
            {
                e.Handled = true;
                FocusDrawerItem(kk);
                LaunchDrawerAllApp(entry);
            };
            tile.RightTapped += (_, e) =>
            {
                e.Handled = true;
                FocusDrawerItem(kk);
                ShowAllAppContextMenu(tile, entry);
            };
            TileStyle.DisableInteractiveFocus(tile);
            canvas.Children.Add(tile);
            _drawerInnerTiles.Add(tile);

            if (string.IsNullOrEmpty(entry.IconPath))
                pendingIcons.Add((entry, iconImg, glyphIcon));
            else if (!_verifiedAllAppIcons.Contains(entry.Target))
                cachedToVerify.Add(entry);
        }

        if (_drawerAllAppsCategory == AllAppsCategory.All)
        {
            // 仅「全部」分类下按 A / B / C / D … / Z / # 分组排布，便于快速定位
            const double headerH = 22;
            const double headerGap = 6;
            const double groupGap = 12;
            var groups = filtered.GroupBy(e => e.InitialGroup).ToList();

            for (var g = 0; g < groups.Count; g++)
            {
                var grp = groups[g];
                if (g > 0) curY += groupGap;

                var headerGrid = new Grid
                {
                    Width = usedW,
                    Height = headerH,
                    ColumnSpacing = 8,
                    IsHitTestVisible = false
                };
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var letterBadge = new TextBlock
                {
                    Text = grp.Key.ToString(),
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    FontFamily = drawerVisual.HeadingFont,
                    Foreground = new SolidColorBrush(drawerVisual.Accent),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var rule = new Border
                {
                    Height = 1,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Color.FromArgb(drawerVisual.IsLight ? (byte)0x28 : (byte)0x2A, drawerVisual.Edge.R, drawerVisual.Edge.G, drawerVisual.Edge.B))
                };
                Grid.SetColumn(rule, 1);
                headerGrid.Children.Add(letterBadge);
                headerGrid.Children.Add(rule);
                Canvas.SetLeft(headerGrid, offsetX);
                Canvas.SetTop(headerGrid, curY);
                canvas.Children.Add(headerGrid);

                curY += headerH + headerGap;

                var col = 0;
                foreach (var entry in grp)
                {
                    PlaceAppTile(entry, col, curY);
                    col++;
                    if (col >= cols)
                    {
                        col = 0;
                        curY += pitch;
                    }
                }
                if (col > 0) curY += unit;
                else if (curY >= Gap) curY -= Gap;
            }
        }
        else
        {
            // 其余分类直接按紧凑网格连续排布，不显示 A/B/C/D 字母分组
            var col = 0;
            foreach (var entry in filtered)
            {
                PlaceAppTile(entry, col, curY);
                col++;
                if (col >= cols)
                {
                    col = 0;
                    curY += pitch;
                }
            }
            if (col > 0) curY += unit;
            else if (curY >= Gap) curY -= Gap;
        }

        canvas.Width = contentW;
        canvas.Height = Math.Max(unit + 16, curY + 8);

        if (pendingIcons.Count > 0 || cachedToVerify.Count > 0)
            LoadAllAppsIconsAsync(pendingIcons, cachedToVerify, version);
    }

    private void ShowAllAppContextMenu(FrameworkElement anchor, DrawerAllAppEntry entry)
    {
        var menu = new MenuFlyout();
        var openItem = new MenuFlyoutItem { Text = "打开", Icon = new FontIcon { Glyph = "\uE768" } };
        openItem.Click += (_, _) => LaunchDrawerAllApp(entry);
        var pinItem = new MenuFlyoutItem { Text = "添加到主页", Icon = new FontIcon { Glyph = "\uE710" } };
        pinItem.Click += (_, _) => AddDrawerAllAppToHome(entry);
        var uninstallItem = new MenuFlyoutItem { Text = "卸载…", Icon = new FontIcon { Glyph = "\uE74D" } };
        uninstallItem.Click += (_, _) => OpenUninstallConfirm(entry);
        menu.Items.Add(openItem);
        menu.Items.Add(pinItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(uninstallItem);
        menu.ShowAt(anchor);
    }

    private async void LoadAllAppsIconsAsync(
        List<(DrawerAllAppEntry Entry, Image Img, FontIcon Glyph)> pending,
        List<DrawerAllAppEntry> cachedToVerify,
        int version)
    {
        using var gate = new SemaphoreSlim(4, 4);
        var hiddenAny = 0;

        var verifyTasks = cachedToVerify.Select(async entry =>
        {
            if (version != _drawerAllAppsRenderVersion) return;
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (version != _drawerAllAppsRenderVersion) return;
                if (await IconExtractService.IsGenericPlaceholderIconAsync(entry.IconPath).ConfigureAwait(false))
                {
                    entry.HiddenNoIcon = true;
                    Interlocked.Exchange(ref hiddenAny, 1);
                }
                lock (_verifiedAllAppIcons) _verifiedAllAppIcons.Add(entry.Target);
            }
            catch { }
            finally { gate.Release(); }
        });

        var extractTasks = pending.Select(async item =>
        {
            if (version != _drawerAllAppsRenderVersion) return;
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (version != _drawerAllAppsRenderVersion) return;
                var path = await IconExtractService.GetOrExtractIconPathAsync(item.Entry.Target).ConfigureAwait(false);
                if (version != _drawerAllAppsRenderVersion) return;

                if (string.IsNullOrEmpty(path) || await IconExtractService.IsGenericPlaceholderIconAsync(path).ConfigureAwait(false))
                {
                    item.Entry.HiddenNoIcon = true;
                    lock (_verifiedAllAppIcons) _verifiedAllAppIcons.Add(item.Entry.Target);
                    Interlocked.Exchange(ref hiddenAny, 1);
                    return;
                }

                item.Entry.IconPath = path;
                lock (_verifiedAllAppIcons) _verifiedAllAppIcons.Add(item.Entry.Target);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (version != _drawerAllAppsRenderVersion) return;
                    if (Models.LaunchItem.CachedImage(path, 96) is { } src)
                    {
                        item.Img.Source = src;
                        item.Img.Visibility = Visibility.Visible;
                        item.Glyph.Visibility = Visibility.Collapsed;
                    }
                });
            }
            catch { }
            finally { gate.Release(); }
        });

        await Task.WhenAll(verifyTasks.Concat(extractTasks));

        // 若本批次筛掉了无真实图标/空白占位图标的应用，批量重排一次画布并刷新计数
        if (hiddenAny != 0 && version == _drawerAllAppsRenderVersion)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (version != _drawerAllAppsRenderVersion || !IsViewingAllApps) return;
                var prevPos = _drawerFocusPos;
                if (_drawerOwner is not null) UpdateDrawerSheetHeader(_drawerOwner);
                LayoutAllAppsContent();
                _drawerFocusPos = _drawerInnerTiles.Count > 0 ? Math.Clamp(prevPos, 0, _drawerInnerTiles.Count - 1) : -1;
                UpdateDrawerSelection(animateHalo: false);
            });
        }
    }

    private async void AddDrawerAllAppToHome(DrawerAllAppEntry? entry)
    {
        if (entry is null) return;
        var exists = _items.Any(it => !DrawerService.IsDrawer(it)
            && (string.Equals(it.Target, entry.Target, StringComparison.OrdinalIgnoreCase)
                || (it.Kind == LaunchKind.App && string.Equals(it.Name, entry.Name, StringComparison.OrdinalIgnoreCase))));
        if (exists)
        {
            ShowToast($"「{entry.Name}」已在主页", ToastKind.Warning);
            return;
        }

        var iconPath = entry.IconPath;
        if (string.IsNullOrEmpty(iconPath))
        {
            iconPath = await IconExtractService.GetOrExtractIconPathAsync(entry.Target);
            if (!string.IsNullOrEmpty(iconPath)) entry.IconPath = iconPath;
        }

        var newItem = new LaunchItem
        {
            Name = entry.Name,
            Target = entry.Target,
            Kind = LaunchKind.App,
            Size = TileSize.Small,
            PageIndex = _page,
            IconFile = string.IsNullOrEmpty(iconPath) ? null : Path.GetFileName(iconPath)
        };
        _items.Add(newItem);
        PersistLayout();
        LayoutTiles();
        UpdateSelection(scrollToSelection: false);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        ShowToast($"已将「{entry.Name}」添加到主页");
    }

    private void OpenUninstallConfirm(DrawerAllAppEntry? entry)
    {
        if (entry is null) return;
        _pendingUninstallApp = entry;
        _uninstallConfirmOpen = true;
        UninstallAppName.Text = entry.Name;
        UninstallAppGlyph.Glyph = entry.Glyph;
        if (!string.IsNullOrEmpty(entry.IconPath) && Models.LaunchItem.CachedImage(entry.IconPath, 96) is { } img)
        {
            UninstallAppIcon.Source = img;
            UninstallAppIcon.Visibility = Visibility.Visible;
            UninstallAppGlyph.Visibility = Visibility.Collapsed;
        }
        else
        {
            UninstallAppIcon.Source = null;
            UninstallAppIcon.Visibility = Visibility.Collapsed;
            UninstallAppGlyph.Visibility = Visibility.Visible;
        }
        UninstallOverlay.Visibility = Visibility.Visible;
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void CloseUninstallConfirm()
    {
        if (!_uninstallConfirmOpen) return;
        _uninstallConfirmOpen = false;
        _pendingUninstallApp = null;
        UninstallOverlay.Visibility = Visibility.Collapsed;
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Back);
    }

    private bool HandleUninstallConfirm(GamepadButtons b)
    {
        if (b.HasFlag(GamepadButtons.A)) { ConfirmUninstallAllApp(); return true; }
        if (b.HasFlag(GamepadButtons.B)) { CloseUninstallConfirm(); return true; }
        return true;
    }

    private async void ConfirmUninstallAllApp()
    {
        var entry = _pendingUninstallApp;
        _uninstallConfirmOpen = false;
        _pendingUninstallApp = null;
        UninstallOverlay.Visibility = Visibility.Collapsed;
        if (entry is null) return;

        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        ShowToast($"正在卸载「{entry.Name}」…");

        var result = await DrawerAllAppsService.UninstallAsync(entry);
        ShowToast(result.Message, result.Success ? ToastKind.Success : ToastKind.Warning);

        if (result.Success && IsViewingAllApps)
        {
            if (DrawerAllAppsService.Cached is not null)
            {
                if (_drawerOwner is not null) UpdateDrawerSheetHeader(_drawerOwner);
                LayoutAllAppsContent();
                _drawerFocusPos = _drawerInnerTiles.Count > 0 ? Math.Clamp(_drawerFocusPos, 0, _drawerInnerTiles.Count - 1) : -1;
                UpdateDrawerSelection(animateHalo: false);
            }
            else
            {
                EnsureAllAppsLoadedAsync();
            }
        }
    }

    private void LaunchDrawerAllApp(DrawerAllAppEntry entry)
    {
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        if (!DrawerAllAppsService.Launch(entry))
        {
            ShowToast($"无法启动「{entry.Name}」", ToastKind.Warning);
            return;
        }
        if (SettingsService.Current.HideAfterLaunch)
        {
            CloseDrawer(animate: false);
            App.Main?.HideToTray();
        }
    }

    private DrawerAllAppEntry? FocusedDrawerAllApp()
        => IsViewingAllApps && _drawerFocusPos >= 0 && _drawerFocusPos < _drawerInnerTiles.Count
            ? _drawerInnerTiles[_drawerFocusPos].Tag as DrawerAllAppEntry
            : null;

    /// <summary>计算抽屉展开卡片内的列数与单格磁贴尺寸：优先保证一排稳定容纳 4 个磁贴，窄窗时适度等比微缩。</summary>
    private static (int Cols, double TileUnit) ComputeDrawerGridMetrics(double contentW, double gap)
    {
        var fullCols = Math.Max(1, (int)((contentW + gap) / (Unit + gap)));
        if (fullCols >= 4) return (fullCols, Unit);
        var fit4 = Math.Floor((contentW - 3 * gap) / 4.0);
        if (fit4 >= 66) return (4, fit4);
        return (fullCols, Unit);
    }

    private void LayoutDrawerContent(LaunchItem item)
    {
        var canvas = DrawerInnerCanvas;
        _drawerInnerCanvas = canvas;
        canvas.Children.Clear();
        _drawerInnerTiles.Clear();
        _drawerAddTile = null;

        var drawers = item.Drawers ?? [];
        if (drawers.Count == 0) return;
        _drawerIndex = Math.Clamp(_drawerIndex, 0, drawers.Count - 1);
        var page = drawers[_drawerIndex];

        var rootW = ((FrameworkElement)Content).ActualWidth;
        var panelW = !double.IsNaN(DrawerSheet.Width) && DrawerSheet.Width > 0
            ? DrawerSheet.Width
            : DrawerSheet.ActualWidth > 0 ? DrawerSheet.ActualWidth : Math.Max(280, rootW - 44);
        var contentW = Math.Max(Unit, panelW - 46);
        var (cols, unit) = ComputeDrawerGridMetrics(contentW, Gap);
        var pitch = unit + Gap;
        var drawerVisual = ResolveDrawerCardVisual();

        var occ = new HashSet<(int, int)>();
        var boxes = new List<(LaunchItem Sub, int C, int R, int W, int H)>();
        foreach (var sub in page.Items)
        {
            // 抽屉内磁贴固定统一 1×1 小磁贴排布
            const int w = 1, h = 1;
            var c = -1;
            var r = -1;
            for (var rr = 0; rr < 1000 && c < 0; rr++)
                for (var cc = 0; cc + w <= cols && c < 0; cc++)
                    if (Fits(occ, cc, rr, w, h)) { c = cc; r = rr; }
            if (c < 0) continue;
            occ.Add((c, r));
            boxes.Add((sub, c, r, w, h));
        }

        (int C, int R)? addSpot = null;
        if (_drawerEditing)
        {
            for (var rr = 0; addSpot is null && rr < 1000; rr++)
                for (var cc = 0; cc < cols && addSpot is null; cc++)
                    if (Fits(occ, cc, rr, 1, 1)) addSpot = (cc, rr);
            if (addSpot is { } asp) occ.Add((asp.C, asp.R));
        }

        var rows = boxes.Count == 0 ? 1 : boxes.Max(b => b.R + b.H);
        var usedW = boxes.Count == 0 ? 0 : boxes.Max(b => b.C + b.W) * pitch - Gap;
        if (addSpot is { } sp)
        {
            rows = Math.Max(rows, sp.R + 1);
            usedW = Math.Max(usedW, (sp.C + 1) * pitch - Gap);
        }
        var canvasH = Math.Max(unit + 16, rows * pitch - Gap);
        var offsetX = Math.Max(0, (contentW - usedW) / 2);
        canvas.Width = contentW;
        canvas.Height = canvasH;

        if (boxes.Count == 0 && addSpot is null)
        {
            var emptyH = Math.Max(canvasH, DrawerSheet.MinHeight > 140 ? DrawerSheet.MinHeight - 134 : canvasH);
            canvas.Height = emptyH;
            canvas.Children.Add(BuildDrawerEmptyState(page, contentW, emptyH));
            return;
        }

        for (var k = 0; k < boxes.Count; k++)
        {
            var b = boxes[k];
            var w = b.W * unit + (b.W - 1) * Gap;
            var h = b.H * unit + (b.H - 1) * Gap;
            Border tile;
            if (b.Sub.Kind == LaunchKind.Widget && b.Sub.WidgetKind == WidgetKind.System)
            {
                var (sysTile, sysRefs) = TileStyle.BuildSystemTile(
                    b.Sub, w, h, TileStyle.AccentFor(b.Sub), TileStyle.IsNoColor(b.Sub),
                    inDrawer: true, drawerLightSurface: drawerVisual.IsLight);
                TileStyle.FillSystemTile(sysRefs, b.Sub);
                RegisterSystemTile(sysRefs, b.Sub);
                tile = sysTile;
            }
            else if (b.Sub.Kind == LaunchKind.Widget && b.Sub.WidgetKind == WidgetKind.Performance)
            {
                var (perfTile, perfRefs) = TileStyle.BuildPerformanceTile(
                    b.Sub, w, h, TileStyle.AccentFor(b.Sub), TileStyle.IsNoColor(b.Sub),
                    inDrawer: true, drawerLightSurface: drawerVisual.IsLight);
                TileStyle.FillPerformanceTile(perfRefs, b.Sub);
                _perfRefs[perfRefs] = b.Sub;
                tile = perfTile;
            }
            else
            {
                tile = TileStyle.BuildStandardTile(
                    b.Sub, null, w, h, TileStyle.AccentFor(b.Sub), TileStyle.IsNoColor(b.Sub),
                    forceSmall: true, inDrawer: true, drawerLightSurface: drawerVisual.IsLight);
            }
            tile.Tag = b.Sub;
            Canvas.SetLeft(tile, offsetX + b.C * pitch);
            Canvas.SetTop(tile, b.R * pitch);
            var kk = k;
            var sub = b.Sub;

            if (_drawerEditing) AttachDrawerTileEditOverlay(tile, sub);

            tile.Tapped += (_, e) =>
            {
                e.Handled = true;
                if (_suppressTap) { _suppressTap = false; return; }
                FocusDrawerItem(kk);
                if (_drawerEditing) return;
                DeferTap(sub, () => ActivateDrawerItem(sub), () => HandleDoubleTapOnDrawer(sub));
            };
            tile.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                HandleDoubleTapOnDrawer(sub);
            };
            AttachInnerTileDrag(tile, sub);
            TileStyle.DisableInteractiveFocus(tile);
            canvas.Children.Add(tile);
            _drawerInnerTiles.Add(tile);
        }

        if (addSpot is { } spot)
        {
            var ki = _drawerInnerTiles.Count;
            var add = CreateAddTile();
            add.Width = unit;
            add.Height = unit;
            if (FindIcon(add) is { } addIcon) addIcon.FontSize = Math.Round(unit * 0.34);
            Canvas.SetLeft(add, offsetX + spot.C * pitch);
            Canvas.SetTop(add, spot.R * pitch);
            add.Tapped += (_, e) =>
            {
                e.Handled = true;
                FocusDrawerItem(ki);
                BeginAddIntoDrawer();
            };
            add.DoubleTapped += (_, e) => e.Handled = true;
            TileStyle.DisableInteractiveFocus(add);
            canvas.Children.Add(add);
            _drawerInnerTiles.Add(add);
            _drawerAddTile = add;
        }
    }

    private void AttachDrawerTileEditOverlay(Border tile, LaunchItem sub)
    {
        if (tile.Child is not UIElement existing) return;
        tile.Child = null;
        var host = new Grid();
        host.Children.Add(existing);

        var moveOut = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x16, 0x1A, 0x24)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4),
            Child = new FontIcon
            {
                Glyph = "\uE8A7",
                FontSize = 11,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        moveOut.Tapped += (_, e) => { e.Handled = true; MoveDrawerItemToHomeDirect(sub); };

        var del = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0xD8, 0x3B, 0x3B)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4),
            Child = new FontIcon
            {
                Glyph = "\uE711",
                FontSize = 10,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        del.Tapped += (_, e) => { e.Handled = true; DeleteInnerTile(sub); };

        host.Children.Add(moveOut);
        host.Children.Add(del);
        tile.Child = host;
    }

    private StackPanel BuildDrawerEmptyState(DrawerPage page, double contentW, double canvasH)
    {
        var v = ResolveDrawerCardVisual();
        var ink = new SolidColorBrush(v.Ink);
        var accent = new SolidColorBrush(v.Accent);
        var stack = new StackPanel
        {
            Width = contentW,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(new TextBlock
        {
            Text = $"「{page.Name}」还是空的",
            FontSize = 13.5,
            FontFamily = v.HeadingFont,
            Opacity = 0.85,
            Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center
        });

        var actionBtn = new Border
        {
            Height = 36,
            Padding = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(Math.Max(0, v.BadgeRadius + 2)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(v.IsLight ? (byte)0x20 : (byte)0x2C, v.Accent.R, v.Accent.G, v.Accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x78, v.Accent.R, v.Accent.G, v.Accent.B)),
            BorderThickness = new Thickness(1)
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new FontIcon
        {
            Glyph = _moving && _marked.Count > 0 ? "\uE896" : "\uE710",
            FontSize = 13,
            Foreground = accent,
            VerticalAlignment = VerticalAlignment.Center
        });
        row.Children.Add(new TextBlock
        {
            Text = _moving && _marked.Count > 0 ? $"移入已标记的 {_marked.Count} 个磁贴" : "添加磁贴到此卡牌",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = v.BodyFont,
            Foreground = ink,
            VerticalAlignment = VerticalAlignment.Center
        });
        actionBtn.Child = row;
        AttachDrawerPillHover(actionBtn);
        actionBtn.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (_moving && _marked.Count > 0) MoveMarkedIntoDrawer(_drawerIndex);
            else BeginAddIntoDrawer();
        };
        stack.Children.Add(actionBtn);

        Canvas.SetLeft(stack, 0);
        Canvas.SetTop(stack, Math.Max(4, canvasH / 2 - 34));
        return stack;
    }

    private void AttachInnerTileDrag(Border tile, LaunchItem sub)
    {
        tile.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (_dragItem is not null) return;
            _suppressTap = false;
            if (!_drawerEditing) StartLongPress(tile, sub, e);
            else FocusDrawerItem(_drawerInnerTiles.IndexOf(tile));
            _dragItem = sub;
            _dragTile = tile;
            _dragStart = e.GetCurrentPoint((UIElement)Content).Position;
            _dragPointerId = e.Pointer.PointerId;
            _dragMoved = false;
            tile.CapturePointer(e.Pointer);
        }), true);

        tile.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (_dragTile is null || !ReferenceEquals(_dragTile, tile) || e.Pointer.PointerId != _dragPointerId) return;
            var p = e.GetCurrentPoint((UIElement)Content).Position;
            if (!_dragMoved && Dist(p, _dragStart) < 12) return;
            CancelLongPress();
            _dragMoved = true;
            tile.RenderTransform = new TranslateTransform { X = p.X - _dragStart.X, Y = p.Y - _dragStart.Y };
            Canvas.SetZIndex(tile, 10);
            MechaConsole.SetTileOutline(tile, TileStyle.EditGrabColor, 3);
        }), true);

        tile.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (_dragTile is null || !ReferenceEquals(_dragTile, tile) || e.Pointer.PointerId != _dragPointerId) return;
            var p = e.GetCurrentPoint((UIElement)Content).Position;
            CancelLongPress();
            var moved = _dragMoved;
            _dragItem = null;
            _dragTile = null;
            _dragMoved = false;
            tile.ReleasePointerCapture(e.Pointer);
            if (!moved) return;
            _suppressTap = true;
            if (!PointInDrawerSheetRoot(p)) MoveDrawerItemToHomeDirect(sub);
            else RevertInnerTileDrag(tile);
        }), true);

        tile.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) =>
        {
            if (ReferenceEquals(_lpTile, tile)) CancelLongPress();
            if (_dragTile is null || !ReferenceEquals(_dragTile, tile)) return;
            var moved = _dragMoved;
            _dragItem = null;
            _dragTile = null;
            _dragMoved = false;
            if (moved) RevertInnerTileDrag(tile);
        }), true);
    }

    private void RevertInnerTileDrag(Border tile)
    {
        tile.RenderTransform = null;
        UpdateDrawerSelection();
    }

    private void MoveDrawerItemToHomeDirect(LaunchItem sub)
    {
        var page = CurrentDrawerPage();
        if (page is null || !page.Items.Remove(sub)) return;
        sub.PageIndex = _page;
        _items.Add(sub);
        PersistLayout();
        LayoutTiles();
        _drawerFocusPos = Math.Clamp(_drawerFocusPos, -1, Math.Max(-1, _drawerInnerTiles.Count - 1));
        UpdateSelection(scrollToSelection: false);
        ShowToast(string.IsNullOrWhiteSpace(sub.Name) ? "已移回主页" : $"已把 {sub.Name} 移回主页");
    }

    private void DeleteInnerTile(LaunchItem sub)
    {
        var page = CurrentDrawerPage();
        if (page is null || !page.Items.Remove(sub)) return;
        PersistLayout();
        RenderDrawerPanel();
        _drawerFocusPos = Math.Clamp(_drawerFocusPos, -1, Math.Max(-1, _drawerInnerTiles.Count - 1));
        UpdateSelection(scrollToSelection: false);
        ShowToast(string.IsNullOrWhiteSpace(sub.Name) ? "已删除磁贴" : $"已删除 {sub.Name}");
    }

    // ==================== 手柄交互（阶段 1 扇形手牌 + 阶段 2 展开大卡）====================

    private bool HandleDrawerGamepad(GamepadButtons buttons)
    {
        // 右摇杆下推：任意阶段直接关闭回主页
        if (buttons.HasFlag(GamepadButtons.RightStickDown))
        {
            CloseDrawer();
            return true;
        }
        if (buttons.HasFlag(GamepadButtons.RightStickUp)) return true;

        _drawerGamepadFocus = true;

        // ---- 阶段 1：扇形手牌层 ----
        if (!_drawerExpanded)
        {
            if (buttons.HasFlag(GamepadButtons.DPadLeft) || buttons.HasFlag(GamepadButtons.LeftShoulder) || buttons.HasFlag(GamepadButtons.LeftTrigger))
            {
                CycleDrawer(-1);
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.DPadRight) || buttons.HasFlag(GamepadButtons.RightShoulder) || buttons.HasFlag(GamepadButtons.RightTrigger))
            {
                CycleDrawer(1);
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.DPadUp) || buttons.HasFlag(GamepadButtons.DPadDown)) return true;

            var cardCount = TotalDrawerCardCount;
            var addSelected = _drawerIndex >= cardCount;
            var onAllApps = IsAllAppsCardIndex(_drawerIndex);

            if (buttons.HasFlag(GamepadButtons.A))
            {
                if (addSelected) AddDrawerTab();
                else if (_moving && _marked.Count > 0)
                {
                    if (onAllApps) ShowToast("「全部应用」为系统应用列表，请移入普通抽屉卡牌", ToastKind.Warning);
                    else MoveMarkedIntoDrawer(_drawerIndex);
                }
                else OpenDrawerCard(_drawerIndex, fromGamepad: true);
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.X))
            {
                if (_drawerEditing) AddDrawerTab();
                else if (!addSelected && !onAllApps) BeginAddIntoDrawer();
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.Y))
            {
                if (_drawerEditing && !addSelected && !onAllApps) DeleteCurrentDrawerTab();
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.RightThumb))
            {
                if (!addSelected && !onAllApps) BeginRenameDrawerTab();
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.LeftThumb))
            {
                ToggleDrawerEditing();
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.B))
            {
                if (_drawerEditing) ToggleDrawerEditing(fromBack: true);
                else CloseDrawer();
                return true;
            }
            return false;
        }

        // ---- 阶段 2：展开大卡层 ----
        if (buttons.HasFlag(GamepadButtons.LeftTrigger)) { CycleDrawer(-1); return true; }
        if (buttons.HasFlag(GamepadButtons.RightTrigger)) { CycleDrawer(1); return true; }

        if (IsViewingAllApps)
        {
            if (buttons.HasFlag(GamepadButtons.DPadUp)) { MoveInDrawer(0, -1); return true; }
            if (buttons.HasFlag(GamepadButtons.DPadDown)) { MoveInDrawer(0, 1); return true; }
            if (buttons.HasFlag(GamepadButtons.DPadLeft)) { MoveInDrawer(-1, 0); return true; }
            if (buttons.HasFlag(GamepadButtons.DPadRight)) { MoveInDrawer(1, 0); return true; }
            if (buttons.HasFlag(GamepadButtons.LeftShoulder)) { CycleAllAppsCategory(-1); return true; }
            if (buttons.HasFlag(GamepadButtons.RightShoulder)) { CycleAllAppsCategory(1); return true; }
            if (buttons.HasFlag(GamepadButtons.A)) { ActivateDrawerFocus(); return true; }
            if (buttons.HasFlag(GamepadButtons.X)) { AddDrawerAllAppToHome(FocusedDrawerAllApp()); return true; }
            if (buttons.HasFlag(GamepadButtons.Y)) { OpenUninstallConfirm(FocusedDrawerAllApp()); return true; }
            if (buttons.HasFlag(GamepadButtons.B)) { BackToDrawerFan(fromGamepad: true); return true; }
            return true;
        }

        if (!_drawerEditing && (buttons.HasFlag(GamepadButtons.RightStickLeft) || buttons.HasFlag(GamepadButtons.RightStickRight)))
        {
            var stickDir = buttons.HasFlag(GamepadButtons.RightStickRight) ? 1 : -1;
            if (SystemItemInFocus() is { } sysItem) { CycleSystemPanel(sysItem, stickDir); return true; }
            if (TryCyclePerformanceQuick(stickDir)) return true;
        }

        if (buttons.HasFlag(GamepadButtons.DPadUp)) { MoveInDrawer(0, -1); return true; }
        if (buttons.HasFlag(GamepadButtons.DPadDown)) { MoveInDrawer(0, 1); return true; }
        if (buttons.HasFlag(GamepadButtons.DPadLeft)) { MoveInDrawer(-1, 0); return true; }
        if (buttons.HasFlag(GamepadButtons.DPadRight)) { MoveInDrawer(1, 0); return true; }

        if (buttons.HasFlag(GamepadButtons.LeftShoulder))
        {
            if (!TryAdjustPerformancePower(-1) && !TryAdjustSystem(-1) && !TryAdjustDrawerMedia(-1))
                CycleDrawer(-1);
            return true;
        }
        if (buttons.HasFlag(GamepadButtons.RightShoulder))
        {
            if (!TryAdjustPerformancePower(1) && !TryAdjustSystem(1) && !TryAdjustDrawerMedia(1))
                CycleDrawer(1);
            return true;
        }

        if (buttons.HasFlag(GamepadButtons.LeftThumb))
        {
            ToggleDrawerEditing();
            return true;
        }

        if (buttons.HasFlag(GamepadButtons.A))
        {
            if (_moving && _marked.Count > 0) MoveMarkedIntoDrawer(_drawerIndex);
            else if (_drawerEditing)
            {
                if (FocusedDrawerIsAddTile()) BeginAddIntoDrawer();
                else if (FocusedDrawerItem() is { } moveOut) MoveDrawerItemToHomeDirect(moveOut);
            }
            else ActivateDrawerFocus();
            return true;
        }

        if (buttons.HasFlag(GamepadButtons.X))
        {
            if (_drawerEditing) AddDrawerTab();
            else BeginAddIntoDrawer();
            return true;
        }

        if (buttons.HasFlag(GamepadButtons.Y))
        {
            if (_drawerEditing) DeleteDrawerItem();
            else if (PerformanceItemInFocus() is not null) OpenPerformanceMenu();
            else HandleItemY(FocusedDrawerItem());
            return true;
        }

        if (buttons.HasFlag(GamepadButtons.RightThumb))
        {
            if (_drawerEditing) BeginRenameDrawerTab();
            else if (FocusedDrawerItem() is { } editItem && !TileStyle.IsFixedTile(editItem))
                App.Main?.NavigateEditItem(editItem);
            else BeginRenameDrawerTab();
            return true;
        }

        if (buttons.HasFlag(GamepadButtons.B))
        {
            if (_drawerEditing) ToggleDrawerEditing(fromBack: true);
            else BackToDrawerFan(fromGamepad: true);
            return true;
        }

        return false;
    }

    private bool TryAdjustDrawerMedia(int dir)
    {
        var item = FocusedDrawerItem();
        if (item is not { Kind: LaunchKind.Widget }) return false;
        if (item.WidgetKind == WidgetKind.Music)
        {
            if (dir < 0) SystemMediaService.Prev(); else SystemMediaService.Next();
            return true;
        }
        if (item.WidgetKind == WidgetKind.Photos && !string.IsNullOrWhiteSpace(item.Target))
        {
            SlideshowService.Skip(item.Target, dir);
            return true;
        }
        return false;
    }

    private void CycleDrawer(int dir)
    {
        var owner = _drawerOwner ?? DrawerService.FindDrawer(_items.ToList());
        if (owner?.Drawers is not { Count: > 0 } ds) return;
        _drawerOwner = owner;
        var cardCount = TotalDrawerCardCount;
        var count = _drawerExpanded ? cardCount : cardCount + 1;
        if (count <= 1) return;
        _drawerIndex = ((_drawerIndex + dir) % count + count) % count;
        if (_drawerExpanded)
        {
            if (IsAllAppsCardIndex(_drawerIndex)) _drawerEditing = false;
            RenderDrawerPanel();
            _drawerFocusPos = _drawerInnerTiles.Count > 0 ? 0 : -1;
            UpdateSelection(scrollToSelection: false);
        }
        else
        {
            _drawerFanHover = -1;
            ApplyDrawerFanState();
            RefreshHomeHints(force: true);
        }
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
    }

    private void AddDrawerTab()
    {
        var owner = _drawerOwner ?? DrawerService.FindDrawer(_items.ToList());
        if (owner is null) return;
        owner.Drawers ??= [];
        if (owner.Drawers.Count >= 8) { ShowToast("卡牌最多 8 张", ToastKind.Warning); return; }
        owner.Drawers.Add(new DrawerPage { Name = DrawerService.NextName(owner.Drawers) });
        _drawerIndex = owner.Drawers.Count - 1;
        PersistLayout();
        if (!_drawerExpanded) _fanEntrancePending = true;
        RenderDrawerPanel();
        if (_drawerExpanded)
        {
            _drawerFocusPos = _drawerInnerTiles.Count > 0 ? 0 : -1;
            UpdateSelection(scrollToSelection: false);
        }
        else
        {
            _drawerGamepadFocus = true;
            ApplyDrawerFanState();
        }
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        ShowToast($"已新增「{owner.Drawers[_drawerIndex].Name}」");
    }

    private void ShiftDrawerTab(int delta)
    {
        if (IsAllAppsCardIndex(_drawerIndex)) return;
        var owner = _drawerOwner ?? DrawerService.FindDrawer(_items.ToList());
        if (owner?.Drawers is not { Count: > 1 } ds) return;
        var target = _drawerIndex + delta;
        if (target < 0 || target >= ds.Count) return;
        var page = ds[_drawerIndex];
        ds.RemoveAt(_drawerIndex);
        ds.Insert(target, page);
        _drawerIndex = target;
        PersistLayout();
        RenderDrawerPanel();
        UpdateSelection(scrollToSelection: false);
    }

    private void DeleteCurrentDrawerTab()
    {
        if (IsAllAppsCardIndex(_drawerIndex)) return;
        var owner = _drawerOwner ?? DrawerService.FindDrawer(_items.ToList());
        if (owner?.Drawers is not { Count: > 0 } ds) return;
        if (ds.Count <= 1)
        {
            ShowToast("至少保留一张卡牌（可在设置中关闭抽屉）", ToastKind.Warning);
            return;
        }
        var idx = Math.Clamp(_drawerIndex, 0, ds.Count - 1);
        var name = ds[idx].Name;
        ds.RemoveAt(idx);
        _drawerIndex = Math.Clamp(idx, 0, ds.Count - 1);
        PersistLayout();
        RenderDrawerPanel();
        _drawerFocusPos = _drawerExpanded && _drawerInnerTiles.Count > 0 ? 0 : -1;
        UpdateSelection(scrollToSelection: false);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Back);
        ShowToast(string.IsNullOrWhiteSpace(name) ? "已删除卡牌" : $"已删除「{name}」");
    }

    // ---- 抽屉改名遮罩 ----

    private void BeginRenameDrawerTab()
    {
        var page = CurrentDrawerPage();
        if (page is null) return;
        _renaming = true;
        RenameTitle.Text = $"重命名「{page.Name}」";
        RenameBox.Text = page.Name;
        RenameOverlay.Visibility = Visibility.Visible;
        RenameBox.Focus(FocusState.Programmatic);
        RenameBox.SelectAll();
    }

    private void CommitRenameDrawerTab()
    {
        var page = CurrentDrawerPage();
        if (page is null) { CloseRename(); return; }
        var name = RenameBox.Text.Trim();
        if (name.Length == 0) { ShowToast("抽屉名不能为空", ToastKind.Warning); return; }
        if (_drawerOwner?.Drawers is { } ds && ds.Any(d => !ReferenceEquals(d, page) && d.Name == name))
        {
            ShowToast($"已有同名卡牌「{name}」", ToastKind.Warning);
            return;
        }
        page.Name = name;
        CloseRename();
        PersistLayout();
        RenderDrawerPanel();
        UpdateSelection(scrollToSelection: false);
        ShowToast($"已重命名为「{name}」");
    }

    private void CancelRenameDrawerTab() => CloseRename();

    private void CloseRename()
    {
        _renaming = false;
        RenameOverlay.Visibility = Visibility.Collapsed;
    }

    private bool HandleRename(GamepadButtons b)
    {
        if (b.HasFlag(GamepadButtons.A)) { CommitRenameDrawerTab(); return true; }
        if (b.HasFlag(GamepadButtons.B)) { CancelRenameDrawerTab(); return true; }
        return true;
    }

    private void OnRenameBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) { CommitRenameDrawerTab(); e.Handled = true; }
        else if (e.Key == Windows.System.VirtualKey.Escape) { CancelRenameDrawerTab(); e.Handled = true; }
    }

    // ---- 内层焦点与滚动 ----

    private bool MoveInDrawer(int dx, int dy)
    {
        if (_drawerInnerTiles.Count == 0) return false;
        if (_drawerFocusPos < 0 || _drawerFocusPos >= _drawerInnerTiles.Count) { FocusDrawerItem(0); return true; }
        var cur = _drawerFocusPos;
        var (cx, cy) = Center(_drawerInnerTiles[cur]);
        var best = -1;
        var bestScore = double.MaxValue;
        for (var i = 0; i < _drawerInnerTiles.Count; i++)
        {
            if (i == cur) continue;
            var (x, y) = Center(_drawerInnerTiles[i]);
            var along = dx != 0 ? (x - cx) * dx : (y - cy) * dy;
            if (along <= 1) continue;
            var cross = dx != 0 ? Math.Abs(y - cy) : Math.Abs(x - cx);
            var score = cross * 10 + along;
            if (score < bestScore) { bestScore = score; best = i; }
        }
        if (best >= 0) { FocusDrawerItem(best); return true; }
        return false;
    }

    private void FocusDrawerItem(int pos)
    {
        if (pos < 0 || pos >= _drawerInnerTiles.Count) return;
        _drawerFocusPos = pos;
        ScrollDrawerTileIntoView(_drawerInnerTiles[pos]);
        UpdateDrawerSelection();
    }

    private void ScrollDrawerTileIntoView(Border tile)
    {
        if (DrawerContentScroll.ScrollableHeight <= 1) return;
        var top = Canvas.GetTop(tile);
        var bottom = top + tile.Height;
        var viewTop = DrawerContentScroll.VerticalOffset;
        var viewBottom = viewTop + DrawerContentScroll.ViewportHeight;
        var topPad = IsViewingAllApps && _drawerAllAppsCategory == AllAppsCategory.All ? 30.0 : 8.0;
        if (top < viewTop + topPad)
            DrawerContentScroll.ChangeView(null, top <= 36 ? 0 : Math.Max(0, top - topPad), null, false);
        else if (bottom > viewBottom - 8)
            DrawerContentScroll.ChangeView(null, Math.Min(DrawerContentScroll.ScrollableHeight, bottom - DrawerContentScroll.ViewportHeight + 12), null, false);
    }

    private void ActivateDrawerFocus()
    {
        if (IsViewingAllApps)
        {
            if (FocusedDrawerAllApp() is { } app) LaunchDrawerAllApp(app);
            return;
        }
        var item = FocusedDrawerItem();
        if (item is null) { ShowToast("当前卡牌为空 · 按 X 添加磁贴", ToastKind.Warning); return; }
        ActivateDrawerItem(item);
    }

    private void ActivateDrawerItem(LaunchItem item)
    {
        if (item.Kind == LaunchKind.Widget) ActivateWidgetItem(item);
        else LaunchItem(item);
    }

    private LaunchItem? FocusedDrawerItem()
        => _drawerExpanded && _drawerFocusPos >= 0 && _drawerFocusPos < _drawerInnerTiles.Count
            ? _drawerInnerTiles[_drawerFocusPos].Tag as LaunchItem
            : null;

    private bool FocusedDrawerIsAddTile()
        => _drawerExpanded && _drawerAddTile is not null && _drawerFocusPos >= 0 && _drawerFocusPos < _drawerInnerTiles.Count
           && ReferenceEquals(_drawerInnerTiles[_drawerFocusPos], _drawerAddTile);

    private void BeginAddIntoDrawer()
    {
        if (IsAllAppsCardIndex(_drawerIndex)) return;
        if (_drawerOwner is not { } owner || string.IsNullOrEmpty(owner.Target)) return;
        var count = owner.Drawers?.Count ?? 0;
        if (count == 0) return;
        if (App.Main is { } main) main.PendingDrawerInsert = (owner.Target, Math.Clamp(_drawerIndex, 0, count - 1));
        OpenAddChoice();
    }

    private DrawerPage? CurrentDrawerPage()
    {
        if (IsAllAppsCardIndex(_drawerIndex)) return null;
        var ds = _drawerOwner?.Drawers;
        if (ds is null || ds.Count == 0) return null;
        return ds[Math.Clamp(_drawerIndex, 0, ds.Count - 1)];
    }

    private void DeleteDrawerItem()
    {
        if (FocusedDrawerItem() is { } item) { DeleteInnerTile(item); return; }
        if (FocusedDrawerIsAddTile()) return;
        DeleteCurrentDrawerTab();
    }

    private void MoveMarkedIntoDrawer(int tab)
    {
        var owner = _drawerOwner ?? DrawerService.FindDrawer(_items.ToList());
        if (owner?.Drawers is not { Count: > 0 } ds) return;
        tab = Math.Clamp(tab, 0, ds.Count - 1);
        var page = ds[tab];

        var moved = 0;
        foreach (var it in _marked.ToList())
        {
            if (DrawerService.IsDrawer(it)) continue;
            _items.Remove(it);
            page.Items.Add(it);
            moved++;
        }
        _marked.Clear();

        PersistLayout();
        LayoutTiles();
        _selected = Math.Clamp(_selected, 0, Math.Max(0, _display.Count - 1));
        if (_inDrawer && _drawerExpanded)
            _drawerFocusPos = _drawerInnerTiles.Count > 0 ? Math.Min(Math.Max(0, _drawerFocusPos), _drawerInnerTiles.Count - 1) : -1;
        UpdateSelection(scrollToSelection: false);
        ShowToast($"已移入「{page.Name}」{moved} 个磁贴");
    }

    private void UpdateDrawerSelection(bool animateHalo = true)
    {
        var drawerLight = ResolveDrawerCardVisual().IsLight;
        var idleBorder = TileStyle.DrawerIdleBorderColor(drawerLight);
        for (var i = 0; i < _drawerInnerTiles.Count; i++)
        {
            var t = _drawerInnerTiles[i];
            var focused = _inDrawer && _drawerExpanded && i == _drawerFocusPos;
            var isAdd = ReferenceEquals(t, _drawerAddTile);
            MechaConsole.SetTileOutline(t, focused
                ? TileStyle.HomeFocusColor
                : isAdd
                    ? TileStyle.EditMarkColor(0x66)
                    : idleBorder, focused ? 2.5 : isAdd ? 1.5 : 1);
            Canvas.SetZIndex(t, focused ? 2 : 0);
        }
        UpdateSelectionHalo(animateScale: animateHalo);
        SyncPerformanceFocus();
        UpdateDrawerPeekVisual();
        if (_inDrawer && !_drawerExpanded && Environment.TickCount64 >= _fanEntranceUntil)
            ApplyDrawerFanState();
        RefreshHomeHints(force: true);
    }

    // ---- 拖拽命中（文件拖入 / 主页磁贴拖入底边条、手牌或大卡）----

    private bool PointInDrawer(Point pInHost)
    {
        FrameworkElement? target = _inDrawer
            ? (_drawerExpanded ? DrawerSheet : DrawerFanCanvas)
            : (DrawerHandle.Visibility == Visibility.Visible ? DrawerHandle : null);
        if (target is null || target.ActualWidth <= 0 || target.ActualHeight <= 0) return false;
        try
        {
            var r = target.TransformToVisual(TileHost)
                .TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            var pad = _inDrawer ? 0 : 12;
            return pInHost.X >= r.X - pad && pInHost.X <= r.X + r.Width + pad
                && pInHost.Y >= r.Y - pad && pInHost.Y <= r.Y + r.Height + pad;
        }
        catch { return false; }
    }

    private bool PointInDrawerSheetRoot(Point pInRoot)
    {
        if (!_inDrawer || !_drawerExpanded || DrawerSheet.ActualWidth <= 0 || DrawerSheet.ActualHeight <= 0) return false;
        try
        {
            var r = DrawerSheet.TransformToVisual((UIElement)Content)
                .TransformBounds(new Rect(0, 0, DrawerSheet.ActualWidth, DrawerSheet.ActualHeight));
            return pInRoot.X >= r.X && pInRoot.X <= r.X + r.Width
                && pInRoot.Y >= r.Y && pInRoot.Y <= r.Y + r.Height;
        }
        catch { return false; }
    }

    private void HighlightDrawerDrop(bool on)
    {
        _dragOverDrawer = on;
        if (_inDrawer && _drawerExpanded)
            ApplyDrawerSheetSurface();
        else if (!_inDrawer && DrawerHandle.Visibility == Visibility.Visible)
            UpdateDrawerPeekVisual();
    }

    private void ResetDrawerHover() => HighlightDrawerDrop(false);

    /// <summary>预览模式专用：支持展示扇形手牌（fan）、展开「全部应用」（allapps）或展开指定下标卡片。</summary>
    internal void PreviewExpandedDrawer(int cardIndex = 0, bool demo = false, string? mode = null)
    {
        if (string.Equals(mode, "uninstall", StringComparison.OrdinalIgnoreCase))
        {
            SettingsService.Current.DrawerShowAllApps = true;
            OpenDrawer(fromGamepad: false);
            OpenDrawerCard(UserDrawerCount, fromGamepad: false);
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(1800);
                if (FocusedDrawerAllApp() is { } app) OpenUninstallConfirm(app);
            });
            return;
        }
        if (string.Equals(mode, "allapps-cat", StringComparison.OrdinalIgnoreCase))
        {
            SettingsService.Current.DrawerShowAllApps = true;
            _drawerAllAppsCategory = AllAppsCategory.Tools;
            OpenDrawer(fromGamepad: false);
            OpenDrawerCard(UserDrawerCount, fromGamepad: false);
            return;
        }
        if (string.Equals(mode, "allapps", StringComparison.OrdinalIgnoreCase))
        {
            SettingsService.Current.DrawerShowAllApps = true;
            OpenDrawer(fromGamepad: false);
            OpenDrawerCard(UserDrawerCount, fromGamepad: false);
            return;
        }
        if (string.Equals(mode, "fan", StringComparison.OrdinalIgnoreCase))
        {
            SettingsService.Current.DrawerShowAllApps = true;
            OpenDrawer(fromGamepad: false);
            return;
        }
        if (demo)
        {
            var owner = _drawerOwner ?? DrawerService.FindDrawer(_items.ToList());
            if (owner?.Drawers is { Count: > 0 } ds)
            {
                var page = ds[Math.Clamp(cardIndex, 0, ds.Count - 1)];
                if (page.Items.Count == 0)
                {
                    page.Items.AddRange([
                        new LaunchItem { Name = "音乐", Target = "widget:music", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Music, Size = TileSize.Small },
                        new LaunchItem { Name = "天气", Target = "widget:weather", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Weather, Size = TileSize.Small },
                        new LaunchItem { Name = "系统优化", Target = "widget:sysopt", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.SystemOptimizer, Size = TileSize.Small },
                        new LaunchItem { Name = "屏幕翻译", Target = "widget:translate", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.ScreenTranslate, Size = TileSize.Small },
                        new LaunchItem { Name = "游戏存档", Target = "widget:backup", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Backup, Size = TileSize.Small },
                        new LaunchItem { Name = "无色示例", Target = "demo:nocolor", Kind = LaunchKind.App, TileColor = "none", Size = TileSize.Small }
                    ]);
                }
            }
        }
        OpenDrawer(fromGamepad: false);
        OpenDrawerCard(cardIndex, fromGamepad: false);
    }

    private void RestoreDrawerFocus(int pos, bool editing, bool expanded)
    {
        var owner = DrawerService.FindDrawer(_items.ToList());
        if (owner?.Drawers is not { Count: > 0 }) return;
        _drawerOwner = owner;
        _inDrawer = true;
        _drawerEditing = editing;
        _drawerExpanded = expanded;
        RenderDrawerPanel();
        ApplyDrawerTheme();
        DrawerMask.Opacity = 1;
        _drawerFocusPos = _drawerExpanded && _drawerInnerTiles.Count > 0
            ? Math.Clamp(pos, 0, _drawerInnerTiles.Count - 1)
            : -1;
    }
}
