using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace GameLocker;

/// <summary>
/// 常规设置：开机自启、启动行为、侧边栏停靠位置。
/// 手柄：方向=移动焦点，A=切换开关/选中单选，View(Select)/B=返回设置主页。
/// </summary>
public sealed partial class GeneralPage : Page, ISettingsGamepad
{
    private Control[] _controls = [];
    /// <summary>开关行卡片 → 对应开关（按 A / 点击时切换真正状态）</summary>
    private (Button row, ToggleSwitch toggle)[] _switchRows = [];
    /// <summary>窗口位置选项卡片（左侧 / 居中 / 右侧）</summary>
    private (DockSide side, Button button, FontIcon check)[] _dockOptions = [];
    private DockSide _selectedDockSide = DockSide.Left;
    private int _index;
    private bool _ready;
    private SelectionGlow? _glow;

    public GeneralPage()
    {
        InitializeComponent();
        // 页面用手绘白框当光标：控件被焦点（含页面加载时 WinUI 自动聚焦）不再画系统焦点框，
        // 避免行描边 + 行内开关焦点框两个框；FocusWithRing 指定的光标控件仍保留
        FocusRing.Attach(this);
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, themeBrush: LauncherPageTheme.Accent);

        var s = SettingsService.Current;
        AutoStartToggle.IsOn = s.AutoStart;
        HideAfterLaunchToggle.IsOn = s.HideAfterLaunch;
        XboxBigScreenToggle.IsOn = s.XboxBigScreenMode;
        UpdateXboxBigScreenHint();
        UiSoundToggle.IsOn = s.UiSoundEnabled;
        EdgeGestureToggle.IsOn = s.EdgeGestureSummon;
        UpdateEdgeGestureHint();
        TabletModeToggle.IsOn = s.TabletMode;
        StartMenuToggle.IsOn = s.StartMenuMode;
        _selectedDockSide = s.SidebarSide;

        _switchRows =
        [
            (AutoStartRow, AutoStartToggle),
            (HideAfterLaunchRow, HideAfterLaunchToggle),
            (XboxBigScreenRow, XboxBigScreenToggle),
            (UiSoundRow, UiSoundToggle),
            (EdgeGestureRow, EdgeGestureToggle),
            (TabletModeRow, TabletModeToggle),
            (StartMenuRow, StartMenuToggle)
        ];
        foreach (var (_, toggle) in _switchRows) toggle.IsTabStop = false;

        _dockOptions =
        [
            (DockSide.Left, LeftDockBtn, LeftDockCheck),
            (DockSide.Center, CenterDockBtn, CenterDockCheck),
            (DockSide.Right, RightDockBtn, RightDockCheck)
        ];
        RefreshDockOptionVisuals();

        UpdateDockVisibility();
        RebuildControls();

        // 卡片网格：宽窗口两列并整块居中，侧边栏窄窗口回成一列靠上
        ContentScroll.SizeChanged += (_, _) => LayoutCards();
        Loaded += (_, _) => LayoutCards();
    }

    /// <summary>可否排两列的最小可用宽度（低于此宽度文字会被挤压，改回单列）</summary>
    private const double TwoColumnMinWidth = 560;

    /// <summary>按可用宽度重排卡片：宽=两列 + 上下居中；窄=单列 + 靠上</summary>
    private void LayoutCards()
    {
        if (SwitchGrid is null || ContentScroll is null) return;
        var avail = ContentScroll.ViewportWidth;
        if (avail <= 0) return;
        var two = avail >= TwoColumnMinWidth;

        SwitchGrid.ColumnDefinitions[1].Width = two
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        SwitchGrid.VerticalAlignment = two ? VerticalAlignment.Center : VerticalAlignment.Top;

        // 首次使用引导排在首位，与 7 个开关卡组成对称 4×2 网格（窄窗口单列顺排）
        Button[] topCards =
        [
            OnboardingRow,
            AutoStartRow, HideAfterLaunchRow, XboxBigScreenRow,
            UiSoundRow, EdgeGestureRow, TabletModeRow, StartMenuRow
        ];

        for (var i = 0; i < topCards.Length; i++)
        {
            var card = topCards[i];
            Grid.SetRow(card, two ? i / 2 : i);
            Grid.SetColumn(card, two ? i % 2 : 0);
            Grid.SetColumnSpan(card, 1);
        }

        var baseRow = two ? (topCards.Length + 1) / 2 : topCards.Length;
        Grid.SetRow(DockSideCard, baseRow);
        Grid.SetColumn(DockSideCard, 0);
        Grid.SetColumnSpan(DockSideCard, 2);
    }

    /// <summary>按开关状态重建导航控件表：开始菜单模式下「窗口位置」整组折叠，不参与手柄导航</summary>
    private void RebuildControls()
    {
        var list = new List<Control>
        {
            OnboardingRow,
            AutoStartRow, HideAfterLaunchRow, XboxBigScreenRow,
            UiSoundRow, EdgeGestureRow, TabletModeRow, StartMenuRow
        };
        if (!StartMenuToggle.IsOn) list.AddRange([LeftDockBtn, CenterDockBtn, RightDockBtn]);
        _controls = list.ToArray();
        // 这些卡片由手柄路由和页面自绘光标管理，不参与 WinUI 自动 XY/Tab 焦点。
        // 否则同一 A 键既被 GamepadService 处理，又可能激活系统当前焦点项。
        foreach (var control in _controls) control.IsTabStop = false;
    }

    /// <summary>开始菜单模式下窗口固定居中停靠，隐藏「窗口位置」卡片</summary>
    private void UpdateDockVisibility()
    {
        DockSideCard.Visibility = StartMenuToggle.IsOn ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = true;
        _index = 0;
        _selectedDockSide = SettingsService.Current.SidebarSide;
        RefreshDockOptionVisuals();
        Focus(FocusState.Programmatic);
        RebuildControls();
        FocusIndex(0);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _ready = false;
    }

    public void HandleGamepad(GamepadButtons buttons)
    {
        if (!_ready) return;

        // 行感知导航：开关为整行单控件、停靠位置/宽度为左右两控件，
        // 上下在相邻行之间移动（取最接近当前列的），左右在同一行内移动。
        if (buttons.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (buttons.HasFlag(GamepadButtons.DPadLeft)) MoveCol(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadRight)) MoveCol(1);
        else if (buttons.HasFlag(GamepadButtons.A))
            ActivateCurrent();
    }

    // 按控件中心 Y 聚成的"行"，每行内按 X 排序（每次按键实时重建，滚动后坐标仍准确）
    private readonly List<List<(int idx, double x, double y)>> _rows = [];

    private void BuildRows()
    {
        _rows.Clear();
        var pts = new List<(int idx, double x, double y)>();
        for (var i = 0; i < _controls.Length; i++)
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

    private bool TryCenter(Control c, out double x, out double y)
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
        var next = Math.Clamp(_index + delta, 0, _controls.Length - 1);
        if (next == _index) return;
        _index = next;
        FocusIndex(next);
    }

    private void ActivateCurrent()
    {
        if (_controls[_index] is not Button btn) return;
        if (ReferenceEquals(btn, OnboardingRow))
        {
            OnOnboardingRowClick(btn, new RoutedEventArgs());
            return;
        }
        foreach (var (side, optionBtn, _) in _dockOptions)
        {
            if (ReferenceEquals(optionBtn, btn))
            {
                SelectDockSide(side);
                return;
            }
        }
        foreach (var (r, t) in _switchRows)
            if (ReferenceEquals(r, btn)) { t.IsOn = !t.IsOn; break; }
    }

    private void FocusIndex(int i)
    {
        var c = _controls[i];
        // 先清掉上一项的系统焦点框：页面用自绘光标/选框，残留的焦点框不会跟着光标走
        FocusRing.HideCurrent(XamlRoot);
        if (c is Button)
        {
            // 卡片/停靠选项：移动只移动光标（高亮），不聚焦——避免焦点/空格等连带变更；
            // 只有按 A（ActivateCurrent）才真正切换并保存。
            UpdateCursor(c);
            EnsureVisible(c);
            return;
        }
        UpdateCursor(null);
        FocusRing.FocusWithRing(c);
        EnsureVisible(c);
    }

    /// <summary>高亮当前光标所在控件：卡片=主题强调描边 + 外侧柔光</summary>
    private void UpdateCursor(Control? cursor)
    {
        var idleCard = LauncherPageTheme.MaterialCardEdge ?? new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var ctl in _controls)
        {
            if (ctl is not Button btn) continue;
            var on = ReferenceEquals(btn, cursor);
            var isDockOption = false;
            foreach (var (side, optionBtn, _) in _dockOptions)
            {
                if (!ReferenceEquals(optionBtn, btn)) continue;
                isDockOption = true;
                var selected = side == _selectedDockSide;
                btn.BorderBrush = on ? LauncherPageTheme.Accent
                    : selected ? LauncherPageTheme.AccentBorder
                    : LauncherPageTheme.Border;
                break;
            }
            if (!isDockOption)
                btn.BorderBrush = on ? LauncherPageTheme.Accent : idleCard;
        }
        if (cursor is not null) _glow?.Show(cursor);
        else _glow?.Hide();
    }

    private void RefreshDockOptionVisuals()
    {
        DockSideBadgeText.Text = _selectedDockSide switch
        {
            DockSide.Right => "右侧停靠",
            DockSide.Center => "居中悬浮",
            _ => "左侧停靠"
        };
        foreach (var (side, btn, check) in _dockOptions)
        {
            var selected = side == _selectedDockSide;
            btn.Background = selected ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            check.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
        var current = _index >= 0 && _index < _controls.Length ? _controls[_index] : null;
        UpdateCursor(current);
    }

    private void SelectDockSide(DockSide side)
    {
        if (!_ready) return;
        _selectedDockSide = side;
        RefreshDockOptionVisuals();
        Persist();
        App.Main?.ApplySidebarLayout();
        App.Main?.SyncEdgeGesture();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>触屏/鼠标点击窗口位置卡片：移动光标并立即生效</summary>
    private void OnDockSideClick(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not Button btn) return;
        foreach (var (side, optionBtn, _) in _dockOptions)
        {
            if (!ReferenceEquals(optionBtn, btn)) continue;
            _index = Math.Max(0, Array.IndexOf(_controls, btn));
            SelectDockSide(side);
            EnsureVisible(btn);
            break;
        }
    }

    /// <summary>重新打开首次使用引导向导</summary>
    private void OnOnboardingRowClick(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _index = Math.Max(0, Array.IndexOf(_controls, OnboardingRow));
        UpdateCursor(OnboardingRow);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        App.Main?.OpenOnboarding(isFirstRun: false);
    }

    /// <summary>触屏/鼠标点击开关行卡片：先选中再切换（与手柄 A 一致）</summary>
    private void OnRowClick(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not Button row) return;
        for (var i = 0; i < _switchRows.Length; i++)
        {
            if (!ReferenceEquals(_switchRows[i].row, row)) continue;
            _index = Math.Max(0, Array.IndexOf(_controls, row));
            UpdateCursor(row);
            EnsureVisible(row);
            _switchRows[i].toggle.IsOn = !_switchRows[i].toggle.IsOn;
            break;
        }
    }

    private void EnsureVisible(Control c)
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

    private void OnToggleChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        Persist();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>先申请管理员授权写入策略，成功后才保存并启停边缘监听。</summary>
    private async void OnEdgeGestureChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        var enabled = EdgeGestureToggle.IsOn;
        EdgeGestureRow.IsEnabled = false;
        EdgeGestureHint.Text = "正在请求管理员授权…";
        try
        {
            if (App.Main != null) await App.Main.SetEdgeGestureEnabledAsync(enabled);
        }
        catch (Exception ex)
        {
            DebugLog.Write($"边缘手势开关失败：{ex}");
        }
        finally
        {
            _ready = false;
            EdgeGestureToggle.IsOn = SettingsService.Current.EdgeGestureSummon;
            _ready = true;
            EdgeGestureRow.IsEnabled = true;
            UpdateEdgeGestureHint();
        }
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void UpdateEdgeGestureHint()
    {
        var error = App.Main?.EdgeGesturePolicyError;
        EdgeGestureHint.Text = error ?? (SettingsService.Current.EdgeGestureSummon
            ? "已写入系统边缘滑动策略；部分系统需重新登录生效，关闭时需授权恢复"
            : "开启时需管理员授权，屏蔽 Windows 小组件和通知中心的边缘滑动");
    }

    /// <summary>操作音效开关 → 关闭前或启用后播放一次选择音效</summary>
    private void OnUiSoundChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        if (!UiSoundToggle.IsOn && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        SettingsService.Update(s => s.UiSoundEnabled = UiSoundToggle.IsOn);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>平板模式开关 → 保存并立即隐藏/恢复本页提示条（其他页面进入时由 GamepadHintBar 自行应用）</summary>
    private void OnTabletModeChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        SettingsService.Update(s => s.TabletMode = TabletModeToggle.IsOn);
        GeneralHeader.SetHintsVisible(!TabletModeToggle.IsOn);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    /// <summary>替代 Windows 开始菜单开关 → 保存并立即切换窗口形态 + 重挂键盘钩子</summary>
    private void OnStartMenuChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        var on = StartMenuToggle.IsOn;
        SettingsService.Update(s =>
        {
            s.StartMenuMode = on;
            if (on) s.SidebarSide = DockSide.Center; // 开始菜单模式固定居中停靠
        });
        if (on) _selectedDockSide = DockSide.Center;
        RefreshDockOptionVisuals();
        UpdateDockVisibility();
        RebuildControls();
        _index = Math.Clamp(_index, 0, _controls.Length - 1);
        FocusIndex(_index);
        App.Main?.ApplyStartMenuMode();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void UpdateXboxBigScreenHint()
    {
        var error = App.Main?.XboxBigScreenError;
        XboxBigScreenHint.Text = error ?? XboxFullScreenStartupService.BuildStatusSummary(XboxBigScreenToggle.IsOn);
    }

    /// <summary>开启/关闭 XBOX 大屏幕模式：注册为 Windows「Xbox 全屏体验」主页应用并切入真实系统级 Xbox 全屏模式</summary>
    private async void OnXboxBigScreenChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_ready) return;
        var enabled = XboxBigScreenToggle.IsOn;
        XboxBigScreenRow.IsEnabled = false;
        XboxBigScreenHint.Text = enabled
            ? "正在开启全屏模式…"
            : "正在恢复原设置…";
        try
        {
            if (App.Main != null)
                await App.Main.SetXboxBigScreenModeEnabledAsync(enabled);
        }
        catch (Exception ex)
        {
            DebugLog.Write($"XBOX 大屏幕模式切换失败：{ex}");
        }
        finally
        {
            _ready = false;
            XboxBigScreenToggle.IsOn = SettingsService.Current.XboxBigScreenMode;
            _ready = true;
            XboxBigScreenRow.IsEnabled = true;
            UpdateXboxBigScreenHint();
        }
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void Persist()
    {
        SettingsService.Update(s =>
        {
            s.AutoStart = AutoStartToggle.IsOn;
            s.HideAfterLaunch = HideAfterLaunchToggle.IsOn;
            s.XboxBigScreenMode = XboxBigScreenToggle.IsOn;
            s.SummonAnimation = true;
            s.StartMenuMode = StartMenuToggle.IsOn;
            s.SidebarSide = StartMenuToggle.IsOn ? DockSide.Center : _selectedDockSide;
        });
    }

    public bool IsCapturing => false;
    public void CaptureButtons(GamepadButtons pressed) { }
    public void NotifyAllReleased() { }
}
