using GameLocker.Controls;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

/// <summary>主页常驻操作和独立的通用手柄帮助。</summary>
public sealed partial class MainPage
{
    private const double HomeHintDefaultWidth = 440;
    private double _homeHintWidth = HomeHintDefaultWidth;
    private double _homeHintAppliedWidth;
    private string? _homeHintSpec;
    private Storyboard? _homeHintTransition;
    private const int HomeGamepadHelpVersion = 1;
    private DispatcherTimer? _homeHintHelpTimer;

    private void ApplyHomeHintTheme()
    {
        var settings = SettingsService.Current;
        var theme = settings.EffectiveTileTheme;
        var palette = LauncherAppearance.HomeHints(settings);
        var mecha = theme == Models.TileTheme.MechaWorkshop;
        var flatKeycaps = mecha || LauncherAppearance.UsesSharedPanelMaterial(theme) ||
            theme is Models.TileTheme.Cyberpunk or Models.TileTheme.BlackGold or Models.TileTheme.PixelArcade
                or Models.TileTheme.PopComic or Models.TileTheme.RetroCrt
                or Models.TileTheme.CrimsonObsidian or Models.TileTheme.AuroraEmerald
                or Models.TileTheme.BigScreenPlayStation or Models.TileTheme.BigScreenXbox
                or Models.TileTheme.BigScreenSwitch;
        var background = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = palette.Top, Offset = 0 },
                new GradientStop { Color = palette.Bottom, Offset = 1 }
            }
        };
        var edge = new SolidColorBrush(palette.Edge);
        var ink = new SolidColorBrush(palette.Ink);
        EditModeIndicator.BorderBrush = edge;
        EditModeIcon.Foreground = new SolidColorBrush(palette.Accent);
        EditModeLabel.Foreground = ink;
        EditModeLabel.FontFamily = GameThemeVisuals.HintFont(theme);
        foreach (var plate in new[] { HomeHintPlate, HomeHintHelp, HomePageNavigation, MoveHintBar })
        {
            plate.Background = background;
            plate.BorderBrush = edge;
            plate.CornerRadius = new CornerRadius(palette.Radius);
            plate.BorderThickness = new Thickness(1);
        }
        foreach (var chip in HomeHintDynamicHost.Children.Concat(HomeHintHelpHost.Children).OfType<GamepadHintBar>())
            chip.SetHomeStyle(ink, palette.Keycap, flatKeycaps, theme);
        PreviousHomePageHint.SetHomeStyle(ink, palette.Keycap, flatKeycaps, theme);
        NextHomePageHint.SetHomeStyle(ink, palette.Keycap, flatKeycaps, theme);
        _homeHintAppliedWidth = double.NaN;
        HomePagePosition.Foreground = ink;
        PreviousHomePageArrow.Foreground = ink;
        NextHomePageArrow.Foreground = ink;
        var buttonRadius = new CornerRadius(theme == Models.TileTheme.PixelArcade ? 0 : Math.Max(2, palette.Radius - 3));
        foreach (var button in new[] { PreviousHomePageButton, NextHomePageButton })
        {
            button.Background = ink;
            button.CornerRadius = buttonRadius;
        }

        MoveHintText.Foreground = ink;
        var color = palette.Ink;
        MoveHintProgress.Background = new SolidColorBrush(Color.FromArgb(0x32, color.R, color.G, color.B));
        ApplyHomeToastAccent(palette);
        RefreshHomeHints(force: true);
    }

    private void ApplyHomeToastAccent(LauncherAppearance.HintPalette palette)
    {
        var color = _toastWarning ? palette.Warning : palette.Accent;
        var accent = new SolidColorBrush(color);
        MoveHintIcon.Foreground = accent;
        MoveHintProgress.Foreground = accent;
        MoveHintBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, color.R, color.G, color.B));
    }

    private void RefreshHomeHints(bool force = false)
    {
        try
        {
            RefreshHomeHintsCore(force);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[提示条] 刷新异常：" + ex);
        }
    }

    private void RefreshHomeHintsCore(bool force)
    {
        var (edit, home) = GetBoardLegend();
        var rows = _moving ? edit : home;
        var items = rows.Where(row => row.Key is not ("B" or "L3") && row.Text != "无").ToList();

        var back = _inDrawer ? (_drawerEditing ? "完成" : _drawerExpanded ? "返回" : "关闭")
            : _moving ? "退出编辑" : null;
        if (back is not null) items.Add(new("B", back));

        var spec = string.Join("|", items.Select(row => $"{row.Key}:{row.Text}"));
        var actionsChanged = spec != _homeHintSpec;
        if (!force && !actionsChanged && _homeHintWidth == _homeHintAppliedWidth) return;

        var description = FitDynamicHomeHints(items, back);
        var mode = EditModeIndicator.Visibility == Visibility.Visible ? "编辑模式。" : "";
        AutomationProperties.SetName(HomeHintPlate, description.Length > 0 ? $"{mode}当前手柄操作：{description}。" : mode);

        var first = _homeHintSpec is null;
        _homeHintSpec = spec;
        _homeHintAppliedWidth = _homeHintWidth;
        _homeHintTransition?.Stop();
        if (!first && !force && actionsChanged && HeaderMotionEnabled && description.Length > 0)
            PlayHomeHintChange();
    }

    private string FitDynamicHomeHints(IReadOnlyList<KeyLegend> items, string? back)
    {
        var settings = SettingsService.Current;
        var showMode = _moving || _leavingEditMode;
        var showKeys = !settings.TabletMode && items.Count > 0;
        EditModeIndicator.Visibility = showMode ? Visibility.Visible : Visibility.Collapsed;
        HomeHintShell.Visibility = !settings.TabletMode || showMode ? Visibility.Visible : Visibility.Collapsed;
        HomeHintDynamicHost.Visibility = showKeys ? Visibility.Visible : Visibility.Collapsed;
        HomeHintPlate.Visibility = showMode || showKeys ? Visibility.Visible : Visibility.Collapsed;
        if (showMode)
        {
            EditModeIndicator.BorderThickness = showKeys ? new Thickness(0, 0, 1, 0) : new Thickness(0);
            EditModeIndicator.Padding = showKeys ? new Thickness(0, 0, HomeHintContent.Spacing, 0) : new Thickness(0);
        }
        if (!showKeys) return "";

        var available = _homeHintWidth - HomeHintPlate.Padding.Left - HomeHintPlate.Padding.Right
            - HomeHintPlate.BorderThickness.Left - HomeHintPlate.BorderThickness.Right;
        if (showMode)
        {
            EditModeIndicator.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            available -= EditModeIndicator.DesiredSize.Width + HomeHintContent.Spacing;
        }
        var children = HomeHintDynamicHost.Children;
        var backChip = (GamepadHintBar)children[^1];
        backChip.Visibility = Visibility.Collapsed;
        if (back is not null)
        {
            SetHomeHintChip(backChip, "B", back);
            var backWidth = MeasureChip(backChip);
            if (backWidth > available)
            {
                SetHomeHintChip(backChip, "B", "");
                backWidth = MeasureChip(backChip);
            }
            available -= backWidth + HomeHintDynamicHost.Spacing;
        }

        var visible = new List<string>();
        var actionCount = items.Count - (back is null ? 0 : 1);
        for (var i = 0; i < children.Count - 1; i++)
        {
            var chip = (GamepadHintBar)children[i];
            if (i >= actionCount)
            {
                chip.Visibility = Visibility.Collapsed;
                continue;
            }

            var item = items[i];
            var spacing = visible.Count > 0 || back is not null ? HomeHintDynamicHost.Spacing : 0;
            SetHomeHintChip(chip, item.Key, item.Text);
            var cost = MeasureChip(chip) + spacing;
            if (cost > available && i == 0)
            {
                SetHomeHintChip(chip, item.Key, "");
                cost = MeasureChip(chip) + spacing;
            }
            if (cost > available)
            {
                chip.Visibility = Visibility.Collapsed;
                continue;
            }
            available -= cost;
            visible.Add($"{KeySpoken(item.Key)} {item.Text}");
        }

        if (back is not null) visible.Add($"B 键 {back}");
        HomeHintPlate.Visibility = showMode || visible.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        return string.Join("，", visible);
    }

    internal void ShowHomeGamepadHelp(bool firstVisit = false)
    {
        var settings = SettingsService.Current;
        if (settings.TabletMode || App.Main is not { IsShown: true } main || !main.IsCurrentPage(this)) return;
        if (!IsLoaded)
        {
            if (!firstVisit)
            {
                void ShowWhenLoaded(object sender, RoutedEventArgs args)
                {
                    Loaded -= ShowWhenLoaded;
                    ShowHomeGamepadHelp();
                }
                Loaded += ShowWhenLoaded;
            }
            return;
        }
        var introPending = settings.HomeGamepadHelpVersion < HomeGamepadHelpVersion;
        if (firstVisit && (!introPending || _moving || _inDrawer
            || HomeHintHelp.Visibility == Visibility.Visible)) return;

        HideHomeGamepadHelp();
        HomeHintHelp.Visibility = Visibility.Visible;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _homeHintHelpTimer = timer;
        timer.Tick += (_, _) =>
        {
            if (_homeHintHelpTimer != timer) return;
            HideHomeGamepadHelp();
            if (introPending)
                SettingsService.Update(s => s.HomeGamepadHelpVersion = HomeGamepadHelpVersion);
        };
        timer.Start();
    }

    private void HideHomeGamepadHelp()
    {
        _homeHintHelpTimer?.Stop();
        _homeHintHelpTimer = null;
        HomeHintHelp.Visibility = Visibility.Collapsed;
    }

    private static void SetHomeHintChip(GamepadHintBar chip, string key, string label)
    {
        chip.Visibility = Visibility.Visible;
        var hints = label.Length > 0 ? $"{key}:{label}" : key;
        if (chip.Hints != hints) chip.Hints = hints;
    }

    private static double MeasureChip(GamepadHintBar chip)
    {
        chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return chip.DesiredSize.Width;
    }

    private static string KeySpoken(string key) => key.ToUpperInvariant() switch
    {
        "DPAD" => "方向键",
        "LB/RB" => "左右肩键",
        "UD" => "上下键",
        "LR" => "左右键",
        "VIEW" => "视图键",
        "MENU" => "菜单键",
        _ => $"{key} 键"
    };

    private void PlayHomeHintChange()
    {
        var transition = new Storyboard();
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slide = new DoubleAnimation { From = -4, To = 0, Duration = TimeSpan.FromMilliseconds(120), EasingFunction = easing };
        var fade = new DoubleAnimation { From = 0.35, To = 1, Duration = TimeSpan.FromMilliseconds(120) };
        Storyboard.SetTarget(slide, HomeHintDynamicSlide);
        Storyboard.SetTargetProperty(slide, nameof(TranslateTransform.X));
        Storyboard.SetTarget(fade, HomeHintDynamicHost);
        Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));
        transition.Children.Add(slide);
        transition.Children.Add(fade);
        _homeHintTransition = transition;
        transition.Begin();
    }

    // ── 猫娘躲提示条 ───────────────────────────────────────────────────────────
    /// <summary>下缩深度：坐姿猫娘身高约 104 DIP，下缩约 52 DIP 让脸部沉到磁贴后、耳朵尖仍露出</summary>
    private const double MascotDuckDepth = 52;

    /// <summary>提示条距标题区底边的距离（三种窗口模式共用，改这一处全模式同步）</summary>
    private const double HomeHintBottom = 10;
    private bool _mascotDucked;
    private DispatcherTimer? _duckTimer;
    private double _duckFrom, _duckTo;
    private long _duckStartedAt;
    private int _duckDuration;

    /// <summary>第一块磁贴的上沿（窗口坐标）；猫娘藏身时以它为"桌面"，露出部分裁在这条线以上</summary>
    private double _firstTileEdgeY = double.NaN;

    private void OnHomeHintLoaded(object sender, RoutedEventArgs e) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            RefreshHomeHints(force: true);
            ShowHomeGamepadHelp(firstVisit: true);
        });

    private void OnHomeHintSizeChanged(object sender, SizeChangedEventArgs e) => UpdateMascotDuck();

    /// <summary>提示条压到猫娘头上时，猫把脑袋缩到磁贴后面，只留耳朵尖；遮挡消失再冒出来。</summary>
    private void UpdateMascotDuck()
    {
        if (MascotLayer is null || HomeHintPlate is null) return;
        if (MascotLayer.Visibility != Visibility.Visible || HomeHintShell.Visibility != Visibility.Visible
            || HomeHintPlate.ActualWidth <= 0 || MascotLayer.ActualWidth <= 0)
        {
            SetMascotDuck(false);
            return;
        }

        var bar = HomeHintPlate.TransformToVisual(this)
            .TransformBounds(new Windows.Foundation.Rect(0, 0, HomeHintPlate.ActualWidth, HomeHintPlate.ActualHeight));
        var cat = MascotLayer.TransformToVisual(this)
            .TransformBounds(new Windows.Foundation.Rect(0, 0, MascotLayer.ActualWidth, MascotLayer.ActualHeight));

        // 用未下缩的头部位置判断遮挡，窗口缩放时不会因避让后的坐标又触发起身。
        var catRestY = cat.Y - MascotDuckSlide.Y;
        var headLeft = cat.X + 6;
        var headRight = cat.X + cat.Width - 6;
        var headTop = catRestY + 6;
        var headBottom = catRestY + cat.Height * 0.7;
        var overlapped = bar.X < headRight && bar.X + bar.Width > headLeft
                         && bar.Y < headBottom && bar.Y + bar.Height > headTop;
        SetMascotDuck(overlapped);
    }

    private void SetMascotDuck(bool duck)
    {
        if (_mascotDucked == duck)
        {
            // 位置或尺寸变了（磁贴滚动、窗口缩放），按当前值重算裁剪
            if (duck) ApplyDuckFrame(MascotDuckSlide.Y);
            return;
        }
        _mascotDucked = duck;

        // 缩下去时禁止拖拽猫娘；万一手柄/鼠标正抓着它，先松手
        if (duck && IsMascotPointerCaptured) Mascot.CancelMovement();
        MascotLayer.IsHitTestVisible = !duck;

        StartDuckTween(duck ? MascotDuckDepth : 0, duck ? 200 : 280);
    }

    /// <summary>下缩/起身的补间：位移与裁剪同一条缓动曲线，看起来是"沉到磁贴后面"而不是"瞬间切换"</summary>
    private void StartDuckTween(double to, int durationMs)
    {
        var timer = EnsureDuckTimer();

        _duckFrom = MascotDuckSlide.Y;
        _duckTo = to;
        _duckDuration = durationMs;
        _duckStartedAt = Environment.TickCount64;

        if (!HeaderMotionEnabled || Math.Abs(to - _duckFrom) < 0.5)
        {
            timer.Stop();
            ApplyDuckFrame(to);
            return;
        }
        timer.Start();
    }

    private DispatcherTimer EnsureDuckTimer()
    {
        if (_duckTimer is null)
        {
            _duckTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            _duckTimer.Tick += OnDuckTick;
        }
        return _duckTimer;
    }

    private void OnDuckTick(object? sender, object e)
    {
        var t = _duckDuration <= 0 ? 1 : Math.Clamp((Environment.TickCount64 - _duckStartedAt) / (double)_duckDuration, 0, 1);
        var eased = 1 - Math.Pow(1 - t, 3); // ease-out cubic
        ApplyDuckFrame(_duckFrom + (_duckTo - _duckFrom) * eased);
        if (t >= 1)
        {
            _duckTimer?.Stop();
            ApplyDuckFrame(_duckTo);
        }
    }

    /// <summary>按当前下缩量同时更新位移和裁剪：露出高度从整只猫平滑收窄到只剩耳朵</summary>
    private void ApplyDuckFrame(double offset)
    {
        MascotDuckSlide.Y = offset;
        if (offset <= 0.5)
        {
            MascotLayer.Clip = null;
            return;
        }

        var fullHeight = MascotLayer.Height;
        // 磁贴上沿每次都现算：窗口缩放/滚动后缓存值可能过期，算不出来就按坐姿基线 74.5% 估算
        var keepAtFull = _firstTileEdgeY - MascotLayer.Margin.Top;
        if (!double.IsFinite(keepAtFull) || keepAtFull <= 0) keepAtFull = fullHeight * Controls.PixelMascot.SeatLineRatio;
        keepAtFull = Math.Clamp(keepAtFull, 20, fullHeight);

        var keepAtEnd = Math.Max(14, keepAtFull - MascotDuckDepth);        // 缩到底时只留猫耳尖
        var progress = Math.Clamp(offset / MascotDuckDepth, 0, 1);
        var visible = fullHeight + (keepAtEnd - fullHeight) * progress;
        if (visible >= fullHeight - 0.5)
        {
            MascotLayer.Clip = null;
            return;
        }
        MascotLayer.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, MascotLayer.Width, Math.Max(4, visible))
        };
    }

}
