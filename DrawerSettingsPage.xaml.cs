using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace GameLocker;

/// <summary>
/// 抽屉设置：主页下方磁贴抽屉区域的显示总开关 + 抽屉控件颜色（标签底色 / 选中下划线 / 面板描边）。
/// 手柄：方向=移动焦点，A=切换开关/选中颜色，View(Select)/B=返回设置主页。
/// </summary>
public sealed partial class DrawerSettingsPage : Page, ISettingsGamepad
{
    /// <summary>可导航控件：4 张开关卡片 + 6 张大色卡</summary>
    private Button[] _controls = [];
    /// <summary>开关卡片 → 对应开关及图标徽章（按 A / 点击时切换真正状态）</summary>
    private (Button row, ToggleSwitch toggle, Border iconBox, FontIcon icon)[] _switchRows = [];
    private int _index;
    private bool _ready;
    private string _colorHex = "none";

    /// <summary>预设色：色值（"none"=默认，用抽屉自身的强调色） → 名称 + 大色卡 + 勾选角标</summary>
    private readonly (string Hex, string Name, Button Card, Border Check)[] Palette;

    private static SolidColorBrush CursorBrush => LauncherPageTheme.Accent;
    private static SolidColorBrush SelectedBrush => LauncherPageTheme.AccentBorder;
    private static SolidColorBrush IdleBrush => LauncherPageTheme.Border;
    private SelectionGlow? _glow;

    public DrawerSettingsPage()
    {
        InitializeComponent();
        FocusRing.Attach(this);
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, themeBrush: LauncherPageTheme.Accent);

        Palette =
        [
            ("none", "默认", DefaultColorCard, DefaultCheck),
            ("#202020", "深灰", DarkGrayCard, DarkGrayCheck),
            ("#000000", "黑色", BlackCard, BlackCheck),
            ("#102A43", "深蓝", BlueCard, BlueCheck),
            ("#2D1B4E", "深紫", PurpleCard, PurpleCheck),
            ("#1B3A2A", "墨绿", GreenCard, GreenCheck),
        ];

        var s = SettingsService.Current;
        DrawerToggle.IsOn = s.DrawerEnabled;
        AutoHideToggle.IsOn = s.DrawerAutoHide;
        AllAppsToggle.IsOn = s.DrawerShowAllApps;
        RunningAppsToggle.IsOn = s.DrawerShowRunningApps;
        _colorHex = s.DrawerColor;

        _switchRows =
        [
            (DrawerRow, DrawerToggle, DrawerIconBox, DrawerIcon),
            (AutoHideRow, AutoHideToggle, AutoHideIconBox, AutoHideIcon),
            (AllAppsRow, AllAppsToggle, AllAppsIconBox, AllAppsIcon),
            (RunningAppsRow, RunningAppsToggle, RunningAppsIconBox, RunningAppsIcon)
        ];

        _controls =
        [
            DrawerRow, AutoHideRow, AllAppsRow, RunningAppsRow,
            DefaultColorCard, DarkGrayCard, BlackCard, BlueCard, PurpleCard, GreenCard
        ];
        foreach (var c in _controls) c.IsTabStop = false;

        RefreshSwitchRowVisuals();
        UpdateColorCards();

        ContentScroll.SizeChanged += (_, _) => LayoutCards();
        Loaded += (_, _) => LayoutCards();
    }

    /// <summary>可否排两列的最小可用宽度（侧边栏 512 DIP 与宽屏均排两列，极窄窗口回退单列）</summary>
    private const double TwoColumnMinWidth = 400;

    /// <summary>按可用宽度重排开关卡片：正常/宽屏两列并排，极窄窗口回退单列</summary>
    private void LayoutCards()
    {
        if (SwitchGrid is null || ContentScroll is null) return;
        var avail = ContentScroll.ViewportWidth;
        if (avail <= 0) return;
        var two = avail >= TwoColumnMinWidth;

        SwitchGrid.ColumnDefinitions[1].Width = two
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);

        for (var i = 0; i < _switchRows.Length; i++)
        {
            var card = _switchRows[i].row;
            Grid.SetRow(card, two ? i / 2 : i);
            Grid.SetColumn(card, two ? i % 2 : 0);
            Grid.SetColumnSpan(card, 1);
        }

        if (_ready && _controls.Length > 0)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_ready || _index < 0 || _index >= _controls.Length) return;
                UpdateCursor(_controls[_index]);
            });
        }
    }

    /// <summary>同步各开关磁贴的图标徽章激活态</summary>
    private void RefreshSwitchRowVisuals()
    {
        foreach (var (_, toggle, iconBox, icon) in _switchRows)
        {
            var on = toggle.IsOn;
            iconBox.Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            iconBox.BorderBrush = on ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            icon.Foreground = on ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        }
    }

    /// <summary>刷新色卡选中标记与顶部配色胶囊文案</summary>
    private void UpdateColorCards()
    {
        var activeName = "默认";
        foreach (var (hex, name, card, check) in Palette)
        {
            var on = string.Equals(hex, _colorHex, StringComparison.OrdinalIgnoreCase);
            if (on) activeName = name;
            check.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!ReferenceEquals(card, CursorCard()))
                card.BorderBrush = on ? SelectedBrush : IdleBrush;
        }
        ColorBadgeText.Text = activeName;
    }

    private Button? CursorCard() => _index >= 0 && _index < _controls.Length ? _controls[_index] : null;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = true;
        _index = 0;
        RefreshSwitchRowVisuals();
        UpdateColorCards();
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

        if (buttons.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (buttons.HasFlag(GamepadButtons.DPadLeft)) MoveCol(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadRight)) MoveCol(1);
        else if (buttons.HasFlag(GamepadButtons.A))
            ActivateCurrent();
    }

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

        const double tol = 40;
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

    private bool TryCenter(Button c, out double x, out double y)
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
        var card = _controls[_index];
        foreach (var (row, toggle, _, _) in _switchRows)
        {
            if (!ReferenceEquals(row, card)) continue;
            toggle.IsOn = !toggle.IsOn;
            return;
        }
        if (TryGetColor(card, out var hex)) ApplyColor(hex, card);
    }

    private bool TryGetColor(Button card, out string hex)
    {
        foreach (var (value, _, c, _) in Palette)
        {
            if (!ReferenceEquals(c, card)) continue;
            hex = value;
            return true;
        }
        hex = "none";
        return false;
    }

    private void ApplyColor(string hex, Button card)
    {
        _colorHex = hex;
        UpdateColorCards();
        UpdateCursor(card);

        SettingsService.Update(s => s.DrawerColor = hex);
        App.Main?.ApplyDrawerSettings();
        if (_ready && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void FocusIndex(int i)
    {
        var c = _controls[i];
        FocusRing.HideCurrent(XamlRoot);
        UpdateCursor(c);
        EnsureVisible(c);
    }

    private void UpdateCursor(Button? cursor)
    {
        foreach (var ctl in _controls)
        {
            var on = ReferenceEquals(ctl, cursor);
            if (on)
            {
                ctl.BorderBrush = CursorBrush;
            }
            else if (TryGetColor(ctl, out var hex))
            {
                ctl.BorderBrush = string.Equals(hex, _colorHex, StringComparison.OrdinalIgnoreCase)
                    ? SelectedBrush : IdleBrush;
            }
            else
            {
                ctl.BorderBrush = IdleBrush;
            }
        }
        if (cursor is not null) _glow?.Show(cursor);
        else _glow?.Hide();
    }

    private void EnsureVisible(Button c)
    {
        try
        {
            if (ReferenceEquals(c, _controls[0]) || (_controls.Length > 1 && ReferenceEquals(c, _controls[1])))
            {
                ContentScroll.ChangeView(null, 0, null);
                return;
            }
            SelectionGlow.ScrollIntoView(ContentScroll, c, topMargin: 44);
        }
        catch { }
    }

    private void OnRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button row) return;
        var i = Array.IndexOf(_controls, row);
        if (i >= 0) { _index = i; FocusIndex(i); }
        ActivateCurrent();
    }

    private void OnColorCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button card) return;
        var i = Array.IndexOf(_controls, card);
        if (i >= 0) _index = i;
        if (TryGetColor(card, out var hex)) ApplyColor(hex, card);
        EnsureVisible(card);
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshSwitchRowVisuals();
        SettingsService.Update(s => s.DrawerEnabled = DrawerToggle.IsOn);
        App.Main?.ApplyDrawerSettings();
        if (_ready && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void OnAutoHideChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshSwitchRowVisuals();
        SettingsService.Update(s => s.DrawerAutoHide = AutoHideToggle.IsOn);
        App.Main?.ApplyDrawerSettings();
        if (_ready && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void OnAllAppsChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshSwitchRowVisuals();
        SettingsService.Update(s => s.DrawerShowAllApps = AllAppsToggle.IsOn);
        App.Main?.ApplyDrawerSettings();
        if (_ready && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void OnRunningAppsChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        RefreshSwitchRowVisuals();
        SettingsService.Update(s => s.DrawerShowRunningApps = RunningAppsToggle.IsOn);
        App.Main?.ApplyDrawerSettings();
        if (_ready && SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    public bool IsCapturing => false;
    public void CaptureButtons(GamepadButtons pressed) { }
    public void NotifyAllReleased() { }
}
