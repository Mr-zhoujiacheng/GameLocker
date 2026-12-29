using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace GameLocker;

public sealed partial class MainPage
{
    private readonly Dictionary<TileStyle.SystemOptimizerTileRefs, LaunchItem> _sysOptRefs = [];

    private bool _sysOptOpen;
    private bool _sysOptBusy;
    private bool _sysOptSuppressToggle;
    private Storyboard? _sysOptIn;
    private SystemOptimizerService.TweakCategory _sysOptCategory = SystemOptimizerService.TweakCategory.Gaming;
    private int _sysOptFocusIndex;
    private int _sysOptColumns = 2;
    private string? _sysOptTransientBadge;
    private long _sysOptTransientUntil;
    private readonly Dictionary<string, bool> _sysOptStates = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<(Border Card, SystemOptimizerService.TweakDef Def, ToggleSwitch Toggle, TextBlock StateText)> _sysOptRows = [];
    private readonly List<(SystemOptimizerService.TweakCategory Category, Border Tab, TextBlock Label, Border Indicator)> _sysOptCategoryTabs = [];

    private static readonly SystemOptimizerService.TweakCategory[] SysOptCategories =
    [
        SystemOptimizerService.TweakCategory.Gaming,
        SystemOptimizerService.TweakCategory.Sleep,
        SystemOptimizerService.TweakCategory.Memory,
        SystemOptimizerService.TweakCategory.Visual,
        SystemOptimizerService.TweakCategory.Privacy
    ];

    private void InitSystemOptimizerUi()
    {
        SystemOptimizerMask.Tapped += (_, _) => CloseSystemOptimizerPanel();
        SystemOptimizerHintBar.HintTapped += key => HandleSystemOptimizer(GamepadHintBar.ToGamepadButtons(key));
        SysOptCleanMemBtn.Tapped += (_, e) => { e.Handled = true; _ = RunSystemOptimizerCleanMemoryInPanelAsync(); };
        SysOptRecommendBtn.Tapped += (_, e) => { e.Handled = true; _ = RunSystemOptimizerRecommendedAsync(); };
        SysOptLtBtn.Tapped += (_, e) => { e.Handled = true; StepSystemOptimizerCategory(-1); };
        SysOptRtBtn.Tapped += (_, e) => { e.Handled = true; StepSystemOptimizerCategory(1); };

        // 顶部图标使用小组件专属护盾闪电矢量图标
        SysOptHeaderIconHost.Child = WidgetIcons.Create(WidgetKind.SystemOptimizer, 21, LauncherPageTheme.Accent);

        // 主机风无框分类标签（底部 2px 强调色细指示条，与小组件画廊一致）
        _sysOptCategoryTabs.Clear();
        SysOptCategoryRail.Children.Clear();
        foreach (var cat in SysOptCategories)
        {
            var label = new TextBlock
            {
                Text = SystemOptimizerService.CategoryLabel(cat),
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var indicator = new Border
            {
                Height = 2.5,
                CornerRadius = new CornerRadius(1.25),
                Margin = new Thickness(4, 3, 4, 0),
                Background = LauncherPageTheme.Accent,
                Opacity = 0
            };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(label);
            stack.Children.Add(indicator);

            var tab = new Border
            {
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = stack
            };
            var captured = cat;
            tab.Tapped += (_, e) =>
            {
                e.Handled = true;
                SwitchSystemOptimizerCategory(captured);
            };
            SysOptCategoryRail.Children.Add(tab);
            _sysOptCategoryTabs.Add((cat, tab, label, indicator));
        }
    }

    /// <summary>刷新主页上所有「系统优化」磁贴的实时内存占比与动作标签</summary>
    private void RefreshSystemOptimizerTiles()
    {
        if (_sysOptRefs.Count == 0) return;
        var badge = Environment.TickCount64 <= _sysOptTransientUntil ? _sysOptTransientBadge : null;
        if (badge is null) _sysOptTransientBadge = null;
        foreach (var (refs, item) in _sysOptRefs)
            TileStyle.FillSystemOptimizerState(refs, item, badge);
    }

    /// <summary>主页按 A / 单击「系统优化」磁贴：执行用户设定的主页触发动作（默认清理内存）</summary>
    private async Task ActivateSystemOptimizerAsync(LaunchItem item)
    {
        if (_sysOptBusy)
        {
            ShowToast("系统优化正在执行中，请稍候…");
            return;
        }
        _sysOptBusy = true;
        try
        {
            var action = item.OptimizerHomeAction == SystemOptimizerAction.OpenPanel
                ? SystemOptimizerAction.CleanMemory : item.OptimizerHomeAction;
            var actionName = SystemOptimizerService.ActionDisplayName(action);
            ShowToast($"正在执行{actionName}…");
            var result = await SystemOptimizerService.ExecuteHomeActionAsync(action);
            if (!string.IsNullOrWhiteSpace(result.TileBadge))
            {
                _sysOptTransientBadge = result.TileBadge;
                _sysOptTransientUntil = Environment.TickCount64 + 6000;
            }
            RefreshSystemOptimizerTiles();
            if (_sysOptOpen) RefreshSystemOptimizerMemoryCard();
            ShowToast(result.Message, result.Ok ? ToastKind.Success : ToastKind.Warning, sound: UiSoundKind.Select);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[系统优化] 主页触发失败：" + ex.Message);
            ShowToast("执行系统优化失败：" + ex.Message, ToastKind.Warning);
        }
        finally
        {
            _sysOptBusy = false;
        }
    }

    /// <summary>打开「系统优化」手柄主机风开关面板（主页按 Y 或长按磁贴呼出）</summary>
    public void OpenSystemOptimizerPanel(LaunchItem? item = null)
        => OpenSystemOptimizerPanel(item, SystemOptimizerService.TweakCategory.Gaming);

    internal void OpenSystemOptimizerPanel(LaunchItem? item, SystemOptimizerService.TweakCategory initialCategory)
    {
        if (_sysOptOpen) return;
        _sysOptOpen = true;
        _sysOptCategory = initialCategory;
        _sysOptFocusIndex = 0;

        SysOptHeaderIconHost.Child = WidgetIcons.Create(WidgetKind.SystemOptimizer, 21, LauncherPageTheme.Accent);

        var availW = Math.Max(340, ActualWidth - 28);
        var availH = Math.Max(440, ActualHeight - 36);
        var contentW = Math.Min(600, availW - 36);
        SystemOptimizerPanelContent.Width = contentW;
        // 直接锁定外层面板高度，让 Grid 的 Row="*" 自动计算 ScrollViewer 精确视口高度，
        // 既保证 LT/RT 切分类不跳动，又确保底行磁贴完整滚动可见、绝不被详情栏遮挡。
        SystemOptimizerPanel.Height = availH;
        SystemOptimizerPanel.MaxHeight = availH;
        _sysOptColumns = contentW >= 420 ? 2 : 1;

        RefreshSystemOptimizerMemoryCard();
        UpdateSystemOptimizerCategoryPills();

        SystemOptimizerOverlay.Visibility = Visibility.Visible;
        PlaySystemOptimizerIn();

        SysOptEnabledCountText.Text = "检测中…";
        SetSystemOptimizerStatus("系统优化", "正在读取 Windows 优化项当前状态…", isWarning: false);
        _ = LoadSystemOptimizerStatesAsync();
    }

    private void CloseSystemOptimizerPanel()
    {
        if (!_sysOptOpen) return;
        _sysOptOpen = false;
        _sysOptIn?.Stop();
        SystemOptimizerOverlay.Visibility = Visibility.Collapsed;
        RefreshSystemOptimizerTiles();
        RefreshHomeHints(force: true);
    }

    private void PlaySystemOptimizerIn()
    {
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(150) };
        Storyboard.SetTarget(fade, SystemOptimizerMask);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var sx = new DoubleAnimation
        {
            From = 0.94, To = 1, Duration = TimeSpan.FromMilliseconds(200),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var sy = new DoubleAnimation
        {
            From = 0.94, To = 1, Duration = TimeSpan.FromMilliseconds(200),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(sx, SystemOptimizerPanelTransform);
        Storyboard.SetTargetProperty(sx, "ScaleX");
        Storyboard.SetTarget(sy, SystemOptimizerPanelTransform);
        Storyboard.SetTargetProperty(sy, "ScaleY");

        var sb = new Storyboard();
        sb.Children.Add(fade);
        sb.Children.Add(sx);
        sb.Children.Add(sy);
        _sysOptIn?.Stop();
        _sysOptIn = sb;
        sb.Begin();
    }

    private async Task LoadSystemOptimizerStatesAsync()
    {
        var states = await Task.Run(SystemOptimizerService.ReadAllStates);
        if (!_sysOptOpen) return;
        _sysOptStates.Clear();
        foreach (var kv in states) _sysOptStates[kv.Key] = kv.Value;
        UpdateSysOptEnabledCounter();
        RebuildSystemOptimizerSwitchGrid();
    }

    private void UpdateSysOptEnabledCounter()
    {
        var enabledCount = _sysOptStates.Values.Count(v => v);
        SysOptEnabledCountText.Text = $"已开 {enabledCount} / {SystemOptimizerService.AllTweaks.Length}";
    }

    private void RefreshSystemOptimizerMemoryCard()
    {
        var mem = SystemOptimizerService.ReadMemory();
        if (mem.TotalBytes == 0)
        {
            SysOptMemPercentText.Text = "内存 --%";
            SysOptMemDetailText.Text = "无法读取内存状态";
            SysOptMemBar.Value = 0;
            return;
        }
        SysOptMemPercentText.Text = $"内存 {mem.LoadPercent}%";
        SysOptMemDetailText.Text = $"可用 {mem.AvailableGb:F1} / {mem.TotalGb:F1} GB";
        SysOptMemBar.Value = Math.Clamp(mem.LoadPercent, 0, 100);
    }

    private void SetSystemOptimizerStatus(string title, string detail, bool isWarning)
    {
        SysOptFocusTitle.Text = title;
        SysOptFocusTitle.Foreground = isWarning ? LauncherPageTheme.Warning : LauncherPageTheme.Ink;
        SysOptStatusText.Text = detail;
    }

    private void StepSystemOptimizerCategory(int delta)
    {
        var idx = Array.IndexOf(SysOptCategories, _sysOptCategory);
        if (idx < 0) idx = 0;
        SwitchSystemOptimizerCategory(SysOptCategories[(idx + delta + SysOptCategories.Length) % SysOptCategories.Length]);
    }

    private void SwitchSystemOptimizerCategory(SystemOptimizerService.TweakCategory category)
    {
        if (_sysOptCategory == category) return;
        _sysOptCategory = category;
        _sysOptFocusIndex = 0;
        UpdateSystemOptimizerCategoryPills();
        RebuildSystemOptimizerSwitchGrid();
        SysOptSwitchScroll.ChangeView(null, 0, null, true);
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
    }

    private void UpdateSystemOptimizerCategoryPills()
    {
        foreach (var (cat, tab, label, indicator) in _sysOptCategoryTabs)
        {
            var selected = cat == _sysOptCategory;
            tab.Background = selected ? LauncherPageTheme.AccentTint : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            label.Foreground = selected ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk;
            label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            indicator.Opacity = selected ? 1.0 : 0.0;
        }
    }

    private static string TweakGlyph(SystemOptimizerService.TweakCategory category) => category switch
    {
        SystemOptimizerService.TweakCategory.Gaming => "\uE7FC",
        SystemOptimizerService.TweakCategory.Sleep => "\uE708",
        SystemOptimizerService.TweakCategory.Memory => "\uE950",
        SystemOptimizerService.TweakCategory.Visual => "\uE7F4",
        SystemOptimizerService.TweakCategory.Privacy => "\uE72E",
        _ => "\uE9D9"
    };

    private void RebuildSystemOptimizerSwitchGrid()
    {
        _sysOptRows.Clear();
        SysOptSwitchGrid.Children.Clear();
        SysOptSwitchGrid.ColumnDefinitions.Clear();
        SysOptSwitchGrid.RowDefinitions.Clear();

        for (var c = 0; c < _sysOptColumns; c++)
            SysOptSwitchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _sysOptSuppressToggle = true;
        try
        {
            var tweaks = _sysOptCategory == SystemOptimizerService.TweakCategory.All
                ? SystemOptimizerService.AllTweaks
                : SystemOptimizerService.AllTweaks.Where(t => t.Category == _sysOptCategory).ToArray();

            var rowCount = (tweaks.Length + _sysOptColumns - 1) / _sysOptColumns;
            for (var r = 0; r < rowCount; r++)
                SysOptSwitchGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var theme = SettingsService.Current.TileTheme;
            var cardRadius = GameThemeVisuals.PanelCornerRadius(theme, 14);
            var badgeRadius = GameThemeVisuals.PanelCornerRadius(theme, 7);
            var tagRadius = GameThemeVisuals.PanelCornerRadius(theme, 5);

            for (var i = 0; i < tweaks.Length; i++)
            {
                var def = tweaks[i];
                var cardIndex = i;
                var isOn = _sysOptStates.TryGetValue(def.Id, out var state) && state;

                // 顶部行：分类小图标徽章 + 右侧胶囊开关
                var iconBadge = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(badgeRadius),
                    Background = LauncherPageTheme.AccentTint,
                    BorderBrush = LauncherPageTheme.AccentBorder,
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new FontIcon
                    {
                        Glyph = TweakGlyph(def.Category),
                        FontSize = 12.5,
                        Foreground = LauncherPageTheme.Accent,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };

                var toggle = new ToggleSwitch
                {
                    Style = (Style)Resources["SysOptToggleStyle"],
                    IsOn = isOn,
                    OnContent = "",
                    OffContent = "",
                    MinWidth = 44,
                    Margin = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    IsTabStop = false
                };

                var stateText = new TextBlock
                {
                    Text = FormatTweakStateLine(def, isOn),
                    FontSize = 11,
                    Foreground = isOn ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };

                toggle.Toggled += (_, _) =>
                {
                    if (_sysOptSuppressToggle) return;
                    _ = ApplySystemOptimizerSwitchAsync(def, toggle, stateText, toggle.IsOn);
                };

                var topBar = new Grid { ColumnSpacing = 8 };
                topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(iconBadge, 0);
                topBar.Children.Add(iconBadge);

                var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                if (def.RecommendedForGaming)
                    tags.Children.Add(CreateSysOptTag("推荐", LauncherPageTheme.AccentTint, LauncherPageTheme.Accent, tagRadius));
                if (def.RequiresAdmin)
                    tags.Children.Add(CreateSysOptTag("管理员", LauncherPageTheme.Surface, LauncherPageTheme.MutedInk, tagRadius));
                if (def.NeedsReboot)
                    tags.Children.Add(CreateSysOptTag("重启", LauncherPageTheme.Surface, LauncherPageTheme.Warning, tagRadius));
                Grid.SetColumn(tags, 1);
                topBar.Children.Add(tags);

                Grid.SetColumn(toggle, 2);
                topBar.Children.Add(toggle);

                var title = new TextBlock
                {
                    Text = def.Title,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                };

                var body = new StackPanel { Spacing = 7 };
                body.Children.Add(topBar);
                body.Children.Add(title);
                body.Children.Add(stateText);

                var card = new Border
                {
                    CornerRadius = new CornerRadius(cardRadius),
                    Padding = new Thickness(12, 11, 12, 11),
                    MinHeight = 92,
                    BorderThickness = new Thickness(1.6),
                    Background = LauncherPageTheme.Surface,
                    BorderBrush = LauncherPageTheme.Border,
                    Child = body
                };
                card.PointerEntered += (_, _) =>
                {
                    _sysOptFocusIndex = cardIndex;
                    UpdateSystemOptimizerFocusVisual(bringIntoView: false);
                };
                card.Tapped += (_, e) =>
                {
                    if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, toggle)) return;
                    e.Handled = true;
                    _sysOptFocusIndex = cardIndex;
                    UpdateSystemOptimizerFocusVisual(bringIntoView: false);
                    toggle.IsOn = !toggle.IsOn;
                };

                Grid.SetRow(card, i / _sysOptColumns);
                Grid.SetColumn(card, i % _sysOptColumns);
                SysOptSwitchGrid.Children.Add(card);
                _sysOptRows.Add((card, def, toggle, stateText));
            }
        }
        finally
        {
            _sysOptSuppressToggle = false;
        }

        _sysOptFocusIndex = Math.Clamp(_sysOptFocusIndex, 0, Math.Max(0, _sysOptRows.Count - 1));
        UpdateSystemOptimizerFocusVisual(bringIntoView: false);
    }

    private static string FormatTweakStateLine(SystemOptimizerService.TweakDef def, bool isOn)
    {
        if (isOn) return def.NeedsReboot ? "已开启 · 重启后完全生效" : "已开启 · 当前生效";
        return def.RequiresAdmin ? "未开启 · 需管理员授权" : "未开启 · 按 A 即时启用";
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        for (var cur = node; cur is not null; cur = VisualTreeHelper.GetParent(cur))
            if (ReferenceEquals(cur, ancestor)) return true;
        return false;
    }

    private static Border CreateSysOptTag(string text, Brush background, Brush foreground, double radius = 5) => new()
    {
        CornerRadius = new CornerRadius(radius),
        Padding = new Thickness(5, 1, 5, 1),
        Background = background,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground
        }
    };

    private void UpdateSystemOptimizerFocusVisual(bool bringIntoView)
    {
        for (var i = 0; i < _sysOptRows.Count; i++)
        {
            var focused = i == _sysOptFocusIndex;
            var (card, _, _, _) = _sysOptRows[i];
            card.BorderBrush = focused ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            card.BorderThickness = new Thickness(focused ? 2.0 : 1.2);
            card.Background = focused ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            if (focused && bringIntoView)
                card.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
        }
        if (_sysOptRows.Count > 0 && _sysOptFocusIndex >= 0 && _sysOptFocusIndex < _sysOptRows.Count)
        {
            var def = _sysOptRows[_sysOptFocusIndex].Def;
            SetSystemOptimizerStatus(def.Title, def.Description, isWarning: false);
        }
    }

    private async Task ApplySystemOptimizerSwitchAsync(
        SystemOptimizerService.TweakDef def, ToggleSwitch toggle, TextBlock stateText, bool targetOn)
    {
        if (_sysOptBusy)
        {
            SetToggleQuiet(toggle, _sysOptStates.TryGetValue(def.Id, out var prev) && prev);
            return;
        }
        _sysOptBusy = true;
        toggle.IsEnabled = false;
        SetSystemOptimizerStatus(def.Title, $"正在{(targetOn ? "开启" : "关闭")}…", isWarning: false);
        try
        {
            var res = await SystemOptimizerService.SetTweakAsync(def.Id, targetOn);
            _sysOptStates[def.Id] = res.ActualState;
            SetToggleQuiet(toggle, res.ActualState);
            stateText.Text = FormatTweakStateLine(def, res.ActualState);
            stateText.Foreground = res.ActualState ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
            UpdateSysOptEnabledCounter();
            SetSystemOptimizerStatus(def.Title, res.Message, isWarning: !res.Ok);
            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(res.Ok ? UiSoundKind.Select : UiSoundKind.Back);
        }
        catch (Exception ex)
        {
            var actual = SystemOptimizerService.ReadState(def.Id);
            _sysOptStates[def.Id] = actual;
            SetToggleQuiet(toggle, actual);
            stateText.Text = FormatTweakStateLine(def, actual);
            stateText.Foreground = actual ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
            SetSystemOptimizerStatus(def.Title, $"设置失败：{ex.Message}", isWarning: true);
        }
        finally
        {
            toggle.IsEnabled = true;
            _sysOptBusy = false;
        }
    }

    private void SetToggleQuiet(ToggleSwitch toggle, bool value)
    {
        _sysOptSuppressToggle = true;
        try { toggle.IsOn = value; }
        finally { _sysOptSuppressToggle = false; }
    }

    private async Task RunSystemOptimizerCleanMemoryInPanelAsync()
    {
        if (_sysOptBusy) return;
        _sysOptBusy = true;
        SetSystemOptimizerStatus("清理内存", "正在整理后台进程工作集并释放备用内存…", isWarning: false);
        try
        {
            var res = await SystemOptimizerService.CleanMemoryAsync();
            if (!string.IsNullOrWhiteSpace(res.TileBadge))
            {
                _sysOptTransientBadge = res.TileBadge;
                _sysOptTransientUntil = Environment.TickCount64 + 6000;
            }
            RefreshSystemOptimizerMemoryCard();
            RefreshSystemOptimizerTiles();
            SetSystemOptimizerStatus("清理内存完成", res.Message, isWarning: !res.Ok);
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        }
        finally
        {
            _sysOptBusy = false;
        }
    }

    private async Task RunSystemOptimizerRecommendedAsync()
    {
        if (_sysOptBusy) return;
        _sysOptBusy = true;
        SetSystemOptimizerStatus("一键游戏优化", "正在批量应用推荐 Windows 游戏优化项…", isWarning: false);
        try
        {
            var res = await SystemOptimizerService.ApplyRecommendedAsync();
            var states = await Task.Run(SystemOptimizerService.ReadAllStates);
            _sysOptStates.Clear();
            foreach (var kv in states) _sysOptStates[kv.Key] = kv.Value;
            UpdateSysOptEnabledCounter();
            if (_sysOptOpen) RebuildSystemOptimizerSwitchGrid();
            SetSystemOptimizerStatus("一键游戏优化", res.Message, isWarning: !res.Ok);
            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(res.Ok ? UiSoundKind.Select : UiSoundKind.Back);
        }
        finally
        {
            _sysOptBusy = false;
        }
    }

    private bool HandleSystemOptimizer(GamepadButtons b)
    {
        if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View))
        {
            CloseSystemOptimizerPanel();
            return true;
        }
        if (b.HasFlag(GamepadButtons.LeftTrigger))
        {
            StepSystemOptimizerCategory(-1);
            return true;
        }
        if (b.HasFlag(GamepadButtons.RightTrigger))
        {
            StepSystemOptimizerCategory(1);
            return true;
        }
        if (_sysOptRows.Count > 0)
        {
            var cols = Math.Max(1, _sysOptColumns);
            var count = _sysOptRows.Count;
            if (b.HasFlag(GamepadButtons.DPadLeft))
            {
                _sysOptFocusIndex = (_sysOptFocusIndex - 1 + count) % count;
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadRight))
            {
                _sysOptFocusIndex = (_sysOptFocusIndex + 1) % count;
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadUp))
            {
                var next = _sysOptFocusIndex - cols;
                if (next < 0)
                {
                    var col = _sysOptFocusIndex % cols;
                    var lastRow = (count - 1) / cols;
                    next = Math.Min(count - 1, lastRow * cols + col);
                }
                _sysOptFocusIndex = next;
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadDown))
            {
                var next = _sysOptFocusIndex + cols;
                if (next >= count)
                    next = _sysOptFocusIndex % cols;
                _sysOptFocusIndex = Math.Clamp(next, 0, count - 1);
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.A) && _sysOptFocusIndex < count)
            {
                var (_, _, toggle, _) = _sysOptRows[_sysOptFocusIndex];
                toggle.IsOn = !toggle.IsOn;
                return true;
            }
        }
        if (b.HasFlag(GamepadButtons.X))
        {
            _ = RunSystemOptimizerCleanMemoryInPanelAsync();
            return true;
        }
        if (b.HasFlag(GamepadButtons.Y))
        {
            _ = RunSystemOptimizerRecommendedAsync();
            return true;
        }
        return true;
    }
}
