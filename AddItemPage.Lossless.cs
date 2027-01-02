using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace GameLocker;

public sealed partial class AddItemPage
{
    private bool _losslessSyncingUi;
    private FrayxelSdkRelease? _pendingFrayxelRelease;
    private bool _frayxelSdkBusy;

    private string SelectedLosslessEngine() =>
        LosslessEngineCombo is null
            ? LosslessScalingService.EngineLsfg
            : LosslessScalingService.NormalizeFrameGenEngine(ComboTag(LosslessEngineCombo, LosslessScalingService.EngineLsfg));

    private bool IsFrayxelEngineSelected() =>
        string.Equals(SelectedLosslessEngine(), LosslessScalingService.EngineFrayxel, StringComparison.OrdinalIgnoreCase);

    private void LoadLosslessSettings(LaunchItem item)
    {
        _pendingLosslessPath = item.LosslessPath;
        _pickingLosslessPath = false;
        LosslessPathText.Text = string.IsNullOrWhiteSpace(item.LosslessPath)
            ? "自动检测（Steam 库）" : item.LosslessPath!;

        _losslessSyncingUi = true;
        try
        {
            SelectComboByTag(LosslessEngineCombo, LosslessScalingService.NormalizeFrameGenEngine(item.FrameGenEngine));
            ReloadLosslessProfiles(item.LosslessProfile);
            LoadLosslessParamsFromXml(CurrentLosslessProfile());
            ApplyFrayxelParamsToUi(item);
            UpdateLosslessEnginePanels();
        }
        finally
        {
            _losslessSyncingUi = false;
        }
    }

    private void ApplyFrayxelParamsToUi(LaunchItem item)
    {
        var prev = _losslessSyncingUi;
        _losslessSyncingUi = true;
        try
        {
            SelectComboByTag(FrayxelQualityCombo, FrayxelProfile.NormalizeQuality(item.FrayxelQuality));
            SelectComboByTag(FrayxelModeCombo, FrayxelProfile.NormalizeMode(item.FrayxelMode));
            FrayxelMultSlider.Value = Math.Clamp(item.FrayxelMultiplier, 2, 6);
            FrayxelTargetSlider.Value = Math.Clamp(item.FrayxelTargetFps, 30, 240);
            FrayxelHdrSwitch.IsOn = item.FrayxelHdr;
            FrayxelTearingSwitch.IsOn = item.FrayxelAllowTearing;
            FrayxelCursorSwitch.IsOn = item.FrayxelCaptureCursor;
            UpdateFrayxelSliderLabels();
            UpdateFrayxelConditionalPanels();
        }
        finally
        {
            _losslessSyncingUi = prev;
        }
    }

    private void LoadLosslessParamsFromXml(string? profileTitle)
    {
        var (p, status) = LosslessScalingService.ReadProfileParams(profileTitle);
        ApplyLosslessParamsToUi(p);
        if (!IsFrayxelEngineSelected())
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
        it.FrameGenEngine = SelectedLosslessEngine();
        it.LosslessPath = string.IsNullOrWhiteSpace(_pendingLosslessPath) ? null : _pendingLosslessPath.Trim();
        var profile = CurrentLosslessProfile();
        it.LosslessProfile = string.IsNullOrWhiteSpace(profile) ? null : profile;
        it.LosslessOptimize = false;

        it.FrayxelQuality = FrayxelProfile.NormalizeQuality(ComboTag(FrayxelQualityCombo, "balanced"));
        it.FrayxelMode = FrayxelProfile.NormalizeMode(ComboTag(FrayxelModeCombo, "fixed"));
        it.FrayxelMultiplier = Math.Clamp((int)Math.Round(FrayxelMultSlider.Value), 2, 6);
        it.FrayxelTargetFps = Math.Clamp((int)Math.Round(FrayxelTargetSlider.Value), 30, 240);
        it.FrayxelHdr = FrayxelHdrSwitch.IsOn;
        it.FrayxelAllowTearing = FrayxelTearingSwitch.IsOn;
        it.FrayxelCaptureCursor = FrayxelCursorSwitch.IsOn;

        LosslessScalingService.InvalidateCache();

        if (string.Equals(it.FrameGenEngine, LosslessScalingService.EngineFrayxel, StringComparison.OrdinalIgnoreCase))
        {
            LosslessSyncStatusText.Text = LosslessScalingService.IsFrayxelInstalled
                ? "已保存 Frayxel 配置 · 下次开启插帧生效"
                : "缺少内置 Frayxel 运行时文件（FrayxelHost.exe / frayxel_gpu.dll）";
            return;
        }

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

    private void UpdateLosslessEnginePanels()
    {
        if (LosslessLsfgSection is null || LosslessFrayxelSection is null) return;
        var isFrayxel = IsFrayxelEngineSelected();
        LosslessLsfgSection.Visibility = isFrayxel ? Visibility.Collapsed : Visibility.Visible;
        LosslessFrayxelSection.Visibility = isFrayxel ? Visibility.Visible : Visibility.Collapsed;
        if (LosslessHeroDuckIcon is not null)
            LosslessHeroDuckIcon.Visibility = isFrayxel ? Visibility.Collapsed : Visibility.Visible;
        if (LosslessHeroFrayxelIcon is not null)
            LosslessHeroFrayxelIcon.Visibility = isFrayxel ? Visibility.Visible : Visibility.Collapsed;
        if (LosslessOpenAppButton is not null)
            LosslessOpenAppButton.Visibility = isFrayxel ? Visibility.Collapsed : Visibility.Visible;
        if (FrayxelSdkUpdateButton is not null)
            FrayxelSdkUpdateButton.Visibility = isFrayxel ? Visibility.Visible : Visibility.Collapsed;

        if (LosslessHeroTitleText is not null)
            LosslessHeroTitleText.Text = isFrayxel ? "Frayxel 帧生成" : "小黄鸭（Lossless Scaling）";
        if (!isFrayxel)
        {
            if (FrayxelSdkRestoreButton is not null) FrayxelSdkRestoreButton.Visibility = Visibility.Collapsed;
            if (FrayxelSdkUpdateStatusText is not null) FrayxelSdkUpdateStatusText.Visibility = Visibility.Collapsed;
            if (LosslessSyncStatusText is not null)
            {
                var (_, status) = LosslessScalingService.ReadProfileParams(CurrentLosslessProfile());
                LosslessSyncStatusText.Text = status.Message;
            }
        }
        UpdateFrayxelConditionalPanels();
        RefreshFrayxelSdkStatus();
        UpdateEditCategoryTabs();
    }

    private void RefreshFrayxelSdkStatus(string? overrideStatus = null)
    {
        if (!IsFrayxelEngineSelected()) return;
        var info = LosslessScalingService.FrayxelSdkUpdates.GetCurrentSdkInfo();
        if (LosslessSyncStatusText is not null)
        {
            if (info is null)
                LosslessSyncStatusText.Text = "运行时缺失（Resources\\Frayxel）";
            else
                LosslessSyncStatusText.Text = info.IsUserUpdated
                    ? $"SDK v{info.Version}（已更新 · 内置 v{info.BuiltInVersion}）"
                    : $"SDK v{info.Version}（内置）· 运行时就绪";
        }

        if (FrayxelSdkUpdateStatusText is not null)
        {
            string? note = overrideStatus;
            if (note is null && info is not null && _pendingFrayxelRelease is { } pending && pending.Version > info.Version)
                note = $"发现新版 v{pending.Version}（{pending.Size / 1024.0 / 1024.0:0.00} MB），点击右上角即可下载并校验激活";
            FrayxelSdkUpdateStatusText.Text = note ?? "";
            FrayxelSdkUpdateStatusText.Visibility = string.IsNullOrWhiteSpace(note) ? Visibility.Collapsed : Visibility.Visible;
        }

        if (FrayxelSdkRestoreButton is not null)
        {
            var prevVis = FrayxelSdkRestoreButton.Visibility;
            FrayxelSdkRestoreButton.Visibility = info is { IsUserUpdated: true } ? Visibility.Visible : Visibility.Collapsed;
            if (prevVis != FrayxelSdkRestoreButton.Visibility) RebuildFormControls();
        }
        if (FrayxelSdkUpdateButtonText is not null && !_frayxelSdkBusy)
        {
            FrayxelSdkUpdateButtonText.Text = info is not null && _pendingFrayxelRelease is { } rel && rel.Version > info.Version
                ? $"更新 v{rel.Version}"
                : "检查更新";
        }
    }

    private async void OnFrayxelSdkUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_frayxelSdkBusy) return;
        _frayxelSdkBusy = true;
        if (FrayxelSdkUpdateButton is not null) FrayxelSdkUpdateButton.IsEnabled = false;
        if (FrayxelSdkRestoreButton is not null) FrayxelSdkRestoreButton.IsEnabled = false;
        try
        {
            var current = LosslessScalingService.FrayxelSdkUpdates.GetCurrentSdkInfo();
            if (_pendingFrayxelRelease is { } pending && (current is null || pending.Version > current.Version))
            {
                if (FrayxelSdkUpdateButtonText is not null) FrayxelSdkUpdateButtonText.Text = "正在更新…";
                RefreshFrayxelSdkStatus($"正在下载 Frayxel SDK v{pending.Version}…");
                var installed = await LosslessScalingService.FrayxelSdkUpdates.InstallAsync(
                    pending,
                    (done, total) => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (FrayxelSdkUpdateStatusText is null) return;
                        FrayxelSdkUpdateStatusText.Text = total is > 0
                            ? $"正在下载 v{pending.Version}… {done * 100 / total}%（校验 SHA-256 与 ABI 中）"
                            : $"正在下载 v{pending.Version}… {done / 1024.0:0} KB";
                    }));
                _pendingFrayxelRelease = null;
                RefreshFrayxelSdkStatus($"已更新并激活 v{installed.Version}（下次开启 Frayxel 插帧立即生效）");
                if (LosslessSyncStatusText is not null && IsFrayxelEngineSelected())
                    LosslessSyncStatusText.Text = $"内置 Frayxel 已就绪（当前 SDK v{installed.Version}）";
                FloatingToastService.Show($"Frayxel SDK 已更新至 v{installed.Version}");
                return;
            }

            if (FrayxelSdkUpdateButtonText is not null) FrayxelSdkUpdateButtonText.Text = "检查中…";
            RefreshFrayxelSdkStatus("正在查询 GitHub 上游仓库最新版本…");
            var latest = await LosslessScalingService.FrayxelSdkUpdates.CheckLatestAsync();
            var curVer = current?.Version ?? new Version(0, 0, 0);
            if (latest.Version > curVer)
            {
                _pendingFrayxelRelease = latest;
                RefreshFrayxelSdkStatus($"发现新版 v{latest.Version}（{latest.Size / 1024.0 / 1024.0:0.00} MB），再次点击即可下载校验并启用");
                FloatingToastService.Show($"发现 Frayxel SDK 新版本 v{latest.Version}");
            }
            else
            {
                _pendingFrayxelRelease = null;
                RefreshFrayxelSdkStatus($"当前已是最新正式版（上游最新：v{latest.Version}）");
            }
        }
        catch (Exception ex)
        {
            RefreshFrayxelSdkStatus($"更新失败：{ex.Message}");
            FloatingToastService.Show($"Frayxel SDK 检查/更新失败：{ex.Message}", warning: true);
        }
        finally
        {
            _frayxelSdkBusy = false;
            if (FrayxelSdkUpdateButton is not null) FrayxelSdkUpdateButton.IsEnabled = true;
            if (FrayxelSdkRestoreButton is not null) FrayxelSdkRestoreButton.IsEnabled = true;
            var keepNote = FrayxelSdkUpdateStatusText?.Visibility == Visibility.Visible ? FrayxelSdkUpdateStatusText.Text : null;
            RefreshFrayxelSdkStatus(keepNote);
        }
    }

    private void OnFrayxelSdkRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_frayxelSdkBusy) return;
        _pendingFrayxelRelease = null;
        var info = LosslessScalingService.FrayxelSdkUpdates.RestoreBuiltIn();
        RefreshFrayxelSdkStatus(info is not null
            ? $"已恢复内置版本 v{info.Version}（下次开启插帧生效）"
            : "已清除在线更新缓存");
        FloatingToastService.Show("已恢复使用内置 Frayxel SDK");
    }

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

    private void UpdateFrayxelSliderLabels()
    {
        if (FrayxelMultValue is not null && FrayxelMultSlider is not null)
            FrayxelMultValue.Text = $"×{(int)Math.Round(FrayxelMultSlider.Value)}";
        if (FrayxelTargetValue is not null && FrayxelTargetSlider is not null)
            FrayxelTargetValue.Text = $"{(int)Math.Round(FrayxelTargetSlider.Value)} FPS";
    }

    private void UpdateFrayxelConditionalPanels()
    {
        if (FrayxelModeCombo is null || FrayxelMultPanel is null || FrayxelTargetPanel is null) return;
        var isAdaptive = string.Equals(ComboTag(FrayxelModeCombo, "fixed"), "adaptive", StringComparison.OrdinalIgnoreCase);
        FrayxelMultPanel.Visibility = isAdaptive ? Visibility.Collapsed : Visibility.Visible;
        FrayxelTargetPanel.Visibility = isAdaptive ? Visibility.Visible : Visibility.Collapsed;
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

    private void OnLosslessEngineChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_losslessSyncingUi || !IsLoaded) return;
        UpdateLosslessEnginePanels();
        LayoutWidgetSettings(ActualWidth);
        RebuildFormControls();
        UpdateAppearancePreview();
        MarkDirty();
    }

    private void OnFrayxelOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_losslessSyncingUi || !IsLoaded) return;
        UpdateFrayxelConditionalPanels();
        RebuildFormControls();
        if (LosslessSyncStatusText is not null)
            LosslessSyncStatusText.Text = "Frayxel 参数已修改 · 点击保存生效";
        MarkDirty();
    }

    private void OnFrayxelSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateFrayxelSliderLabels();
        if (_losslessSyncingUi || !IsLoaded) return;
        if (LosslessSyncStatusText is not null)
            LosslessSyncStatusText.Text = "Frayxel 参数已修改 · 点击保存生效";
        MarkDirty();
    }

    private void OnFrayxelParamToggled(object sender, RoutedEventArgs e)
    {
        if (_losslessSyncingUi || !IsLoaded) return;
        if (LosslessSyncStatusText is not null)
            LosslessSyncStatusText.Text = "Frayxel 参数已修改 · 点击保存生效";
        MarkDirty();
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
