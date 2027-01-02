using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace GameLocker;

/// <summary>磁贴主题下拉项：名称加粗，后面跟普通小字说明</summary>
public sealed record TileThemeOption(TileTheme Theme, string Name, string Desc);

/// <summary>
/// 外观设置：窗口玻璃/透明度/宽度/背景颜色 + 磁贴主题/形状/透明度/间距。
/// 手柄：方向=移动光标，A=切换开关/选色/±微调，View(Select)/B=返回设置主页。
/// </summary>
public sealed partial class AppearancePage : Page, ISettingsGamepad
{
    private List<FrameworkElement> _controls = [];
    private int _index;
    private bool _ready;
    private double _opacity = 1.0;
    private double _spacing = 10;
    private double _tileOpacity = 1.0;
    private double _widthPct = 0.40;

    /// <summary>磁贴主题可选项（名称 + 说明 + 迷你预览条）</summary>
    private static readonly TileThemeOption[] ThemeOptions =
    [
        new(TileTheme.NeonCyber, "液态玻璃", "冰晶蓝灰磨砂玻璃 · 镜面高光与冰蓝描边"),
        new(TileTheme.MechaWorkshop, "机甲装备", "钛黑装甲骨架 · 绯红护板与琥珀航电"),
        new(TileTheme.WarmPaper, "暖白纸面", "素雅象牙宣纸 · 咖啡墨字与陶朱印色"),
        new(TileTheme.NightVoyage, "深黑夜航", "星海深蓝仪表面 · 钴蓝边框与琥珀航标"),
        new(TileTheme.SilverMist, "雾银柔光", "霜银冰雾轻质感 · 宝石蓝点缀与清透图标"),
        new(TileTheme.BlackGold, "黑金臻选", "曜石丝绒黑底 · 流光香槟金纹饰"),
        new(TileTheme.PixelArcade, "像素街机", "霓虹深紫机台 · 像素阶梯边与电光金薄荷"),
        new(TileTheme.Cyberpunk, "赛博朋克", "夜城深蓝切角槽 · 电光青描边与霓虹黄导轨"),
        new(TileTheme.PopComic, "漫绘波普", "美漫波普硬黑影 · 粗墨描边与三原色色块"),
        new(TileTheme.RetroCrt, "荧光终端", "纯黑荧光终端 · 边缘示波刻度与荧光绿线框"),
        new(TileTheme.CrimsonObsidian, "绯红暗刃", "双斜切碳纤装甲 · 绯红刀锋倒角与隐匿双翼"),
        new(TileTheme.AuroraEmerald, "极光秘境", "极夜三色极光光谱 · 晶面折射与四芒星芒"),
    ];

    /// <summary>主题预览用的示例颜色（固定，避免预览随磁贴随机配色变化）</summary>
    private static readonly Windows.UI.Color PreviewAccent =
        Windows.UI.Color.FromArgb(0xFF, 0x25, 0x7A, 0xF2);

    /// <summary>展开列表中的选项行（光标高亮 + 选中标记用）</summary>
    private readonly Dictionary<TileTheme, Border> _themeOptionBorders = [];
    private readonly Dictionary<TileTheme, UIElement> _themeChecks = [];
    private readonly List<Border> _themeRows = [];
    private bool _themeExpanded;
    private TileTheme _currentTheme = TileTheme.MechaWorkshop;

    /// <summary>预设色：色值 → 大色卡 + 勾</summary>
    private readonly (string Hex, Button Card, FontIcon Check)[] Palette;

    /// <summary>开关卡片 → 对应开关及图标徽章（按 A / 点击卡片时切换真正状态）</summary>
    private readonly (Button Card, ToggleSwitch Toggle, Border IconBox, FontIcon Icon)[] _switchCards;

    private string _selectedColorHex = LauncherAppearance.LiquidGlassBackground;

    private static readonly SolidColorBrush CursorBrush = LauncherPageTheme.Accent;
    private static SolidColorBrush SelectedBrush => LauncherPageTheme.AccentBorder;
    private static readonly SolidColorBrush TransparentBrush =
        new(Microsoft.UI.Colors.Transparent);
    private SelectionGlow? _glow;

    public AppearancePage()
    {
        InitializeComponent();
        // 页面用手绘白框当光标：非光标控件被焦点时不再画系统焦点框，避免两个框
        FocusRing.Attach(this);
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, themeBrush: LauncherPageTheme.Accent);

        Palette =
        [
            (LauncherAppearance.LiquidGlassBackground, DarkGrayCard, DarkGrayCheck),
            (LauncherAppearance.CyberpunkBackground, BlackCard, BlackCheck),
            (LauncherAppearance.CrimsonObsidianBackground, BlueCard, BlueCheck),
            (LauncherAppearance.PixelArcadeBackground, PurpleCard, PurpleCheck),
            (LauncherAppearance.RetroCrtBackground, GreenCard, GreenCheck),
            (LauncherAppearance.BlackGoldBackground, BrownCard, BrownCheck),
            (LauncherAppearance.NightVoyageBackground, InkBlueCard, InkBlueCheck),
            (LauncherAppearance.MechaBackground, WineCard, WineCheck),
            (LauncherAppearance.AuroraEmeraldBackground, TealCard, TealCheck),
            AddLightColorCard(1, LauncherAppearance.PopComicBackground, "漫绘米"),
            AddLightColorCard(2, LauncherAppearance.SilverMistBackground, "霜银"),
            AddLightColorCard(3, LauncherAppearance.WarmPaperBackground, "象牙白"),
        ];

        _switchCards =
        [
            (GlassCard, GlassToggle, GlassIconBox, GlassIcon),
            (CornerCard, TileCornerToggle, CornerIconBox, CornerIcon),
            (NameCard, TileNameToggle, NameIconBox, NameIcon),
            (GroupAnimCard, GroupAnimToggle, GroupAnimIconBox, GroupAnimIcon),
            (RandomColorCard, RandomColorToggle, RandomColorIconBox, RandomColorIcon),
        ];
        foreach (var (_, toggle, _, _) in _switchCards) toggle.IsTabStop = false;

        var s = SettingsService.Current;
        GlassToggle.IsOn = s.GlassEffect;
        FillTileThemes(s.EffectiveTileTheme);
        TileCornerToggle.IsOn = TileStyle.IsSquareRadius;
        TileNameToggle.IsOn = s.ShowTileName;
        GroupAnimToggle.IsOn = s.GroupExpandAnimation;
        RandomColorToggle.IsOn = s.RandomTileColor;
        RefreshMascotWardrobeSummary();
        CheckColor(s.BackgroundColor);
        _opacity = Math.Clamp(s.WindowOpacity, 0.3, 1.0);
        OpacityText.Text = $"{(int)Math.Round(_opacity * 100)}%";
        _widthPct = Math.Clamp(s.SidebarWidthPercent, 0.38, 0.5);
        WidthText.Text = $"{(int)Math.Round(_widthPct * 100)}%";
        _spacing = Math.Clamp(s.TileSpacing, 0, 30);
        SpacingText.Text = $"{(int)Math.Round(_spacing)}px";
        _tileOpacity = Math.Clamp(s.TileOpacity, 0.3, 1.0);
        TileOpacityText.Text = $"{(int)Math.Round(_tileOpacity * 100)}%";

        SyncBigScreenThemeOverrideState();
        SyncControls();
        RefreshSwitchRowVisuals();

        // 卡片网格：自适应两列网格，切换尺寸后重排并刷新光标
        ContentScroll.SizeChanged += (_, _) => { LayoutCards(); LayoutThemeOptions(); UpdateBars(); };
        Loaded += (_, _) => { LayoutCards(); LayoutThemeOptions(); UpdateBars(); };
    }

    private void RefreshSwitchRowVisuals()
    {
        foreach (var (_, toggle, iconBox, icon) in _switchCards)
        {
            var on = toggle.IsOn;
            iconBox.Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            iconBox.BorderBrush = on ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            icon.Foreground = on ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        }
    }

    private (string, Button, FontIcon) AddLightColorCard(int column, string hex, string name)
    {
        var ink = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 26, 39, 48));
        var check = new FontIcon
        {
            Glyph = "\uE73E", FontSize = 12, Foreground = ink, Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 5, 6, 0)
        };
        var swatch = new Grid();
        swatch.Children.Add(new Border
        {
            Background = new SolidColorBrush(TileStyle.ParseTileColor(hex)!.Value),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x34, 26, 39, 48)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7)
        });
        swatch.Children.Add(check);
        swatch.Children.Add(new TextBlock
        {
            Text = name, FontSize = 11, Foreground = ink,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(7, 0, 2, 5),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var button = new Button { Tag = hex, Style = (Style)Resources["ColorCardStyle"], Content = swatch };
        button.Click += OnColorCardClick;
        Grid.SetRow(button, 2);
        Grid.SetColumn(button, column);
        ColorGrid.Children.Add(button);
        return (hex, button, check);
    }

    /// <summary>窗口区域左右分栏的最小宽度；磁贴开关网格与双滑块在 400+ DIP 即排两列</summary>
    private const double TwoColumnMinWidth = 560;
    private const double TileTwoColMinWidth = 400;

    /// <summary>按可用宽度重排卡片：400+ DIP 全程两列紧凑磁贴（透明度|宽度并排 + 磁贴开关2×2 + 磁贴滑块并排）</summary>
    private void LayoutCards()
    {
        if (SettingsGrid is null || ContentScroll is null) return;
        var avail = ContentScroll.ViewportWidth;
        if (avail <= 0) return;
        var two = avail >= TileTwoColMinWidth;

        SettingsGrid.ColumnDefinitions[1].Width = two
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        SettingsGrid.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRowSpan(ColorsCard, 1);

        var row = 0;
        if (two)
        {
            // 统一两列节奏（侧边栏 512 DIP 与宽屏体验完全一致）
            Place(WindowSection, row++, 0, 2);
            Place(GlassCard, row++, 0, 2);
            Place(OpacityCard, row, 0);
            Place(WidthCard, row++, 1);
            Place(ColorsCard, row++, 0, 2);
            Place(TileSection, row++, 0, 2);
            Place(TileThemeCard, row++, 0, 2);
            Place(CornerCard, row, 0);
            Place(NameCard, row++, 1);
            Place(GroupAnimCard, row, 0);
            Place(RandomColorCard, row++, 1);
            Place(TileOpacityCard, row, 0);
            Place(SpacingCard, row++, 1);
            Place(MascotSection, row++, 0, 2);
            Place(MascotWardrobeCard, row, 0, 2);
        }
        else
        {
            Place(WindowSection, row++, 0, 2);
            Place(GlassCard, row++, 0, 2);
            Place(OpacityCard, row++, 0, 2);
            Place(WidthCard, row++, 0, 2);
            Place(ColorsCard, row++, 0, 2);
            Place(TileSection, row++, 0, 2);
            Place(TileThemeCard, row++, 0, 2);
            Place(CornerCard, row++, 0, 2);
            Place(NameCard, row++, 0, 2);
            Place(GroupAnimCard, row++, 0, 2);
            Place(RandomColorCard, row++, 0, 2);
            Place(TileOpacityCard, row++, 0, 2);
            Place(SpacingCard, row++, 0, 2);
            Place(MascotSection, row++, 0, 2);
            Place(MascotWardrobeCard, row, 0, 2);
        }

        if (_ready && _controls.Count > 0)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_ready || _index < 0 || _index >= _controls.Count) return;
                UpdateCursor(_controls[_index]);
            });
        }
    }

    private static void Place(FrameworkElement el, int row, int col, int span = 1)
    {
        Grid.SetRow(el, row);
        Grid.SetColumn(el, col);
        Grid.SetColumnSpan(el, span);
    }

    /// <summary>滑轨填充宽度按当前值比例刷新</summary>
    private void UpdateBars()
    {
        SetBar(OpacityFill, OpacityTrack, (_opacity - 0.3) / 0.7);
        SetBar(WidthFill, WidthTrack, (_widthPct - 0.38) / 0.12);
        SetBar(TileOpacityFill, TileOpacityTrack, (_tileOpacity - 0.3) / 0.7);
        SetBar(SpacingFill, SpacingTrack, _spacing / 30.0);
    }

    private static void SetBar(Border fill, Grid track, double pct)
    {
        var w = track.ActualWidth;
        if (w <= 0) w = 120;
        fill.Width = Math.Max(4, w * Math.Clamp(pct, 0, 1));
    }

    private static bool IsThemeOverriddenByBigScreen => SettingsService.Current.IsBigScreenThemeOverrideActive;

    private void SyncBigScreenThemeOverrideState()
    {
        var s = SettingsService.Current;
        var overridden = s.IsBigScreenThemeOverrideActive;
        if (overridden)
        {
            if (_themeExpanded)
            {
                _themeExpanded = false;
                TileThemeList.Visibility = Visibility.Collapsed;
                ThemeChevronRotate.Angle = 0;
            }
            var desktopName = LauncherAppearance.ThemeDisplayName(s.TileTheme);
            ThemeCardSubtitle.Text = $"已由全屏模式接管，退出全屏模式后恢复「{desktopName}」";
            ThemeChevron.Visibility = Visibility.Collapsed;
            ColorsCardHint.Text = "全屏主题接管中";
            ColorsCard.Opacity = 0.56;
            ColorGrid.IsHitTestVisible = false;
            ApplyThemeSelection(s.EffectiveTileTheme);
        }
        else
        {
            ThemeCardSubtitle.Text = "点击展开全部主题；切换时同步应用推荐窗口色";
            ThemeChevron.Visibility = Visibility.Visible;
            ColorsCardHint.Text = "12 款主题底色";
            ColorsCard.Opacity = 1.0;
            ColorGrid.IsHitTestVisible = true;
            CheckColor(s.BackgroundColor);
            ApplyThemeSelection(s.TileTheme);
        }
    }

    /// <summary>按展开状态重建可导航控件列表：折叠时移除选项行，
    /// 避免光标落到已隐藏的行上（ActualHeight 残留会让 BuildRows 仍把它们算成一行）</summary>
    private void SyncControls()
    {
        var overridden = IsThemeOverriddenByBigScreen;
        var controls = new List<FrameworkElement>
        {
            GlassCard, OpacityDownButton, OpacityUpButton,
            WidthDownButton, WidthUpButton
        };
        if (!overridden)
            foreach (var (_, card, _) in Palette) controls.Add(card);
        // 展开后只导航卡片内的选项行：标题卡本身变高、中心 Y 会落在选项行之间，
        // 留在列表里会让光标被判成同一行而"跑回大卡片"上；收起用 B/Select
        if (!_themeExpanded || overridden) controls.Add(TileThemeCard);
        if (_themeExpanded && !overridden) controls.AddRange(_themeRows);
        controls.AddRange([CornerCard, NameCard, GroupAnimCard, RandomColorCard,
            TileOpacityDownButton, TileOpacityUpButton, SpacingDownButton, SpacingUpButton,
            MascotWardrobeCard]);
        _controls = controls;
        // 这些控件只由手柄路由和自绘光标管理，阻止原生焦点导航用同一 A 键再触发一次。
        foreach (var control in _controls)
            if (control is Control tabStop) tabStop.IsTabStop = false;
    }

    /// <summary>勾选与当前窗口色匹配的色卡。</summary>
    private void CheckColor(string hex)
    {
        _selectedColorHex = hex;

        foreach (var (value, card, check) in Palette)
        {
            var on = string.Equals(value, hex, StringComparison.OrdinalIgnoreCase);
            check.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            card.BorderBrush = on ? SelectedBrush : TransparentBrush;
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = false;
        SyncBigScreenThemeOverrideState();
        SyncControls();
        RefreshMascotWardrobeSummary();
        RefreshSwitchRowVisuals();
        _ready = true;
        _index = 0;
        Focus(FocusState.Programmatic);
        FocusIndex(0);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _ready = false;
        // 离开页面时收起主题列表（不移动光标，避免触发滚动）
        CollapseThemeList(false);
    }

    public void HandleGamepad(GamepadButtons buttons)
    {
        if (!_ready) return;
        _consumedBack = false;

        // 主题列表展开中：B/Select 只收起列表，不返回设置主页
        if (_themeExpanded && (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View)))
        {
            CollapseThemeList(true);
            _consumedBack = true;
            return;
        }

        // 行感知导航：开关/色卡为多列，−/＋ 为一行两控件，
        // 上下在相邻行之间移动（取最接近当前列的），左右在同一行内移动。
        if (buttons.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (buttons.HasFlag(GamepadButtons.DPadLeft)) MoveCol(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadRight)) MoveCol(1);
        else if (buttons.HasFlag(GamepadButtons.A))
            ActivateCurrent();
    }

    private bool _consumedBack;

    /// <summary>是否已消费本次 B（主题列表展开时只收起列表，不返回设置主页）</summary>
    public bool ConsumedBack => _consumedBack;

    /// <summary>展开/收起卡片内的主题列表（不使用弹层）</summary>
    private void ToggleThemeList()
    {
        if (IsThemeOverriddenByBigScreen)
        {
            var bsName = LauncherAppearance.BigScreenThemeDisplayName(SettingsService.Current.BigScreenTheme);
            FloatingToastService.Show($"当前全屏模式正在使用「{bsName}」主题，请在「常规」设置切换全屏主题或退出全屏模式", warning: false);
            if (_ready && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            return;
        }
        if (_themeExpanded) CollapseThemeList(true);
        else ExpandThemeList();
        if (_ready && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
    }

    private void ExpandThemeList()
    {
        _themeExpanded = true;
        TileThemeList.Visibility = Visibility.Visible;
        ThemeChevronRotate.Angle = 180;
        SyncControls();
        // 展开后光标直接落在当前选中的主题上：选中框始终可见，也方便直接按 A 确认
        if (_ready && _themeOptionBorders.TryGetValue(_currentTheme, out var selected))
        {
            _index = _controls.IndexOf(selected);
            if (_index >= 0) FocusIndex(_index);
        }
    }

    /// <summary>收起主题列表；restoreCursor=true 时把光标移回标题行（保证选中框不消失）</summary>
    private void CollapseThemeList(bool restoreCursor)
    {
        _themeExpanded = false;
        TileThemeList.Visibility = Visibility.Collapsed;
        ThemeChevronRotate.Angle = 0;
        SyncControls();
        // 无论光标此前在选项行还是已在标题行，收起后统一回到标题行并重绘选中框
        if (restoreCursor)
        {
            var header = _controls.IndexOf(TileThemeCard);
            if (header >= 0)
            {
                _index = header;
                FocusIndex(header);
            }
        }
        else if (_index >= _controls.Count)
        {
            _index = Math.Max(0, _controls.Count - 1); // 选项行已被移除，避免留下越界索引
        }
    }

    /// <summary>切换主题时同时应用其推荐窗口色。</summary>
    private void SelectTheme(TileTheme theme)
    {
        if (_ready && SettingsService.Current.TileTheme != theme)
        {
            var background = LauncherAppearance.ThemeBackground(theme);
            SettingsService.Update(s =>
            {
                s.TileTheme = theme;
                s.BackgroundColor = background;
            });
            CheckColor(background);
            App.Main?.ApplyBackground();
            _ready = false;
            try { TileCornerToggle.IsOn = TileStyle.IsSquareRadius; }
            finally { _ready = true; }
            RefreshSwitchRowVisuals();
        }
        ApplyThemeSelection(theme);
        CollapseThemeList(true);
        if (_ready && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>选项行 → 主题</summary>
    private bool TryGetTheme(Border row, out TileTheme theme)
    {
        foreach (var (t, b) in _themeOptionBorders)
        {
            if (!ReferenceEquals(b, row)) continue;
            theme = t;
            return true;
        }
        theme = default;
        return false;
    }

    // 按控件中心 Y 聚成的"行"，每行内按 X 排序（每次按键实时重建，滚动后坐标仍准确）
    private readonly List<List<(int idx, double x, double y)>> _rows = [];

    private void BuildRows()
    {
        _rows.Clear();
        var pts = new List<(int idx, double x, double y)>();
        for (var i = 0; i < _controls.Count; i++)
        {
            if (!TryCenter(_controls[i], out var x, out var y)) continue;
            pts.Add((i, x, y));
        }
        pts.Sort((a, b) => a.y.CompareTo(b.y));

        const double tol = 40; // 行间距 > 控件高+间隔，同行中心 Y 相同，40px 容差安全
        for (var k = 0; k < pts.Count;)
        {
            var rowY = pts[k].y;
            var row = new List<(int idx, double x, double y)>();
            while (k < pts.Count && pts[k].y - rowY <= tol) row.Add(pts[k++]);
            row.Sort((a, b) => a.x.CompareTo(b.x));
            _rows.Add(row);
        }
    }

    private (int row, int col) LocateCurrent()
    {
        for (var r = 0; r < _rows.Count; r++)
            for (var c = 0; c < _rows[r].Count; c++)
                if (_rows[r][c].idx == _index) return (r, c);
        return (-1, -1);
    }

    /// <summary>上下：移动到相邻行，取 X 最接近当前列的控件；到顶/到底不移动</summary>
    private void MoveRow(int delta)
    {
        BuildRows();
        var (ri, ci) = LocateCurrent();
        if (ri < 0) { Move(delta); return; }
        var target = ri + delta;
        if (target < 0 || target >= _rows.Count) return;
        var row = _rows[target];
        var curX = _rows[ri][ci].x;
        var best = row[0];
        var bd = Math.Abs(row[0].x - curX);
        foreach (var p in row)
        {
            var d = Math.Abs(p.x - curX);
            if (d < bd) { bd = d; best = p; }
        }
        _index = best.idx;
        FocusIndex(best.idx);
    }

    /// <summary>左右：同一行内移动；单控件行（开关）到头不移动</summary>
    private void MoveCol(int delta)
    {
        BuildRows();
        var (ri, ci) = LocateCurrent();
        if (ri < 0) { Move(delta); return; }
        var row = _rows[ri];
        var nc = ci + delta;
        if (nc < 0 || nc >= row.Count) return;
        _index = row[nc].idx;
        FocusIndex(row[nc].idx);
    }

    private bool TryCenter(FrameworkElement c, out double x, out double y)
    {
        x = y = 0;
        if (c.ActualWidth <= 0 || c.ActualHeight <= 0) return false;
        try
        {
            var r = c.TransformToVisual(ContentScroll)
                      .TransformBounds(new Windows.Foundation.Rect(0, 0, c.ActualWidth, c.ActualHeight));
            x = r.X + r.Width / 2;
            y = r.Y + r.Height / 2;
            return true;
        }
        catch { return false; }
    }

    private void Move(int delta)
    {
        var next = Math.Clamp(_index + delta, 0, _controls.Count - 1);
        if (next == _index) return;
        _index = next;
        FocusIndex(next);
    }

    private void ActivateCurrent()
    {
        var c = _controls[_index];
        // 磁贴主题：A 键展开/收起卡片内列表；选项行 A 键直接选中
        if (c is Border b && ReferenceEquals(b, TileThemeCard))
        {
            ToggleThemeList();
            return;
        }
        if (c is Border row && TryGetTheme(row, out var theme))
        {
            SelectTheme(theme);
            return;
        }
        if (c is not Button btn) return;

        foreach (var (card, toggle, _, _) in _switchCards)
            if (ReferenceEquals(card, btn)) { toggle.IsOn = !toggle.IsOn; return; }
        foreach (var (hex, card, _) in Palette)
            if (ReferenceEquals(card, btn)) { ApplyColor(hex); return; }

        if (ReferenceEquals(btn, OpacityDownButton)) { ChangeOpacity(-0.1); return; }
        if (ReferenceEquals(btn, OpacityUpButton)) { ChangeOpacity(+0.1); return; }
        if (ReferenceEquals(btn, WidthDownButton)) { ChangeWidth(-0.02); return; }
        if (ReferenceEquals(btn, WidthUpButton)) { ChangeWidth(+0.02); return; }
        if (ReferenceEquals(btn, TileOpacityDownButton)) { ChangeTileOpacity(-0.1); return; }
        if (ReferenceEquals(btn, TileOpacityUpButton)) { ChangeTileOpacity(+0.1); return; }
        if (ReferenceEquals(btn, SpacingDownButton)) { ChangeSpacing(-2); return; }
        if (ReferenceEquals(btn, SpacingUpButton)) { ChangeSpacing(+2); return; }
        if (ReferenceEquals(btn, MascotWardrobeCard)) { OpenMascotWardrobe(); }
    }

    private void FocusIndex(int i)
    {
        var c = _controls[i];
        // 先清掉上一项的系统焦点框：页面用自绘光标/选框，残留的焦点框不会跟着光标走
        FocusRing.HideCurrent(XamlRoot);
        if (IsCursorDrawn(c))
        {
            // 卡片类（开关行 / 色卡 / 主题行）：移动只重绘光标，不聚焦——避免焦点/空格等连带变更；
            // 只有按 A（ActivateCurrent）才真正切换并保存。
            UpdateCursor(c);
            EnsureVisible(c);
            return;
        }
        UpdateCursor(null);
        if (c is Control ctl) FocusRing.FocusWithRing(ctl);
        EnsureVisible(c);
    }

    /// <summary>该控件是否由页面自绘光标（改为 BorderBrush），而不是系统焦点框</summary>
    private bool IsCursorDrawn(FrameworkElement c) =>
        // 卡片与 ± 步进按钮统一自绘白框（系统焦点框在这些小按钮上几乎看不见）
        c is Border or Button;

    /// <summary>高亮当前光标所在控件：卡片/步进按钮=强调色框；未聚焦卡片保留细腻主题边</summary>
    private void UpdateCursor(FrameworkElement? cursor)
    {
        var idleCard = LauncherPageTheme.Border;
        _themeOptionBorders.TryGetValue(_currentTheme, out var activeThemeRow);
        foreach (var ctl in _controls)
        {
            var on = ReferenceEquals(ctl, cursor);
            switch (ctl)
            {
                case Button b:
                    var isColor = false;
                    var selected = false;
                    foreach (var (hex, card, _) in Palette)
                    {
                        if (!ReferenceEquals(card, b)) continue;
                        isColor = true;
                        if (string.Equals(hex, _selectedColorHex, StringComparison.OrdinalIgnoreCase))
                            selected = true;
                        break;
                    }
                    b.BorderBrush = on ? CursorBrush : selected ? SelectedBrush : isColor ? TransparentBrush : idleCard;
                    break;
                // 主题卡片与展开的选项行：描边直接画在该行 Border 上
                case Border bd:
                    if (on)
                        bd.BorderBrush = CursorBrush;
                    else if (ReferenceEquals(bd, activeThemeRow))
                        bd.BorderBrush = SelectedBrush;
                    else
                        bd.BorderBrush = idleCard;
                    break;
            }
        }
        if (cursor is not null) _glow?.Show(cursor);
        else _glow?.Hide();
    }

    private void EnsureVisible(FrameworkElement c)
    {
        // 窄窗口下焦点控件自动滚入可视区（WinUI3 无 BringIntoView，用 ChangeView 手动实现）
        try
        {
            // 光标在首/尾控件：整页滚到顶/底，避免上方（分组标题）或下方内容被裁切
            if (ReferenceEquals(c, _controls[0]))
            {
                ContentScroll.ChangeView(null, 0, null);
                return;
            }
            if (ReferenceEquals(c, _controls[^1]))
            {
                ContentScroll.ChangeView(null, ContentScroll.ScrollableHeight, null);
                return;
            }

            SelectionGlow.ScrollIntoView(ContentScroll, c, topMargin: 44);
        }
        catch { }
    }

    /// <summary>玻璃效果开关 → 立即保存并应用</summary>
    private void OnGlassChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshSwitchRowVisuals();
        SettingsService.Update(s => s.GlassEffect = GlassToggle.IsOn);
        App.Main?.ApplyBackground();
        UpdateCurrentThemeSwatch();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>鼠标/触屏点击标题行展开/收起主题列表（手柄走 A 键）；点击选项行不冒泡到这里</summary>
    private void OnTileThemeCardTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (!_ready) return;
        ToggleThemeList();
    }

    /// <summary>点击开关卡片：光标移过去并切换（手柄走 A 键）</summary>
    private void OnGlassCardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        ToggleCard(GlassCard, GlassToggle);

    private void OnCornerCardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        ToggleCard(CornerCard, TileCornerToggle);

    private void OnNameCardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        ToggleCard(NameCard, TileNameToggle);

    private void OnGroupAnimCardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        ToggleCard(GroupAnimCard, GroupAnimToggle);

    private void OnRandomColorCardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        ToggleCard(RandomColorCard, RandomColorToggle);

    private void OnMascotWardrobeClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        SelectCard(MascotWardrobeCard);
        OpenMascotWardrobe();
    }

    private static void OpenMascotWardrobe()
    {
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        App.Main?.NavigateSettings(typeof(MascotWardrobePage));
    }

    private void RefreshMascotWardrobeSummary()
    {
        var s = SettingsService.Current;
        var outfit = MascotWardrobeService.ResolveOutfit(s.MascotOutfit);
        var hair = MascotWardrobeService.ResolveHair(s.MascotHairColor);
        var acc = MascotWardrobeService.ResolveAccessory(s.MascotAccessory);
        MascotWardrobeDesc.Text = $"当前：{outfit.Name} · {hair.Name} · {acc.Name}（长按主页猫娘 2 秒也可进入）";
        try
        {
            if (System.IO.File.Exists(outfit.FilePath))
                MascotPreviewThumb.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(outfit.FilePath));
        }
        catch { }
    }

    private void ToggleCard(Button card, ToggleSwitch toggle)
    {
        if (!_ready) return;
        SelectCard(card);
        toggle.IsOn = !toggle.IsOn;
    }

    /// <summary>点击大色卡：选中并立即应用窗口背景色</summary>
    private void OnColorCardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready || IsThemeOverriddenByBigScreen) return;
        if (sender is not Button btn || btn.Tag is not string hex) return;
        SelectCard(btn);
        ApplyColor(hex);
    }

    private void SelectCard(Button card)
    {
        var i = _controls.IndexOf(card);
        if (i < 0) return;
        _index = i;
        FocusIndex(i);
    }

    private void ApplyColor(string hex)
    {
        CheckColor(hex);
        SettingsService.Update(s => s.BackgroundColor = hex);
        App.Main?.ApplyBackground();
        UpdateCurrentThemeSwatch();
        UpdateCursor(_controls.Count > _index ? _controls[_index] : null);
        if (_ready && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>按主题表生成展开列表的卡片（大预览块 + 名称 + 说明 + 选中勾）</summary>
    private void FillTileThemes(TileTheme current)
    {
        TileThemeList.Children.Clear();
        _themeRows.Clear();
        _themeOptionBorders.Clear();
        _themeChecks.Clear();
        foreach (var opt in ThemeOptions)
            TileThemeList.Children.Add(BuildThemeRow(opt));
        ApplyThemeSelection(current);
        LayoutThemeOptions();
    }

    /// <summary>主题选项排布：可用宽度够就两列，否则单列（与卡片网格同一套宽度判断）</summary>
    private const double ThemeTwoColumnMinWidth = 420;

    private void LayoutThemeOptions()
    {
        if (TileThemeList is null || _themeRows.Count == 0) return;
        var avail = ContentScroll?.ViewportWidth ?? 0;
        var two = avail >= ThemeTwoColumnMinWidth;

        // 先补齐行/列定义，再分配位置（行索引超出定义个数会落到隐式行里，高度不可控）
        var rowCount = two ? (_themeRows.Count + 1) / 2 : _themeRows.Count;
        TileThemeList.RowDefinitions.Clear();
        for (var i = 0; i < rowCount; i++)
            TileThemeList.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        TileThemeList.ColumnDefinitions.Clear();
        TileThemeList.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (two)
            TileThemeList.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        TileThemeList.ColumnSpacing = two ? 10 : 0;
        for (var i = 0; i < _themeRows.Count; i++)
        {
            var row = _themeRows[i];
            Grid.SetColumn(row, two ? i % 2 : 0);
            Grid.SetRow(row, two ? i / 2 : i);
        }
    }

    private Border BuildThemeRow(TileThemeOption opt)
    {
        var previewSettings = new AppSettings
        {
            TileTheme = opt.Theme,
            BackgroundColor = LauncherAppearance.ThemeBackground(opt.Theme),
            GlassEffect = false,
            IgnoreBigScreenThemeOverride = true
        };
        var previewPalette = LauncherAppearance.HomeHints(previewSettings);
        var backdropColor = TileStyle.ParseTileColor(previewSettings.BackgroundColor) ?? previewPalette.Bottom;
        var tileRadius = opt.Theme switch
        {
            TileTheme.NeonCyber => 6,
            TileTheme.MechaWorkshop => 4,
            TileTheme.NightVoyage => 3,
            TileTheme.BlackGold => 7,
            TileTheme.PixelArcade => 0,
            TileTheme.Cyberpunk => 2,
            TileTheme.PopComic => 4,
            TileTheme.RetroCrt => 0,
            TileTheme.CrimsonObsidian => 4,
            TileTheme.AuroraEmerald => 7,
            _ => 7
        };

        var miniTile = new Border
        {
            Width = 36,
            Height = 34,
            CornerRadius = new CornerRadius(tileRadius),
            Background = TileStyle.FillFor(opt.Theme, PreviewAccent, previewSettings),
            Child = BuildThemeSwatchGlyph(opt.Theme, 15),
            BorderBrush = new SolidColorBrush(TileStyle.TileBorderColorFor(opt.Theme, PreviewAccent)),
            BorderThickness = new Thickness(opt.Theme == TileTheme.PopComic ? 1.8 : TileStyle.TileBorderThicknessFor(opt.Theme)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        GameThemeVisuals.ApplyTile(miniTile, opt.Theme);

        var accentChip = new Border
        {
            Width = 17,
            Height = 34,
            CornerRadius = new CornerRadius(opt.Theme is TileTheme.PixelArcade or TileTheme.Cyberpunk or TileTheme.RetroCrt ? 0 : Math.Min(tileRadius, 4)),
            Background = new SolidColorBrush(opt.Theme == TileTheme.PopComic
                ? PopComicVisuals.PopYellow
                : Windows.UI.Color.FromArgb(0x3C, previewPalette.Accent.R, previewPalette.Accent.G, previewPalette.Accent.B)),
            BorderBrush = new SolidColorBrush(opt.Theme == TileTheme.PopComic ? PopComicVisuals.Ink : previewPalette.Accent),
            BorderThickness = new Thickness(opt.Theme == TileTheme.PopComic ? 1.5 : 1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(opt.Theme is TileTheme.PixelArcade or TileTheme.Cyberpunk or TileTheme.RetroCrt ? 0 : 3),
                Background = new SolidColorBrush(opt.Theme == TileTheme.PopComic ? PopComicVisuals.PopRed : previewPalette.Accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 0, 0)
            }
        };

        var headerBar = BuildThemePreviewHeader(opt.Theme, previewPalette);

        var previewContent = new Grid { Padding = new Thickness(5) };
        previewContent.Children.Add(headerBar);
        previewContent.Children.Add(miniTile);
        previewContent.Children.Add(accentChip);

        var swatchRadius = opt.Theme is TileTheme.PixelArcade or TileTheme.Cyberpunk or TileTheme.RetroCrt
            ? 0
            : opt.Theme is TileTheme.PopComic or TileTheme.CrimsonObsidian ? 4 : opt.Theme == TileTheme.MechaWorkshop ? 2 : 9;
        var swatch = new Border
        {
            Width = 70,
            Height = 54,
            CornerRadius = new CornerRadius(swatchRadius),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, previewPalette.Top.R, previewPalette.Top.G, previewPalette.Top.B), Offset = 0 },
                    new GradientStop { Color = backdropColor, Offset = 1 }
                }
            },
            BorderBrush = new SolidColorBrush(previewPalette.Edge),
            BorderThickness = new Thickness(opt.Theme == TileTheme.PopComic ? 2 : 1.2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = previewContent
        };

        var name = new TextBlock
        {
            Text = opt.Name,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        // 迷你三色色点（底色 / 强调色 / 边框色），直观呈现每套主题的配色语言
        var dotRadius = new CornerRadius(opt.Theme is TileTheme.PixelArcade or TileTheme.Cyberpunk or TileTheme.RetroCrt ? 0 : 3);
        var paletteDots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var dotColor in new[] { backdropColor, previewPalette.Accent, previewPalette.Edge })
        {
            paletteDots.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = dotRadius,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, dotColor.R, dotColor.G, dotColor.B)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 255, 255, 255)),
                BorderThickness = new Thickness(0.6)
            });
        }

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        nameRow.Children.Add(name);
        nameRow.Children.Add(paletteDots);

        var desc = new TextBlock
        {
            Text = opt.Desc,
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2
        };
        var text = new StackPanel { Spacing = 3, Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(nameRow);
        text.Children.Add(desc);

        var activeBadge = new Border
        {
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(5),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = "\uE73E",
                        FontSize = 10.5,
                        Foreground = LauncherPageTheme.Accent,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = "当前",
                        FontSize = 10.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = LauncherPageTheme.Accent,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(activeBadge, 2);
        grid.Children.Add(swatch);
        grid.Children.Add(text);
        grid.Children.Add(activeBadge);

        var row = new Border
        {
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(8),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(1.5),
            MinHeight = 78,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = grid
        };
        // 选项行自行处理点按并阻止冒泡，避免误触外层卡片把列表收起
        row.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (!_ready) return;
            SelectTheme(opt.Theme);
        };

        _themeRows.Add(row);
        _themeOptionBorders[opt.Theme] = row;
        _themeChecks[opt.Theme] = activeBadge;
        return row;
    }

    private static FontIcon? BuildThemeSwatchGlyph(TileTheme theme, double size)
    {
        var glyph = theme switch
        {
            TileTheme.NeonCyber => "\uE790",
            TileTheme.MechaWorkshop => "\uE90F",
            TileTheme.WarmPaper => "\uE736",
            TileTheme.NightVoyage => "\uE708",
            TileTheme.SilverMist => "\uE8EC",
            TileTheme.PixelArcade => "\uE7FC",
            TileTheme.Cyberpunk => "\uE945",
            TileTheme.BlackGold => "\uE735",
            TileTheme.PopComic => "\uE734",
            TileTheme.RetroCrt => "\uE756",
            TileTheme.CrimsonObsidian => "\uE9D9",
            TileTheme.AuroraEmerald => "\uE706",
            TileTheme.BigScreenPlayStation => "\uE7FC",
            TileTheme.BigScreenXbox => "\uE7FC",
            TileTheme.BigScreenSwitch => "\uE7FC",
            _ => null
        };
        if (glyph is null) return null;

        return new FontIcon
        {
            Glyph = glyph,
            FontSize = size,
            Foreground = new SolidColorBrush(theme switch
            {
                TileTheme.NeonCyber => LauncherAppearance.GlassHighlight,
                TileTheme.MechaWorkshop => MechaConsole.Focus,
                TileTheme.WarmPaper => Windows.UI.Color.FromArgb(255, 184, 83, 42),
                TileTheme.NightVoyage => LauncherAppearance.VoyageSignal,
                TileTheme.SilverMist => TileStyle.SilverGlyphColor(PreviewAccent, darkInk: true),
                TileTheme.PixelArcade => PixelArcadeVisuals.Focus,
                TileTheme.Cyberpunk => CyberInventorySlot.Glyph,
                TileTheme.BlackGold => TileStyle.BlackGoldGlyph,
                TileTheme.PopComic => PopComicVisuals.Ink,
                TileTheme.RetroCrt => RetroCrtVisuals.Phosphor,
                TileTheme.CrimsonObsidian => TileStyle.CrimsonGlyph,
                TileTheme.AuroraEmerald => TileStyle.AuroraGlyph,
                TileTheme.BigScreenPlayStation => Windows.UI.Color.FromArgb(255, 96, 200, 255),
                TileTheme.BigScreenXbox => Windows.UI.Color.FromArgb(255, 46, 216, 82),
                TileTheme.BigScreenSwitch => SwitchThemeClock.IsDaytimeNow()
                    ? Windows.UI.Color.FromArgb(255, 0, 154, 224)
                    : Windows.UI.Color.FromArgb(255, 50, 214, 245),
                _ => Microsoft.UI.Colors.White
            }),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
    }

    /// <summary>生成每个主题的专属迷你顶部标饰，让预览图一眼辨认主题语言。</summary>
    private static UIElement BuildThemePreviewHeader(TileTheme theme, LauncherAppearance.HintPalette palette)
    {
        if (theme == TileTheme.PopComic)
        {
            var strip = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            strip.Children.Add(new Border { Width = 14, Height = 4, Background = new SolidColorBrush(PopComicVisuals.PopRed), BorderBrush = new SolidColorBrush(PopComicVisuals.Ink), BorderThickness = new Thickness(0.8) });
            strip.Children.Add(new Border { Width = 10, Height = 4, Background = new SolidColorBrush(PopComicVisuals.PopYellow), BorderBrush = new SolidColorBrush(PopComicVisuals.Ink), BorderThickness = new Thickness(0.8) });
            strip.Children.Add(new Border { Width = 7, Height = 4, Background = new SolidColorBrush(PopComicVisuals.PopBlue), BorderBrush = new SolidColorBrush(PopComicVisuals.Ink), BorderThickness = new Thickness(0.8) });
            return strip;
        }
        if (theme == TileTheme.PixelArcade)
        {
            var strip = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            strip.Children.Add(new Border { Width = 12, Height = 3, Background = new SolidColorBrush(PixelArcadeVisuals.Mint) });
            strip.Children.Add(new Border { Width = 10, Height = 3, Background = new SolidColorBrush(PixelArcadeVisuals.Focus) });
            strip.Children.Add(new Border { Width = 7, Height = 3, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 95, 162)) });
            return strip;
        }
        if (theme == TileTheme.Cyberpunk)
        {
            var row = new Grid { VerticalAlignment = VerticalAlignment.Top };
            row.Children.Add(new Border { Width = 22, Height = 3, Background = new SolidColorBrush(CyberInventorySlot.FocusColor), HorizontalAlignment = HorizontalAlignment.Left });
            row.Children.Add(new Border { Width = 14, Height = 3, Background = new SolidColorBrush(CyberInventorySlot.ActiveRail), HorizontalAlignment = HorizontalAlignment.Right });
            return row;
        }
        if (theme == TileTheme.RetroCrt)
        {
            var strip = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            strip.Children.Add(new Border { Width = 16, Height = 2.5, Background = new SolidColorBrush(RetroCrtVisuals.Phosphor) });
            strip.Children.Add(new Border { Width = 6, Height = 2.5, Background = new SolidColorBrush(RetroCrtVisuals.Wire) });
            strip.Children.Add(new Border { Width = 3, Height = 2.5, Background = new SolidColorBrush(RetroCrtVisuals.AlertAmber) });
            return strip;
        }
        if (theme == TileTheme.BlackGold)
        {
            var row = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Top };
            row.Children.Add(new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Color = Windows.UI.Color.FromArgb(0x10, 0xF5, 0xD3, 0x8A), Offset = 0 },
                        new GradientStop { Color = Windows.UI.Color.FromArgb(0xF0, 0xF5, 0xD3, 0x8A), Offset = 0.5 },
                        new GradientStop { Color = Windows.UI.Color.FromArgb(0x10, 0xF5, 0xD3, 0x8A), Offset = 1 }
                    }
                }
            });
            row.Children.Add(new Border
            {
                Width = 4, Height = 4,
                Background = new SolidColorBrush(TileStyle.BlackGoldGlyph),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = 45 }
            });
            return row;
        }
        if (theme == TileTheme.CrimsonObsidian)
        {
            var strip = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2.5,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            strip.Children.Add(new Border { Width = 14, Height = 3, Background = new SolidColorBrush(CrimsonBladeVisuals.BladeRed) });
            strip.Children.Add(new Border
            {
                Width = 4, Height = 4,
                Background = new SolidColorBrush(CrimsonBladeVisuals.BladeHot),
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = 45 }
            });
            strip.Children.Add(new Border { Width = 10, Height = 3, Background = new SolidColorBrush(CrimsonBladeVisuals.EmberOrange) });
            return strip;
        }
        if (theme == TileTheme.AuroraEmerald)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            row.Children.Add(new Border
            {
                Height = 3,
                Width = 30,
                CornerRadius = new CornerRadius(1.5),
                VerticalAlignment = VerticalAlignment.Center,
                Background = AuroraPrismVisuals.CreateAuroraSpectrumBrush(0xF5)
            });
            row.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Fill = new SolidColorBrush(AuroraPrismVisuals.Starlight),
                VerticalAlignment = VerticalAlignment.Center,
                Data = AuroraPrismVisuals.BuildFourPointStar(3.5, 3.5, 3.2, 0.9)
            });
            return row;
        }
        return new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(theme is TileTheme.MechaWorkshop or TileTheme.NightVoyage ? 1 : 1.5),
            Background = new SolidColorBrush(palette.Accent),
            Width = 28,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
    }

    /// <summary>刷新选中状态（选项行底色 + 描边 + 勾）+ 标题行的当前主题名称与预览</summary>
    private void ApplyThemeSelection(TileTheme current)
    {
        _currentTheme = current;
        var rowRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(current, 8));
        var idleBorder = LauncherPageTheme.MaterialCardEdge ?? TransparentBrush;
        foreach (var (theme, row) in _themeOptionBorders)
        {
            var on = theme == current;
            row.CornerRadius = rowRadius;
            row.Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            row.BorderBrush = on ? SelectedBrush : idleBorder;
            _themeChecks[theme].Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateCurrentThemeSwatch();
        ThemeCurrentSwatch.CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(current, 5));
        ThemeCurrentSwatch.Child = AppSettings.IsBigScreenTileTheme(current)
            ? new Viewbox
            {
                MaxWidth = 30,
                MaxHeight = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = ConsoleThemeVisuals.CreateHeaderEmblem(current)
            }
            : BuildThemeSwatchGlyph(current, 12);
        ThemeCurrentSwatch.BorderBrush = new SolidColorBrush(TileStyle.TileBorderColorFor(current, PreviewAccent));
        ThemeCurrentText.Text = System.Array.Find(ThemeOptions, o => o.Theme == current)?.Name
                                ?? LauncherAppearance.ThemeDisplayName(current);
    }

    private void UpdateCurrentThemeSwatch()
    {
        var settings = SettingsService.Current;
        ThemeCurrentSwatch.Background = TileStyle.FillFor(_currentTheme, PreviewAccent,
            settings.EffectiveTileTheme == _currentTheme ? settings : null);
    }

    private void OnTileNameChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshSwitchRowVisuals();
        SettingsService.Update(s => s.ShowTileName = TileNameToggle.IsOn);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>方形/圆角开关 → 立即保存为显式设置（之后不再随主题默认变化）</summary>
    private void OnTileCornerChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshSwitchRowVisuals();
        SettingsService.Update(s => s.TileCornerShape =
            TileCornerToggle.IsOn ? TileCorner.Square : TileCorner.Rounded);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>磁贴组展开动画开关 → 立即保存；主页展开/收起时动态读取</summary>
    private void OnGroupAnimChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshSwitchRowVisuals();
        SettingsService.Update(s => s.GroupExpandAnimation = GroupAnimToggle.IsOn);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void OnRandomColorChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshSwitchRowVisuals();
        SettingsService.Update(s => s.RandomTileColor = RandomColorToggle.IsOn);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>透明度 ±0.1（范围 0.3~1.0）</summary>
    private void ChangeOpacity(double delta)
    {
        _opacity = Math.Clamp(_opacity + delta, 0.3, 1.0);
        OpacityText.Text = $"{(int)Math.Round(_opacity * 100)}%";
        SettingsService.Update(s => s.WindowOpacity = _opacity);
        App.Main?.ApplyBackground();
        UpdateBars();
    }

    private void OnOpacityDown(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ChangeOpacity(-0.1);
    private void OnOpacityUp(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ChangeOpacity(+0.1);

    /// <summary>侧边栏宽度 ±2%（范围 38%~50%），即时落盘并重排窗口</summary>
    private void ChangeWidth(double delta)
    {
        _widthPct = Math.Clamp(_widthPct + delta, 0.38, 0.5);
        WidthText.Text = $"{(int)Math.Round(_widthPct * 100)}%";
        SettingsService.Update(s => s.SidebarWidthPercent = _widthPct);
        App.Main?.ApplySidebarLayout();
        UpdateBars();
    }

    private void OnWidthDown(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ChangeWidth(-0.02);
    private void OnWidthUp(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ChangeWidth(+0.02);

    /// <summary>磁贴间距 ±2px（范围 0~30）；主页 LayoutTiles 动态读取该值，返回主页即生效</summary>
    private void ChangeSpacing(double delta)
    {
        _spacing = Math.Clamp(_spacing + delta, 0, 30);
        SpacingText.Text = $"{(int)Math.Round(_spacing)}px";
        SettingsService.Update(s => s.TileSpacing = _spacing);
        UpdateBars();
    }

    private void OnSpacingDown(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ChangeSpacing(-2);
    private void OnSpacingUp(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ChangeSpacing(+2);

    /// <summary>磁贴透明度 ±10%（范围 30%~100%）</summary>
    private void ChangeTileOpacity(double delta)
    {
        _tileOpacity = Math.Clamp(_tileOpacity + delta, 0.3, 1.0);
        TileOpacityText.Text = $"{(int)Math.Round(_tileOpacity * 100)}%";
        SettingsService.Update(s => s.TileOpacity = _tileOpacity);
        UpdateBars();
    }

    private void OnTileOpacityDown(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ChangeTileOpacity(-0.1);
    private void OnTileOpacityUp(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ChangeTileOpacity(+0.1);

    public bool IsCapturing => false;
    public void CaptureButtons(GamepadButtons pressed) { }
    public void NotifyAllReleased() { }
}
