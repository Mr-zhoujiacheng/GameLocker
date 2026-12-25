using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace GameLocker;

/// <summary>
/// 首次安装引导向导（现代磨砂沉浸式 5 步设计）：
/// 步骤 1：选择储存内容（软件 → 抽屉 / 游戏 → 卡包，可多选）
/// 步骤 2：影院级动态演示所选功能的呼出方式
/// 步骤 3：选择窗口出现形态（开始菜单 / 左侧 / 居中 / 右侧）+ 真实感极光桌面滑入预览
/// 步骤 4：迷你界面主题画廊（实时整窗换肤 + 磨砂质感滑块开关）
/// 步骤 5：舒展 2×2 使用习惯多选 + 标签式配置摘要，一键完成并进入 Game Locker
/// </summary>
public sealed partial class OnboardingPage : Page
{
    private const int StepCount = 5;
    private static readonly string[] StepTitles = ["储存内容", "呼出演示", "窗口形态", "视觉风格", "使用习惯"];

    private OnboardingWindow? _host;
    private OnboardingProfile _profile = new();
    private int _step;
    private int _cursorIndex;
    private bool _showGamepadCursor;
    private bool _finished;

    private Storyboard? _ambientStoryboard;
    private Storyboard? _drawerDemoStoryboard;
    private Storyboard? _packDemoStoryboard;
    private Storyboard? _dockPreviewStoryboard;

    private readonly Border[] _stepPills;
    private readonly Grid[] _stepPanels;
    private readonly CompositeTransform[] _stepTransforms;
    private readonly (OnboardingWindowStyle Style, Button Card, Border Radio)[] _dockCards;
    private readonly (TileTheme Theme, Button Card, FontIcon Check)[] _themeCards;
    private readonly (string Key, Button Card, Border Track, Ellipse Knob, CompositeTransform KnobTx)[] _habitCards;

    public OnboardingPage()
    {
        InitializeComponent();

        _stepPills = [StepPill0, StepPill1, StepPill2, StepPill3, StepPill4];
        _stepPanels = [Step1Panel, Step2Panel, Step3Panel, Step4Panel, Step5Panel];
        _stepTransforms = [Step1Transform, Step2Transform, Step3Transform, Step4Transform, Step5Transform];

        _dockCards =
        [
            (OnboardingWindowStyle.StartMenu, DockStartMenuCard, DockRadioStartMenu),
            (OnboardingWindowStyle.DockLeft, DockLeftCard, DockRadioLeft),
            (OnboardingWindowStyle.FloatCenter, DockCenterCard, DockRadioCenter),
            (OnboardingWindowStyle.DockRight, DockRightCard, DockRadioRight)
        ];

        _themeCards =
        [
            (TileTheme.MechaWorkshop, ThemeMechaCard, ThemeCheckMecha),
            (TileTheme.NeonCyber, ThemeGlassCard, ThemeCheckGlass),
            (TileTheme.Cyberpunk, ThemeCyberCard, ThemeCheckCyber),
            (TileTheme.BlackGold, ThemeBlackGoldCard, ThemeCheckBlackGold),
            (TileTheme.PixelArcade, ThemePixelCard, ThemeCheckPixel),
            (TileTheme.WarmPaper, ThemeWarmPaperCard, ThemeCheckWarmPaper)
        ];

        _habitCards =
        [
            ("AutoStart", HabitAutoStartCard, HabitAutoStartTrack, HabitAutoStartKnob, HabitAutoStartKnobTx),
            ("HideAfterLaunch", HabitHideCard, HabitHideTrack, HabitHideKnob, HabitHideKnobTx),
            ("UiSoundEnabled", HabitSoundCard, HabitSoundTrack, HabitSoundKnob, HabitSoundKnobTx),
            ("SystemEnabled", HabitSystemCard, HabitSystemTrack, HabitSystemKnob, HabitSystemKnobTx),
            ("TabletMode", HabitTabletCard, HabitTabletTrack, HabitTabletKnob, HabitTabletKnobTx)
        ];

        AttachViewportClip(AmbientCanvas);
        AttachViewportClip(DrawerDemoViewport);
        AttachViewportClip(CardPackDemoViewport);
        AttachViewportClip(MonitorPreviewCanvas);

        Loaded += (_, _) =>
        {
            LoadBrandIcon();
            RestoreConsistentRadii();
            PlayWindowEntrance();
            StartAmbientOrbAnimation();
            UpdateGamepadCursorVisuals();
            NextButton.IsTabStop = true;
            NextButton.UseSystemFocusVisuals = false;
            NextButton.Focus(FocusState.Programmatic);
        };

        Unloaded += (_, _) => StopAllAnimations();
    }

    internal void BindHost(OnboardingWindow host, OnboardingProfile profile, bool isFirstRun)
    {
        _host = host;
        _profile = profile;

        if (!isFirstRun)
        {
            SkipButton.Content = new TextBlock { Text = "取消" };
        }

        ApplyLiveThemePreview();
        SyncAllVisuals();
        UpdateStepVisuals(animateTransition: false, direction: 0);
    }

    // ==================== 主题与品牌图标 ====================

    private void LoadBrandIcon()
    {
        try
        {
            var png = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "GameLocker-256.png");
            if (System.IO.File.Exists(png)) BrandLogo.Source = new BitmapImage(new Uri(png));
        }
        catch { }
    }

    private void ApplyLiveThemePreview()
    {
        var preview = new AppSettings
        {
            TileTheme = _profile.Theme,
            BackgroundColor = LauncherAppearance.ThemeBackground(_profile.Theme),
            GlassEffect = _profile.GlassEffect
        };
        _host?.ApplyThemePreview(preview);
        WindowFrame.Background = LauncherPageTheme.UsesWindowSurface(preview)
            ? LauncherPageTheme.WorkSurface
            : new SolidColorBrush(LauncherAppearance.BackgroundColor(preview));
        RestoreConsistentRadii();
    }

    /// <summary>
    /// 保持引导向导各步骤圆角语言统一（避免赛博/像素等直角主题把当前可见页按钮改成直角、未显示页仍是圆角的不一致）。
    /// </summary>
    private void RestoreConsistentRadii()
    {
        SoftwareChoiceCard.CornerRadius = new CornerRadius(18);
        GamesChoiceCard.CornerRadius = new CornerRadius(18);
        DrawerDemoCard.CornerRadius = new CornerRadius(18);
        CardPackDemoCard.CornerRadius = new CornerRadius(18);
        foreach (var (_, card, _) in _dockCards) card.CornerRadius = new CornerRadius(15);
        foreach (var (_, card, _) in _themeCards) card.CornerRadius = new CornerRadius(16);
        GlassOptionCard.CornerRadius = new CornerRadius(15);
        foreach (var (_, card, _, _, _) in _habitCards) card.CornerRadius = new CornerRadius(15);
        ReplayDemoButton.CornerRadius = new CornerRadius(17);
        BackButton.CornerRadius = new CornerRadius(20);
        NextButton.CornerRadius = new CornerRadius(21);
        SkipButton.CornerRadius = new CornerRadius(15);
        CloseButton.CornerRadius = new CornerRadius(15);
    }

    // ==================== 步骤切换与过渡动画 ====================

    private void GoToStep(int targetStep)
    {
        targetStep = Math.Clamp(targetStep, 0, StepCount - 1);
        if (targetStep == _step) return;

        if (_step == 0 && targetStep > 0 && !_profile.HasAnyStorageTarget)
        {
            PlayStep1ShakeWarning();
            return;
        }

        var direction = targetStep > _step ? 1 : -1;
        _step = targetStep;
        _cursorIndex = 0;
        _showGamepadCursor = false;
        SyncAllVisuals();
        UpdateStepVisuals(animateTransition: true, direction: direction);
        UpdateGamepadCursorVisuals();

        if (_profile.UiSoundEnabled)
            UiSound.Play(direction > 0 ? UiSoundKind.Confirm : UiSoundKind.Back);
    }

    private void UpdateStepVisuals(bool animateTransition, int direction)
    {
        HeaderStepTag.Text = $"·  {StepTitles[_step]}";
        StepCounterText.Text = $"{_step + 1} / {StepCount}";
        BackButton.Visibility = _step > 0 ? Visibility.Visible : Visibility.Collapsed;
        FooterHintBar.Visibility = _profile.TabletMode ? Visibility.Collapsed : Visibility.Visible;

        if (_step == StepCount - 1)
        {
            NextButtonText.Text = "开始使用 Game Locker";
            NextButtonIcon.Glyph = "\uE73E";
        }
        else
        {
            NextButtonText.Text = "下一步";
            NextButtonIcon.Glyph = "\uE72A";
        }

        // 顶部极简胶囊进度指示器：当前项平滑拉长高亮，已完成半亮，未到达柔和暗灰
        for (var i = 0; i < StepCount; i++)
        {
            var pill = _stepPills[i];
            var active = i == _step;
            var done = i < _step;

            pill.Width = active ? 32 : (done ? 16 : 14);
            pill.Background = active || done ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            pill.Opacity = active ? 1.0 : (done ? 0.52 : 0.36);
        }

        for (var i = 0; i < StepCount; i++)
            _stepPanels[i].Visibility = i == _step ? Visibility.Visible : Visibility.Collapsed;

        if (animateTransition && direction != 0)
            PlayStepSlideIn(_stepPanels[_step], _stepTransforms[_step], direction);

        if (_step == 1)
        {
            LayoutStep2Demos();
            PlayFeatureDemoAnimations();
        }
        else
        {
            StopFeatureDemoAnimations();
        }

        if (_step == 2)
            PlayDockPreviewAnimation(_profile.WindowStyle);
    }

    // ==================== 卡片视觉同步 ====================

    private void SyncAllVisuals()
    {
        // Step 1：储存内容双卡
        ApplyChoiceCardState(SoftwareChoiceCard, SoftwareSelectedWash, SoftwareCheckBadge, SoftwareCheckIcon, _profile.StoreSoftware);
        ApplyChoiceCardState(GamesChoiceCard, GamesSelectedWash, GamesCheckBadge, GamesCheckIcon, _profile.StoreGames);

        if (_profile.StoreSoftware && _profile.StoreGames)
        {
            Step1NoticeIcon.Glyph = "\uE73E";
            Step1NoticeIcon.Foreground = LauncherPageTheme.Accent;
            Step1NoticeText.Text = "已全选：同时开启「底部抽屉」与「游戏卡包」，软件管理与游戏助手一步到位";
        }
        else if (_profile.StoreSoftware)
        {
            Step1NoticeIcon.Glyph = "\uE73E";
            Step1NoticeIcon.Foreground = LauncherPageTheme.Accent;
            Step1NoticeText.Text = "将开启「底部扇形抽屉」，保持桌面清爽极简；游戏卡包保持关闭";
        }
        else if (_profile.StoreGames)
        {
            Step1NoticeIcon.Glyph = "\uE73E";
            Step1NoticeIcon.Foreground = LauncherPageTheme.Accent;
            Step1NoticeText.Text = "将开启「侧边游戏卡包」，专注游戏库、存档与游玩性能监控；抽屉保持关闭";
        }
        else
        {
            Step1NoticeIcon.Glyph = "\uE7BA";
            Step1NoticeIcon.Foreground = LauncherPageTheme.Warning;
            Step1NoticeText.Text = "请至少选择一项用途，再进入下一步";
        }

        // Step 2：卡包呼出边说明
        var packSideName = GameLibrarySummonSettings.SideName(_profile.PredictedCardPackSide);
        PackSideHintText.Text = $"从屏幕{packSideName}边缘向内滑动，随时唤起游戏卡包";

        // Step 3：窗口形态单选卡 + 桌面预览标签
        foreach (var (style, card, radio) in _dockCards)
        {
            var selected = style == _profile.WindowStyle;
            card.Background = selected ? LauncherPageTheme.AccentTint : LauncherPageTheme.Card;
            card.BorderBrush = selected ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            card.BorderThickness = new Thickness(selected ? 1.5 : 1.0);
            radio.BorderBrush = selected ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            radio.BorderThickness = new Thickness(selected ? 5.0 : 1.5);
        }
        DockPreviewModeLabel.Text = _profile.WindowStyleName;
        DockPreviewHint.Text = _profile.WindowSummonHint;
        PreviewCardPackEdgeIndicator.Visibility = _profile.StoreGames ? Visibility.Visible : Visibility.Collapsed;
        PreviewCardPackEdgeIndicator.HorizontalAlignment = _profile.PredictedCardPackSide == DockSide.Left
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Right;
        DockPreviewPackNote.Text = _profile.StoreGames
            ? $"已开启游戏卡包，默认从屏幕{packSideName}呼出（紫色灯条），自动错开主页停靠边。"
            : "当前未开启游戏卡包，随时可在「设置 → 游戏卡包」中开启。";

        // Step 4：主题画廊 + 磨砂滑块开关
        foreach (var (theme, card, check) in _themeCards)
        {
            var selected = theme == _profile.Theme;
            card.Background = selected ? LauncherPageTheme.AccentTint : LauncherPageTheme.Card;
            card.BorderBrush = selected ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            card.BorderThickness = new Thickness(selected ? 1.6 : 1.0);
            check.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
        ApplyPillSwitch(GlassSwitchTrack, GlassSwitchKnob, GlassSwitchKnobTransform, _profile.GlassEffect, animate: false);
        GlassOptionCard.BorderBrush = _profile.GlassEffect ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;

        // Step 5：使用习惯滑块开关 + 摘要标签
        foreach (var (key, card, track, knob, knobTx) in _habitCards)
        {
            var on = GetHabitValue(key);
            card.Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Card;
            card.BorderBrush = on ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            card.BorderThickness = new Thickness(on ? 1.4 : 1.0);
            ApplyPillSwitch(track, knob, knobTx, on, animate: false);
        }

        SummaryChipStorage.Text = (_profile.StoreSoftware, _profile.StoreGames) switch
        {
            (true, true) => "抽屉 + 卡包全开",
            (true, false) => "日常软件 · 抽屉",
            (false, true) => "游戏库 · 卡包",
            _ => "未选择"
        };
        SummaryChipDock.Text = _profile.WindowStyleName;
        SummaryChipTheme.Text = OnboardingProfile.ThemeName(_profile.Theme);

        var enabledHabits = 0;
        if (_profile.AutoStart) enabledHabits++;
        if (_profile.HideAfterLaunch) enabledHabits++;
        if (_profile.UiSoundEnabled) enabledHabits++;
        if (_profile.SystemEnabled) enabledHabits++;
        if (_profile.TabletMode) enabledHabits++;
        SummaryExtraText.Text = enabledHabits > 0
            ? $"· 已选 {enabledHabits} 项习惯 · 弹出动画默认开启"
            : "· 弹出动画默认开启";
    }

    private static void ApplyChoiceCardState(Button card, Border wash, Border badge, FontIcon icon, bool selected)
    {
        card.Background = selected ? LauncherPageTheme.AccentTint : LauncherPageTheme.Card;
        card.BorderBrush = selected ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
        card.BorderThickness = new Thickness(selected ? 1.6 : 1.0);
        wash.Opacity = selected ? 0.18 : 0.0;

        badge.Background = selected ? LauncherPageTheme.Accent : LauncherPageTheme.Surface;
        badge.BorderBrush = selected ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
        icon.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ApplyPillSwitch(Border track, Ellipse knob, CompositeTransform knobTx, bool isOn, bool animate)
    {
        track.Background = isOn ? LauncherPageTheme.Accent : LauncherPageTheme.Surface;
        track.BorderBrush = isOn ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
        track.BorderThickness = new Thickness(isOn ? 0 : 1);
        knob.Fill = isOn ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk;

        var targetX = isOn ? 18.0 : 0.0;
        if (!animate)
        {
            knobTx.TranslateX = targetX;
            return;
        }
        var sb = new Storyboard();
        AddDouble(sb, knob, "(UIElement.RenderTransform).(CompositeTransform.TranslateX)", null, targetX, 180, 0,
            () => new CubicEase { EasingMode = EasingMode.EaseOut });
        sb.Begin();
    }

    private void LayoutStep2Demos()
    {
        var showDrawer = _profile.StoreSoftware;
        var showPack = _profile.StoreGames;

        DrawerDemoCard.Visibility = showDrawer ? Visibility.Visible : Visibility.Collapsed;
        CardPackDemoCard.Visibility = showPack ? Visibility.Visible : Visibility.Collapsed;

        DrawerDemoCol.Width = showDrawer ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PackDemoCol.Width = showPack ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        DemoStageGrid.ColumnSpacing = (showDrawer && showPack) ? 18 : 0;

        // 单选某一项时，居中限宽展示，避免拉伸过度
        var single = showDrawer ^ showPack;
        DrawerDemoCard.MaxWidth = single ? 660 : double.PositiveInfinity;
        CardPackDemoCard.MaxWidth = single ? 660 : double.PositiveInfinity;

        Step2Heading.Text = (showDrawer, showPack) switch
        {
            (true, true) => "看看怎么随时呼出它们",
            (true, false) => "看看怎么随时呼出「磁贴抽屉」",
            (false, true) => "看看怎么随时呼出「游戏卡包」",
            _ => "看看怎么随时呼出它们"
        };
        Step2Subtitle.Text = (showDrawer, showPack) switch
        {
            (true, true) => "下面同步演示「底部扇形抽屉」与「侧边游戏卡包」的呼出方式。",
            (true, false) => "把低频工具收进底部扇形抽屉，需要时轻点拉手或上推摇杆即刻展开。",
            (false, true) => "游玩过程中随时从屏幕侧边呼出游戏卡包，快速管理存档、帧率与修改器。",
            _ => "熟悉一下基础呼出方式，即可快速上手。"
        };
    }

    // ==================== 悬停缩放微动效 & 交互事件 ====================

    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.RenderTransform is not CompositeTransform) return;
        AnimateScale(el, 1.014, 150);
    }

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.RenderTransform is not CompositeTransform) return;
        AnimateScale(el, 1.0, 170);
    }

    private static void AnimateScale(FrameworkElement el, double scale, int durationMs)
    {
        var sb = new Storyboard();
        AddDouble(sb, el, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)", null, scale, durationMs, 0,
            () => new CubicEase { EasingMode = EasingMode.EaseOut });
        AddDouble(sb, el, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)", null, scale, durationMs, 0,
            () => new CubicEase { EasingMode = EasingMode.EaseOut });
        sb.Begin();
    }

    private static void PulseBadge(FrameworkElement el)
    {
        var sb = new Storyboard();
        AddDouble(sb, el, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)", 0.72, 1.0, 240, 0,
            () => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 });
        AddDouble(sb, el, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)", 0.72, 1.0, 240, 0,
            () => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 });
        sb.Begin();
    }

    private void OnTitleBarPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) return;
        _host?.BeginDragMove();
    }

    private void OnStepTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string raw || !int.TryParse(raw, out var target)) return;
        GoToStep(target);
    }

    private void OnSoftwareChoiceClick(object sender, RoutedEventArgs e)
    {
        _cursorIndex = 0;
        _showGamepadCursor = false;
        ToggleSoftwareChoice();
    }

    private void OnGamesChoiceClick(object sender, RoutedEventArgs e)
    {
        _cursorIndex = 1;
        _showGamepadCursor = false;
        ToggleGamesChoice();
    }

    private void ToggleSoftwareChoice()
    {
        _profile.StoreSoftware = !_profile.StoreSoftware;
        SyncAllVisuals();
        if (_profile.StoreSoftware) PulseBadge(SoftwareCheckBadge);
        UpdateGamepadCursorVisuals();
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void ToggleGamesChoice()
    {
        _profile.StoreGames = !_profile.StoreGames;
        SyncAllVisuals();
        if (_profile.StoreGames) PulseBadge(GamesCheckBadge);
        UpdateGamepadCursorVisuals();
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void OnReplayDemoClick(object sender, RoutedEventArgs e)
    {
        PlayFeatureDemoAnimations();
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void OnDockCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        if (!Enum.TryParse<OnboardingWindowStyle>(tag, out var style)) return;
        _showGamepadCursor = false;
        SelectWindowStyle(style);
    }

    private void SelectWindowStyle(OnboardingWindowStyle style)
    {
        _profile.WindowStyle = style;
        _cursorIndex = Array.FindIndex(_dockCards, x => x.Style == style);
        SyncAllVisuals();
        PlayDockPreviewAnimation(style);
        UpdateGamepadCursorVisuals();
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void OnThemeCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        if (!Enum.TryParse<TileTheme>(tag, out var theme)) return;
        _showGamepadCursor = false;
        SelectTheme(theme);
    }

    private void SelectTheme(TileTheme theme)
    {
        _profile.Theme = theme;
        _cursorIndex = Array.FindIndex(_themeCards, x => x.Theme == theme);
        ApplyLiveThemePreview();
        SyncAllVisuals();
        UpdateStepVisuals(animateTransition: false, direction: 0);
        UpdateGamepadCursorVisuals();
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void OnGlassOptionClick(object sender, RoutedEventArgs e)
    {
        _profile.GlassEffect = !_profile.GlassEffect;
        _cursorIndex = _themeCards.Length;
        _showGamepadCursor = false;
        ApplyLiveThemePreview();
        SyncAllVisuals();
        ApplyPillSwitch(GlassSwitchTrack, GlassSwitchKnob, GlassSwitchKnobTransform, _profile.GlassEffect, animate: true);
        UpdateStepVisuals(animateTransition: false, direction: 0);
        UpdateGamepadCursorVisuals();
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void OnHabitCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string key) return;
        _showGamepadCursor = false;
        ToggleHabit(key);
    }

    private void ToggleHabit(string key)
    {
        var next = !GetHabitValue(key);
        SetHabitValue(key, next);
        var idx = Array.FindIndex(_habitCards, x => x.Key == key);
        _cursorIndex = Math.Max(0, idx);
        SyncAllVisuals();
        if (idx >= 0)
        {
            var item = _habitCards[idx];
            ApplyPillSwitch(item.Track, item.Knob, item.KnobTx, next, animate: true);
        }
        FooterHintBar.Visibility = _profile.TabletMode ? Visibility.Collapsed : Visibility.Visible;
        UpdateGamepadCursorVisuals();
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private bool GetHabitValue(string key) => key switch
    {
        "AutoStart" => _profile.AutoStart,
        "HideAfterLaunch" => _profile.HideAfterLaunch,
        "UiSoundEnabled" => _profile.UiSoundEnabled,
        "SystemEnabled" => _profile.SystemEnabled,
        "TabletMode" => _profile.TabletMode,
        _ => false
    };

    private void SetHabitValue(string key, bool value)
    {
        switch (key)
        {
            case "AutoStart": _profile.AutoStart = value; break;
            case "HideAfterLaunch": _profile.HideAfterLaunch = value; break;
            case "UiSoundEnabled": _profile.UiSoundEnabled = value; break;
            case "SystemEnabled": _profile.SystemEnabled = value; break;
            case "TabletMode": _profile.TabletMode = value; break;
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => GoToStep(_step - 1);

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_step < StepCount - 1)
        {
            GoToStep(_step + 1);
            return;
        }
        CompleteWizard();
    }

    private void OnSkipClick(object sender, RoutedEventArgs e) => SkipWizard();

    private void CompleteWizard()
    {
        if (_finished) return;
        if (!_profile.HasAnyStorageTarget)
        {
            GoToStep(0);
            PlayStep1ShakeWarning();
            return;
        }
        _finished = true;
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        StopAllAnimations();
        _host?.FinishCompleted(_profile);
    }

    private void SkipWizard()
    {
        if (_finished) return;
        _finished = true;
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Back);
        StopAllAnimations();
        _host?.FinishSkipped();
    }

    // ==================== 键盘与手柄导航 ====================

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                SkipWizard();
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                OnNextClick(NextButton, new RoutedEventArgs());
                e.Handled = true;
                break;
            case VirtualKey.Space:
                ActivateCurrentCursor();
                e.Handled = true;
                break;
            case VirtualKey.Left:
                MoveCursor(-1, 0);
                e.Handled = true;
                break;
            case VirtualKey.Right:
                MoveCursor(1, 0);
                e.Handled = true;
                break;
            case VirtualKey.Up:
                MoveCursor(0, -1);
                e.Handled = true;
                break;
            case VirtualKey.Down:
                MoveCursor(0, 1);
                e.Handled = true;
                break;
            case VirtualKey.PageUp:
                if (_step > 0) GoToStep(_step - 1);
                e.Handled = true;
                break;
            case VirtualKey.PageDown:
                if (_step < StepCount - 1) GoToStep(_step + 1);
                e.Handled = true;
                break;
        }
    }

    internal void HandleGamepad(GamepadButtons buttons)
    {
        if (_finished) return;

        if (buttons.HasFlag(GamepadButtons.LeftShoulder))
        {
            if (_step > 0) GoToStep(_step - 1);
            return;
        }
        if (buttons.HasFlag(GamepadButtons.RightShoulder) || buttons.HasFlag(GamepadButtons.Menu))
        {
            OnNextClick(NextButton, new RoutedEventArgs());
            return;
        }
        if (buttons.HasFlag(GamepadButtons.B))
        {
            if (_step > 0) GoToStep(_step - 1);
            else SkipWizard();
            return;
        }
        if (buttons.HasFlag(GamepadButtons.X) && _step == 1)
        {
            OnReplayDemoClick(ReplayDemoButton, new RoutedEventArgs());
            return;
        }
        if (buttons.HasFlag(GamepadButtons.DPadLeft)) { MoveCursor(-1, 0); return; }
        if (buttons.HasFlag(GamepadButtons.DPadRight)) { MoveCursor(1, 0); return; }
        if (buttons.HasFlag(GamepadButtons.DPadUp)) { MoveCursor(0, -1); return; }
        if (buttons.HasFlag(GamepadButtons.DPadDown)) { MoveCursor(0, 1); return; }
        if (buttons.HasFlag(GamepadButtons.A))
        {
            if (_step == 1) OnNextClick(NextButton, new RoutedEventArgs());
            else ActivateCurrentCursor();
        }
    }

    private void MoveCursor(int dx, int dy)
    {
        _showGamepadCursor = true;
        var prev = _cursorIndex;
        switch (_step)
        {
            case 0:
                if (dx != 0) _cursorIndex = Math.Clamp(_cursorIndex + dx, 0, 1);
                break;
            case 1:
                return;
            case 2:
                var stepDelta = dy != 0 ? dy : dx;
                _cursorIndex = Math.Clamp(_cursorIndex + stepDelta, 0, _dockCards.Length - 1);
                if (_cursorIndex != prev) SelectWindowStyle(_dockCards[_cursorIndex].Style);
                return;
            case 3:
                if (_cursorIndex == _themeCards.Length)
                {
                    if (dy < 0) _cursorIndex = 3;
                }
                else
                {
                    var row = _cursorIndex / 3;
                    var col = _cursorIndex % 3;
                    if (dx != 0) col = Math.Clamp(col + dx, 0, 2);
                    if (dy > 0)
                    {
                        if (row == 0) row = 1;
                        else { _cursorIndex = _themeCards.Length; break; }
                    }
                    else if (dy < 0 && row == 1) row = 0;
                    _cursorIndex = row * 3 + col;
                }
                break;
            case 4:
                if (_cursorIndex == 4)
                {
                    if (dy < 0) _cursorIndex = 2;
                }
                else
                {
                    var row = _cursorIndex / 2;
                    var col = _cursorIndex % 2;
                    if (dx != 0) col = Math.Clamp(col + dx, 0, 1);
                    if (dy > 0)
                    {
                        if (row == 0) row = 1;
                        else { _cursorIndex = 4; break; }
                    }
                    else if (dy < 0 && row == 1) row = 0;
                    _cursorIndex = row * 2 + col;
                }
                break;
        }

        if (_cursorIndex != prev)
        {
            UpdateGamepadCursorVisuals();
            if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        }
    }

    private void ActivateCurrentCursor()
    {
        switch (_step)
        {
            case 0:
                if (_cursorIndex == 0) ToggleSoftwareChoice();
                else ToggleGamesChoice();
                break;
            case 1:
                OnReplayDemoClick(ReplayDemoButton, new RoutedEventArgs());
                break;
            case 2:
                if (_cursorIndex >= 0 && _cursorIndex < _dockCards.Length)
                    SelectWindowStyle(_dockCards[_cursorIndex].Style);
                break;
            case 3:
                if (_cursorIndex == _themeCards.Length)
                    OnGlassOptionClick(GlassOptionCard, new RoutedEventArgs());
                else if (_cursorIndex >= 0 && _cursorIndex < _themeCards.Length)
                    SelectTheme(_themeCards[_cursorIndex].Theme);
                break;
            case 4:
                if (_cursorIndex >= 0 && _cursorIndex < _habitCards.Length)
                    ToggleHabit(_habitCards[_cursorIndex].Key);
                break;
        }
    }

    private void UpdateGamepadCursorVisuals()
    {
        SyncAllVisuals();
        if (!_showGamepadCursor) return;

        Button? focusCard = _step switch
        {
            0 => _cursorIndex == 0 ? SoftwareChoiceCard : GamesChoiceCard,
            2 when _cursorIndex >= 0 && _cursorIndex < _dockCards.Length => _dockCards[_cursorIndex].Card,
            3 when _cursorIndex == _themeCards.Length => GlassOptionCard,
            3 when _cursorIndex >= 0 && _cursorIndex < _themeCards.Length => _themeCards[_cursorIndex].Card,
            4 when _cursorIndex >= 0 && _cursorIndex < _habitCards.Length => _habitCards[_cursorIndex].Card,
            _ => null
        };

        if (focusCard is null) return;
        focusCard.BorderBrush = LauncherPageTheme.Ink;
        focusCard.BorderThickness = new Thickness(2.0);
    }

    // ==================== 动画系统（GPU 合成变换，流畅轻盈） ====================

    private const string PropTx = "(UIElement.RenderTransform).(CompositeTransform.TranslateX)";
    private const string PropTy = "(UIElement.RenderTransform).(CompositeTransform.TranslateY)";
    private const string PropSx = "(UIElement.RenderTransform).(CompositeTransform.ScaleX)";
    private const string PropSy = "(UIElement.RenderTransform).(CompositeTransform.ScaleY)";
    private const string PropRot = "(UIElement.RenderTransform).(CompositeTransform.Rotation)";

    private void PlayWindowEntrance()
    {
        WindowFrame.Opacity = 0;
        WindowEntranceTransform.ScaleX = 0.96;
        WindowEntranceTransform.ScaleY = 0.96;
        WindowEntranceTransform.TranslateY = 14;

        var sb = new Storyboard();
        AddDouble(sb, WindowFrame, nameof(UIElement.Opacity), 0, 1, 300, 0, () => new CubicEase { EasingMode = EasingMode.EaseOut });
        AddDouble(sb, WindowFrame, PropSx, 0.96, 1.0, 360, 0, () => new CubicEase { EasingMode = EasingMode.EaseOut });
        AddDouble(sb, WindowFrame, PropSy, 0.96, 1.0, 360, 0, () => new CubicEase { EasingMode = EasingMode.EaseOut });
        AddDouble(sb, WindowFrame, PropTy, 14, 0, 360, 0, () => new CubicEase { EasingMode = EasingMode.EaseOut });
        sb.Begin();
    }

    private void StartAmbientOrbAnimation()
    {
        _ambientStoryboard?.Stop();
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
        AddDouble(sb, AmbientOrbA, PropTx, 0, 36, 7200, 0, () => new SineEase { EasingMode = EasingMode.EaseInOut });
        AddDouble(sb, AmbientOrbA, PropTy, 0, 24, 7200, 0, () => new SineEase { EasingMode = EasingMode.EaseInOut });
        AddDouble(sb, AmbientOrbB, PropTx, 0, -34, 8200, 0, () => new SineEase { EasingMode = EasingMode.EaseInOut });
        AddDouble(sb, AmbientOrbB, PropTy, 0, -26, 8200, 0, () => new SineEase { EasingMode = EasingMode.EaseInOut });
        AddDouble(sb, AmbientOrbC, PropTx, -22, 22, 9000, 0, () => new SineEase { EasingMode = EasingMode.EaseInOut });
        _ambientStoryboard = sb;
        sb.Begin();
    }

    private static void PlayStepSlideIn(FrameworkElement panel, CompositeTransform transform, int direction)
    {
        panel.Opacity = 0;
        transform.TranslateX = direction > 0 ? 34 : -34;
        var sb = new Storyboard();
        AddDouble(sb, panel, nameof(UIElement.Opacity), 0, 1, 250, 0, () => new CubicEase { EasingMode = EasingMode.EaseOut });
        AddDouble(sb, panel, PropTx, transform.TranslateX, 0, 310, 0, () => new CubicEase { EasingMode = EasingMode.EaseOut });
        sb.Begin();
    }

    private void PlayStep1ShakeWarning()
    {
        if (_profile.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
        var sb = new Storyboard();
        var anim = new DoubleAnimationUsingKeyFrames();
        (int ms, double x)[] keys = [(0, 0), (55, -10), (110, 10), (165, -7), (220, 7), (275, -3), (320, 0)];
        foreach (var (ms, x) in keys)
            anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(ms), Value = x });
        Storyboard.SetTarget(anim, Step1NoticeBanner);
        Storyboard.SetTargetProperty(anim, PropTx);
        sb.Children.Add(anim);
        sb.Begin();
    }

    private void PlayFeatureDemoAnimations()
    {
        StopFeatureDemoAnimations();

        if (_profile.StoreSoftware)
        {
            var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };

            AddKeyFrames(sb, DrawerTouchDot, nameof(UIElement.Opacity),
                (0, 0), (220, 0.95), (760, 0.85), (1050, 0), (3800, 0));
            AddKeyFrames(sb, DrawerTouchDot, PropTy,
                (0, 10), (220, 4), (780, -68), (1050, -76), (3800, 10));
            AddKeyFrames(sb, DrawerTouchDot, PropSx,
                (0, 0.72), (220, 1.05), (780, 0.92), (1050, 1.2), (3800, 0.72));
            AddKeyFrames(sb, DrawerTouchDot, PropSy,
                (0, 0.72), (220, 1.05), (780, 0.92), (1050, 1.2), (3800, 0.72));

            AddKeyFrames(sb, DrawerDemoHandle, PropSx,
                (0, 1.0), (240, 1.18), (680, 1.0), (3800, 1.0));
            AddKeyFrames(sb, DrawerStickBadge, nameof(UIElement.Opacity),
                (0, 0), (340, 1), (2600, 1), (3100, 0), (3800, 0));
            AddKeyFrames(sb, DrawerStickBadge, PropTy,
                (0, 8), (360, 0), (3100, 0), (3800, 8));

            AddKeyFrames(sb, FanCardCenter, nameof(UIElement.Opacity),
                (0, 0), (460, 0), (740, 1), (2850, 1), (3280, 0), (3800, 0));
            AddKeyFrames(sb, FanCardCenter, PropTy,
                (0, 74), (460, 74), (820, -4), (2850, -4), (3280, 74), (3800, 74));
            AddKeyFrames(sb, FanCardCenter, PropSx,
                (0, 0.84), (460, 0.84), (820, 1.0), (2850, 1.0), (3280, 0.86), (3800, 0.84));
            AddKeyFrames(sb, FanCardCenter, PropSy,
                (0, 0.84), (460, 0.84), (820, 1.0), (2850, 1.0), (3280, 0.86), (3800, 0.84));

            AddKeyFrames(sb, FanCardLeft, nameof(UIElement.Opacity),
                (0, 0), (540, 0), (860, 0.92), (2850, 0.92), (3280, 0), (3800, 0));
            AddKeyFrames(sb, FanCardLeft, PropTx,
                (0, 0), (540, 0), (920, -68), (2850, -68), (3280, 0), (3800, 0));
            AddKeyFrames(sb, FanCardLeft, PropTy,
                (0, 74), (540, 74), (920, 10), (2850, 10), (3280, 74), (3800, 74));
            AddKeyFrames(sb, FanCardLeft, PropRot,
                (0, 0), (540, 0), (920, -13), (2850, -13), (3280, 0), (3800, 0));

            AddKeyFrames(sb, FanCardRight, nameof(UIElement.Opacity),
                (0, 0), (540, 0), (860, 0.92), (2850, 0.92), (3280, 0), (3800, 0));
            AddKeyFrames(sb, FanCardRight, PropTx,
                (0, 0), (540, 0), (920, 68), (2850, 68), (3280, 0), (3800, 0));
            AddKeyFrames(sb, FanCardRight, PropTy,
                (0, 74), (540, 74), (920, 10), (2850, 10), (3280, 74), (3800, 74));
            AddKeyFrames(sb, FanCardRight, PropRot,
                (0, 0), (540, 0), (920, 13), (2850, 13), (3280, 0), (3800, 0));

            _drawerDemoStoryboard = sb;
            sb.Begin();
        }

        if (_profile.StoreGames)
        {
            var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };

            AddKeyFrames(sb, PackEdgeBeam, nameof(UIElement.Opacity),
                (0, 0), (200, 0.95), (860, 0.25), (1200, 0), (4000, 0));

            AddKeyFrames(sb, PackSwipeDot, nameof(UIElement.Opacity),
                (0, 0), (220, 0.95), (800, 0.8), (1050, 0), (4000, 0));
            AddKeyFrames(sb, PackSwipeDot, PropTx,
                (0, 8), (220, 4), (820, -110), (1050, -124), (4000, 8));

            AddKeyFrames(sb, PackDemoPanel, nameof(UIElement.Opacity),
                (0, 0), (420, 0), (700, 1), (3050, 1), (3480, 0), (4000, 0));
            AddKeyFrames(sb, PackDemoPanel, PropTx,
                (0, 180), (420, 180), (860, 0), (3050, 0), (3480, 180), (4000, 180));

            AddKeyFrames(sb, PackItem1, nameof(UIElement.Opacity),
                (0, 0), (740, 0), (960, 1), (3000, 1), (3360, 0), (4000, 0));
            AddKeyFrames(sb, PackItem1, PropTx,
                (0, 18), (740, 18), (960, 0), (3000, 0), (3360, 18), (4000, 18));

            AddKeyFrames(sb, PackItem2, nameof(UIElement.Opacity),
                (0, 0), (880, 0), (1100, 1), (3000, 1), (3360, 0), (4000, 0));
            AddKeyFrames(sb, PackItem2, PropTx,
                (0, 18), (880, 18), (1100, 0), (3000, 0), (3360, 18), (4000, 18));

            AddKeyFrames(sb, PackItem3, nameof(UIElement.Opacity),
                (0, 0), (1020, 0), (1240, 1), (3000, 1), (3360, 0), (4000, 0));
            AddKeyFrames(sb, PackItem3, PropTx,
                (0, 18), (1020, 18), (1240, 0), (3000, 0), (3360, 18), (4000, 18));

            _packDemoStoryboard = sb;
            sb.Begin();
        }
    }

    private void StopFeatureDemoAnimations()
    {
        _drawerDemoStoryboard?.Stop();
        _drawerDemoStoryboard = null;
        _packDemoStoryboard?.Stop();
        _packDemoStoryboard = null;
    }

    private void PlayDockPreviewAnimation(OnboardingWindowStyle style)
    {
        _dockPreviewStoryboard?.Stop();
        _dockPreviewStoryboard = null;

        double fromX = 0, fromY = 0, fromScale = 1.0;

        switch (style)
        {
            case OnboardingWindowStyle.StartMenu:
                PreviewLauncherWindow.HorizontalAlignment = HorizontalAlignment.Center;
                PreviewLauncherWindow.VerticalAlignment = VerticalAlignment.Bottom;
                PreviewLauncherWindow.Width = 204;
                PreviewLauncherWindow.Height = 160;
                PreviewLauncherWindow.Margin = new Thickness(0, 0, 0, 26);
                PreviewLauncherWindow.CornerRadius = new CornerRadius(12);
                fromY = 64;
                fromScale = 0.94;
                break;

            case OnboardingWindowStyle.DockLeft:
                PreviewLauncherWindow.HorizontalAlignment = HorizontalAlignment.Left;
                PreviewLauncherWindow.VerticalAlignment = VerticalAlignment.Stretch;
                PreviewLauncherWindow.Width = 114;
                PreviewLauncherWindow.Height = double.NaN;
                PreviewLauncherWindow.Margin = new Thickness(2, 2, 0, 24);
                PreviewLauncherWindow.CornerRadius = new CornerRadius(10);
                fromX = -126;
                break;

            case OnboardingWindowStyle.FloatCenter:
                PreviewLauncherWindow.HorizontalAlignment = HorizontalAlignment.Center;
                PreviewLauncherWindow.VerticalAlignment = VerticalAlignment.Center;
                PreviewLauncherWindow.Width = 250;
                PreviewLauncherWindow.Height = 158;
                PreviewLauncherWindow.Margin = new Thickness(0, 0, 0, 18);
                PreviewLauncherWindow.CornerRadius = new CornerRadius(14);
                fromY = -28;
                fromScale = 0.90;
                break;

            case OnboardingWindowStyle.DockRight:
                PreviewLauncherWindow.HorizontalAlignment = HorizontalAlignment.Right;
                PreviewLauncherWindow.VerticalAlignment = VerticalAlignment.Stretch;
                PreviewLauncherWindow.Width = 114;
                PreviewLauncherWindow.Height = double.NaN;
                PreviewLauncherWindow.Margin = new Thickness(0, 2, 2, 24);
                PreviewLauncherWindow.CornerRadius = new CornerRadius(10);
                fromX = 126;
                break;
        }

        var sb = new Storyboard();
        AddDouble(sb, PreviewLauncherWindow, nameof(UIElement.Opacity), 0.15, 1.0, 260, 0, () => new CubicEase { EasingMode = EasingMode.EaseOut });
        AddDouble(sb, PreviewLauncherWindow, PropTx, fromX, 0, 380, 0, () => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 });
        AddDouble(sb, PreviewLauncherWindow, PropTy, fromY, 0, 380, 0, () => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 });
        AddDouble(sb, PreviewLauncherWindow, PropSx, fromScale, 1.0, 360, 0, () => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 });
        AddDouble(sb, PreviewLauncherWindow, PropSy, fromScale, 1.0, 360, 0, () => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 });

        _dockPreviewStoryboard = sb;
        sb.Begin();
    }

    private void StopAllAnimations()
    {
        _ambientStoryboard?.Stop();
        _ambientStoryboard = null;
        StopFeatureDemoAnimations();
        _dockPreviewStoryboard?.Stop();
        _dockPreviewStoryboard = null;
    }

    private static void AddDouble(
        Storyboard sb,
        DependencyObject target,
        string property,
        double? from,
        double to,
        int durationMs,
        int beginMs,
        Func<EasingFunctionBase>? easingFactory)
    {
        var anim = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(durationMs),
            BeginTime = TimeSpan.FromMilliseconds(beginMs),
            EasingFunction = easingFactory?.Invoke()
        };
        if (from.HasValue) anim.From = from.Value;
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    private static void AddKeyFrames(
        Storyboard sb,
        DependencyObject target,
        string property,
        params (int Ms, double Value)[] frames)
    {
        var anim = new DoubleAnimationUsingKeyFrames();
        for (var i = 0; i < frames.Length; i++)
        {
            var (ms, value) = frames[i];
            if (i == 0)
            {
                anim.KeyFrames.Add(new DiscreteDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(ms),
                    Value = value
                });
            }
            else
            {
                anim.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(ms),
                    Value = value,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
        }
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    private static void AttachViewportClip(FrameworkElement element)
    {
        element.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
            {
                element.Clip = new RectangleGeometry
                {
                    Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
                };
            }
        };
    }
}
