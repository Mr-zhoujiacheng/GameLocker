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
    private enum SysOptFocusZone
    {
        ModeBar,
        IdleSlider,
        DelaySlider,
        SwitchGrid
    }

    private sealed record SysOptRowEntry(
        Border Card,
        SystemOptimizerService.TweakDef Def,
        ToggleSwitch Toggle,
        TextBlock StateText,
        int VisualRow,
        int VisualCol);

    private readonly Dictionary<TileStyle.SystemOptimizerTileRefs, LaunchItem> _sysOptRefs = [];

    private bool _sysOptOpen;
    private bool _sysOptBusy;
    private bool _sysOptSuppressToggle;
    private bool _sysOptSuppressSlider;
    private Storyboard? _sysOptIn;
    private SystemOptimizerService.TweakCategory _sysOptCategory = SystemOptimizerService.TweakCategory.Gaming;
    private SysOptFocusZone _sysOptFocusZone = SysOptFocusZone.SwitchGrid;
    private int _sysOptModeFocusIndex;
    private int _sysOptFocusIndex;
    private int _sysOptColumns = 2;
    private string? _sysOptTransientBadge;
    private long _sysOptTransientUntil;
    private CancellationTokenSource? _sysOptDelayDebounceCts;
    private readonly Dictionary<string, bool> _sysOptStates = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<SysOptRowEntry> _sysOptRows = [];
    private readonly List<(SystemOptimizerService.TweakCategory Category, Border Tab, TextBlock Label, Border Indicator)> _sysOptCategoryTabs = [];
    private readonly List<(HandheldSleepMode Mode, Border Pill, TextBlock Label)> _sysOptModePills = [];

    private Border? _sysOptIdleCard;
    private Slider? _sysOptIdleSlider;
    private TextBlock? _sysOptIdleValueText;
    private Border? _sysOptDelayCard;
    private Slider? _sysOptDelaySlider;
    private TextBlock? _sysOptDelayValueText;
    private TextBlock? _sysOptSleepSummaryText;

    private static readonly SystemOptimizerService.TweakCategory[] SysOptCategories =
    [
        SystemOptimizerService.TweakCategory.Gaming,
        SystemOptimizerService.TweakCategory.Sleep,
        SystemOptimizerService.TweakCategory.Memory,
        SystemOptimizerService.TweakCategory.Visual,
        SystemOptimizerService.TweakCategory.Privacy
    ];

    private static readonly HandheldSleepMode[] SysOptSleepModes =
    [
        HandheldSleepMode.Off,
        HandheldSleepMode.Sleep,
        HandheldSleepMode.Hibernate,
        HandheldSleepMode.SleepThenHibernate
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
                Padding = new Thickness(11, 0, 11, 0),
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
        ResetCategoryFocus();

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

    private void ResetCategoryFocus()
    {
        if (_sysOptCategory == SystemOptimizerService.TweakCategory.Sleep)
        {
            _sysOptFocusZone = SysOptFocusZone.ModeBar;
            _sysOptModeFocusIndex = Math.Max(0, Array.IndexOf(SysOptSleepModes, SettingsService.Current.HandheldSleepMode));
            _sysOptFocusIndex = 0;
        }
        else
        {
            _sysOptFocusZone = SysOptFocusZone.SwitchGrid;
            _sysOptFocusIndex = 0;
        }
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
        ResetCategoryFocus();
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

    private static string TweakGlyph(SystemOptimizerService.TweakDef def)
    {
        if (def.Category == SystemOptimizerService.TweakCategory.Sleep)
            return def.Scope == SystemOptimizerService.SleepScope.Hibernate ? "\uE769" : "\uE708";
        return def.Category switch
        {
            SystemOptimizerService.TweakCategory.Gaming => "\uE7FC",
            SystemOptimizerService.TweakCategory.Memory => "\uE950",
            SystemOptimizerService.TweakCategory.Visual => "\uE7F4",
            SystemOptimizerService.TweakCategory.Privacy => "\uE72E",
            _ => "\uE9D9"
        };
    }

    private bool HasIdleSlider =>
        _sysOptCategory == SystemOptimizerService.TweakCategory.Sleep
        && SettingsService.Current.HandheldSleepMode != HandheldSleepMode.Off
        && _sysOptIdleCard is not null;

    private bool HasDelaySlider =>
        _sysOptCategory == SystemOptimizerService.TweakCategory.Sleep
        && SettingsService.Current.HandheldSleepMode == HandheldSleepMode.SleepThenHibernate
        && _sysOptDelayCard is not null;

    private void RebuildSystemOptimizerSwitchGrid(bool preserveStatus = false)
    {
        _sysOptRows.Clear();
        _sysOptModePills.Clear();
        _sysOptIdleCard = null;
        _sysOptIdleSlider = null;
        _sysOptIdleValueText = null;
        _sysOptDelayCard = null;
        _sysOptDelaySlider = null;
        _sysOptDelayValueText = null;
        _sysOptSleepSummaryText = null;
        SysOptSwitchSections.Children.Clear();

        var theme = SettingsService.Current.EffectiveTileTheme;
        var cardRadius = GameThemeVisuals.PanelCornerRadius(theme, 14);
        var badgeRadius = GameThemeVisuals.PanelCornerRadius(theme, 7);
        var tagRadius = GameThemeVisuals.PanelCornerRadius(theme, 5);

        _sysOptSuppressToggle = true;
        _sysOptSuppressSlider = true;
        try
        {
            if (_sysOptCategory == SystemOptimizerService.TweakCategory.Sleep)
            {
                BuildSleepPolicyCard(cardRadius, badgeRadius, tagRadius);
                SysOptSleepPolicyHost.Visibility = Visibility.Visible;

                var activeMode = SettingsService.Current.HandheldSleepMode;
                var allSleepTweaks = SystemOptimizerService.AllTweaks
                    .Where(t => t.Category == SystemOptimizerService.TweakCategory.Sleep)
                    .ToArray();

                var visualRowOffset = 0;
                switch (activeMode)
                {
                    case HandheldSleepMode.Off:
                        SysOptSwitchSections.Children.Add(BuildSleepOffPlaceholder(cardRadius));
                        break;

                    case HandheldSleepMode.Sleep:
                    {
                        var sleepItems = allSleepTweaks
                            .Where(t => t.Scope.HasFlag(SystemOptimizerService.SleepScope.Sleep))
                            .ToArray();
                        AddSwitchSection("睡眠优化", "\uE708", sleepItems, ref visualRowOffset, cardRadius, badgeRadius, tagRadius);
                        break;
                    }

                    case HandheldSleepMode.Hibernate:
                    {
                        var hiberItems = allSleepTweaks
                            .Where(t => t.Scope.HasFlag(SystemOptimizerService.SleepScope.Hibernate))
                            .ToArray();
                        AddSwitchSection("休眠优化", "\uE769", hiberItems, ref visualRowOffset, cardRadius, badgeRadius, tagRadius);
                        break;
                    }

                    case HandheldSleepMode.SleepThenHibernate:
                    {
                        var sleepItems = allSleepTweaks
                            .Where(t => t.Scope.HasFlag(SystemOptimizerService.SleepScope.Sleep))
                            .ToArray();
                        // 唤醒免密码已在睡眠优化中展示，休眠优化区仅展示休眠专属项避免重复
                        var hiberItems = allSleepTweaks
                            .Where(t => t.Scope == SystemOptimizerService.SleepScope.Hibernate)
                            .ToArray();
                        AddSwitchSection("睡眠优化", "\uE708", sleepItems, ref visualRowOffset, cardRadius, badgeRadius, tagRadius);
                        AddSwitchSection("休眠优化", "\uE769", hiberItems, ref visualRowOffset, cardRadius, badgeRadius, tagRadius);
                        break;
                    }
                }
            }
            else
            {
                SysOptSleepPolicyHost.Visibility = Visibility.Collapsed;
                SysOptSleepPolicyHost.Child = null;

                var tweaks = _sysOptCategory == SystemOptimizerService.TweakCategory.All
                    ? SystemOptimizerService.AllTweaks
                    : SystemOptimizerService.AllTweaks.Where(t => t.Category == _sysOptCategory).ToArray();
                var visualRowOffset = 0;
                AddSwitchSection(null, null, tweaks, ref visualRowOffset, cardRadius, badgeRadius, tagRadius);
            }
        }
        finally
        {
            _sysOptSuppressToggle = false;
            _sysOptSuppressSlider = false;
        }

        if (_sysOptCategory != SystemOptimizerService.TweakCategory.Sleep)
            _sysOptFocusZone = SysOptFocusZone.SwitchGrid;
        else if (_sysOptFocusZone == SysOptFocusZone.IdleSlider && !HasIdleSlider)
            _sysOptFocusZone = SysOptFocusZone.ModeBar;
        else if (_sysOptFocusZone == SysOptFocusZone.DelaySlider && !HasDelaySlider)
            _sysOptFocusZone = HasIdleSlider ? SysOptFocusZone.IdleSlider : SysOptFocusZone.ModeBar;
        else if (_sysOptFocusZone == SysOptFocusZone.SwitchGrid && _sysOptRows.Count == 0)
            _sysOptFocusZone = SysOptFocusZone.ModeBar;

        _sysOptModeFocusIndex = Math.Clamp(_sysOptModeFocusIndex, 0, SysOptSleepModes.Length - 1);
        _sysOptFocusIndex = Math.Clamp(_sysOptFocusIndex, 0, Math.Max(0, _sysOptRows.Count - 1));
        UpdateSystemOptimizerFocusVisual(bringIntoView: false, updateStatus: !preserveStatus);
    }

    private void BuildSleepPolicyCard(double cardRadius, double badgeRadius, double tagRadius)
    {
        var activeMode = SettingsService.Current.HandheldSleepMode;
        var idleMinutes = SystemOptimizerService.ClampIdleSleepMinutes(SettingsService.Current.IdleSleepMinutes);
        var delayMinutes = SystemOptimizerService.ClampHibernateDelay(SettingsService.Current.SleepToHibernateMinutes);
        var isActive = activeMode != HandheldSleepMode.Off;

        SysOptSleepPolicyHost.CornerRadius = new CornerRadius(cardRadius);
        SysOptSleepPolicyHost.Padding = new Thickness(13, 11, 13, 11);
        SysOptSleepPolicyHost.Background = LauncherPageTheme.Surface;
        SysOptSleepPolicyHost.BorderBrush = isActive ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
        SysOptSleepPolicyHost.BorderThickness = new Thickness(1.2);

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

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
                Glyph = activeMode == HandheldSleepMode.Hibernate ? "\uE769" : "\uE708",
                FontSize = 12.5,
                Foreground = LauncherPageTheme.Accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(iconBadge, 0);
        header.Children.Add(iconBadge);

        var titleText = new TextBlock
        {
            Text = "掌机睡眠 / 休眠策略",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(titleText, 1);
        header.Children.Add(titleText);

        var statusBadge = CreateSysOptTag(
            isActive ? "强制覆盖系统设置" : "未接管",
            isActive ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            isActive ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk,
            tagRadius);
        statusBadge.BorderBrush = isActive ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
        statusBadge.BorderThickness = new Thickness(1);
        statusBadge.Padding = new Thickness(7, 2, 7, 2);
        Grid.SetColumn(statusBadge, 2);
        header.Children.Add(statusBadge);

        // 四档模式选择条：关闭 | 睡眠 | 休眠 | 睡眠后休眠
        var modeGrid = new Grid { ColumnSpacing = 6 };
        for (var i = 0; i < SysOptSleepModes.Length; i++)
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < SysOptSleepModes.Length; i++)
        {
            var mode = SysOptSleepModes[i];
            var modeIdx = i;
            var label = new TextBlock
            {
                Text = SystemOptimizerService.SleepModeLabel(mode),
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var pill = new Border
            {
                Height = 32,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(Math.Max(6, badgeRadius + 1)),
                BorderThickness = new Thickness(1.4),
                Child = label
            };
            pill.PointerEntered += (_, _) =>
            {
                _sysOptFocusZone = SysOptFocusZone.ModeBar;
                _sysOptModeFocusIndex = modeIdx;
                UpdateSystemOptimizerFocusVisual(bringIntoView: false);
            };
            pill.Tapped += (_, e) =>
            {
                e.Handled = true;
                _sysOptFocusZone = SysOptFocusZone.ModeBar;
                _sysOptModeFocusIndex = modeIdx;
                UpdateSystemOptimizerFocusVisual(bringIntoView: false);
                _ = ApplySleepModeAsync(mode);
            };

            Grid.SetColumn(pill, i);
            modeGrid.Children.Add(pill);
            _sysOptModePills.Add((mode, pill, label));
        }

        _sysOptSleepSummaryText = new TextBlock
        {
            Text = SystemOptimizerService.SleepModeSummary(activeMode, idleMinutes, delayMinutes),
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2
        };

        var root = new StackPanel { Spacing = 9 };
        root.Children.Add(header);
        root.Children.Add(modeGrid);
        root.Children.Add(_sysOptSleepSummaryText);

        // 开启接管（睡眠 / 休眠 / 睡眠后休眠）时显示「无操作自动熄屏进入睡眠/休眠」滑块
        if (activeMode != HandheldSleepMode.Off)
        {
            var idleTitle = activeMode switch
            {
                HandheldSleepMode.Hibernate => "无操作多久后熄屏并休眠",
                HandheldSleepMode.SleepThenHibernate => "无操作多久后熄屏睡眠",
                _ => "无操作多久后熄屏并睡眠"
            };
            var idleHeader = new Grid { ColumnSpacing = 8 };
            idleHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            idleHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var idleLabel = new TextBlock
            {
                Text = idleTitle,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.Ink,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(idleLabel, 0);
            idleHeader.Children.Add(idleLabel);

            _sysOptIdleValueText = new TextBlock
            {
                Text = SystemOptimizerService.FormatIdleSleep(idleMinutes),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.Accent,
                VerticalAlignment = VerticalAlignment.Center
            };
            var idleBadge = new Border
            {
                CornerRadius = new CornerRadius(tagRadius),
                Padding = new Thickness(7, 2, 7, 2),
                Background = LauncherPageTheme.AccentTint,
                BorderBrush = LauncherPageTheme.AccentBorder,
                BorderThickness = new Thickness(1),
                Child = _sysOptIdleValueText
            };
            Grid.SetColumn(idleBadge, 1);
            idleHeader.Children.Add(idleBadge);

            _sysOptIdleSlider = new Slider
            {
                Minimum = 0,
                Maximum = 60,
                StepFrequency = 5,
                SmallChange = 5,
                LargeChange = 15,
                Value = idleMinutes,
                IsThumbToolTipEnabled = false,
                IsTabStop = false,
                Margin = new Thickness(0, -2, 0, -4)
            };
            _sysOptIdleSlider.ValueChanged += (_, e) =>
            {
                if (_sysOptSuppressSlider) return;
                var minutes = SystemOptimizerService.ClampIdleSleepMinutes((int)Math.Round(e.NewValue));
                OnSleepTimeoutChanged(minutes, SystemOptimizerService.ClampHibernateDelay(SettingsService.Current.SleepToHibernateMinutes),
                    isIdleSlider: true, applyImmediately: false);
            };

            var idleScaleRow = new Grid();
            idleScaleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            idleScaleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var idleMinText = new TextBlock { Text = "从不（仅按键/合盖）", FontSize = 10.5, Foreground = LauncherPageTheme.MutedInk };
            var idleMaxText = new TextBlock { Text = "1 小时", FontSize = 10.5, Foreground = LauncherPageTheme.MutedInk };
            Grid.SetColumn(idleMinText, 0);
            Grid.SetColumn(idleMaxText, 1);
            idleScaleRow.Children.Add(idleMinText);
            idleScaleRow.Children.Add(idleMaxText);

            var idleStack = new StackPanel { Spacing = 4 };
            idleStack.Children.Add(idleHeader);
            idleStack.Children.Add(_sysOptIdleSlider);
            idleStack.Children.Add(idleScaleRow);

            _sysOptIdleCard = new Border
            {
                CornerRadius = new CornerRadius(Math.Max(8, cardRadius - 4)),
                Padding = new Thickness(10, 8, 10, 8),
                BorderThickness = new Thickness(1.2),
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                Child = idleStack
            };
            _sysOptIdleCard.PointerEntered += (_, _) =>
            {
                _sysOptFocusZone = SysOptFocusZone.IdleSlider;
                UpdateSystemOptimizerFocusVisual(bringIntoView: false);
            };
            root.Children.Add(_sysOptIdleCard);
        }

        // 仅选择「睡眠后休眠」时显示多久后休眠滑块
        if (activeMode == HandheldSleepMode.SleepThenHibernate)
        {
            var delayHeader = new Grid { ColumnSpacing = 8 };
            delayHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            delayHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var delayLabel = new TextBlock
            {
                Text = "睡眠多久后自动休眠",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.Ink,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(delayLabel, 0);
            delayHeader.Children.Add(delayLabel);

            _sysOptDelayValueText = new TextBlock
            {
                Text = SystemOptimizerService.FormatHibernateDelay(delayMinutes),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.Accent,
                VerticalAlignment = VerticalAlignment.Center
            };
            var delayBadge = new Border
            {
                CornerRadius = new CornerRadius(tagRadius),
                Padding = new Thickness(7, 2, 7, 2),
                Background = LauncherPageTheme.AccentTint,
                BorderBrush = LauncherPageTheme.AccentBorder,
                BorderThickness = new Thickness(1),
                Child = _sysOptDelayValueText
            };
            Grid.SetColumn(delayBadge, 1);
            delayHeader.Children.Add(delayBadge);

            _sysOptDelaySlider = new Slider
            {
                Minimum = 5,
                Maximum = 180,
                StepFrequency = 5,
                SmallChange = 5,
                LargeChange = 15,
                Value = delayMinutes,
                IsThumbToolTipEnabled = false,
                IsTabStop = false,
                Margin = new Thickness(0, -2, 0, -4)
            };
            _sysOptDelaySlider.ValueChanged += (_, e) =>
            {
                if (_sysOptSuppressSlider) return;
                var minutes = SystemOptimizerService.ClampHibernateDelay((int)Math.Round(e.NewValue));
                OnSleepTimeoutChanged(SystemOptimizerService.ClampIdleSleepMinutes(SettingsService.Current.IdleSleepMinutes), minutes,
                    isIdleSlider: false, applyImmediately: false);
            };

            var scaleRow = new Grid();
            scaleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            scaleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var minText = new TextBlock { Text = "5 分钟", FontSize = 10.5, Foreground = LauncherPageTheme.MutedInk };
            var maxText = new TextBlock { Text = "3 小时", FontSize = 10.5, Foreground = LauncherPageTheme.MutedInk };
            Grid.SetColumn(minText, 0);
            Grid.SetColumn(maxText, 1);
            scaleRow.Children.Add(minText);
            scaleRow.Children.Add(maxText);

            var delayStack = new StackPanel { Spacing = 4 };
            delayStack.Children.Add(delayHeader);
            delayStack.Children.Add(_sysOptDelaySlider);
            delayStack.Children.Add(scaleRow);

            _sysOptDelayCard = new Border
            {
                CornerRadius = new CornerRadius(Math.Max(8, cardRadius - 4)),
                Padding = new Thickness(10, 8, 10, 8),
                BorderThickness = new Thickness(1.2),
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                Child = delayStack
            };
            _sysOptDelayCard.PointerEntered += (_, _) =>
            {
                _sysOptFocusZone = SysOptFocusZone.DelaySlider;
                UpdateSystemOptimizerFocusVisual(bringIntoView: false);
            };
            root.Children.Add(_sysOptDelayCard);
        }

        SysOptSleepPolicyHost.Child = root;
    }

    private Border BuildSleepOffPlaceholder(double cardRadius)
    {
        var stack = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(new FontIcon
        {
            Glyph = "\uE708",
            FontSize = 22,
            Foreground = LauncherPageTheme.MutedInk,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        stack.Children.Add(new TextBlock
        {
            Text = "未启用掌机睡眠/休眠强接管",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        stack.Children.Add(new TextBlock
        {
            Text = "在上方选择「睡眠」「休眠」或「睡眠后休眠」后，将强制覆盖系统电源设置，并在下方展开对应的优化开关。",
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420
        });
        return new Border
        {
            CornerRadius = new CornerRadius(cardRadius),
            Padding = new Thickness(18, 22, 18, 22),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = stack
        };
    }

    private void AddSwitchSection(
        string? sectionTitle,
        string? sectionGlyph,
        SystemOptimizerService.TweakDef[] tweaks,
        ref int visualRowOffset,
        double cardRadius,
        double badgeRadius,
        double tagRadius)
    {
        if (tweaks.Length == 0) return;

        var sectionStack = new StackPanel { Spacing = 7 };
        if (!string.IsNullOrWhiteSpace(sectionTitle))
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(2, 2, 0, 0) };
            if (!string.IsNullOrEmpty(sectionGlyph))
            {
                header.Children.Add(new FontIcon
                {
                    Glyph = sectionGlyph,
                    FontSize = 12,
                    Foreground = LauncherPageTheme.Accent,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            header.Children.Add(new TextBlock
            {
                Text = sectionTitle,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.MutedInk,
                VerticalAlignment = VerticalAlignment.Center
            });
            sectionStack.Children.Add(header);
        }

        var grid = new Grid { ColumnSpacing = 9, RowSpacing = 9 };
        for (var c = 0; c < _sysOptColumns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rowCount = (tweaks.Length + _sysOptColumns - 1) / _sysOptColumns;
        for (var r = 0; r < rowCount; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < tweaks.Length; i++)
        {
            var def = tweaks[i];
            var cardIndex = _sysOptRows.Count;
            var localRow = i / _sysOptColumns;
            var localCol = i % _sysOptColumns;
            var visualRow = visualRowOffset + localRow;
            var isOn = _sysOptStates.TryGetValue(def.Id, out var state) && state;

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
                    Glyph = TweakGlyph(def),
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
                _sysOptFocusZone = SysOptFocusZone.SwitchGrid;
                _sysOptFocusIndex = cardIndex;
                UpdateSystemOptimizerFocusVisual(bringIntoView: false);
            };
            card.Tapped += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, toggle)) return;
                e.Handled = true;
                _sysOptFocusZone = SysOptFocusZone.SwitchGrid;
                _sysOptFocusIndex = cardIndex;
                UpdateSystemOptimizerFocusVisual(bringIntoView: false);
                toggle.IsOn = !toggle.IsOn;
            };

            Grid.SetRow(card, localRow);
            Grid.SetColumn(card, localCol);
            grid.Children.Add(card);
            _sysOptRows.Add(new SysOptRowEntry(card, def, toggle, stateText, visualRow, localCol));
        }

        visualRowOffset += rowCount;
        sectionStack.Children.Add(grid);
        SysOptSwitchSections.Children.Add(sectionStack);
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

    private void UpdateSystemOptimizerFocusVisual(bool bringIntoView, bool updateStatus = true)
    {
        var activeMode = SettingsService.Current.HandheldSleepMode;
        var idleMinutes = SystemOptimizerService.ClampIdleSleepMinutes(SettingsService.Current.IdleSleepMinutes);
        var delayMinutes = SystemOptimizerService.ClampHibernateDelay(SettingsService.Current.SleepToHibernateMinutes);

        // 1. 睡眠/休眠四档策略按钮视觉
        for (var i = 0; i < _sysOptModePills.Count; i++)
        {
            var (mode, pill, label) = _sysOptModePills[i];
            var selected = mode == activeMode;
            var focused = _sysOptCategory == SystemOptimizerService.TweakCategory.Sleep
                && _sysOptFocusZone == SysOptFocusZone.ModeBar
                && i == _sysOptModeFocusIndex;

            pill.Background = selected
                ? LauncherPageTheme.AccentTint
                : focused ? LauncherPageTheme.AccentTint : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            pill.BorderBrush = focused
                ? LauncherPageTheme.Accent
                : selected ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            pill.BorderThickness = new Thickness(focused ? 2.0 : selected ? 1.5 : 1.0);
            label.Foreground = (selected || focused) ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk;
            label.FontWeight = (selected || focused) ? FontWeights.SemiBold : FontWeights.Normal;
            if (focused && bringIntoView)
                SysOptSleepPolicyHost.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
        }

        // 2. 无操作自动熄屏滑块区视觉
        if (_sysOptIdleCard is not null)
        {
            var focused = _sysOptCategory == SystemOptimizerService.TweakCategory.Sleep
                && _sysOptFocusZone == SysOptFocusZone.IdleSlider;
            _sysOptIdleCard.BorderBrush = focused ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            _sysOptIdleCard.BorderThickness = new Thickness(focused ? 2.0 : 1.2);
            _sysOptIdleCard.Background = focused ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            if (focused && bringIntoView)
                _sysOptIdleCard.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
        }

        // 3. 睡眠后休眠滑块区视觉
        if (_sysOptDelayCard is not null)
        {
            var focused = _sysOptCategory == SystemOptimizerService.TweakCategory.Sleep
                && _sysOptFocusZone == SysOptFocusZone.DelaySlider;
            _sysOptDelayCard.BorderBrush = focused ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            _sysOptDelayCard.BorderThickness = new Thickness(focused ? 2.0 : 1.2);
            _sysOptDelayCard.Background = focused ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            if (focused && bringIntoView)
                _sysOptDelayCard.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
        }

        // 4. 优化开关卡片视觉
        for (var i = 0; i < _sysOptRows.Count; i++)
        {
            var focused = _sysOptFocusZone == SysOptFocusZone.SwitchGrid && i == _sysOptFocusIndex;
            var card = _sysOptRows[i].Card;
            card.BorderBrush = focused ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            card.BorderThickness = new Thickness(focused ? 2.0 : 1.2);
            card.Background = focused ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            if (focused && bringIntoView)
                card.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
        }

        if (!updateStatus) return;

        if (_sysOptCategory == SystemOptimizerService.TweakCategory.Sleep && _sysOptFocusZone == SysOptFocusZone.ModeBar)
        {
            var highlighted = SysOptSleepModes[Math.Clamp(_sysOptModeFocusIndex, 0, SysOptSleepModes.Length - 1)];
            var title = $"策略档位 · {SystemOptimizerService.SleepModeLabel(highlighted)}";
            var detail = highlighted switch
            {
                HandheldSleepMode.Off => "关闭接管：不强制覆盖 Windows 电源设置，保持系统当前睡眠/休眠配置",
                HandheldSleepMode.Sleep => "强制覆盖电源键/合盖与无操作熄屏全部进入睡眠，关闭自动转休眠，下方仅展示睡眠优化项",
                HandheldSleepMode.Hibernate => "强制启用 S4 休眠并覆盖电源键/合盖直接休眠，无操作熄屏后也自动进 S4 休眠，下方仅展示休眠优化项",
                HandheldSleepMode.SleepThenHibernate => $"强制覆盖电源键/合盖与熄屏先进入睡眠，{SystemOptimizerService.FormatHibernateDelay(delayMinutes)}后自动转 S4 休眠，下方同时展示睡眠与休眠优化项",
                _ => ""
            };
            SetSystemOptimizerStatus(title, detail, isWarning: false);
        }
        else if (_sysOptCategory == SystemOptimizerService.TweakCategory.Sleep && _sysOptFocusZone == SysOptFocusZone.IdleSlider)
        {
            var idleText = SystemOptimizerService.FormatIdleSleep(idleMinutes);
            var desc = idleMinutes == 0
                ? "左右方向键按 5 分钟步进调节；设为「从不」时不会自动熄屏，仅在按电源键或合盖时触发"
                : activeMode == HandheldSleepMode.Hibernate
                    ? $"无操作 {idleText} 自动熄屏后随即进入 S4 深度休眠（插电与电池同步强制覆盖）"
                    : $"无操作 {idleText} 后自动熄屏并触发睡眠（插电与电池同步强制覆盖）";
            SetSystemOptimizerStatus($"无操作自动熄屏 · {idleText}", desc, isWarning: false);
        }
        else if (_sysOptCategory == SystemOptimizerService.TweakCategory.Sleep && _sysOptFocusZone == SysOptFocusZone.DelaySlider)
        {
            SetSystemOptimizerStatus(
                $"睡眠后自动休眠 · {SystemOptimizerService.FormatHibernateDelay(delayMinutes)}",
                "左右方向键按 5 分钟步进调节超时时间，超时后系统自动从睡眠转入 S4 深度休眠彻底断电",
                isWarning: false);
        }
        else if (_sysOptRows.Count > 0 && _sysOptFocusIndex >= 0 && _sysOptFocusIndex < _sysOptRows.Count)
        {
            var def = _sysOptRows[_sysOptFocusIndex].Def;
            SetSystemOptimizerStatus(def.Title, def.Description, isWarning: false);
        }
    }

    private async Task ApplySleepModeAsync(HandheldSleepMode mode)
    {
        if (_sysOptBusy) return;
        _sysOptBusy = true;
        var idle = SystemOptimizerService.ClampIdleSleepMinutes(SettingsService.Current.IdleSleepMinutes);
        var delay = SystemOptimizerService.ClampHibernateDelay(SettingsService.Current.SleepToHibernateMinutes);
        var label = SystemOptimizerService.SleepModeLabel(mode);
        SetSystemOptimizerStatus($"切换至「{label}」", "正在强制覆盖 Windows 电源方案设置…", isWarning: false);
        try
        {
            var res = await SystemOptimizerService.ApplyHandheldSleepPolicyAsync(mode, idle, delay);
            var latestStates = await Task.Run(SystemOptimizerService.ReadAllStates);
            _sysOptStates.Clear();
            foreach (var kv in latestStates) _sysOptStates[kv.Key] = kv.Value;
            UpdateSysOptEnabledCounter();
            if (_sysOptOpen && _sysOptCategory == SystemOptimizerService.TweakCategory.Sleep)
            {
                _sysOptFocusZone = SysOptFocusZone.ModeBar;
                _sysOptModeFocusIndex = Math.Max(0, Array.IndexOf(SysOptSleepModes, SettingsService.Current.HandheldSleepMode));
                RebuildSystemOptimizerSwitchGrid(preserveStatus: true);
            }
            SetSystemOptimizerStatus($"掌机策略 · {SystemOptimizerService.SleepModeLabel(SettingsService.Current.HandheldSleepMode)}",
                res.Message, isWarning: !res.Ok);
            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(res.Ok ? UiSoundKind.Select : UiSoundKind.Back);
        }
        catch (Exception ex)
        {
            SetSystemOptimizerStatus($"切换「{label}」失败", ex.Message, isWarning: true);
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Back);
        }
        finally
        {
            _sysOptBusy = false;
        }
    }

    private void OnSleepTimeoutChanged(int idleMinutes, int delayMinutes, bool isIdleSlider, bool applyImmediately)
    {
        var activeMode = SettingsService.Current.HandheldSleepMode;
        SettingsService.Current.IdleSleepMinutes = idleMinutes;
        SettingsService.Current.SleepToHibernateMinutes = delayMinutes;
        SettingsService.Save(SettingsService.Current);

        if (_sysOptIdleValueText is not null)
            _sysOptIdleValueText.Text = SystemOptimizerService.FormatIdleSleep(idleMinutes);
        if (_sysOptDelayValueText is not null)
            _sysOptDelayValueText.Text = SystemOptimizerService.FormatHibernateDelay(delayMinutes);
        if (_sysOptSleepSummaryText is not null)
            _sysOptSleepSummaryText.Text = SystemOptimizerService.SleepModeSummary(activeMode, idleMinutes, delayMinutes);

        var statusTitle = isIdleSlider
            ? $"无操作自动熄屏 · {SystemOptimizerService.FormatIdleSleep(idleMinutes)}"
            : $"睡眠后自动休眠 · {SystemOptimizerService.FormatHibernateDelay(delayMinutes)}";
        if (_sysOptFocusZone is SysOptFocusZone.IdleSlider or SysOptFocusZone.DelaySlider)
            SetSystemOptimizerStatus(statusTitle, "正在同步到系统电源方案…", isWarning: false);

        _sysOptDelayDebounceCts?.Cancel();
        _sysOptDelayDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _sysOptDelayDebounceCts = cts;
        _ = ApplySleepTimeoutDebouncedAsync(activeMode, idleMinutes, delayMinutes, statusTitle, applyImmediately ? 0 : 350, cts.Token);
    }

    private async Task ApplySleepTimeoutDebouncedAsync(
        HandheldSleepMode mode, int idleMinutes, int delayMinutes, string statusTitle, int delayMs, CancellationToken token)
    {
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, token);
            if (token.IsCancellationRequested) return;
            if (SettingsService.Current.HandheldSleepMode != mode || mode == HandheldSleepMode.Off) return;

            var res = await SystemOptimizerService.ApplyHandheldSleepPolicyAsync(mode, idleMinutes, delayMinutes);
            if (token.IsCancellationRequested || !_sysOptOpen) return;
            SetSystemOptimizerStatus(statusTitle, res.Message, isWarning: !res.Ok);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            DebugLog.Write($"[系统优化] 更新睡眠/休眠超时失败：{ex.Message}");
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
            var latestStates = await Task.Run(SystemOptimizerService.ReadAllStates);
            _sysOptStates.Clear();
            foreach (var kv in latestStates) _sysOptStates[kv.Key] = kv.Value;
            _sysOptStates[def.Id] = res.ActualState;

            foreach (var row in _sysOptRows)
            {
                var rowOn = _sysOptStates.TryGetValue(row.Def.Id, out var s) && s;
                SetToggleQuiet(row.Toggle, rowOn);
                row.StateText.Text = FormatTweakStateLine(row.Def, rowOn);
                row.StateText.Foreground = rowOn ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
            }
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
            if (_sysOptOpen) RebuildSystemOptimizerSwitchGrid(preserveStatus: true);
            SetSystemOptimizerStatus("一键游戏优化", res.Message, isWarning: !res.Ok);
            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(res.Ok ? UiSoundKind.Select : UiSoundKind.Back);
        }
        finally
        {
            _sysOptBusy = false;
        }
    }

    private int FindRowIndex(int targetRow, int preferredCol)
    {
        var best = -1;
        for (var i = 0; i < _sysOptRows.Count; i++)
        {
            if (_sysOptRows[i].VisualRow != targetRow) continue;
            best = i;
            if (_sysOptRows[i].VisualCol == preferredCol) return i;
        }
        return best;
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

        var isSleepTab = _sysOptCategory == SystemOptimizerService.TweakCategory.Sleep;

        if (isSleepTab && _sysOptFocusZone == SysOptFocusZone.ModeBar)
        {
            if (b.HasFlag(GamepadButtons.DPadLeft))
            {
                _sysOptModeFocusIndex = (_sysOptModeFocusIndex - 1 + SysOptSleepModes.Length) % SysOptSleepModes.Length;
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadRight))
            {
                _sysOptModeFocusIndex = (_sysOptModeFocusIndex + 1) % SysOptSleepModes.Length;
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadDown))
            {
                if (HasIdleSlider)
                {
                    _sysOptFocusZone = SysOptFocusZone.IdleSlider;
                    UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                }
                else if (HasDelaySlider)
                {
                    _sysOptFocusZone = SysOptFocusZone.DelaySlider;
                    UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                }
                else if (_sysOptRows.Count > 0)
                {
                    _sysOptFocusZone = SysOptFocusZone.SwitchGrid;
                    _sysOptFocusIndex = 0;
                    UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                }
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadUp))
            {
                if (_sysOptRows.Count > 0)
                {
                    _sysOptFocusZone = SysOptFocusZone.SwitchGrid;
                    _sysOptFocusIndex = _sysOptRows.Count - 1;
                    UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                }
                return true;
            }
            if (b.HasFlag(GamepadButtons.A))
            {
                _ = ApplySleepModeAsync(SysOptSleepModes[Math.Clamp(_sysOptModeFocusIndex, 0, SysOptSleepModes.Length - 1)]);
                return true;
            }
            return true;
        }

        if (isSleepTab && _sysOptFocusZone == SysOptFocusZone.IdleSlider && HasIdleSlider)
        {
            if (b.HasFlag(GamepadButtons.DPadLeft) || b.HasFlag(GamepadButtons.DPadRight))
            {
                var delta = b.HasFlag(GamepadButtons.DPadRight) ? 5 : -5;
                var next = SystemOptimizerService.ClampIdleSleepMinutes(SettingsService.Current.IdleSleepMinutes + delta);
                if (_sysOptIdleSlider is not null)
                {
                    _sysOptSuppressSlider = true;
                    try { _sysOptIdleSlider.Value = next; }
                    finally { _sysOptSuppressSlider = false; }
                }
                OnSleepTimeoutChanged(next, SystemOptimizerService.ClampHibernateDelay(SettingsService.Current.SleepToHibernateMinutes),
                    isIdleSlider: true, applyImmediately: false);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadUp))
            {
                _sysOptFocusZone = SysOptFocusZone.ModeBar;
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadDown))
            {
                if (HasDelaySlider)
                {
                    _sysOptFocusZone = SysOptFocusZone.DelaySlider;
                    UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                }
                else if (_sysOptRows.Count > 0)
                {
                    _sysOptFocusZone = SysOptFocusZone.SwitchGrid;
                    _sysOptFocusIndex = 0;
                    UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                }
                return true;
            }
            if (b.HasFlag(GamepadButtons.A))
            {
                OnSleepTimeoutChanged(
                    SystemOptimizerService.ClampIdleSleepMinutes(SettingsService.Current.IdleSleepMinutes),
                    SystemOptimizerService.ClampHibernateDelay(SettingsService.Current.SleepToHibernateMinutes),
                    isIdleSlider: true, applyImmediately: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
                return true;
            }
            return true;
        }

        if (isSleepTab && _sysOptFocusZone == SysOptFocusZone.DelaySlider && HasDelaySlider)
        {
            if (b.HasFlag(GamepadButtons.DPadLeft) || b.HasFlag(GamepadButtons.DPadRight))
            {
                var delta = b.HasFlag(GamepadButtons.DPadRight) ? 5 : -5;
                var next = SystemOptimizerService.ClampHibernateDelay(SettingsService.Current.SleepToHibernateMinutes + delta);
                if (_sysOptDelaySlider is not null)
                {
                    _sysOptSuppressSlider = true;
                    try { _sysOptDelaySlider.Value = next; }
                    finally { _sysOptSuppressSlider = false; }
                }
                OnSleepTimeoutChanged(SystemOptimizerService.ClampIdleSleepMinutes(SettingsService.Current.IdleSleepMinutes), next,
                    isIdleSlider: false, applyImmediately: false);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadUp))
            {
                _sysOptFocusZone = HasIdleSlider ? SysOptFocusZone.IdleSlider : SysOptFocusZone.ModeBar;
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadDown) && _sysOptRows.Count > 0)
            {
                _sysOptFocusZone = SysOptFocusZone.SwitchGrid;
                _sysOptFocusIndex = 0;
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.A))
            {
                OnSleepTimeoutChanged(
                    SystemOptimizerService.ClampIdleSleepMinutes(SettingsService.Current.IdleSleepMinutes),
                    SystemOptimizerService.ClampHibernateDelay(SettingsService.Current.SleepToHibernateMinutes),
                    isIdleSlider: false, applyImmediately: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
                return true;
            }
            return true;
        }

        if (_sysOptRows.Count > 0)
        {
            var count = _sysOptRows.Count;
            var cur = _sysOptRows[Math.Clamp(_sysOptFocusIndex, 0, count - 1)];
            var maxRow = _sysOptRows.Max(r => r.VisualRow);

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
                if (cur.VisualRow == 0)
                {
                    if (isSleepTab)
                    {
                        _sysOptFocusZone = HasDelaySlider ? SysOptFocusZone.DelaySlider
                            : HasIdleSlider ? SysOptFocusZone.IdleSlider
                            : SysOptFocusZone.ModeBar;
                    }
                    else
                    {
                        var wrapped = FindRowIndex(maxRow, cur.VisualCol);
                        if (wrapped >= 0) _sysOptFocusIndex = wrapped;
                    }
                }
                else
                {
                    var prev = FindRowIndex(cur.VisualRow - 1, cur.VisualCol);
                    if (prev >= 0) _sysOptFocusIndex = prev;
                }
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.DPadDown))
            {
                if (cur.VisualRow >= maxRow)
                {
                    if (isSleepTab)
                    {
                        _sysOptFocusZone = SysOptFocusZone.ModeBar;
                    }
                    else
                    {
                        var wrapped = FindRowIndex(0, cur.VisualCol);
                        if (wrapped >= 0) _sysOptFocusIndex = wrapped;
                    }
                }
                else
                {
                    var next = FindRowIndex(cur.VisualRow + 1, cur.VisualCol);
                    if (next >= 0) _sysOptFocusIndex = next;
                }
                UpdateSystemOptimizerFocusVisual(bringIntoView: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                return true;
            }
            if (b.HasFlag(GamepadButtons.A) && _sysOptFocusIndex < count)
            {
                var toggle = _sysOptRows[_sysOptFocusIndex].Toggle;
                toggle.IsOn = !toggle.IsOn;
                return true;
            }
        }
        return true;
    }
}
