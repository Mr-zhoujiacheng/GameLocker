using System.Numerics;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker.Controls;

public sealed partial class GameLibraryPerformanceControl : UserControl
{
    private static readonly Color SmoothGreenColor = Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A);
    private static readonly Color CyanAccentColor = Color.FromArgb(0xFF, 0x4C, 0xC9, 0xF0);
    private static readonly Color WarmAmberColor = Color.FromArgb(0xFF, 0xFF, 0xB3, 0x47);
    private static readonly Color CoralRedColor = Color.FromArgb(0xFF, 0xFF, 0x6B, 0x6B);
    private static readonly SolidColorBrush OrangeAccent = new(Color.FromArgb(0xFF, 0xFF, 0x9A, 0x4D));
    private static readonly SolidColorBrush SmoothGreenBrush = new(SmoothGreenColor);
    private static readonly SolidColorBrush WarmAmberBrush = new(WarmAmberColor);
    private static readonly SolidColorBrush CoralRedBrush = new(CoralRedColor);
    private static readonly SolidColorBrush TrackInactiveDarkBrush = new(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush TrackInactiveLightBrush = new(Color.FromArgb(0x24, 0x10, 0x18, 0x28));
    private static readonly SolidColorBrush SubtleFillDarkBrush = new(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SubtleFillLightBrush = new(Color.FromArgb(0x14, 0x10, 0x18, 0x28));
    private static readonly SolidColorBrush PresetInactiveDarkBrush = new(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush PresetInactiveLightBrush = new(Color.FromArgb(0x10, 0x10, 0x18, 0x28));
    private static readonly SolidColorBrush GaugeTrackDarkBrush = new(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush GaugeTrackLightBrush = new(Color.FromArgb(0x24, 0x10, 0x18, 0x28));
    private static readonly SolidColorBrush WaveGridDarkBrush = new(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush WaveGridLightBrush = new(Color.FromArgb(0x1E, 0x10, 0x18, 0x28));
    private static readonly SolidColorBrush WaveBaselineDarkBrush = new(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush WaveBaselineLightBrush = new(Color.FromArgb(0x2C, 0x10, 0x18, 0x28));
    private static readonly SolidColorBrush MonitorActiveBg = new(Color.FromArgb(0x2A, 0x66, 0xE0, 0x8A));
    private static readonly SolidColorBrush MonitorActiveBorder = new(Color.FromArgb(0x99, 0x66, 0xE0, 0x8A));
    private static readonly SolidColorBrush PowerActiveCardBg = new(Color.FromArgb(0x18, 0xFF, 0x9A, 0x4D));
    private static readonly SolidColorBrush PowerActiveCardBorder = new(Color.FromArgb(0x88, 0xFF, 0x9A, 0x4D));
    private static readonly SolidColorBrush PowerIconActiveBg = new(Color.FromArgb(0x33, 0xFF, 0x9A, 0x4D));
    private static readonly SolidColorBrush PowerPillActiveBg = new(Color.FromArgb(0x26, 0xFF, 0x9A, 0x4D));
    private static readonly SolidColorBrush CyanAccentBrush = new(CyanAccentColor);
    private static readonly SolidColorBrush FrameActiveCardBg = new(Color.FromArgb(0x16, 0x4C, 0xC9, 0xF0));
    private static readonly SolidColorBrush FrameActiveCardBorder = new(Color.FromArgb(0x88, 0x4C, 0xC9, 0xF0));
    private static readonly SolidColorBrush FrameIconActiveBg = new(Color.FromArgb(0x2E, 0x4C, 0xC9, 0xF0));
    private static readonly SolidColorBrush FramePillActiveBg = new(Color.FromArgb(0x26, 0x4C, 0xC9, 0xF0));

    private static bool IsLightTheme => LauncherAppearance.UsesLightPages(SettingsService.Current.TileTheme);

    private SolidColorBrush TrackInactiveBrush =>
        Resources.TryGetValue("PerfTrackInactiveBrush", out var b) && b is SolidColorBrush sb
            ? sb : (IsLightTheme ? TrackInactiveLightBrush : TrackInactiveDarkBrush);
    private SolidColorBrush SubtleFillBrush =>
        Resources.TryGetValue("PerfSubtleFillBrush", out var b) && b is SolidColorBrush sb
            ? sb : (IsLightTheme ? SubtleFillLightBrush : SubtleFillDarkBrush);
    private SolidColorBrush PresetInactiveBg =>
        Resources.TryGetValue("PerfPresetInactiveBrush", out var b) && b is SolidColorBrush sb
            ? sb : (IsLightTheme ? PresetInactiveLightBrush : PresetInactiveDarkBrush);
    private static SolidColorBrush GaugeTrackBrush => IsLightTheme ? GaugeTrackLightBrush : GaugeTrackDarkBrush;
    private static SolidColorBrush WaveGridBrush => IsLightTheme ? WaveGridLightBrush : WaveGridDarkBrush;
    private static SolidColorBrush WaveBaselineBrush => IsLightTheme ? WaveBaselineLightBrush : WaveBaselineDarkBrush;

    private sealed record SectionCardVisual(Border Card, Border TintOverlay);
    private sealed record DualSelectionBinding(SectionCardVisual Section, Border? SubCard);

    private readonly Dictionary<Control, DualSelectionBinding> _dualSelectionMap = new();
    private SectionCardVisual? _highlightedSection;
    private Border? _highlightedSubCard;
    private Slider? _highlightedSlider;
    private Thumb? _highlightedSliderThumb;
    private Brush? _highlightedThumbRestBg;
    private Control? _cursorControl;
    private Control? _hoveredControl;
    private Control? _focusedControl;
    private DispatcherQueueTimer? _refreshBadgeResetTimer;

    private GameLibraryEntry? _game;
    private Func<bool, PowerProfile?, Task>? _saveGameProfileAsync;
    private bool _active;
    private bool _useCustomMode;
    private bool _syncing;
    private bool _hardwareLoaded;
    private bool _hardwareLoading;
    private int _hardwareVersion;
    private bool _saving;
    private bool _pendingCommit;
    private bool _telemetryBusy;
    private Func<bool>? _isGameRunning;
    private int _telemetryVersion;
    private bool _powerToggling;
    private bool _cpuPowerEnabled;
    private bool _frameLimitActive;
    private bool _powerAdvancedExpanded;
    private bool _monitorToggling;
    private bool _monitorSubscribed;
    private int _selectedPowerMode = 1;
    private bool _boostEnabled = true;
    private int _frequencyMhz;
    private int[] _coreSteps = [0];
    private GameFrameTelemetry? _lastGameTelemetry;
    private double _lastGaugeRatio;
    private Color _lastGaugeColor = SmoothGreenColor;
    private bool _lastGaugeActive;
    private double[] _lastWaveHistory = [];
    private Color _lastWaveColor = SmoothGreenColor;
    private bool _lastWaveHasData;
    private double _lastLowRatio;

    private PerformanceService.PerformanceState _systemPowerState = PerformanceService.PerformanceState.Unknown;
    private FrameLimitService.State _frameState = new(false, "", 0, "");
    private CpuPowerService.State _cpuPowerState = new(false, false, "", []);
    private PerformanceService.CpuSettingsState _cpuSettingsState = new(false, 0, false, 0);

    private DispatcherQueueTimer? _commitDebounceTimer;
    private DispatcherQueueTimer? _statusResetTimer;

    internal Control PrimaryFocusTarget => ModeToggleButton;
    private bool IsCustomMode => _useCustomMode;
    private int EffectiveMinFps => _frameState.Minimum > 0 ? _frameState.Minimum : 30;

    public GameLibraryPerformanceControl()
    {
        _syncing = true;
        InitializeComponent();
        ApplyThemeBrushes();
        FrameLimitSlider.ValueChanged += OnFrameSliderChanged;
        Pl1Slider.ValueChanged += OnPowerSliderChanged;
        Pl2Slider.ValueChanged += OnPowerSliderChanged;
        FpptSlider.ValueChanged += OnPowerSliderChanged;
        FrequencySlider.ValueChanged += OnFrequencySliderChanged;
        CoreAutoRadio.Checked += OnCoreModeChanged;
        CorePerfRadio.Checked += OnCoreModeChanged;
        CoreEffRadio.Checked += OnCoreModeChanged;
        CoreSelectionSlider.ValueChanged += OnCoreSelectionSliderChanged;

        CoreSelectionSlider.Loaded += (_, _) => RenderCoreTicks();
        CoreSelectionTicks.SizeChanged += (_, _) => RenderCoreTicks();
        FpsGaugeCanvas.Loaded += (_, _) => RenderFpsGauge();
        FrameWaveCanvas.SizeChanged += (_, _) => RenderFrameWave();
        LowBarTrack.SizeChanged += (_, _) => UpdateLowBarWidth();
        ActualThemeChanged += (_, _) =>
        {
            ApplyThemeBrushes();
            RenderCoreTicks();
            RenderFpsGauge();
            RenderFrameWave();
        };
        AttachCommitOnRelease(FrameLimitSlider);
        AttachCommitOnRelease(Pl1Slider);
        AttachCommitOnRelease(Pl2Slider);
        AttachCommitOnRelease(FpptSlider);
        AttachCommitOnRelease(FrequencySlider);
        AttachCommitOnRelease(CoreSelectionSlider);
        InitializeDualSelection();
        Unloaded += (_, _) => { if (!IsLoaded) SetActive(false); };
        _syncing = false;
    }

    private void ApplyThemeBrushes()
    {
        var light = IsLightTheme;
        var accent = LauncherPageTheme.Accent.Color;
        OrangeAccent.Color = LauncherPageTheme.ReadableColor(Color.FromArgb(0xFF, 0xFF, 0x9A, 0x4D));
        CyanAccentBrush.Color = LauncherPageTheme.ReadableColor(CyanAccentColor);
        SmoothGreenBrush.Color = LauncherPageTheme.ReadableColor(SmoothGreenColor);
        WarmAmberBrush.Color = LauncherPageTheme.ReadableColor(WarmAmberColor);
        CoralRedBrush.Color = LauncherPageTheme.ReadableColor(CoralRedColor);
        if (Resources.TryGetValue("SliderTrackFill", out var stf) && stf is SolidColorBrush sliderTrack)
            sliderTrack.Color = light ? Color.FromArgb(0x2E, 0x10, 0x18, 0x28) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
        if (Resources.TryGetValue("SliderTrackFillDisabled", out var stfd) && stfd is SolidColorBrush sliderTrackDisabled)
            sliderTrackDisabled.Color = light ? Color.FromArgb(0x1C, 0x10, 0x18, 0x28) : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF);
        if (Resources.TryGetValue("SliderTrackValueFill", out var stvf) && stvf is SolidColorBrush sliderValueFill)
            sliderValueFill.Color = accent;
        if (Resources.TryGetValue("SliderThumbBackground", out var stb) && stb is SolidColorBrush sliderThumb)
            sliderThumb.Color = accent;
        if (Resources.TryGetValue("SliderThumbBackgroundPointerOver", out var stbo) && stbo is SolidColorBrush sliderThumbOver)
            sliderThumbOver.Color = accent;
        if (Resources.TryGetValue("SliderThumbBackgroundPressed", out var stbp) && stbp is SolidColorBrush sliderThumbPressed)
            sliderThumbPressed.Color = accent;
        if (Resources.TryGetValue("PerfTrackInactiveBrush", out var pti) && pti is SolidColorBrush perfTrackInactive)
            perfTrackInactive.Color = light ? Color.FromArgb(0x24, 0x10, 0x18, 0x28) : Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
        if (Resources.TryGetValue("PerfSubtleFillBrush", out var psf) && psf is SolidColorBrush perfSubtleFill)
            perfSubtleFill.Color = light ? Color.FromArgb(0x14, 0x10, 0x18, 0x28) : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF);
        if (Resources.TryGetValue("PerfPresetInactiveBrush", out var ppi) && ppi is SolidColorBrush perfPresetInactive)
            perfPresetInactive.Color = light ? Color.FromArgb(0x10, 0x10, 0x18, 0x28) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
    }

    private void InitializeDualSelection()
    {
        var powerSection = new SectionCardVisual(PowerSectionCard, PowerSectionTint);
        var powerModeSection = new SectionCardVisual(PowerModeSectionCard, PowerModeSectionTint);
        var frameSection = new SectionCardVisual(FrameLimitSectionCard, FrameLimitSectionTint);
        var cpuSection = new SectionCardVisual(CpuTuningSectionCard, CpuTuningSectionTint);

        RegisterDualSelection(PowerAdvancedToggleButton, powerSection, null);
        RegisterDualSelection(CpuPowerToggleButton, powerSection, SustainedPowerCard);
        RegisterDualSelection(Pl1Slider, powerSection, SustainedPowerCard);
        RegisterDualSelection(Pl2Slider, powerSection, Pl2Card);
        RegisterDualSelection(FpptSlider, powerSection, FpptCard);

        RegisterDualSelection(EcoButton, powerModeSection, null);
        RegisterDualSelection(BalancedButton, powerModeSection, null);
        RegisterDualSelection(PerformanceButton, powerModeSection, null);

        RegisterDualSelection(FpsPresetOffButton, frameSection, FrameLimitCard);
        RegisterDualSelection(FpsPreset30Button, frameSection, FrameLimitCard);
        RegisterDualSelection(FpsPreset45Button, frameSection, FrameLimitCard);
        RegisterDualSelection(FpsPreset60Button, frameSection, FrameLimitCard);
        RegisterDualSelection(FpsPreset90Button, frameSection, FrameLimitCard);
        RegisterDualSelection(FpsPreset120Button, frameSection, FrameLimitCard);
        RegisterDualSelection(FrameLimitSlider, frameSection, FrameLimitCard);

        RegisterDualSelection(BoostToggleButton, cpuSection, null);
        RegisterDualSelection(FrequencySlider, cpuSection, FrequencyCard);
        RegisterDualSelection(CoreAutoRadio, cpuSection, CoreModeCard);
        RegisterDualSelection(CorePerfRadio, cpuSection, CoreModeCard);
        RegisterDualSelection(CoreEffRadio, cpuSection, CoreModeCard);
        RegisterDualSelection(CoreSelectionSlider, cpuSection, CoreSelectionCard);

        GameStatusCardButton.GotFocus += (_, _) => SetGameStatusRefreshHintFocused(true);
        GameStatusCardButton.LostFocus += (_, _) => SetGameStatusRefreshHintFocused(false);
        GameStatusCardButton.PointerEntered += (_, _) => SetGameStatusRefreshHintFocused(true);
        GameStatusCardButton.PointerExited += (_, _) => SetGameStatusRefreshHintFocused(ReferenceEquals(_cursorControl, GameStatusCardButton));
    }

    private void SetGameStatusRefreshHintFocused(bool focused)
    {
        if (_refreshBadgeResetTimer is { IsRunning: true }) return;
        GameStatusRefreshBadge.Background = focused ? FramePillActiveBg : LauncherPageTheme.Surface;
        GameStatusRefreshBadge.BorderBrush = focused ? CyanAccentBrush : LauncherPageTheme.Border;
        GameStatusRefreshIcon.Foreground = focused ? CyanAccentBrush : LauncherPageTheme.MutedInk;
        GameStatusRefreshLabel.Foreground = focused ? CyanAccentBrush : LauncherPageTheme.MutedInk;
    }

    private void RegisterDualSelection(Control control, SectionCardVisual section, Border? subCard)
    {
        _dualSelectionMap[control] = new DualSelectionBinding(section, subCard);
        control.GotFocus += (_, _) =>
        {
            _focusedControl = control;
            RefreshDualSelection();
        };
        control.LostFocus += (_, _) =>
        {
            if (ReferenceEquals(_focusedControl, control)) _focusedControl = null;
            RefreshDualSelection();
        };
        control.PointerEntered += (_, _) =>
        {
            _hoveredControl = control;
            RefreshDualSelection();
        };
        control.PointerExited += (_, _) =>
        {
            if (ReferenceEquals(_hoveredControl, control)) _hoveredControl = null;
            RefreshDualSelection();
        };
    }

    /// <summary>由详情页手柄/键盘导航光标同步调用，实现控件与所属卡片的双重选中。</summary>
    internal void SyncDualSelection(Control? cursorControl)
    {
        var previous = _cursorControl;
        _cursorControl = cursorControl;
        if (cursorControl is not null)
        {
            _hoveredControl = null;
        }
        else
        {
            _focusedControl = null;
            if (previous is not null) RestoreStatefulButtonBorder(previous);
        }
        SetGameStatusRefreshHintFocused(ReferenceEquals(cursorControl, GameStatusCardButton));
        RefreshDualSelection();
    }

    private void RestoreStatefulButtonBorder(Control control)
    {
        if (ReferenceEquals(control, ModeToggleButton))
            ModeToggleButton.BorderBrush = IsCustomMode ? LauncherPageTheme.Accent : LauncherPageTheme.AccentBorder;
        else if (ReferenceEquals(control, CpuPowerToggleButton))
            CpuPowerToggleButton.BorderBrush = LauncherPageTheme.Border;
        else if (ReferenceEquals(control, BoostToggleButton))
            BoostToggleButton.BorderBrush = LauncherPageTheme.Border;
        else if (ReferenceEquals(control, MonitorToggleButton))
            MonitorToggleButton.BorderBrush = MonitorService.IsRunning ? MonitorActiveBorder : LauncherPageTheme.Border;
        else if (ReferenceEquals(control, PowerAdvancedToggleButton))
            PowerAdvancedToggleButton.BorderBrush = _powerAdvancedExpanded ? PowerActiveCardBorder : LauncherPageTheme.Border;
        else if (ReferenceEquals(control, EcoButton) || ReferenceEquals(control, BalancedButton) || ReferenceEquals(control, PerformanceButton))
            RenderPowerModeSelection();
        else if (control is Button btn && btn.Tag is string tag && int.TryParse(tag, out _))
        {
            var minFps = EffectiveMinFps;
            var currentFps = !_frameState.Supported || FrameLimitSlider.Value < minFps ? 0 : (int)Math.Round(FrameLimitSlider.Value);
            RenderFrameLimitVisuals(currentFps);
        }
    }

    private void ClearDualSelectionState()
    {
        _cursorControl = null;
        _hoveredControl = null;
        _focusedControl = null;
        SetGameStatusRefreshHintFocused(false);
        RefreshDualSelection();
    }

    private void RefreshDualSelection()
    {
        var active = _hoveredControl ?? _cursorControl ?? _focusedControl;
        SectionCardVisual? nextSection = null;
        Border? nextSubCard = null;
        if (active is not null && _dualSelectionMap.TryGetValue(active, out var binding))
        {
            nextSection = binding.Section;
            nextSubCard = binding.SubCard;
        }

        // 外层卡片：轻量辅助高亮（仅柔和淡边 + 极淡底色，不加左侧竖条）
        if (!ReferenceEquals(_highlightedSection, nextSection))
        {
            if (_highlightedSection is { } prev)
            {
                prev.Card.BorderBrush = LauncherPageTheme.Border;
                prev.Card.BorderThickness = new Thickness(1);
                prev.TintOverlay.Opacity = 0;
            }
            _highlightedSection = nextSection;
            if (nextSection is not null)
            {
                nextSection.Card.BorderBrush = LauncherPageTheme.AccentBorder;
                nextSection.Card.BorderThickness = new Thickness(1);
                nextSection.TintOverlay.Opacity = 0.13;
            }
        }

        // 子卡片：同样保持轻量辅助边框
        if (!ReferenceEquals(_highlightedSubCard, nextSubCard))
        {
            if (_highlightedSubCard is { } prevSub)
                RestoreSubCardBorder(prevSub);
            _highlightedSubCard = nextSubCard;
        }

        if (_highlightedSubCard is not null)
        {
            _highlightedSubCard.BorderBrush = LauncherPageTheme.AccentBorder;
            _highlightedSubCard.BorderThickness = new Thickness(1);
        }

        // 滑块选中：直接聚焦滑块圆钮（Thumb）本身，而非整块矩形外框
        var nextSlider = active as Slider;
        if (!ReferenceEquals(_highlightedSlider, nextSlider))
        {
            if (_highlightedSliderThumb is { } prevThumb)
            {
                AnimateSliderThumbScale(prevThumb, focused: false);
                if (_highlightedThumbRestBg is not null)
                    prevThumb.Background = _highlightedThumbRestBg;
            }
            _highlightedSlider = nextSlider;
            _highlightedSliderThumb = null;
            _highlightedThumbRestBg = null;

            if (nextSlider is not null)
            {
                var thumb = FindSliderThumb(nextSlider);
                if (thumb is not null)
                {
                    _highlightedSliderThumb = thumb;
                    _highlightedThumbRestBg = thumb.Background;
                    thumb.Background = LauncherPageTheme.Accent;
                    AnimateSliderThumbScale(thumb, focused: true);
                }
            }
        }
    }

    private static Thumb? FindSliderThumb(DependencyObject root)
    {
        if (root is Slider slider) slider.ApplyTemplate();
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Thumb thumb) return thumb;
            var nested = FindSliderThumb(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static void AnimateSliderThumbScale(Thumb thumb, bool focused)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(thumb);
            var w = thumb.ActualWidth > 0 ? thumb.ActualWidth : 20.0;
            var h = thumb.ActualHeight > 0 ? thumb.ActualHeight : 20.0;
            visual.CenterPoint = new Vector3((float)(w / 2.0), (float)(h / 2.0), 0f);
            var compositor = visual.Compositor;
            var anim = compositor.CreateVector3KeyFrameAnimation();
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
            if (focused)
            {
                anim.Duration = TimeSpan.FromMilliseconds(180);
                anim.InsertKeyFrame(0.55f, new Vector3(1.28f, 1.28f, 1f), ease);
                anim.InsertKeyFrame(1.00f, new Vector3(1.20f, 1.20f, 1f), ease);
            }
            else
            {
                anim.Duration = TimeSpan.FromMilliseconds(140);
                anim.InsertKeyFrame(1.00f, Vector3.One, ease);
            }
            visual.StartAnimation("Scale", anim);
        }
        catch { }
    }

    private void RestoreSubCardBorder(Border subCard)
    {
        if (ReferenceEquals(subCard, SustainedPowerCard))
            subCard.BorderBrush = _cpuPowerEnabled ? PowerActiveCardBorder : LauncherPageTheme.Border;
        else if (ReferenceEquals(subCard, FrameLimitCard))
            subCard.BorderBrush = _frameLimitActive ? FrameActiveCardBorder : LauncherPageTheme.Border;
        else
            subCard.BorderBrush = LauncherPageTheme.Border;
        subCard.BorderThickness = new Thickness(1);
    }

    internal void Bind(GameLibraryEntry game, Func<bool> isGameRunning, Func<bool, PowerProfile?, Task> saveGameProfileAsync)
    {
        _telemetryVersion++;
        _hardwareVersion++;
        _hardwareLoaded = false;
        _hardwareLoading = false;
        _pendingCommit = false;
        _isGameRunning = isGameRunning;
        _game = game;
        _saveGameProfileAsync = saveGameProfileAsync;
        _lastGameTelemetry = null;
        _powerAdvancedExpanded = false;
        ClearDualSelectionState();
        ApplyThemeBrushes();

        _syncing = true;
        try
        {
            _useCustomMode = game.Profile.UseCustomPerformance;
            RenderModeToggleButton();
            RenderMonitorToggleButton();
            RenderPowerAdvancedSection();
            RenderGameStatus(null);
        }
        finally { _syncing = false; }

        if (_active)
            _ = LoadAllHardwareAsync();
    }

    internal void SetActive(bool active)
    {
        _active = active;
        if (active)
        {
            ApplyThemeBrushes();
            if (!_monitorSubscribed)
            {
                MonitorService.StateChanged += OnMonitorStateChanged;
                _monitorSubscribed = true;
            }
            RenderMonitorToggleButton();
            _ = RefreshTelemetryAsync();
            if (!_hardwareLoaded) _ = LoadAllHardwareAsync();
        }
        else
        {
            ClearDualSelectionState();
            if (_monitorSubscribed)
            {
                MonitorService.StateChanged -= OnMonitorStateChanged;
                _monitorSubscribed = false;
            }
            if (_commitDebounceTimer is { IsRunning: true })
            {
                _commitDebounceTimer.Stop();
                _ = CommitCurrentValuesAsync();
            }
            _statusResetTimer?.Stop();
            _refreshBadgeResetTimer?.Stop();
            _telemetryVersion++;
            GameStatusRefreshLabel.Text = "刷新";
            SetGameStatusRefreshHintFocused(false);
        }
    }

    private void OnMonitorStateChanged()
    {
        DispatcherQueue.TryEnqueue(RenderMonitorToggleButton);
    }

    internal void StepSlider(Slider slider, int direction)
    {
        if (!slider.IsEnabled || _saving) return;
        var step = slider.StepFrequency > 0 ? slider.StepFrequency : 1;
        if (ReferenceEquals(slider, FrameLimitSlider) && _frameState.Step > 0) step = _frameState.Step;
        var next = Math.Clamp(slider.Value + direction * step, slider.Minimum, slider.Maximum);
        if (Math.Abs(next - slider.Value) < 0.0001) return;
        slider.Value = next;
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
        ScheduleCommit();
    }

    private void AttachCommitOnRelease(Slider slider)
    {
        var pointerDown = false;
        var dirty = false;

        slider.ValueChanged += (_, _) =>
        {
            if (_syncing)
            {
                dirty = false;
                return;
            }
            if (!slider.IsEnabled) return;
            if (pointerDown)
                dirty = true;
            else
                ScheduleCommit();
        };

        slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            if (!slider.IsEnabled) return;
            if (_commitDebounceTimer is { IsRunning: true })
            {
                _commitDebounceTimer.Stop();
                dirty = true;
            }
            pointerDown = true;
        }), true);

        void CommitIfDirty()
        {
            var shouldCommit = pointerDown && dirty && slider.IsEnabled;
            pointerDown = false;
            dirty = false;
            if (shouldCommit) ScheduleCommit();
        }

        slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => CommitIfDirty()), true);
        slider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => CommitIfDirty()), true);
    }

    private void ScheduleCommit(int delayMs = 380)
    {
        if (_syncing) return;
        if (_commitDebounceTimer is null)
        {
            _commitDebounceTimer = DispatcherQueue.CreateTimer();
            _commitDebounceTimer.IsRepeating = false;
            _commitDebounceTimer.Tick += (_, _) => _ = CommitCurrentValuesAsync();
        }
        _commitDebounceTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _commitDebounceTimer.Stop();
        _commitDebounceTimer.Start();
    }

    private async Task LoadAllHardwareAsync(bool force = false)
    {
        if (_hardwareLoading && !force) return;
        var boundGameId = _game?.Id;
        if (boundGameId is null) return;
        var version = ++_hardwareVersion;
        _hardwareLoading = true;
        try
        {
            var powerTask = Task.Run(PerformanceService.GetState);
            var frameTask = Task.Run(FrameLimitService.Read);
            var tdpTask = Task.Run(CpuPowerService.Read);
            var cpuTask = Task.Run(PerformanceService.GetCpuSettings);
            await Task.WhenAll(powerTask, frameTask, tdpTask, cpuTask);

            if (version != _hardwareVersion || _game?.Id != boundGameId) return;

            _systemPowerState = powerTask.Result;
            _frameState = frameTask.Result;
            _cpuPowerState = tdpTask.Result;
            _cpuSettingsState = cpuTask.Result;
            _hardwareLoaded = true;

            PopulateControlsFromSource();
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[游戏性能] 读取硬件参数失败：{ex.Message}");
        }
        finally
        {
            if (version == _hardwareVersion)
                _hardwareLoading = false;
        }
    }

    private void PopulateControlsFromSource()
    {
        _syncing = true;
        try
        {
            var custom = IsCustomMode;
            var saved = custom ? _game?.Profile.CustomPerformance : null;
            var topology = GameCpuService.Topology;

            // 1. 电源模式
            _selectedPowerMode = saved is { PowerMode: >= 0 and <= 2 }
                ? saved.PowerMode
                : Math.Clamp((int)_systemPowerState.Level, 0, 2);
            RenderPowerModeSelection();

            // 2. 全局锁帧
            var minFps = EffectiveMinFps;
            var maxFps = Math.Max(minFps, _frameState.Maximum > 0 ? _frameState.Maximum : 144);
            var stepFps = _frameState.Step > 0 ? _frameState.Step : 1;
            FrameLimitSlider.Maximum = maxFps;
            FrameLimitSlider.Minimum = minFps - stepFps;
            FrameLimitSlider.StepFrequency = stepFps;
            var fpsVal = saved is { FrameLimitFps: >= 0 } ? saved.FrameLimitFps : _frameState.Fps;
            var clampedFps = fpsVal <= 0 ? 0 : Math.Clamp(fpsVal, minFps, maxFps);
            FrameLimitSlider.Value = clampedFps <= 0 ? minFps - stepFps : clampedFps;
            FrameLimitSlider.IsEnabled = _frameState.Supported;
            FrameMinText.Text = "不限";
            FrameMaxText.Text = $"{maxFps} FPS";
            var (brandText, brandColor, _) = TileStyle.BackendBrand(_frameState.Backend);
            FrameBrandText.Text = brandText;
            FrameBrandText.Foreground = new SolidColorBrush(brandColor);
            FrameBrandPill.Visibility = _frameState.Supported && brandText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderFrameLimitVisuals(clampedFps);

            // 3. 功耗控制
            var tdpEnabled = custom
                ? (saved?.CpuPowerEnabled ?? false) && _cpuPowerState.Enabled
                : _cpuPowerState.Enabled;
            RenderCpuPowerControls(tdpEnabled, saved);

            // 4. CPU 睿频 & 最高频率
            _boostEnabled = saved is { Boost: 0 or 2 }
                ? saved.Boost != 0
                : (_cpuSettingsState.BoostSupported && _cpuSettingsState.BoostMode != 0);
            RenderBoostControl();

            _frequencyMhz = saved is { MaxFrequencyMhz: >= 0 }
                ? saved.MaxFrequencyMhz
                : _cpuSettingsState.MaxFrequencyMhz;
            FrequencySlider.IsEnabled = _cpuSettingsState.FrequencySupported;
            FrequencySlider.Value = _frequencyMhz <= 0 ? 0.9 : Math.Clamp(_frequencyMhz / 1000.0, 1.0, 5.0);
            FrequencyReadText.Text = !_cpuSettingsState.FrequencySupported ? "不支持"
                : _frequencyMhz <= 0 ? "不限制" : $"{_frequencyMhz / 1000.0:0.0} GHz";

            // 5. 核心调度
            var canHybrid = topology.Supported && topology.Hybrid;
            var mode = saved is { CoreModeCaptured: true } ? saved.CoreMode : SettingsService.Current.GameCoreMode;
            if (!canHybrid) mode = GameCoreMode.Auto;
            CoreAutoRadio.IsChecked = mode == GameCoreMode.Auto;
            CorePerfRadio.IsChecked = mode == GameCoreMode.PerformanceFirst;
            CoreEffRadio.IsChecked = mode == GameCoreMode.EfficiencyFirst;
            CoreAutoRadio.IsEnabled = CorePerfRadio.IsEnabled = CoreEffRadio.IsEnabled = canHybrid;
            CoreModeHintText.Text = canHybrid ? "" : topology.Supported ? "仅同类核心" : "不支持";

            // 6. 核心选择
            var totalCores = topology.CoreCount;
            var steps = new List<int>();
            for (long c = 1; c < totalCores; c *= 2) steps.Add((int)c);
            steps.Add(0);
            _coreSteps = steps.ToArray();
            var coreCount = saved is { CoreSelection: >= 0 } ? saved.CoreSelection : SettingsService.Current.GameCoreCount;
            var idx = Array.IndexOf(_coreSteps, coreCount >= totalCores ? 0 : coreCount);
            if (idx < 0)
                idx = Enumerable.Range(0, _coreSteps.Length)
                    .OrderBy(i => Math.Abs((_coreSteps[i] == 0 ? totalCores : _coreSteps[i]) - coreCount)).First();
            CoreSelectionSlider.Minimum = 0;
            CoreSelectionSlider.Maximum = Math.Max(0, _coreSteps.Length - 1);
            CoreSelectionSlider.Value = idx;
            CoreSelectionSlider.IsEnabled = topology.Supported && _coreSteps.Length > 1;
            CoreSelectionReadText.Text = _coreSteps[idx] == 0 ? "自动" : $"{_coreSteps[idx]} 核";
            RenderCoreTicks();
            UpdateDefaultModeStatus();
        }
        finally { _syncing = false; }
    }

    private void RenderPowerModeSelection()
    {
        var cards = new[]
        {
            (EcoButton, EcoDot, LauncherPageTheme.Success),
            (BalancedButton, BalancedDot, LauncherPageTheme.Accent),
            (PerformanceButton, PerformanceDot, LauncherPageTheme.Warning)
        };
        for (var i = 0; i < cards.Length; i++)
        {
            var selected = i == _selectedPowerMode;
            cards[i].Item1.Background = selected ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            cards[i].Item1.BorderBrush = selected ? cards[i].Item3 : LauncherPageTheme.Border;
            cards[i].Item2.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void RenderCpuPowerControls(bool enabled, PowerProfile? saved)
    {
        _cpuPowerEnabled = enabled;

        SustainedPowerCard.Background = enabled ? PowerActiveCardBg : LauncherPageTheme.Surface;
        SustainedPowerCard.BorderBrush = enabled ? PowerActiveCardBorder : LauncherPageTheme.Border;

        CpuPowerIconBadge.Background = enabled ? PowerIconActiveBg : SubtleFillBrush;
        CpuPowerIconBadge.BorderBrush = enabled ? PowerActiveCardBorder : LauncherPageTheme.Border;
        CpuPowerIconGlyph.Foreground = enabled ? OrangeAccent : LauncherPageTheme.MutedInk;

        CpuPowerSubtext.Text = _powerToggling
            ? "正在切换功耗接管…"
            : enabled ? "已开启 · 点击关闭功耗接管" : "已关闭 · 点击开启功耗接管";

        CpuPowerPill.Background = enabled ? OrangeAccent : LauncherPageTheme.Surface;
        CpuPowerPill.BorderBrush = enabled ? OrangeAccent : LauncherPageTheme.Border;
        CpuPowerDot.HorizontalAlignment = enabled ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        CpuPowerDot.Margin = enabled ? new Thickness(0, 0, 2, 0) : new Thickness(2, 0, 0, 0);
        CpuPowerDot.Background = enabled ? LauncherPageTheme.OnAccent : LauncherPageTheme.Ink;

        Pl1ValuePill.Background = enabled ? PowerPillActiveBg : SubtleFillBrush;
        Pl1ValuePill.BorderBrush = enabled ? PowerActiveCardBorder : LauncherPageTheme.Border;
        Pl1ReadText.Foreground = enabled ? OrangeAccent : LauncherPageTheme.MutedInk;

        var sliders = new[]
        {
            (Pl1Slider, Pl1ReadText, Pl1MinText, Pl1MaxText, saved?.CpuPowerPl1 ?? 0),
            (Pl2Slider, Pl2ReadText, Pl2MinText, Pl2MaxText, saved?.CpuPowerPl2 ?? 0),
            (FpptSlider, FpptReadText, FpptMinText, FpptMaxText, saved?.CpuPowerFppt ?? 0)
        };
        for (var i = 0; i < sliders.Length; i++)
        {
            var (slider, read, minText, maxText, savedWatts) = sliders[i];
            var limit = i < _cpuPowerState.Limits.Length ? _cpuPowerState.Limits[i] : null;
            var writable = enabled && limit is { Writable: true } && !_powerToggling;
            slider.IsEnabled = writable;
            if (limit is not null)
            {
                slider.Maximum = Math.Max(limit.Minimum, limit.Maximum);
                slider.Minimum = limit.Minimum;
                var val = enabled && savedWatts > 0 ? savedWatts : limit.Watts;
                slider.Value = Math.Clamp(val, slider.Minimum, slider.Maximum);
                read.Text = enabled ? $"{slider.Value:0} W" : "未启用";
                if (i > 0) read.Foreground = enabled ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk;
                minText.Text = $"{limit.Minimum:0} W";
                maxText.Text = $"{limit.Maximum:0} W";
            }
            else
            {
                read.Text = _cpuPowerState.Enabled ? "不支持" : "未启用";
                if (i > 0) read.Foreground = LauncherPageTheme.MutedInk;
                minText.Text = "";
                maxText.Text = "";
            }
        }

        RenderPowerAdvancedSection();
        RefreshDualSelection();
    }

    private void RenderPowerAdvancedSection()
    {
        var hasAdvanced = !_cpuPowerState.Enabled || _cpuPowerState.Limits.Length > 1;
        PowerAdvancedToggleButton.Visibility = hasAdvanced ? Visibility.Visible : Visibility.Collapsed;
        var showAdvanced = hasAdvanced && _powerAdvancedExpanded;
        AdvancedPowerPanel.Visibility = showAdvanced ? Visibility.Visible : Visibility.Collapsed;
        FpptCard.Visibility = (!_cpuPowerState.Enabled || _cpuPowerState.Limits.Length >= 3)
            ? Visibility.Visible
            : Visibility.Collapsed;

        PowerAdvancedText.Text = showAdvanced ? "收起功耗" : "更多功耗";
        PowerAdvancedChevron.Glyph = showAdvanced ? "\uE70E" : "\uE70D";
        PowerAdvancedToggleButton.Background = showAdvanced ? PowerPillActiveBg : LauncherPageTheme.Surface;
        PowerAdvancedToggleButton.BorderBrush = showAdvanced ? PowerActiveCardBorder : LauncherPageTheme.Border;
        PowerAdvancedText.Foreground = showAdvanced ? OrangeAccent : LauncherPageTheme.MutedInk;
        PowerAdvancedChevron.Foreground = showAdvanced ? OrangeAccent : LauncherPageTheme.MutedInk;
    }

    private void OnPowerAdvancedToggleClick(object sender, RoutedEventArgs e)
    {
        PlaySelectSound();
        _powerAdvancedExpanded = !_powerAdvancedExpanded;
        RenderPowerAdvancedSection();
        RefreshDualSelection();
    }

    private void RenderBoostControl()
    {
        var supported = _cpuSettingsState.BoostSupported;
        BoostToggleButton.IsEnabled = supported;
        BoostStateText.Text = !supported ? "不支持" : _boostEnabled ? "已开启" : "已关闭";
        BoostStateText.Foreground = supported && _boostEnabled ? OrangeAccent : LauncherPageTheme.MutedInk;
        BoostPill.Opacity = supported ? 1 : 0.45;
        BoostPill.Background = supported && _boostEnabled ? OrangeAccent : LauncherPageTheme.Surface;
        BoostPill.BorderBrush = supported && _boostEnabled ? OrangeAccent : LauncherPageTheme.Border;
        BoostDot.HorizontalAlignment = supported && _boostEnabled ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        BoostDot.Margin = supported && _boostEnabled ? new Thickness(0, 0, 2, 0) : new Thickness(2, 0, 0, 0);
        BoostDot.Background = supported && _boostEnabled ? LauncherPageTheme.OnAccent : LauncherPageTheme.Ink;
    }

    private PowerProfile BuildCurrentProfileSnapshot()
    {
        var topology = GameCpuService.Topology;
        var fps = _frameState.Supported
            ? (FrameLimitSlider.Value < EffectiveMinFps ? 0 : (int)Math.Round(FrameLimitSlider.Value))
            : -1;
        var tdpEnabled = _cpuPowerEnabled && _cpuPowerState.Enabled && _cpuPowerState.Limits.Length > 0;
        var pl1 = tdpEnabled ? (int)Math.Round(Pl1Slider.Value) : 0;
        var pl2 = tdpEnabled && _cpuPowerState.Limits.Length > 1 ? Math.Max(pl1, (int)Math.Round(Pl2Slider.Value)) : 0;
        var fppt = tdpEnabled && _cpuPowerState.Limits.Length > 2 ? Math.Max(pl2, (int)Math.Round(FpptSlider.Value)) : 0;

        var coreMode = CorePerfRadio.IsChecked == true ? GameCoreMode.PerformanceFirst
            : CoreEffRadio.IsChecked == true ? GameCoreMode.EfficiencyFirst
            : GameCoreMode.Auto;
        var coreIdx = Math.Clamp((int)Math.Round(CoreSelectionSlider.Value), 0, Math.Max(0, _coreSteps.Length - 1));
        var coreSel = topology.Supported && _coreSteps.Length > 0 ? _coreSteps[coreIdx] : -1;

        return new PowerProfile
        {
            PowerMode = _systemPowerState.Available ? _selectedPowerMode : -1,
            FrameLimitFps = fps,
            CpuPowerEnabled = tdpEnabled,
            CpuPowerPl1 = pl1,
            CpuPowerPl2 = pl2,
            CpuPowerFppt = fppt,
            Boost = _cpuSettingsState.BoostSupported ? (_boostEnabled ? 2 : 0) : -1,
            MaxFrequencyMhz = _cpuSettingsState.FrequencySupported ? _frequencyMhz : -1,
            CoreMode = coreMode,
            CoreModeCaptured = topology.Supported && topology.Hybrid,
            CoreSelection = coreSel
        };
    }

    private async void OnModeToggleClick(object sender, RoutedEventArgs e)
    {
        var targetGame = _game;
        var saveCallback = _saveGameProfileAsync;
        if (_syncing || _saving || _powerToggling || targetGame is null || saveCallback is null) return;
        PlaySelectSound();
        _commitDebounceTimer?.Stop();
        _pendingCommit = false;
        _saving = true;
        var nextCustom = !_useCustomMode;
        _useCustomMode = nextCustom;
        RenderModeToggleButton();

        try
        {
            if (nextCustom)
            {
                // 独立配置不区分插电/离电，隐藏供电徽标
                AcBadge.Visibility = Visibility.Collapsed;
                BatteryBadge.Visibility = Visibility.Collapsed;
                var profile = targetGame.Profile.CustomPerformance?.Copy() ?? BuildCurrentProfileSnapshot();
                if (_game?.Id == targetGame.Id)
                    _game = targetGame with { Profile = targetGame.Profile with { UseCustomPerformance = true, CustomPerformance = profile } };
                await saveCallback(true, profile);
                if (_game?.Id != targetGame.Id) return;
                PopulateControlsFromSource();
                FlashModeStatus("已切换独立配置 · 单独保存");
            }
            else
            {
                if (_game?.Id == targetGame.Id)
                    _game = targetGame with { Profile = targetGame.Profile with { UseCustomPerformance = false } };
                await saveCallback(false, targetGame.Profile.CustomPerformance);
                if (_game?.Id != targetGame.Id) return;
                await LoadAllHardwareAsync(force: true);
                if (_game?.Id != targetGame.Id) return;
                _ = RefreshTelemetryAsync();
                FlashModeStatus("已切换跟随系统 · 同步主参数");
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[游戏性能] 切换性能模式失败：{ex.Message}");
            if (_game?.Id == targetGame.Id)
            {
                _useCustomMode = !nextCustom;
                RenderModeToggleButton();
                FlashModeStatus($"切换失败：{ex.Message}", warn: true);
            }
        }
        finally
        {
            _saving = false;
            if (_pendingCommit && _game?.Id == targetGame.Id)
                _ = CommitCurrentValuesAsync();
        }
    }

    private void OnPowerModeClick(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _selectedPowerMode = ReferenceEquals(sender, EcoButton) ? 0
            : ReferenceEquals(sender, PerformanceButton) ? 2 : 1;
        RenderPowerModeSelection();
        PlaySelectSound();
        _ = CommitCurrentValuesAsync();
    }

    private void RenderFrameLimitVisuals(int fps)
    {
        var supported = _frameState.Supported;
        var minFps = EffectiveMinFps;
        var maxFps = Math.Max(minFps, _frameState.Maximum > 0 ? _frameState.Maximum : 144);
        var active = supported && fps > 0;
        _frameLimitActive = active;

        FrameLimitCard.Background = active ? FrameActiveCardBg : LauncherPageTheme.Surface;
        FrameLimitCard.BorderBrush = active ? FrameActiveCardBorder : LauncherPageTheme.Border;

        FrameLimitIconBadge.Background = active ? FrameIconActiveBg : SubtleFillBrush;
        FrameLimitIconBadge.BorderBrush = active ? FrameActiveCardBorder : LauncherPageTheme.Border;
        FrameLimitIconGlyph.Foreground = active ? CyanAccentBrush : LauncherPageTheme.MutedInk;

        FrameValuePill.Background = active ? FramePillActiveBg : SubtleFillBrush;
        FrameValuePill.BorderBrush = active ? FrameActiveCardBorder : LauncherPageTheme.Border;
        FrameReadText.Text = !supported ? "不可用" : active ? $"{fps} FPS" : "不限";
        FrameReadText.Foreground = active ? CyanAccentBrush : LauncherPageTheme.MutedInk;

        FrameLimitSubtext.Text = !supported
            ? "当前设备未检测到可用锁帧后端"
            : active ? $"已限制最高 {fps} 帧 · 可点选或拖动微调" : "未限制帧率 · 点击档位或拖动开启";

        var presets = new (Button Btn, int Value)[]
        {
            (FpsPresetOffButton, 0),
            (FpsPreset30Button, 30),
            (FpsPreset45Button, 45),
            (FpsPreset60Button, 60),
            (FpsPreset90Button, 90),
            (FpsPreset120Button, 120)
        };
        foreach (var (btn, val) in presets)
        {
            var canSelect = supported && (val == 0 || (val >= minFps && val <= maxFps));
            btn.IsEnabled = canSelect;
            var selected = supported && ((val == 0 && fps <= 0) || (val > 0 && fps == val));
            btn.Background = selected ? FramePillActiveBg : PresetInactiveBg;
            btn.BorderBrush = selected ? CyanAccentBrush : LauncherPageTheme.Border;
            btn.Foreground = selected ? CyanAccentBrush : LauncherPageTheme.Ink;
        }
        RefreshDualSelection();
    }

    private void OnFramePresetClick(object sender, RoutedEventArgs e)
    {
        if (_syncing || !_frameState.Supported || sender is not Button) return;
        var btn = (Button)sender;
        if (!int.TryParse(btn.Tag?.ToString(), out var presetFps)) return;

        var minFps = EffectiveMinFps;
        var maxFps = Math.Max(minFps, _frameState.Maximum > 0 ? _frameState.Maximum : 144);
        var stepFps = _frameState.Step > 0 ? _frameState.Step : 1;

        var targetFps = presetFps <= 0 ? 0 : Math.Clamp(presetFps, minFps, maxFps);
        if (targetFps > 0 && stepFps > 1)
            targetFps = minFps + (int)Math.Round((targetFps - minFps) / (double)stepFps) * stepFps;

        PlaySelectSound();
        _syncing = true;
        try
        {
            FrameLimitSlider.Value = targetFps <= 0 ? minFps - stepFps : targetFps;
            RenderFrameLimitVisuals(targetFps);
        }
        finally { _syncing = false; }

        _ = CommitCurrentValuesAsync();
    }

    private void OnFrameSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || !_frameState.Supported) return;
        var fps = e.NewValue < EffectiveMinFps ? 0 : (int)Math.Round(e.NewValue);
        RenderFrameLimitVisuals(fps);
    }

    private void OnPowerSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing) return;
        if (ReferenceEquals(sender, Pl1Slider))
        {
            Pl1ReadText.Text = $"{e.NewValue:0} W";
            var minBurst = Math.Clamp(e.NewValue + 2, Pl2Slider.Minimum, Pl2Slider.Maximum);
            if (Pl2Slider.IsEnabled && Pl2Slider.Value < minBurst && (e.NewValue >= e.OldValue || Pl2Slider.Value <= e.NewValue))
            {
                _syncing = true;
                try
                {
                    Pl2Slider.Value = minBurst;
                    Pl2ReadText.Text = $"{Pl2Slider.Value:0} W";
                }
                finally { _syncing = false; }
            }
            if (FpptSlider.IsEnabled && FpptSlider.Value < Pl2Slider.Value)
            {
                _syncing = true;
                try
                {
                    FpptSlider.Value = Math.Clamp(Pl2Slider.Value, FpptSlider.Minimum, FpptSlider.Maximum);
                    FpptReadText.Text = $"{FpptSlider.Value:0} W";
                }
                finally { _syncing = false; }
            }
        }
        else if (ReferenceEquals(sender, Pl2Slider))
        {
            Pl2ReadText.Text = $"{e.NewValue:0} W";
            if (FpptSlider.IsEnabled && FpptSlider.Value < e.NewValue)
            {
                _syncing = true;
                try
                {
                    FpptSlider.Value = Math.Clamp(e.NewValue, FpptSlider.Minimum, FpptSlider.Maximum);
                    FpptReadText.Text = $"{FpptSlider.Value:0} W";
                }
                finally { _syncing = false; }
            }
        }
        else if (ReferenceEquals(sender, FpptSlider))
        {
            FpptReadText.Text = $"{e.NewValue:0} W";
        }
    }

    private async void OnMonitorToggleClick(object sender, RoutedEventArgs e)
    {
        if (_monitorToggling || App.Main?.IsExiting == true || MonitorService.IsStopping) return;
        PlaySelectSound();
        _monitorToggling = true;
        RenderMonitorToggleButton();
        try
        {
            if (MonitorService.IsRunning)
                await MonitorService.StopAsync();
            else if (_game is { } game)
                MonitorService.StartForGame(game, _isGameRunning?.Invoke() == true);
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[游戏性能] 切换性能监控失败：{ex.Message}");
            MonitorButtonSubtext.Text = "切换失败";
        }
        finally
        {
            _monitorToggling = false;
            RenderMonitorToggleButton();
        }
    }

    private void RenderMonitorToggleButton()
    {
        var busy = _monitorToggling || MonitorService.IsStopping;
        var running = MonitorService.IsRunning;

        if (running)
        {
            MonitorToggleButton.Background = MonitorActiveBg;
            MonitorToggleButton.BorderBrush = MonitorActiveBorder;
            MonitorIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x2E, SmoothGreenColor.R, SmoothGreenColor.G, SmoothGreenColor.B));
            MonitorButtonIcon.Foreground = SmoothGreenBrush;
            MonitorStatusDot.Fill = SmoothGreenBrush;
            MonitorButtonTitle.Foreground = LauncherPageTheme.Ink;
            MonitorButtonSubtext.Foreground = LauncherPageTheme.ReadableStatus(SmoothGreenBrush);
            MonitorButtonSubtext.Text = busy
                ? "关闭中…"
                : MonitorService.LastError.Length > 0
                    ? MonitorService.LastError
                    : "已开启";
        }
        else
        {
            MonitorToggleButton.Background = LauncherPageTheme.Surface;
            MonitorToggleButton.BorderBrush = LauncherPageTheme.Border;
            MonitorIconBadge.Background = SubtleFillBrush;
            MonitorButtonIcon.Foreground = LauncherPageTheme.MutedInk;
            MonitorStatusDot.Fill = busy ? WarmAmberBrush : LauncherPageTheme.MutedInk;
            MonitorButtonTitle.Foreground = LauncherPageTheme.Ink;
            MonitorButtonSubtext.Foreground = LauncherPageTheme.MutedInk;
            MonitorButtonSubtext.Text = busy ? "开启中…" : "已关闭";
        }
    }

    private async void OnCpuPowerToggleClick(object sender, RoutedEventArgs e)
    {
        if (_syncing || _powerToggling || _saving) return;
        var boundGameId = _game?.Id;
        PlaySelectSound();
        var currentlyOn = _cpuPowerEnabled;

        if (IsCustomMode)
        {
            if (!currentlyOn && !_cpuPowerState.Enabled)
            {
                _powerToggling = true;
                RenderCpuPowerControls(false, _game?.Profile.CustomPerformance);
                try
                {
                    var enableRes = await Task.Run(CpuPowerService.Enable);
                    _cpuPowerState = await Task.Run(CpuPowerService.Read);
                    if (!enableRes.Ok || !_cpuPowerState.Enabled)
                    {
                        _powerToggling = false;
                        if (_game?.Id == boundGameId)
                        {
                            FlashModeStatus(enableRes.Message, warn: true);
                            _syncing = true;
                            try { RenderCpuPowerControls(false, _game?.Profile.CustomPerformance); }
                            finally { _syncing = false; }
                        }
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _powerToggling = false;
                    if (_game?.Id == boundGameId)
                    {
                        FlashModeStatus($"功耗切换失败：{ex.Message}", warn: true);
                        _syncing = true;
                        try { RenderCpuPowerControls(false, _game?.Profile.CustomPerformance); }
                        finally { _syncing = false; }
                    }
                    return;
                }
                finally { _powerToggling = false; }
            }
            if (_game?.Id != boundGameId) return;
            _syncing = true;
            try { RenderCpuPowerControls(!currentlyOn, _game?.Profile.CustomPerformance); }
            finally { _syncing = false; }
            await CommitCurrentValuesAsync();
            return;
        }

        // 跟随系统模式：与性能控制组件一致直接开关硬件功耗接管
        _powerToggling = true;
        RenderCpuPowerControls(currentlyOn, null);
        try
        {
            var result = currentlyOn
                ? await CpuPowerService.DisableAsync()
                : await Task.Run(CpuPowerService.Enable);
            _cpuPowerState = await Task.Run(CpuPowerService.Read);
            _powerToggling = false;
            if (_game?.Id == boundGameId)
            {
                _syncing = true;
                try { RenderCpuPowerControls(_cpuPowerState.Enabled, null); }
                finally { _syncing = false; }
                FlashModeStatus(result.Message, warn: !result.Ok);
            }
            PowerProfileWatcher.NotifyExternalApplied();
        }
        catch (Exception ex)
        {
            _powerToggling = false;
            if (_game?.Id == boundGameId)
            {
                _syncing = true;
                try { RenderCpuPowerControls(_cpuPowerState.Enabled, null); }
                finally { _syncing = false; }
                FlashModeStatus($"功耗切换失败：{ex.Message}", warn: true);
            }
        }
        finally { _powerToggling = false; }
    }

    private void OnBoostToggleClick(object sender, RoutedEventArgs e)
    {
        if (_syncing || !_cpuSettingsState.BoostSupported) return;
        _boostEnabled = !_boostEnabled;
        RenderBoostControl();
        PlaySelectSound();
        _ = CommitCurrentValuesAsync();
    }

    private void OnFrequencySliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || !_cpuSettingsState.FrequencySupported) return;
        _frequencyMhz = e.NewValue < 0.95 ? 0 : (int)Math.Round(e.NewValue * 10) * 100;
        FrequencyReadText.Text = _frequencyMhz == 0 ? "不限制" : $"{_frequencyMhz / 1000.0:0.0} GHz";
    }

    private void OnCoreModeChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        PlaySelectSound();
        _ = CommitCurrentValuesAsync();
    }

    private void OnCoreSelectionSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _coreSteps.Length == 0) return;
        var idx = Math.Clamp((int)Math.Round(e.NewValue), 0, _coreSteps.Length - 1);
        CoreSelectionReadText.Text = _coreSteps[idx] == 0 ? "自动" : $"{_coreSteps[idx]} 核";
    }

    private async Task CommitCurrentValuesAsync()
    {
        if (_game is null || _saveGameProfileAsync is null) return;
        if (_saving)
        {
            _pendingCommit = true;
            return;
        }
        _saving = true;
        try
        {
            do
            {
                _pendingCommit = false;
                var targetGame = _game;
                var saveCallback = _saveGameProfileAsync;
                if (targetGame is null || saveCallback is null) break;

                var customMode = IsCustomMode;
                var snapshot = BuildCurrentProfileSnapshot();
                if (customMode)
                {
                    if (_game?.Id == targetGame.Id)
                        _game = targetGame with { Profile = targetGame.Profile with { UseCustomPerformance = true, CustomPerformance = snapshot } };
                    await saveCallback(true, snapshot);
                    if (_game?.Id == targetGame.Id)
                        FlashModeStatus("已保存独立配置");
                    continue;
                }

                // 跟随系统模式：与性能控制组件行为保持一致（直接写入系统并存入 PowerProfileService）
                var failures = new List<string>();
                var onAc = PowerProfileService.OnAc;

                PowerProfileService.CaptureFromPanel(
                    snapshot.PowerMode, snapshot.FrameLimitFps, snapshot.CpuPowerEnabled,
                    snapshot.CpuPowerPl1, snapshot.CpuPowerPl2, snapshot.CpuPowerFppt,
                    snapshot.Boost, snapshot.MaxFrequencyMhz, snapshot.CoreMode, snapshot.CoreModeCaptured,
                    snapshot.CoreSelection);

                var powerStateSnapshot = _systemPowerState;
                var frameStateSnapshot = _frameState;
                var cpuPowerStateSnapshot = _cpuPowerState;
                var cpuSettingsSnapshot = _cpuSettingsState;

                await Task.Run(() =>
                {
                    if (powerStateSnapshot.Available && snapshot.PowerMode is >= 0 and <= 2 && (int)powerStateSnapshot.Level != snapshot.PowerMode)
                    {
                        var (ok, msg) = PerformanceService.ApplyLevel((PerformanceLevel)snapshot.PowerMode);
                        if (!ok) failures.Add(msg);
                    }

                    if (frameStateSnapshot.Supported && snapshot.FrameLimitFps >= 0
                        && (snapshot.FrameLimitFps != frameStateSnapshot.Fps || (snapshot.FrameLimitFps > 0 && frameStateSnapshot.Backend == "RTSS")))
                    {
                        var (ok, msg) = FrameLimitService.Apply(frameStateSnapshot, snapshot.FrameLimitFps, persistProfile: false);
                        if (!ok) failures.Add(msg);
                    }

                    if (snapshot.CpuPowerEnabled && cpuPowerStateSnapshot.Enabled && cpuPowerStateSnapshot.Limits.Length > 0)
                    {
                        var limits = cpuPowerStateSnapshot.Limits;
                        var current = limits.Select(l => l.Watts).ToArray();
                        var desired = new double[limits.Length];
                        desired[0] = Math.Clamp(snapshot.CpuPowerPl1, limits[0].Minimum, limits[0].Maximum);
                        if (desired.Length > 1) desired[1] = Math.Clamp(Math.Max(desired[0], snapshot.CpuPowerPl2), limits[1].Minimum, limits[1].Maximum);
                        if (desired.Length > 2) desired[2] = Math.Clamp(Math.Max(desired[1], snapshot.CpuPowerFppt), limits[2].Minimum, limits[2].Maximum);
                        var targets = Enumerable.Range(0, limits.Length)
                            .Where(i => limits[i].Writable && Math.Abs(desired[i] - current[i]) > 0.05)
                            .Select(i => (Index: i, Watts: desired[i]))
                            .ToArray();
                        if (targets.Length > 0)
                        {
                            var (ok, msg) = PowerProfileService.ApplyPowerLimitsSync(targets, current);
                            if (!ok) failures.Add(msg);
                            else
                            {
                                var latestPower = CpuPowerService.Read();
                                if (latestPower.Enabled && latestPower.Limits.Length > 0 && latestPower.Limits[0].Watts >= 1)
                                {
                                    CpuPowerAutoApply.RememberOriginals(latestPower);
                                    var pl1 = (int)Math.Round(latestPower.Limits[0].Watts);
                                    var pl2 = latestPower.Limits.Length > 1 ? (int)Math.Round(latestPower.Limits[1].Watts) : 0;
                                    var fppt = latestPower.Limits.Length > 2 ? (int)Math.Round(latestPower.Limits[2].Watts) : 0;
                                    SettingsService.Update(s =>
                                    {
                                        s.CpuPowerPl1 = pl1;
                                        s.CpuPowerPl2 = pl2;
                                        s.CpuPowerFppt = fppt;
                                        s.CpuPowerTakeover = true;
                                    });
                                    CpuPowerService.EnsureAutoApplyTask();
                                }
                            }
                        }
                    }

                    if (cpuSettingsSnapshot.BoostSupported && snapshot.Boost is 0 or 2 && snapshot.Boost != cpuSettingsSnapshot.BoostMode)
                    {
                        var (ok, msg) = PerformanceService.ApplyCpuSetting(true, snapshot.Boost, onAc);
                        if (!ok) failures.Add(msg);
                    }

                    if (cpuSettingsSnapshot.FrequencySupported && snapshot.MaxFrequencyMhz >= 0 && snapshot.MaxFrequencyMhz != cpuSettingsSnapshot.MaxFrequencyMhz)
                    {
                        var (ok, msg) = PerformanceService.ApplyCpuSetting(false, snapshot.MaxFrequencyMhz, onAc);
                        if (!ok) failures.Add(msg);
                    }

                    var topology = GameCpuService.Topology;
                    if (topology.Supported)
                    {
                        var settings = SettingsService.Current;
                        var count = snapshot.CoreSelection >= topology.CoreCount ? 0 : Math.Max(0, snapshot.CoreSelection);
                        var mode = topology.Hybrid ? snapshot.CoreMode : settings.GameCoreMode;
                        if (count != settings.GameCoreCount || mode != settings.GameCoreMode)
                        {
                            SettingsService.Update(s => { s.GameCoreCount = count; s.GameCoreMode = mode; });
                            var res = GameCpuService.Configure(count, mode);
                            if (!res.Ok) failures.Add(res.Message);
                        }
                    }
                });

                PowerProfileWatcher.NotifyExternalApplied();
                if (_pendingCommit) continue;

                // 读回系统实际状态并通知主页性能控制磁贴同步刷新
                if (_game?.Id == targetGame.Id)
                {
                    await LoadAllHardwareAsync(force: true);
                    if (_game?.Id == targetGame.Id)
                        FlashModeStatus(failures.Count == 0 ? "已应用到系统" : failures[0], warn: failures.Count > 0);
                }
            }
            while (_pendingCommit);
        }
        catch (Exception ex)
        {
            FlashModeStatus($"保存失败：{ex.Message}", warn: true);
        }
        finally { _saving = false; }
    }

    private async void OnGameStatusRefreshClick(object sender, RoutedEventArgs e)
    {
        if (!_active || _game is null) return;
        PlaySelectSound();
        _refreshBadgeResetTimer?.Stop();
        GameStatusRefreshBadge.Background = FramePillActiveBg;
        GameStatusRefreshBadge.BorderBrush = CyanAccentBrush;
        GameStatusRefreshIcon.Foreground = CyanAccentBrush;
        GameStatusRefreshLabel.Foreground = CyanAccentBrush;
        GameStatusRefreshLabel.Text = "刷新中…";

        var version = _telemetryVersion;
        var previous = _lastGameTelemetry?.LastFrame ?? 0;
        var updated = await RefreshTelemetryAsync(force: true);
        if (!_active || version != _telemetryVersion) return;

        var fresh = updated && _lastGameTelemetry is { Paused: false } latest && latest.LastFrame > previous;
        var review = updated && _lastGameTelemetry?.IsReview == true;
        var color = fresh ? SmoothGreenBrush : LauncherPageTheme.MutedInk;
        GameStatusRefreshBadge.Background = fresh ? MonitorActiveBg : LauncherPageTheme.Surface;
        GameStatusRefreshBadge.BorderBrush = fresh ? MonitorActiveBorder : LauncherPageTheme.Border;
        GameStatusRefreshIcon.Foreground = color;
        GameStatusRefreshLabel.Foreground = LauncherPageTheme.ReadableStatus(color);
        GameStatusRefreshLabel.Text = !updated ? "请重试" : review ? "已读取" : fresh ? "已更新"
            : _lastGameTelemetry?.Paused == true ? "已暂停" : "无新帧";

        if (_refreshBadgeResetTimer is null)
        {
            _refreshBadgeResetTimer = DispatcherQueue.CreateTimer();
            _refreshBadgeResetTimer.IsRepeating = false;
            _refreshBadgeResetTimer.Tick += (_, _) =>
            {
                GameStatusRefreshLabel.Text = "刷新";
                SetGameStatusRefreshHintFocused(ReferenceEquals(_cursorControl, GameStatusCardButton));
            };
        }
        _refreshBadgeResetTimer.Interval = TimeSpan.FromMilliseconds(1300);
        _refreshBadgeResetTimer.Stop();
        _refreshBadgeResetTimer.Start();
    }

    internal void RefreshGameStatus()
    {
        if (_active && IsLoaded) _ = RefreshTelemetryAsync();
    }

    private async Task<bool> RefreshTelemetryAsync(bool force = false)
    {
        if (!_active || _game is not { } game) return false;
        var version = _telemetryVersion;
        if (_telemetryBusy)
        {
            if (!force) return false;
            for (var i = 0; i < 15 && _telemetryBusy; i++)
                await Task.Delay(40);
            if (_telemetryBusy || !_active || version != _telemetryVersion) return false;
        }
        _telemetryBusy = true;
        try
        {
            var running = _isGameRunning?.Invoke() == true;
            var sample = await Task.Run(() => MonitorService.ReadGameFrameTelemetry(game, running, userRequested: force));
            if (!_active || version != _telemetryVersion || _game?.Id != game.Id) return false;
            if (sample == _lastGameTelemetry && !force) return true;
            _lastGameTelemetry = sample;
            RenderGameStatus(sample);
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write("[游戏状态] 读取失败：" + ex.Message);
            if (_active && version == _telemetryVersion)
            {
                _lastGameTelemetry = null;
                RenderGameStatus(null);
                GameStateText.Text = "读取失败";
                WaveStandbyText.Text = "正在重试采集";
            }
            return false;
        }
        finally { _telemetryBusy = false; }
    }

    private void RenderGameStatus(GameFrameTelemetry? sample)
    {
        // 供电方式徽标（仅跟随系统显示）
        if (sample is null || IsCustomMode)
        {
            AcBadge.Visibility = Visibility.Collapsed;
            BatteryBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            AcBadge.Visibility = sample.OnAc ? Visibility.Visible : Visibility.Collapsed;
            BatteryBadge.Visibility = sample.OnAc ? Visibility.Collapsed : Visibility.Visible;
            if (!sample.OnAc && double.IsFinite(sample.BatteryPercent))
            {
                var pct = (int)Math.Round(Math.Clamp(sample.BatteryPercent, 0, 100));
                var (glyph, color) = BatteryService.Describe(pct);
                BatteryIcon.Glyph = glyph;
                BatteryIcon.Foreground = LauncherPageTheme.ReadableStatus(new SolidColorBrush(color));
                BatteryPercentText.Text = $"{pct}%";
                BatteryPercentText.Foreground = BatteryIcon.Foreground;
            }
        }

        var segments = new[] { StabSeg0, StabSeg1, StabSeg2, StabSeg3, StabSeg4 };
        FpsHeroLabel.Text = sample?.IsReview == true ? "平均 FPS" : sample?.Paused == true ? "暂停前 FPS" : "当前 FPS";
        var played = TimeSpan.FromSeconds(sample?.PlaySeconds ?? 0);
        LastPlayedText.Text = played.TotalHours >= 1 ? $"{(long)played.TotalHours}小时{played.Minutes:00}分"
            : played.TotalMinutes >= 1 ? $"{played.Minutes}分{played.Seconds:00}秒"
            : played.TotalSeconds >= 1 ? $"{played.Seconds}秒"
            : played > TimeSpan.Zero ? "不足1秒" : "—";
        GameStateText.Text = sample?.StatusHint ?? "读取中";
        if (sample is null || !sample.HasFrameData)
        {
            GameStateDot.Fill = LauncherPageTheme.MutedInk;
            GameStateText.Foreground = LauncherPageTheme.MutedInk;
            FpsHeroText.Text = "--";
            FpsHeroText.Foreground = LauncherPageTheme.MutedInk;
            FrameMsPillText.Text = "—";
            LowFpsText.Text = "--";
            JitterText.Text = "—";
            JitterText.Foreground = LauncherPageTheme.MutedInk;
            JitterDot.Fill = LauncherPageTheme.MutedInk;
            _lastLowRatio = 0;
            UpdateLowBarWidth();
            foreach (var seg in segments) seg.Background = TrackInactiveBrush;
            WaveMetaText.Text = string.Empty;
            WaveStandbyText.Text = sample?.StandbyHint ?? "正在读取游戏状态";
            WaveStandbyText.Visibility = Visibility.Visible;
            RenderFpsGauge(0, SmoothGreenColor, active: false);
            RenderFrameWave([], SmoothGreenColor, hasData: false);
            return;
        }

        var fps = sample.IsReview ? sample.AvgFps : sample.CurrentFps;
        var low = Math.Max(0, sample.OnePercentLowFps);
        var gaugeMax = Math.Max(Math.Clamp(sample.TargetHz, 60, 240), Math.Ceiling(fps / 10.0) * 10.0);

        var fpsColor = fps >= 45 ? SmoothGreenColor : fps >= 28 ? WarmAmberColor : CoralRedColor;
        var fpsBrush = fps >= 45 ? SmoothGreenBrush : fps >= 28 ? WarmAmberBrush : CoralRedBrush;

        var statusBrush = sample.StatusHint switch
        {
            "流畅" or "较流畅" => SmoothGreenBrush,
            "偶有卡顿" => WarmAmberBrush,
            "明显卡顿" => CoralRedBrush,
            _ => LauncherPageTheme.MutedInk
        };
        GameStateDot.Fill = statusBrush;
        GameStateText.Foreground = LauncherPageTheme.ReadableStatus(statusBrush);

        FpsHeroText.Text = fps > 0 ? $"{fps:0.#}" : "--";
        FpsHeroText.Foreground = fps > 0 ? LauncherPageTheme.ReadableStatus(fpsBrush) : LauncherPageTheme.MutedInk;
        FrameMsPillText.Text = fps > 0 ? $"{1000 / fps:0.0} ms" : sample.Paused ? "无读数" : "暂无新帧";

        RenderFpsGauge(Math.Clamp(fps / gaugeMax, 0.04, 1.0), fpsColor, active: fps > 0);

        LowFpsText.Text = $"{low:0.0} FPS";
        _lastLowRatio = Math.Clamp(low / gaugeMax, 0, 1);
        UpdateLowBarWidth();

        // 帧波动 5 段稳定性指示条
        var litCount = sample.StabilityPercent switch
        {
            >= 86 => 5,
            >= 70 => 4,
            >= 52 => 3,
            >= 32 => 2,
            _ => 1
        };
        var stabBrush = litCount >= 4 ? SmoothGreenBrush : litCount == 3 ? WarmAmberBrush : CoralRedBrush;
        var stabLabel = litCount >= 5 ? "极稳" : litCount == 4 ? "平稳" : litCount == 3 ? "微波动" : "波动";
        JitterDot.Fill = stabBrush;
        JitterText.Text = $"{stabLabel} ±{sample.JitterMs:0.0}ms";
        JitterText.Foreground = LauncherPageTheme.ReadableStatus(stabBrush);
        for (var i = 0; i < segments.Length; i++)
            segments[i].Background = i < litCount ? stabBrush : TrackInactiveBrush;

        WaveMetaText.Text = sample.IsReview
            ? $"平均 {sample.FrameMs:0.0}ms · 峰值 {sample.MaxFrameMs:0.0}ms"
            : $"平均 {sample.AvgFps:0.#} FPS · 峰值 {sample.MaxFrameMs:0.0}ms";
        WaveStandbyText.Visibility = Visibility.Collapsed;
        var waveColor = litCount >= 4 ? CyanAccentColor : litCount == 3 ? WarmAmberColor : CoralRedColor;
        RenderFrameWave(sample.FrameHistoryMs, waveColor, hasData: true);
    }

    private void UpdateLowBarWidth()
    {
        if (_lastLowRatio <= 0)
        {
            LowBarFill.Width = 0;
            return;
        }
        var lowTrackW = LowBarTrack.ActualWidth;
        if (lowTrackW > 0)
            LowBarFill.Width = Math.Max(6, lowTrackW * _lastLowRatio);
    }

    private void RenderFpsGauge() => RenderFpsGauge(_lastGaugeRatio, _lastGaugeColor, _lastGaugeActive);

    /// <summary>绘制 240° 环形 FPS 仪表盘（底轨 + 发光晕环 + 进度圆弧）。</summary>
    private void RenderFpsGauge(double ratio, Color accentColor, bool active)
    {
        _lastGaugeRatio = ratio;
        _lastGaugeColor = accentColor;
        _lastGaugeActive = active;

        FpsGaugeCanvas.Children.Clear();
        const double cx = 48.0, cy = 48.0, radius = 40.0;
        const double startDeg = 150.0;
        const double totalSweep = 240.0;
        var trackColor = IsLightTheme
            ? Color.FromArgb(0x28, 0x10, 0x18, 0x28)
            : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF);

        // 底轨圆弧
        FpsGaugeCanvas.Children.Add(CreateArcPath(cx, cy, radius, startDeg, totalSweep,
            new SolidColorBrush(trackColor), thickness: 7.5));

        if (!active || ratio <= 0.005) return;

        var sweep = Math.Clamp(ratio, 0.02, 1.0) * totalSweep;
        // 柔和发光外晕
        FpsGaugeCanvas.Children.Add(CreateArcPath(cx, cy, radius, startDeg, sweep,
            new SolidColorBrush(Color.FromArgb(0x38, accentColor.R, accentColor.G, accentColor.B)), thickness: 12.5));
        // 主进度弧
        FpsGaugeCanvas.Children.Add(CreateArcPath(cx, cy, radius, startDeg, sweep,
            new SolidColorBrush(accentColor), thickness: 7.5));
    }

    private static Microsoft.UI.Xaml.Shapes.Path CreateArcPath(
        double cx, double cy, double radius, double startDeg, double sweepDeg, Brush stroke, double thickness)
    {
        var startRad = startDeg * Math.PI / 180.0;
        var endRad = (startDeg + sweepDeg) * Math.PI / 180.0;
        var startPt = new Point(cx + radius * Math.Cos(startRad), cy + radius * Math.Sin(startRad));
        var endPt = new Point(cx + radius * Math.Cos(endRad), cy + radius * Math.Sin(endRad));

        var figure = new PathFigure { StartPoint = startPt, IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new Size(radius, radius),
            IsLargeArc = sweepDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);

        return new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geometry,
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
    }

    private void RenderFrameWave() => RenderFrameWave(_lastWaveHistory, _lastWaveColor, _lastWaveHasData);

    /// <summary>按有效游玩时间绘制历史帧时间曲线。</summary>
    private void RenderFrameWave(double[] historyMs, Color strokeColor, bool hasData)
    {
        _lastWaveHistory = historyMs;
        _lastWaveColor = strokeColor;
        _lastWaveHasData = hasData;

        FrameWaveCanvas.Children.Clear();
        var width = FrameWaveCanvas.ActualWidth;
        var height = FrameWaveCanvas.ActualHeight;
        if (width <= 8 || height <= 8) return;

        if (!hasData || historyMs.Length < 2)
        {
            // 待机态不绘制背景参考虚线，避免穿过居中的提示文案造成视觉杂乱
            return;
        }

        var light = IsLightTheme;
        var guideColor = light ? Color.FromArgb(0x1E, 0x10, 0x18, 0x28) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF);

        // 顶部/中段参考水平辅助线
        foreach (var frac in new[] { 0.35, 0.70 })
        {
            FrameWaveCanvas.Children.Add(new Line
            {
                X1 = 0,
                X2 = width,
                Y1 = height * frac,
                Y2 = height * frac,
                Stroke = new SolidColorBrush(guideColor),
                StrokeThickness = 1,
                StrokeDashArray = [3, 4]
            });
        }

        var maxVal = Math.Max(33.3, historyMs.Max() * 1.18);
        maxVal = Math.Min(maxVal, 120.0);
        const double topPad = 4.0;
        var plotH = Math.Max(10.0, height - topPad - 3.0);

        var linePoints = new PointCollection();
        var areaPoints = new PointCollection { new Point(0, height) };
        var n = historyMs.Length;
        for (var i = 0; i < n; i++)
        {
            var x = width * i / (n - 1);
            var clamped = Math.Clamp(historyMs[i], 0, maxVal);
            // 帧时间越大（卡顿）波峰越高，视觉直观反映帧波动
            var y = topPad + plotH * (1.0 - clamped / maxVal);
            var pt = new Point(x, y);
            linePoints.Add(pt);
            areaPoints.Add(pt);
        }
        areaPoints.Add(new Point(width, height));

        var fillBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(0x52, strokeColor.R, strokeColor.G, strokeColor.B), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(0x04, strokeColor.R, strokeColor.G, strokeColor.B), Offset = 1 }
            }
        };
        FrameWaveCanvas.Children.Add(new Polygon { Points = areaPoints, Fill = fillBrush });

        FrameWaveCanvas.Children.Add(new Polyline
        {
            Points = linePoints,
            Stroke = new SolidColorBrush(strokeColor),
            StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });

        var last = linePoints[^1];
        var pulseDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = new SolidColorBrush(strokeColor)
        };
        Canvas.SetLeft(pulseDot, Math.Clamp(last.X - 3, 0, width - 6));
        Canvas.SetTop(pulseDot, Math.Clamp(last.Y - 3, 0, height - 6));
        FrameWaveCanvas.Children.Add(pulseDot);
    }

    private void RenderCoreTicks()
    {
        CoreSelectionTicks.Children.Clear();
        var width = CoreSelectionTicks.ActualWidth;
        if (width <= 0 || _coreSteps.Length <= 1) return;
        const double inset = 10.0;
        var count = _coreSteps.Length;
        for (var i = 0; i < count; i++)
        {
            var x = inset + (width - 2 * inset) * i / (count - 1);
            var mark = new Border
            {
                Width = 1, Height = 4,
                Background = LauncherPageTheme.MutedInk,
                Opacity = 0.55
            };
            Canvas.SetLeft(mark, x - 0.5);
            CoreSelectionTicks.Children.Add(mark);

            var cores = _coreSteps[i];
            var label = new TextBlock
            {
                Text = cores == 0 ? "自动" : $"{cores}核",
                FontSize = 10,
                Foreground = LauncherPageTheme.MutedInk
            };
            label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(label, Math.Clamp(x - label.DesiredSize.Width / 2, 0, Math.Max(0, width - label.DesiredSize.Width)));
            Canvas.SetTop(label, 6);
            CoreSelectionTicks.Children.Add(label);
        }
    }

    private void RenderModeToggleButton()
    {
        if (IsCustomMode)
        {
            ModeToggleButton.Background = LauncherPageTheme.Accent;
            ModeToggleButton.BorderBrush = LauncherPageTheme.Accent;
            ModeButtonIcon.Glyph = "\uE7FC";
            ModeButtonIcon.Foreground = LauncherPageTheme.OnAccent;
            ModeButtonTitle.Text = "独立配置";
            ModeButtonTitle.Foreground = LauncherPageTheme.OnAccent;
            ModeButtonSubtext.Foreground = LauncherPageTheme.OnAccent;
        }
        else
        {
            ModeToggleButton.Background = LauncherPageTheme.AccentTint;
            ModeToggleButton.BorderBrush = LauncherPageTheme.AccentBorder;
            ModeButtonIcon.Glyph = "\uE770";
            ModeButtonIcon.Foreground = LauncherPageTheme.Accent;
            ModeButtonTitle.Text = "跟随系统";
            ModeButtonTitle.Foreground = LauncherPageTheme.Ink;
            ModeButtonSubtext.Foreground = LauncherPageTheme.MutedInk;
        }
        UpdateDefaultModeStatus();
    }

    private void UpdateDefaultModeStatus()
    {
        ModeButtonSubtext.Text = IsCustomMode
            ? "仅本游戏生效 · 点击切换跟随系统"
            : "同步软件主要参数 · 点击切换独立配置";
    }

    private void FlashModeStatus(string text, bool warn = false)
    {
        ModeButtonSubtext.Text = text;
        if (warn && !IsCustomMode)
            ModeButtonSubtext.Foreground = LauncherPageTheme.Warning;
        else
            ModeButtonSubtext.Foreground = IsCustomMode ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk;

        if (_statusResetTimer is null)
        {
            _statusResetTimer = DispatcherQueue.CreateTimer();
            _statusResetTimer.IsRepeating = false;
            _statusResetTimer.Tick += (_, _) =>
            {
                ModeButtonSubtext.Foreground = IsCustomMode ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk;
                UpdateDefaultModeStatus();
            };
        }
        _statusResetTimer.Interval = TimeSpan.FromMilliseconds(warn ? 3200 : 2200);
        _statusResetTimer.Stop();
        _statusResetTimer.Start();
    }

    private static void PlaySelectSound()
    {
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }
}
