using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace GameLocker;

public sealed partial class AddItemPage
{
    private bool _losslessSyncingUi;

    private void LoadLosslessSettings(LaunchItem item)
    {
        _pendingLosslessPath = item.LosslessPath;
        _pickingLosslessPath = false;
        LosslessPathText.Text = string.IsNullOrWhiteSpace(item.LosslessPath)
            ? "自动检测（Steam 库）" : item.LosslessPath!;

        _losslessSyncingUi = true;
        try
        {
            ReloadLosslessProfiles(item.LosslessProfile);
            LoadLosslessParamsFromXml(CurrentLosslessProfile());
        }
        finally
        {
            _losslessSyncingUi = false;
        }
    }

    private void LoadLosslessParamsFromXml(string? profileTitle)
    {
        var (p, status) = LosslessScalingService.ReadProfileParams(profileTitle);
        ApplyLosslessParamsToUi(p);
        LosslessSyncStatusText.Text = status.Message;
    }

    private void ApplyLosslessParamsToUi(LosslessScalingService.ProfileParams p)
    {
        var prev = _losslessSyncingUi;
        _losslessSyncingUi = true;
        try
        {
            SelectComboByTag(LosslessFgAlgoCombo, p.FrameGeneration);
            SelectComboByTag(LosslessFgModeCombo, p.LsfgMode);
            LosslessFgMultSlider.Value = Math.Clamp(p.LsfgMultiplier, 2, 10);
            LosslessFgTargetSlider.Value = Math.Clamp(p.LsfgTarget, 30, 240);
            LosslessFlowScaleSlider.Value = Math.Clamp(p.FlowScale, 25, 100);
            LosslessFgPerfSwitch.IsOn = p.PerformanceMode;

            SelectComboByTag(LosslessScalingTypeCombo, p.ScalingType);
            SelectComboByTag(LosslessScalingModeCombo, p.ScalingMode);
            LosslessSharpnessSlider.Value = Math.Clamp(p.Sharpness, 0, 10);

            SelectComboByTag(LosslessCaptureApiCombo, p.CaptureApi);
            SelectComboByTag(LosslessSyncModeCombo, p.SyncMode);
            SelectComboByTag(LosslessQueueTargetCombo, Math.Clamp(p.QueueTarget, 0, 2).ToString());
            SelectComboByTag(LosslessMaxLatencyCombo, NormalizeLatencyOption(p.MaxFrameLatency));

            LosslessHdrSwitch.IsOn = p.HdrSupport;
            LosslessGsyncSwitch.IsOn = p.GsyncSupport;
            LosslessDrawFpsSwitch.IsOn = p.DrawFps;
            LosslessClipCursorSwitch.IsOn = p.ClipCursor;
            LosslessMultiDisplaySwitch.IsOn = p.MultiDisplayMode;

            UpdateLosslessSliderLabels();
            UpdateLosslessConditionalPanels();
        }
        finally
        {
            _losslessSyncingUi = prev;
        }
    }

    private LosslessScalingService.ProfileParams ReadLosslessParamsFromUi()
    {
        var maxLatency = int.TryParse(ComboTag(LosslessMaxLatencyCombo, "3"), out var ml) ? ml : 3;
        var queue = int.TryParse(ComboTag(LosslessQueueTargetCombo, "1"), out var qt) ? qt : 1;
        return new LosslessScalingService.ProfileParams(
            FrameGeneration: ComboTag(LosslessFgAlgoCombo, "LSFG4"),
            LsfgMode: ComboTag(LosslessFgModeCombo, "Fixed"),
            LsfgMultiplier: (int)Math.Round(LosslessFgMultSlider.Value),
            LsfgTarget: (int)Math.Round(LosslessFgTargetSlider.Value),
            FlowScale: (int)Math.Round(LosslessFlowScaleSlider.Value),
            PerformanceMode: LosslessFgPerfSwitch.IsOn,
            ScalingType: ComboTag(LosslessScalingTypeCombo, "Off"),
            ScalingMode: ComboTag(LosslessScalingModeCombo, "Auto"),
            Sharpness: (int)Math.Round(LosslessSharpnessSlider.Value),
            CaptureApi: ComboTag(LosslessCaptureApiCombo, "DXGI"),
            SyncMode: ComboTag(LosslessSyncModeCombo, "Default"),
            QueueTarget: queue,
            MaxFrameLatency: maxLatency,
            HdrSupport: LosslessHdrSwitch.IsOn,
            GsyncSupport: LosslessGsyncSwitch.IsOn,
            DrawFps: LosslessDrawFpsSwitch.IsOn,
            ClipCursor: LosslessClipCursorSwitch.IsOn,
            MultiDisplayMode: LosslessMultiDisplaySwitch.IsOn);
    }

    private void SaveLosslessSettings(LaunchItem it)
    {
        it.Size = SelectedSize();
        it.TileColor = SelectedColor();
        it.FrameGenEngine = LosslessScalingService.EngineLsfg;
        it.LosslessPath = string.IsNullOrWhiteSpace(_pendingLosslessPath) ? null : _pendingLosslessPath.Trim();
        var profile = CurrentLosslessProfile();
        it.LosslessProfile = string.IsNullOrWhiteSpace(profile) ? null : profile;
        it.LosslessOptimize = false;
        LosslessScalingService.InvalidateCache();

        var sync = LosslessScalingService.WriteProfileParams(it.LosslessProfile, ReadLosslessParamsFromUi());
        LosslessSyncStatusText.Text = sync.Message;
        if (!sync.Ok) FloatingToastService.Show(sync.Message, warning: true);
    }

    private static string NormalizeLatencyOption(int value) => value switch
    {
        <= 1 => "1",
        2 => "2",
        3 => "3",
        4 => "4",
        <= 7 => "5",
        _ => "10"
    };

    private void UpdateLosslessSliderLabels()
    {
        if (LosslessFgMultValue is not null && LosslessFgMultSlider is not null)
            LosslessFgMultValue.Text = $"×{(int)Math.Round(LosslessFgMultSlider.Value)}";
        if (LosslessFgTargetValue is not null && LosslessFgTargetSlider is not null)
            LosslessFgTargetValue.Text = $"{(int)Math.Round(LosslessFgTargetSlider.Value)} FPS";
        if (LosslessFlowScaleValue is not null && LosslessFlowScaleSlider is not null)
            LosslessFlowScaleValue.Text = $"{(int)Math.Round(LosslessFlowScaleSlider.Value)}%";
        if (LosslessSharpnessValue is not null && LosslessSharpnessSlider is not null)
            LosslessSharpnessValue.Text = $"{(int)Math.Round(LosslessSharpnessSlider.Value)}";
    }

    private void UpdateLosslessConditionalPanels()
    {
        if (LosslessFgAlgoCombo is null || LosslessFgModeCombo is null || LosslessFgMultPanel is null
            || LosslessFgTargetPanel is null || LosslessFlowScaleSlider is null || LosslessFgPerfSwitch is null
            || LosslessScalingTypeCombo is null || LosslessScalingModeCombo is null
            || LosslessSharpnessSlider is null || LosslessSharpnessPanel is null)
            return;

        var fgOff = string.Equals(ComboTag(LosslessFgAlgoCombo, "LSFG4"), "Off", StringComparison.OrdinalIgnoreCase);
        var isAdaptive = string.Equals(ComboTag(LosslessFgModeCombo, "Fixed"), "Adaptive", StringComparison.OrdinalIgnoreCase);
        LosslessFgModeCombo.IsEnabled = !fgOff;
        LosslessFgMultPanel.Visibility = !fgOff && !isAdaptive ? Visibility.Visible : Visibility.Collapsed;
        LosslessFgTargetPanel.Visibility = !fgOff && isAdaptive ? Visibility.Visible : Visibility.Collapsed;
        LosslessFlowScaleSlider.IsEnabled = !fgOff;
        LosslessFgPerfSwitch.IsEnabled = !fgOff;

        var scaleOff = string.Equals(ComboTag(LosslessScalingTypeCombo, "Off"), "Off", StringComparison.OrdinalIgnoreCase);
        LosslessScalingModeCombo.IsEnabled = !scaleOff;
        LosslessSharpnessSlider.IsEnabled = !scaleOff;
        LosslessSharpnessPanel.Opacity = scaleOff ? 0.55 : 1.0;
    }

    private void OnLosslessProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_losslessSyncingUi || !IsLoaded) return;
        LoadLosslessParamsFromXml(CurrentLosslessProfile());
        MarkDirty();
    }

    private void OnLosslessFgOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_losslessSyncingUi || !IsLoaded) return;
        UpdateLosslessConditionalPanels();
        RebuildFormControls();
        if (LosslessSyncStatusText is not null)
            LosslessSyncStatusText.Text = "参数已修改 · 点击保存后自动同步到小黄鸭本体";
        MarkDirty();
    }

    private void OnLosslessScalingTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_losslessSyncingUi || !IsLoaded) return;
        UpdateLosslessConditionalPanels();
        if (LosslessSyncStatusText is not null)
            LosslessSyncStatusText.Text = "参数已修改 · 点击保存后自动同步到小黄鸭本体";
        MarkDirty();
    }

    private void OnLosslessComboDirtyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_losslessSyncingUi || !IsLoaded) return;
        if (LosslessSyncStatusText is not null)
            LosslessSyncStatusText.Text = "参数已修改 · 点击保存后自动同步到小黄鸭本体";
        MarkDirty();
    }

    private void OnLosslessSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateLosslessSliderLabels();
        if (_losslessSyncingUi || !IsLoaded) return;
        if (LosslessSyncStatusText is not null)
            LosslessSyncStatusText.Text = "参数已修改 · 点击保存后自动同步到小黄鸭本体";
        MarkDirty();
    }

    private void OnLosslessParamToggled(object sender, RoutedEventArgs e)
    {
        if (_losslessSyncingUi || !IsLoaded) return;
        if (LosslessSyncStatusText is not null)
            LosslessSyncStatusText.Text = "参数已修改 · 点击保存后自动同步到小黄鸭本体";
        MarkDirty();
    }
}
