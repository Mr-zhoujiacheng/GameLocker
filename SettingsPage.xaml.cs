using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace GameLocker;

/// <summary>
/// 设置主页：三大分区 + 实时状态徽章的双列掌机磁贴导航（核心与系统 / 扩展功能 / 软件与支持）。
/// 手柄：方向跟随列数移动光标，A=进入子页，View(Select)/B=返回主页。
/// </summary>
public sealed partial class SettingsPage : Page, ISettingsGamepad
{
    /// <summary>卡片顺序与 OpenCategory 的分支编号一致（0=常规 … 6=关于）</summary>
    private Button[] _cards = [];
    private int _index;
    private bool _ready;
    private bool _openingCategory;
    private bool _twoColumn = true;
    private SelectionGlow? _glow;

    public SettingsPage()
    {
        InitializeComponent();
        FocusRing.Attach(this);
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, themeBrush: LauncherPageTheme.Accent);
        _cards = [GeneralCard, AppearanceCard, DrawerCard, ControlCard, SystemCard, GameLibraryCard, AboutCard];
        foreach (var card in _cards) card.UseSystemFocusVisuals = false;

        RefreshStatusBadges();
        ApplyCategoryTheme(SettingsService.Current.EffectiveTileTheme);

        CategoryScroll.SizeChanged += (_, _) => LayoutCategories();
        Loaded += (_, _) =>
        {
            RefreshStatusBadges();
            ApplyCategoryTheme(SettingsService.Current.EffectiveTileTheme);
            LayoutCategories();
            UpdateCursor();
        };
    }

    /// <summary>刷新各分类卡片右上角的实时状态胶囊，进入前即可一目了然当前配置</summary>
    private void RefreshStatusBadges()
    {
        var s = SettingsService.Current;

        GeneralStatusText.Text = s.XboxBigScreenMode ? "全屏模式"
            : s.StartMenuMode ? "开始菜单"
            : s.SidebarSide switch
            {
                DockSide.Right => "右侧停靠",
                DockSide.Center => "居中悬浮",
                _ => "左侧停靠"
            };

        AppearanceStatusText.Text = LauncherAppearance.ThemeDisplayName(s.EffectiveTileTheme);

        ApplyStatusPill(SystemStatusPill, SystemStatusText, s.SystemEnabled, s.SystemEnabled ? "已开启" : "未启用");

        ControlStatusText.Text = !string.IsNullOrWhiteSpace(s.LauncherHandheldButton)
            ? HandheldButtonService.Describe(s.LauncherHandheldButton)
            : GamepadService.Describe(s.SummonCombo);

        ApplyStatusPill(DrawerStatusPill, DrawerStatusText, s.DrawerEnabled, s.DrawerEnabled ? "已开启" : "未启用");

        var cardCount = s.GameLibraryCardPack?.Count ?? 5;
        ApplyStatusPill(LibraryStatusPill, LibraryStatusText, s.GameLibraryEnabled,
            s.GameLibraryEnabled ? $"已装 {cardCount} 张" : "未启用");

        var ver = UpdateService.CurrentVersion;
        var verLabel = $"v{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        AboutVersionText.Text = SettingsService.Current.UseBetaUpdates ? $"{verLabel} · 测试版" : verLabel;
        FooterSummaryText.Text = $"Game Locker {verLabel}";
    }

    private static void ApplyStatusPill(Border pill, TextBlock label, bool active, string text)
    {
        label.Text = text;
        pill.Background = active ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
        pill.BorderBrush = active ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
        label.Foreground = active ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
    }

    /// <summary>分类磁贴网格：全部 12 套主题统一 400+ DIP 双列排布与一致卡片高度，极窄窗口回退单列。</summary>
    private void LayoutCategories()
    {
        if (CoreGrid is null || ExtGrid is null || CategoryScroll is null) return;
        var avail = CategoryScroll.ViewportWidth;
        if (avail <= 0) return;
        _twoColumn = avail >= 400;

        LayoutGrid(CoreGrid, [GeneralCard, AppearanceCard, DrawerCard, ControlCard], _twoColumn);
        LayoutGrid(ExtGrid, [SystemCard, GameLibraryCard], _twoColumn);

        if (_ready)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_ready) UpdateCursor();
            });
        }
    }

    private static void LayoutGrid(Grid grid, Button[] items, bool two)
    {
        grid.ColumnDefinitions[1].Width = two
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        grid.ColumnSpacing = two ? 11 : 0;
        grid.RowSpacing = 11;

        for (var i = 0; i < items.Length; i++)
        {
            Grid.SetRow(items[i], two ? i / 2 : i);
            Grid.SetColumn(items[i], two ? i % 2 : 0);
        }
    }

    /// <summary>按当前主题同步顶栏材质、底线、主机徽章与卡片焦点（与全部设置子页 SettingsHeader 保持一致）。</summary>
    internal void ApplyCategoryTheme(TileTheme theme)
    {
        var showRule = theme is TileTheme.MechaWorkshop or TileTheme.BlackGold
            or TileTheme.Cyberpunk or TileTheme.RetroCrt or TileTheme.PopComic
            or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald
            or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch;
        MechaHeaderRule.Visibility = showRule ? Visibility.Visible : Visibility.Collapsed;
        MechaHeaderRule.Opacity = theme is TileTheme.BlackGold or TileTheme.AuroraEmerald
            or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch ? 0.55
            : theme == TileTheme.PopComic ? 0.85 : 0.75;
        HeaderBar.Background = theme is TileTheme.MechaWorkshop or TileTheme.PixelArcade or TileTheme.PopComic or TileTheme.RetroCrt
            or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch
            || LauncherAppearance.UsesSharedPanelMaterial(theme)
            ? LauncherPageTheme.Header
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        var emblem = ConsoleThemeVisuals.CreateHeaderEmblem(theme);
        if (DefaultAccentBar is not null && ConsoleEmblemHost is not null)
        {
            ConsoleEmblemHost.Content = emblem;
            ConsoleEmblemHost.Visibility = emblem is not null ? Visibility.Visible : Visibility.Collapsed;
            DefaultAccentBar.Visibility = emblem is not null ? Visibility.Collapsed : Visibility.Visible;
        }

        RefreshStatusBadges();
        LayoutCategories();
        if (_ready && IsLoaded) UpdateCursor();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = true;
        _openingCategory = false;
        ApplyCategoryTheme(SettingsService.Current.EffectiveTileTheme);
        UpdateCursor();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _ready = false;
    }

    public void HandleGamepad(GamepadButtons buttons)
    {
        if (!_ready || _openingCategory) return;

        var col = _index % 2;
        if (_twoColumn && buttons.HasFlag(GamepadButtons.DPadLeft) && col == 1 && _index < _cards.Length - 1) Move(-1);
        else if (_twoColumn && buttons.HasFlag(GamepadButtons.DPadRight) && col == 0 && _index < _cards.Length - 1) Move(1);
        else if (buttons.HasFlag(GamepadButtons.DPadUp)) Move(_twoColumn ? -2 : -1);
        else if (buttons.HasFlag(GamepadButtons.DPadDown)) Move(_twoColumn ? Math.Min(2, _cards.Length - 1 - _index) : 1);
        else if (buttons.HasFlag(GamepadButtons.A)) OpenCategory(_index);
    }

    private void Move(int delta)
    {
        var next = _index + delta;
        if (next < 0 || next >= _cards.Length || next == _index) return;
        _index = next;
        UpdateCursor();
    }

    private void OnCategoryCardClick(object sender, RoutedEventArgs e)
    {
        var idx = Array.IndexOf(_cards, sender);
        if (idx < 0 || _openingCategory) return;
        _index = idx;
        UpdateCursor();
        OpenCategory(idx);
    }

    private void UpdateCursor()
    {
        if (_cards.Length == 0) return;
        var idle = LauncherPageTheme.Border;
        for (var i = 0; i < _cards.Length; i++)
        {
            var on = i == _index;
            _cards[i].BorderBrush = on ? LauncherPageTheme.Accent : idle;
        }
        _glow?.Show(_cards[_index]);
        FocusRing.HideCurrent(XamlRoot);
        if (_ready) SelectionGlow.ScrollIntoView(CategoryScroll, _cards[_index]);
    }

    private void OpenCategory(int index)
    {
        if (_openingCategory) return;
        _openingCategory = true;
        var page = index switch
        {
            1 => typeof(AppearancePage),
            2 => typeof(DrawerSettingsPage),
            3 => typeof(KeybindPage),
            4 => typeof(StatusBarSettingsPage),
            5 => typeof(GameLibrarySettingsPage),
            6 => typeof(AboutPage),
            _ => typeof(GeneralPage)
        };
        App.Main?.NavigateSettings(page);
    }

    public bool IsCapturing => false;
    public void CaptureButtons(GamepadButtons pressed) { }
    public void NotifyAllReleased() { }
}
