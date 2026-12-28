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
    private bool _mechaLayout;
    private SelectionGlow? _glow;

    public SettingsPage()
    {
        InitializeComponent();
        FocusRing.Attach(this);
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, themeBrush: LauncherPageTheme.Accent);
        _cards = [GeneralCard, AppearanceCard, DrawerCard, ControlCard, SystemCard, GameLibraryCard, AboutCard];
        foreach (var card in _cards) card.UseSystemFocusVisuals = false;
        foreach (var c in _cards) c.RenderTransform = new CompositeTransform();

        RefreshStatusBadges();

        CategoryScroll.SizeChanged += (_, _) => LayoutCategories();
        Loaded += (_, _) =>
        {
            RefreshStatusBadges();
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

        AppearanceStatusText.Text = s.TileTheme switch
        {
            TileTheme.NeonCyber => "液态玻璃",
            TileTheme.MechaWorkshop => "机甲装备",
            TileTheme.WarmPaper => "暖白纸面",
            TileTheme.NightVoyage => "深黑夜航",
            TileTheme.SilverMist => "雾银柔光",
            TileTheme.BlackGold => "黑金臻选",
            TileTheme.PixelArcade => "像素街机",
            TileTheme.Cyberpunk => "赛博朋克",
            TileTheme.PopComic => "漫绘波普",
            TileTheme.RetroCrt => "荧光终端",
            TileTheme.CrimsonObsidian => "绯红暗刃",
            TileTheme.AuroraEmerald => "极光秘境",
            _ => "默认主题"
        };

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

    /// <summary>分类磁贴网格：400+ DIP（含侧边栏与居中/全屏）统一双列排布，极窄窗口回退单列。</summary>
    private void LayoutCategories()
    {
        if (CoreGrid is null || ExtGrid is null || CategoryScroll is null) return;
        var avail = CategoryScroll.ViewportWidth;
        if (avail <= 0) return;
        _twoColumn = avail >= 400 && (!_mechaLayout || avail >= 460);
        var compact = _mechaLayout || SettingsService.Current.TileTheme == TileTheme.BlackGold;

        LayoutGrid(CoreGrid, [GeneralCard, AppearanceCard, DrawerCard, ControlCard], _twoColumn, compact);
        LayoutGrid(ExtGrid, [SystemCard, GameLibraryCard], _twoColumn, compact);

        if (compact) AboutCard.MinHeight = 64;
        else AboutCard.ClearValue(MinHeightProperty);

        if (_ready)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_ready) UpdateCursor();
            });
        }
    }

    private static void LayoutGrid(Grid grid, Button[] items, bool two, bool compact)
    {
        grid.ColumnDefinitions[1].Width = two
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        grid.ColumnSpacing = two ? 11 : 0;
        grid.RowSpacing = compact ? 9 : 11;

        for (var i = 0; i < items.Length; i++)
        {
            if (compact) items[i].MinHeight = 106;
            else items[i].ClearValue(MinHeightProperty);
            Grid.SetRow(items[i], two ? i / 2 : i);
            Grid.SetColumn(items[i], two ? i % 2 : 0);
        }
    }

    internal void ApplyCategoryTheme(TileTheme theme)
    {
        var mecha = theme == TileTheme.MechaWorkshop;
        if (_mechaLayout == mecha) return;
        _mechaLayout = mecha;
        MechaHeaderRule.Visibility = mecha ? Visibility.Visible : Visibility.Collapsed;
        var template = (ControlTemplate)Resources["MechaCategoryTemplate"];
        foreach (var card in _cards)
        {
            if (mecha) card.Template = template;
            else card.ClearValue(TemplateProperty);
        }
        LayoutCategories();
        if (_ready && IsLoaded) UpdateCursor();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = true;
        _openingCategory = false;
        RefreshStatusBadges();
        LayoutCategories();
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
        var cyber = SettingsService.Current.TileTheme == TileTheme.Cyberpunk;
        var idle = _mechaLayout ? new SolidColorBrush(Microsoft.UI.Colors.Transparent) : LauncherPageTheme.Border;
        for (var i = 0; i < _cards.Length; i++)
        {
            var on = i == _index;
            GameThemeVisuals.ApplyCyberCategoryFrame(_cards[i], cyber, on);
            _cards[i].BorderBrush = on ? LauncherPageTheme.Accent : idle;
            AnimateLift(_cards[i], on && SettingsService.Current.TileTheme is not
                (TileTheme.MechaWorkshop or TileTheme.BlackGold or TileTheme.Cyberpunk
                    or TileTheme.PixelArcade or TileTheme.RetroCrt or TileTheme.CrimsonObsidian) ? -3 : 0);
        }
        _glow?.Show(_cards[_index]);
        FocusRing.HideCurrent(XamlRoot);
        if (_ready) SelectionGlow.ScrollIntoView(CategoryScroll, _cards[_index]);
    }

    private static void AnimateLift(Control c, double to)
    {
        if (c.RenderTransform is not CompositeTransform t) return;
        var anim = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(anim, t);
        Storyboard.SetTargetProperty(anim, "TranslateY");
        var sb = new Storyboard();
        sb.Children.Add(anim);
        sb.Begin();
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
