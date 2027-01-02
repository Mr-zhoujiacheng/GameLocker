using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private bool _displayLosslessSettingsOpen;
    private CancellationTokenSource? _displayLosslessSaveCts;
    private readonly SemaphoreSlim _displayLosslessWriteGate = new(1, 1);
    private int _displayLosslessWriteSeq;

    private void ResetDisplayViewState()
    {
        FlushPendingDisplayProfileSave();
        _displayLosslessSettingsOpen = false;
        _displayRebuildQueued = false;
        _displaySliderSteppers.Clear();

        var prevSync = Interlocked.Exchange(ref _displaySyncCts, null);
        if (prevSync is not null)
        {
            try { prevSync.Cancel(); }
            catch { }
            finally { prevSync.Dispose(); }
        }

        var prevSave = Interlocked.Exchange(ref _displayLosslessSaveCts, null);
        if (prevSave is not null)
        {
            try { prevSave.Cancel(); }
            catch { }
            finally { prevSave.Dispose(); }
        }
    }

    private void OpenDisplayLosslessSettings()
    {
        if (_game is null || _displayLosslessSettingsOpen) return;
        _displayLosslessSettingsOpen = true;
        ScheduleRebuildDisplaySectionOnly(focusContent: true, resetScroll: true);
    }

    private void CloseDisplayLosslessSettings(bool deferRebuild = false)
    {
        if (!_displayLosslessSettingsOpen) return;
        _displayLosslessSettingsOpen = false;
        if (deferRebuild)
            ScheduleRebuildDisplaySectionOnly(focusContent: true, resetScroll: true);
        else
            RebuildDisplaySectionOnly(focusContent: true, resetScroll: true);
    }

    private void InvalidateDisplayNavRows()
    {
        var idx = FindDetailSectionIndex(GameLibraryCardIds.Display);
        if (idx >= 0 && idx < _detailSections.Length)
            _detailSections[idx].CachedNavRows = null;
    }

    private static void SelectLosslessComboByTag(ComboBox combo, string? tag)
    {
        var target = tag ?? "";
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem { Tag: string t }
                && string.Equals(t, target, StringComparison.OrdinalIgnoreCase))
            {
                if (combo.SelectedIndex != i) combo.SelectedIndex = i;
                return;
            }
        }
        if (combo.Items.Count > 0 && combo.SelectedIndex != 0)
            combo.SelectedIndex = 0;
    }

    private static string LatencyTagFor(int maxFrameLatency) => maxFrameLatency switch
    {
        <= 1 => "1",
        2 => "2",
        3 => "3",
        4 => "4",
        <= 7 => "5",
        _ => "10"
    };

    private Control BuildDisplayLosslessSettingsPage(StackPanel host, GameLibraryEntry game)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var btnRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var tileRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 9));

        var widget = ConfigService.FindLosslessWidget() ?? new LaunchItem
        {
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.LosslessScaling,
            Name = "小黄鸭"
        };
        var currentEngine = LosslessScalingService.NormalizeFrameGenEngine(widget.FrameGenEngine);
        var currentPath = widget.LosslessPath ?? "";
        var currentProfile = widget.LosslessProfile ?? "";
        var currentFrayxel = LosslessScalingService.BuildFrayxelProfile(widget);
        var (currentParams, syncStatus) = LosslessScalingService.ReadProfileParams(currentProfile);
        var profiles = LosslessScalingService.ReadProfiles();
        var duckColor = Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24);
        var suppressControlEvents = false;
        var profileLoadSeq = 0;

        // =====================================================================
        // 1) 顶部栏：返回画面 + 标题 + 打开本体
        // =====================================================================
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var backBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 40,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uE72B", FontSize = 13, Foreground = LauncherPageTheme.Ink },
                    new TextBlock { Text = "返回", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink }
                }
            }
        };
        AutomationProperties.SetName(backBtn, "返回画面卡片");
        backBtn.Click += (_, _) => CloseDisplayLosslessSettings(deferRebuild: true);
        topRow.Children.Add(backBtn);

        var statusText = new TextBlock
        {
            Text = string.Equals(currentEngine, LosslessScalingService.EngineFrayxel, StringComparison.OrdinalIgnoreCase)
                ? (LosslessScalingService.IsFrayxelInstalled ? "内置 Frayxel 运行时已就绪（D3D11 + WGC + HDR）" : "缺少内置 Frayxel 运行时文件")
                : syncStatus.Message,
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var headerIconHost = new ContentControl
        {
            Content = string.Equals(currentEngine, LosslessScalingService.EngineFrayxel, StringComparison.OrdinalIgnoreCase)
                ? CreateFrayxelIcon(20)
                : CreateLosslessDuckIcon(19),
            VerticalAlignment = VerticalAlignment.Center
        };
        var headerTitleText = new TextBlock
        {
            Text = string.Equals(currentEngine, LosslessScalingService.EngineFrayxel, StringComparison.OrdinalIgnoreCase)
                ? "Frayxel 参数设置"
                : "小黄鸭参数设置",
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center
        };
        var headerTitle = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    Children =
                    {
                        headerIconHost,
                        headerTitleText
                    }
                },
                statusText
            }
        };
        Grid.SetColumn(headerTitle, 1);
        topRow.Children.Add(headerTitle);

        var openAppBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 40,
            Padding = new Thickness(11, 0, 11, 0),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE8A7", FontSize = 12.5, Foreground = LauncherPageTheme.Ink },
                    new TextBlock { Text = "打开本体", FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = LauncherPageTheme.Ink }
                }
            }
        };
        AutomationProperties.SetName(openAppBtn, "打开小黄鸭主程序");
        openAppBtn.Click += async (_, _) =>
        {
            var draft = (ConfigService.FindLosslessWidget() ?? widget).Clone();
            draft.LosslessPath = string.IsNullOrWhiteSpace(currentPath) ? null : currentPath.Trim();
            statusText.Text = "正在打开小黄鸭…";
            var ok = await LosslessScalingService.OpenAsync(draft);
            if (!_displayLosslessSettingsOpen || _game?.Id != game.Id) return;
            statusText.Text = ok ? "已打开小黄鸭" : "未检测到小黄鸭，请先在下方指定程序路径";
            SetStatus(statusText.Text);
        };
        Grid.SetColumn(openAppBtn, 2);
        topRow.Children.Add(openAppBtn);
        host.Children.Add(topRow);

        // =====================================================================
        // 1.5) 帧生成引擎选择（小黄鸭 LSFG / 内置 Frayxel）
        // =====================================================================
        var lsfgHost = new StackPanel { Spacing = 10 };
        var frayxelHost = new StackPanel { Spacing = 10 };

        void ApplyEngineVisibility()
        {
            var isFx = string.Equals(currentEngine, LosslessScalingService.EngineFrayxel, StringComparison.OrdinalIgnoreCase);
            lsfgHost.Visibility = isFx ? Visibility.Collapsed : Visibility.Visible;
            frayxelHost.Visibility = isFx ? Visibility.Visible : Visibility.Collapsed;
            openAppBtn.Visibility = isFx ? Visibility.Collapsed : Visibility.Visible;
            headerIconHost.Content = isFx ? CreateFrayxelIcon(20) : CreateLosslessDuckIcon(19);
            headerTitleText.Text = isFx ? "Frayxel 参数设置" : "小黄鸭参数设置";
            statusText.Text = isFx
                ? (LosslessScalingService.IsFrayxelInstalled ? "内置 Frayxel 运行时已就绪（D3D11 + WGC + HDR）" : "缺少内置 Frayxel 运行时文件")
                : syncStatus.Message;
        }

        void SaveFrayxelProfile(FrayxelProfile next)
        {
            currentFrayxel = next.Normalized();
            var snap = currentFrayxel;
            statusText.Text = "已保存 Frayxel 参数 · 下次开启插帧生效";
            _ = Task.Run(() =>
            {
                ConfigService.UpdateLosslessWidget(it =>
                {
                    it.FrameGenEngine = LosslessScalingService.EngineFrayxel;
                    it.FrayxelQuality = snap.Quality;
                    it.FrayxelMode = snap.Mode;
                    it.FrayxelMultiplier = snap.Multiplier;
                    it.FrayxelTargetFps = snap.TargetFps;
                    it.FrayxelHdr = snap.Hdr;
                    it.FrayxelAllowTearing = snap.AllowTearing;
                    it.FrayxelCaptureCursor = snap.CaptureCursor;
                });
            });
        }

        var engineStack = new StackPanel { Spacing = 8 };
        engineStack.Children.Add(BuildLosslessSubCardTitle("帧生成引擎", "\uE950"));
        var engineRow = BuildLosslessCombo("当前引擎",
        [
            (LosslessScalingService.EngineLsfg, "小黄鸭（Lossless Scaling · LSFG）"),
            (LosslessScalingService.EngineFrayxel, "Frayxel（内置开源光流 · 2×–6× / HDR）")
        ], currentEngine, tag =>
        {
            if (suppressControlEvents) return;
            currentEngine = LosslessScalingService.NormalizeFrameGenEngine(tag);
            _displayLosslessInstalledCache = null;
            ApplyEngineVisibility();
            InvalidateDisplayNavRows();
            var engineSnap = currentEngine;
            _ = Task.Run(() =>
            {
                ConfigService.UpdateLosslessWidget(it => it.FrameGenEngine = engineSnap);
            });
        }, out _);
        engineStack.Children.Add(engineRow);
        host.Children.Add(CreateDetailCard(engineStack));
        host.Children.Add(lsfgHost);
        host.Children.Add(frayxelHost);

        // ---- Frayxel SDK 内核版本与在线检查更新 ----
        var fxSdkStack = new StackPanel { Spacing = 8 };
        fxSdkStack.Children.Add(BuildLosslessSubCardTitle("Frayxel SDK 内核", "\uE896"));

        var fxSdkVerText = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        };
        var fxSdkHintText = new TextBlock
        {
            FontSize = 11.2,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        };
        FrayxelSdkRelease? pendingFxRelease = null;
        var fxSdkBusy = false;

        var fxSdkUpdateBtnText = new TextBlock
        {
            Text = "检查更新",
            FontSize = 12.5,
            Foreground = LauncherPageTheme.Ink
        };
        var fxSdkUpdateBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE896", FontSize = 12.5, Foreground = LauncherPageTheme.Ink },
                    fxSdkUpdateBtnText
                }
            }
        };
        AutomationProperties.SetName(fxSdkUpdateBtn, "检查或更新 Frayxel SDK");

        var fxSdkRestoreBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 36,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE777", FontSize = 12, Foreground = LauncherPageTheme.Ink },
                    new TextBlock { Text = "恢复内置", FontSize = 12, Foreground = LauncherPageTheme.Ink }
                }
            }
        };
        AutomationProperties.SetName(fxSdkRestoreBtn, "恢复内置 Frayxel SDK");

        void RefreshFxSdkCard(string? hintOverride = null)
        {
            var info = LosslessScalingService.FrayxelSdkUpdates.GetCurrentSdkInfo();
            if (info is null)
            {
                fxSdkVerText.Text = "当前版本：运行时缺失";
                fxSdkHintText.Text = hintOverride ?? "未检测到内置 Resources\\Frayxel\\frayxel_gpu.dll";
                fxSdkRestoreBtn.Visibility = Visibility.Collapsed;
                return;
            }
            fxSdkVerText.Text = info.IsUserUpdated
                ? $"当前版本：v{info.Version}（已在线更新 · 内置 v{info.BuiltInVersion}）"
                : $"当前版本：v{info.Version}（内置）";
            fxSdkHintText.Text = hintOverride
                ?? (pendingFxRelease is { } rel && rel.Version > info.Version
                    ? $"发现新版 v{rel.Version}（{rel.Size / 1024.0 / 1024.0:0.00} MB），点击更新自动校验 SHA-256 与 ABI"
                    : "支持从上游 GitHub 在线校验 SHA-256 与 ABI V2 后安全更新");
            var prevRestoreVis = fxSdkRestoreBtn.Visibility;
            fxSdkRestoreBtn.Visibility = info.IsUserUpdated ? Visibility.Visible : Visibility.Collapsed;
            if (prevRestoreVis != fxSdkRestoreBtn.Visibility) InvalidateDisplayNavRows();
            if (!fxSdkBusy)
            {
                fxSdkUpdateBtnText.Text = pendingFxRelease is { } r && r.Version > info.Version
                    ? $"更新到 v{r.Version}"
                    : "检查更新";
            }
        }

        fxSdkUpdateBtn.Click += async (_, _) =>
        {
            if (fxSdkBusy) return;
            fxSdkBusy = true;
            fxSdkUpdateBtn.IsEnabled = false;
            fxSdkRestoreBtn.IsEnabled = false;
            try
            {
                var current = LosslessScalingService.FrayxelSdkUpdates.GetCurrentSdkInfo();
                if (pendingFxRelease is { } rel && (current is null || rel.Version > current.Version))
                {
                    fxSdkUpdateBtnText.Text = "正在更新…";
                    RefreshFxSdkCard($"正在下载 Frayxel SDK v{rel.Version}…");
                    var installed = await LosslessScalingService.FrayxelSdkUpdates.InstallAsync(
                        rel,
                        (done, total) => DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!_displayLosslessSettingsOpen || _game?.Id != game.Id) return;
                            fxSdkHintText.Text = total is > 0
                                ? $"正在下载 v{rel.Version}… {done * 100 / total}%"
                                : $"正在下载 v{rel.Version}… {done / 1024.0:0} KB";
                        }));
                    pendingFxRelease = null;
                    if (_displayLosslessSettingsOpen && _game?.Id == game.Id)
                    {
                        RefreshFxSdkCard($"已更新至 v{installed.Version}（下次开启 Frayxel 立即生效）");
                        statusText.Text = $"Frayxel SDK 已更新至 v{installed.Version}";
                        SetStatus(statusText.Text);
                    }
                    return;
                }

                fxSdkUpdateBtnText.Text = "检查中…";
                RefreshFxSdkCard("正在查询 GitHub 上游最新版本…");
                var latest = await LosslessScalingService.FrayxelSdkUpdates.CheckLatestAsync();
                if (!_displayLosslessSettingsOpen || _game?.Id != game.Id) return;
                var curVer = current?.Version ?? new Version(0, 0, 0);
                if (latest.Version > curVer)
                {
                    pendingFxRelease = latest;
                    RefreshFxSdkCard($"发现新版 v{latest.Version}（{latest.Size / 1024.0 / 1024.0:0.00} MB），再次点击即可下载校验并启用");
                    SetStatus($"发现 Frayxel SDK v{latest.Version}");
                }
                else
                {
                    pendingFxRelease = null;
                    RefreshFxSdkCard($"当前已是最新正式版（上游最新：v{latest.Version}）");
                }
            }
            catch (Exception ex)
            {
                if (_displayLosslessSettingsOpen && _game?.Id == game.Id)
                {
                    RefreshFxSdkCard($"检查/更新失败：{ex.Message}");
                    SetStatus($"Frayxel SDK 更新失败：{ex.Message}");
                }
            }
            finally
            {
                fxSdkBusy = false;
                if (_displayLosslessSettingsOpen && _game?.Id == game.Id)
                {
                    fxSdkUpdateBtn.IsEnabled = true;
                    fxSdkRestoreBtn.IsEnabled = true;
                    RefreshFxSdkCard(fxSdkHintText.Text);
                }
            }
        };

        fxSdkRestoreBtn.Click += (_, _) =>
        {
            if (fxSdkBusy) return;
            pendingFxRelease = null;
            var info = LosslessScalingService.FrayxelSdkUpdates.RestoreBuiltIn();
            RefreshFxSdkCard(info is not null ? $"已恢复内置版本 v{info.Version}" : "已清除在线更新缓存");
            SetStatus("已恢复使用内置 Frayxel SDK");
        };

        var fxSdkBtnRow = new Grid { ColumnSpacing = 8 };
        fxSdkBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fxSdkBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fxSdkBtnRow.Children.Add(fxSdkUpdateBtn);
        Grid.SetColumn(fxSdkRestoreBtn, 1);
        fxSdkBtnRow.Children.Add(fxSdkRestoreBtn);

        fxSdkStack.Children.Add(fxSdkVerText);
        fxSdkStack.Children.Add(fxSdkHintText);
        fxSdkStack.Children.Add(fxSdkBtnRow);
        RefreshFxSdkCard();
        frayxelHost.Children.Add(CreateDetailCard(fxSdkStack));

        // ---- Frayxel 专属参数卡片 ----
        var fxFgStack = new StackPanel { Spacing = 10 };
        fxFgStack.Children.Add(BuildLosslessSubCardTitle("Frayxel 帧生成参数", "\uE945"));

        var fxIsAdaptive = string.Equals(currentFrayxel.Mode, "adaptive", StringComparison.OrdinalIgnoreCase);
        Border fxMultTile = null!;
        Border fxTargetTile = null!;

        var fxQualityRow = BuildLosslessCombo("合成档位",
        [
            ("standard", "标准（画质优先）"),
            ("balanced", "平衡（推荐 · 降显存带宽）"),
            ("performance", "性能（半分辨率 · 掌机推荐）")
        ], currentFrayxel.Quality, tag =>
        {
            if (suppressControlEvents) return;
            SaveFrayxelProfile(currentFrayxel with { Quality = tag });
        }, out _);

        var fxModeRow = BuildLosslessCombo("生成模式",
        [
            ("fixed", "固定倍率（2×～6×）"),
            ("adaptive", "自适应目标帧率（Adaptive）")
        ], currentFrayxel.Mode, tag =>
        {
            if (suppressControlEvents) return;
            var nextAdaptive = string.Equals(tag, "adaptive", StringComparison.OrdinalIgnoreCase);
            fxMultTile.Visibility = nextAdaptive ? Visibility.Collapsed : Visibility.Visible;
            fxTargetTile.Visibility = nextAdaptive ? Visibility.Visible : Visibility.Collapsed;
            SaveFrayxelProfile(currentFrayxel with { Mode = tag });
            InvalidateDisplayNavRows();
        }, out _);
        fxFgStack.Children.Add(BuildTwoColGrid(fxQualityRow, fxModeRow));

        fxMultTile = BuildLosslessSliderTile("帧率倍率", 2, 6, 1, currentFrayxel.Multiplier, v => $"×{v}", true, tileRadius, v =>
        {
            if (suppressControlEvents) return;
            SaveFrayxelProfile(currentFrayxel with { Multiplier = v });
        }, out _, out _);
        fxMultTile.Visibility = fxIsAdaptive ? Visibility.Collapsed : Visibility.Visible;

        fxTargetTile = BuildLosslessSliderTile("目标帧率", 30, 240, 5, currentFrayxel.TargetFps, v => $"{v} FPS", true, tileRadius, v =>
        {
            if (suppressControlEvents) return;
            SaveFrayxelProfile(currentFrayxel with { TargetFps = v });
        }, out _, out _);
        fxTargetTile.Visibility = fxIsAdaptive ? Visibility.Visible : Visibility.Collapsed;

        var fxRateHost = new Grid();
        fxRateHost.Children.Add(fxMultTile);
        fxRateHost.Children.Add(fxTargetTile);
        fxFgStack.Children.Add(fxRateHost);
        frayxelHost.Children.Add(CreateDetailCard(fxFgStack));

        var fxFlagsStack = new StackPanel { Spacing = 10 };
        fxFlagsStack.Children.Add(BuildLosslessSubCardTitle("显示与 HDR 选项", "\uE7F4"));
        var fxHdrTile = BuildLosslessSwitchTile("HDR 支持（scRGB）", "系统开启 HDR 时自动启用 FP16 scRGB 链路",
            currentFrayxel.Hdr, true, tileRadius, on =>
            {
                if (suppressControlEvents) return;
                SaveFrayxelProfile(currentFrayxel with { Hdr = on });
            }, out _);
        var fxTearingTile = BuildLosslessSwitchTile("VRR / 允许撕裂", "降低输出延迟，兼容可变刷新率",
            currentFrayxel.AllowTearing, true, tileRadius, on =>
            {
                if (suppressControlEvents) return;
                SaveFrayxelProfile(currentFrayxel with { AllowTearing = on });
            }, out _);
        fxFlagsStack.Children.Add(BuildTwoColGrid(fxHdrTile, fxTearingTile));

        var fxCursorTile = BuildLosslessSwitchTile("捕获鼠标光标", "在覆盖层显示系统指针，避免游戏内菜单看不到鼠标",
            currentFrayxel.CaptureCursor, true, tileRadius, on =>
            {
                if (suppressControlEvents) return;
                SaveFrayxelProfile(currentFrayxel with { CaptureCursor = on });
            }, out _);
        fxFlagsStack.Children.Add(fxCursorTile);
        frayxelHost.Children.Add(CreateDetailCard(fxFlagsStack));
        ApplyEngineVisibility();

        void CommitParams(LosslessScalingService.ProfileParams next, bool debounce, bool allowWhenClosed = false)
        {
            currentParams = next;
            var profileSnapshot = currentProfile;
            var writeSeq = ++_displayLosslessWriteSeq;

            var cts = allowWhenClosed ? null : new CancellationTokenSource();
            var token = cts?.Token ?? CancellationToken.None;
            var prev = Interlocked.Exchange(ref _displayLosslessSaveCts, cts);
            if (prev is not null)
            {
                try { prev.Cancel(); }
                catch { }
                finally { prev.Dispose(); }
            }

            if (_displayLosslessSettingsOpen)
                statusText.Text = "正在同步到小黄鸭本体…";

            _ = Task.Run(async () =>
            {
                try
                {
                    if (debounce && !allowWhenClosed)
                        await Task.Delay(180, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) return;

                    await _displayLosslessWriteGate.WaitAsync().ConfigureAwait(false);
                    LosslessScalingService.SettingsSyncResult res;
                    try
                    {
                        if (token.IsCancellationRequested) return;
                        res = LosslessScalingService.WriteProfileParams(profileSnapshot, next);
                    }
                    finally
                    {
                        _displayLosslessWriteGate.Release();
                    }

                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (writeSeq != _displayLosslessWriteSeq || _game?.Id != game.Id) return;
                        if (_displayLosslessSettingsOpen && !token.IsCancellationRequested)
                            statusText.Text = res.Message;
                        if (!res.Ok) SetStatus(res.Message);
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    DebugLog.Write($"[小黄鸭] 写入配置失败：{ex.Message}");
                }
            });
        }

        // =====================================================================
        // 2) 程序路径与同步配置
        // =====================================================================
        var pathStack = new StackPanel { Spacing = 10 };
        pathStack.Children.Add(BuildLosslessSubCardTitle("程序路径与同步配置", "\uE8E5"));

        var pathValueText = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(currentPath) ? currentPath : "正在检测 LosslessScaling.exe…",
            FontSize = 11.2,
            Foreground = LauncherPageTheme.MutedInk,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (string.IsNullOrWhiteSpace(currentPath))
        {
            var widgetSnapshot = widget.Clone();
            _ = Task.Run(() => LosslessScalingService.DetectExe(widgetSnapshot)).ContinueWith(t =>
            {
                var found = t.IsCompletedSuccessfully ? t.Result : null;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_displayLosslessSettingsOpen || _game?.Id != game.Id || !string.IsNullOrWhiteSpace(currentPath))
                        return;
                    pathValueText.Text = found is not null
                        ? $"自动检测：{found}"
                        : "未检测到 LosslessScaling.exe，请手动选择";
                    if (!string.IsNullOrWhiteSpace(found))
                        ToolTipService.SetToolTip(pathValueText, found);
                });
            });
        }
        var pathStripGrid = new Grid { ColumnSpacing = 7 };
        pathStripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathStripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var pathFolderIcon = new FontIcon
        {
            Glyph = "\uE8B7",
            FontSize = 12,
            Foreground = new SolidColorBrush(LauncherPageTheme.ReadableColor(duckColor)),
            VerticalAlignment = VerticalAlignment.Center
        };
        pathStripGrid.Children.Add(pathFolderIcon);
        Grid.SetColumn(pathValueText, 1);
        pathValueText.MaxLines = 1;
        pathStripGrid.Children.Add(pathValueText);
        if (!string.IsNullOrWhiteSpace(currentPath))
            ToolTipService.SetToolTip(pathValueText, currentPath);

        var pathDisplayStrip = new Border
        {
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = tileRadius,
            Padding = new Thickness(10, 7, 10, 7),
            Child = pathStripGrid
        };
        pathStack.Children.Add(pathDisplayStrip);

        var pathBtnRow = new Grid { ColumnSpacing = 8 };
        pathBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var pickExeBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE8E5", FontSize = 12.5, Foreground = LauncherPageTheme.Ink },
                    new TextBlock { Text = "选择 LosslessScaling.exe", FontSize = 12.5, Foreground = LauncherPageTheme.Ink }
                }
            }
        };
        AutomationProperties.SetName(pickExeBtn, "选择小黄鸭程序路径");
        pickExeBtn.Click += async (_, _) =>
        {
            try
            {
                var file = await Picker(".exe").PickSingleFileAsync();
                if (file is null || !_displayLosslessSettingsOpen || _game?.Id != game.Id) return;
                currentPath = file.Path;
                var pickedPath = currentPath;
                pathValueText.Text = pickedPath;
                _displayLosslessInstalledCache = null;
                await Task.Run(() =>
                {
                    ConfigService.UpdateLosslessWidget(it =>
                    {
                        it.FrameGenEngine = LosslessScalingService.EngineLsfg;
                        it.LosslessPath = pickedPath;
                    });
                    LosslessScalingService.InvalidateCache();
                });
                if (_displayLosslessSettingsOpen && _game?.Id == game.Id)
                    SetStatus("已保存小黄鸭程序路径");
            }
            catch (Exception ex)
            {
                if (_displayLosslessSettingsOpen && _game?.Id == game.Id)
                    SetStatus($"选择程序失败：{ex.Message}");
            }
        };
        pathBtnRow.Children.Add(pickExeBtn);

        var autoDetectBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 36,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE72C", FontSize = 12, Foreground = LauncherPageTheme.Ink },
                    new TextBlock { Text = "自动检测", FontSize = 12, Foreground = LauncherPageTheme.Ink }
                }
            }
        };
        AutomationProperties.SetName(autoDetectBtn, "恢复自动检测小黄鸭路径");
        autoDetectBtn.Click += async (_, _) =>
        {
            currentPath = "";
            _displayLosslessInstalledCache = null;
            pathValueText.Text = "正在自动检测…";
            var found = await Task.Run(() =>
            {
                var saved = ConfigService.UpdateLosslessWidget(it =>
                {
                    it.FrameGenEngine = LosslessScalingService.EngineLsfg;
                    it.LosslessPath = null;
                });
                LosslessScalingService.InvalidateCache();
                return LosslessScalingService.DetectExe(saved);
            });
            if (!_displayLosslessSettingsOpen || _game?.Id != game.Id) return;
            _displayLosslessInstalledCache = found is not null;
            pathValueText.Text = found is not null ? $"自动检测：{found}" : "未在 Steam 库检测到小黄鸭，请手动选择";
            SetStatus(found is not null ? "已自动检测到小黄鸭" : "未检测到小黄鸭");
        };
        Grid.SetColumn(autoDetectBtn, 1);
        pathBtnRow.Children.Add(autoDetectBtn);
        pathStack.Children.Add(pathBtnRow);

        var profileOptions = new List<(string Tag, string Label)> { ("", "默认配置（跟随本体默认）") };
        foreach (var pr in profiles)
        {
            var file = string.IsNullOrWhiteSpace(pr.Path) ? "" : Path.GetFileName(pr.Path.Replace('/', '\\'));
            profileOptions.Add((pr.Title, file.Length == 0 ? pr.Title : $"{pr.Title}（{file}）"));
        }
        if (!string.IsNullOrWhiteSpace(currentProfile)
            && !profileOptions.Any(o => string.Equals(o.Tag, currentProfile, StringComparison.OrdinalIgnoreCase)))
        {
            profileOptions.Add((currentProfile, $"{currentProfile}（已不存在）"));
        }

        Action<LosslessScalingService.ProfileParams>? applyAllParamsRef = null;
        Action? applyDependentStatesRef = null;

        var profileComboRow = BuildLosslessCombo("同步配置（Game Profile）", profileOptions, currentProfile, selected =>
        {
            if (suppressControlEvents) return;
            currentProfile = selected;
            var seq = ++profileLoadSeq;
            statusText.Text = "正在读取配置参数…";
            _ = Task.Run(() =>
            {
                ConfigService.UpdateLosslessWidget(it =>
                {
                    it.FrameGenEngine = LosslessScalingService.EngineLsfg;
                    it.LosslessProfile = string.IsNullOrWhiteSpace(selected) ? null : selected;
                });
                return LosslessScalingService.ReadProfileParams(selected);
            }).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;
                var (loadedParams, loadedStatus) = t.Result;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_displayLosslessSettingsOpen || _game?.Id != game.Id || seq != profileLoadSeq) return;
                    currentParams = loadedParams;
                    applyAllParamsRef?.Invoke(loadedParams);
                    statusText.Text = loadedStatus.Message;
                });
            });
        }, out _);
        pathStack.Children.Add(profileComboRow);
        lsfgHost.Children.Add(CreateDetailCard(pathStack));

        // =====================================================================
        // 3) 帧生成（LSFG）
        // =====================================================================
        var fgStack = new StackPanel { Spacing = 10 };
        fgStack.Children.Add(BuildLosslessSubCardTitle("帧生成（LSFG）", "\uE945"));

        var fgOff = string.Equals(currentParams.FrameGeneration, "Off", StringComparison.OrdinalIgnoreCase);
        var isAdaptive = string.Equals(currentParams.LsfgMode, "Adaptive", StringComparison.OrdinalIgnoreCase);

        var fgAlgoRow = BuildLosslessCombo("帧生成算法",
        [
            ("LSFG4", "LSFG 4.0"),
            ("LSFG3", "LSFG 3.1"),
            ("LSFG2", "LSFG 2.3"),
            ("LSFG1", "LSFG 1.1"),
            ("Off", "关闭帧生成")
        ], currentParams.FrameGeneration, tag =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { FrameGeneration = tag }, debounce: false);
            applyDependentStatesRef?.Invoke();
        }, out var fgAlgoCombo);

        var fgModeRow = BuildLosslessCombo("生成模式",
        [
            ("Fixed", "固定倍率（Fixed）"),
            ("Adaptive", "自适应目标帧率（Adaptive）")
        ], currentParams.LsfgMode, tag =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { LsfgMode = tag }, debounce: false);
            applyDependentStatesRef?.Invoke();
        }, out var fgModeCombo, enabled: !fgOff);

        fgStack.Children.Add(BuildTwoColGrid(fgAlgoRow, fgModeRow));

        var multTile = BuildLosslessSliderTile("帧率倍率", 2, 10, 1, currentParams.LsfgMultiplier, v => $"×{v}", !fgOff, tileRadius, v =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { LsfgMultiplier = v }, debounce: true);
        }, out var multSlider, out var multValText);
        multTile.Visibility = !isAdaptive ? Visibility.Visible : Visibility.Collapsed;

        var targetTile = BuildLosslessSliderTile("目标帧率", 30, 240, 5, currentParams.LsfgTarget, v => $"{v} FPS", !fgOff, tileRadius, v =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { LsfgTarget = v }, debounce: true);
        }, out var targetSlider, out var targetValText);
        targetTile.Visibility = isAdaptive ? Visibility.Visible : Visibility.Collapsed;

        var multOrTargetHost = new Grid();
        multOrTargetHost.Children.Add(multTile);
        multOrTargetHost.Children.Add(targetTile);

        var flowScaleTile = BuildLosslessSliderTile("流缩放", 25, 100, 5, currentParams.FlowScale, v => $"{v}%", !fgOff, tileRadius, v =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { FlowScale = v }, debounce: true);
        }, out var flowScaleSlider, out var flowScaleValText);

        fgStack.Children.Add(BuildTwoColGrid(multOrTargetHost, flowScaleTile));

        var perfSwitchTile = BuildLosslessSwitchTile("性能模式", "降低插帧显存与 GPU 负载，掌机推荐",
            currentParams.PerformanceMode, !fgOff, tileRadius, on =>
            {
                if (suppressControlEvents) return;
                CommitParams(currentParams with { PerformanceMode = on }, debounce: false);
            }, out var perfToggle);
        fgStack.Children.Add(perfSwitchTile);

        lsfgHost.Children.Add(CreateDetailCard(fgStack));

        // =====================================================================
        // 4) 画面缩放（Scaling）
        // =====================================================================
        var scaleStack = new StackPanel { Spacing = 10 };
        scaleStack.Children.Add(BuildLosslessSubCardTitle("画面缩放（Scaling）", "\uE790"));

        var scaleOff = string.Equals(currentParams.ScalingType, "Off", StringComparison.OrdinalIgnoreCase);
        var scaleTypeRow = BuildLosslessCombo("缩放算法",
        [
            ("Off", "关闭（Off）"),
            ("LS1", "LS1"),
            ("FSR", "AMD FSR"),
            ("NIS", "NVIDIA NIS"),
            ("SGSR", "SGSR"),
            ("BCAS", "BCAS"),
            ("Anime4K", "Anime4K"),
            ("xBR", "xBR"),
            ("Integer", "整数缩放（Integer）"),
            ("Nearest", "最近邻（Nearest）")
        ], currentParams.ScalingType, tag =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { ScalingType = tag }, debounce: false);
            applyDependentStatesRef?.Invoke();
        }, out var scaleTypeCombo);

        var scaleModeRow = BuildLosslessCombo("缩放模式",
        [
            ("Auto", "自动（Auto）"),
            ("Custom", "自定义（Custom）")
        ], currentParams.ScalingMode, tag =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { ScalingMode = tag }, debounce: false);
        }, out var scaleModeCombo, enabled: !scaleOff);

        scaleStack.Children.Add(BuildTwoColGrid(scaleTypeRow, scaleModeRow));

        var sharpTile = BuildLosslessSliderTile("锐化强度（Sharpness）", 0, 10, 1, currentParams.Sharpness, v => v.ToString(), !scaleOff, tileRadius, v =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { Sharpness = v }, debounce: true);
        }, out var sharpSlider, out var sharpValText);
        scaleStack.Children.Add(sharpTile);

        lsfgHost.Children.Add(CreateDetailCard(scaleStack));

        // =====================================================================
        // 5) 捕获与同步（Capture & Sync）
        // =====================================================================
        var capStack = new StackPanel { Spacing = 10 };
        capStack.Children.Add(BuildLosslessSubCardTitle("捕获与同步（Capture & Sync）", "\uE9D9"));

        var capApiRow = BuildLosslessCombo("捕获 API",
        [
            ("DXGI", "DXGI（通用推荐）"),
            ("WGC", "WGC（Win11 24H2+ 推荐）"),
            ("GDI", "GDI（兼容模式）")
        ], currentParams.CaptureApi, tag =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { CaptureApi = tag }, debounce: false);
        }, out var capApiCombo);

        var syncModeRow = BuildLosslessCombo("同步模式",
        [
            ("Default", "默认（Default）"),
            ("Off", "关闭 · 允许撕裂"),
            ("Vsync", "垂直同步（VSync）"),
            ("VsyncHalf", "1/2 刷新率同步"),
            ("VsyncThird", "1/3 刷新率同步"),
            ("VsyncQuarter", "1/4 刷新率同步")
        ], currentParams.SyncMode, tag =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { SyncMode = tag }, debounce: false);
        }, out var syncModeCombo);

        var queueRow = BuildLosslessCombo("队列目标（QueueTarget）",
        [
            ("0", "0 · 最低延迟"),
            ("1", "1 · 均衡推荐"),
            ("2", "2 · 更稳防抖")
        ], Math.Clamp(currentParams.QueueTarget, 0, 2).ToString(), tag =>
        {
            if (suppressControlEvents) return;
            if (int.TryParse(tag, out var q)) CommitParams(currentParams with { QueueTarget = q }, debounce: false);
        }, out var queueCombo);

        var latencyRow = BuildLosslessCombo("最大帧延迟（MaxFrameLatency）",
        [
            ("1", "1"),
            ("2", "2"),
            ("3", "3（推荐）"),
            ("4", "4"),
            ("5", "5"),
            ("10", "10")
        ], LatencyTagFor(currentParams.MaxFrameLatency), tag =>
        {
            if (suppressControlEvents) return;
            if (int.TryParse(tag, out var l)) CommitParams(currentParams with { MaxFrameLatency = l }, debounce: false);
        }, out var latencyCombo);

        capStack.Children.Add(BuildTwoColGrid(capApiRow, syncModeRow));
        capStack.Children.Add(BuildTwoColGrid(queueRow, latencyRow));
        lsfgHost.Children.Add(CreateDetailCard(capStack));

        // =====================================================================
        // 6) 显示与辅助选项
        // =====================================================================
        var flagsStack = new StackPanel { Spacing = 10 };
        flagsStack.Children.Add(BuildLosslessSubCardTitle("显示与辅助选项", "\uE7F4"));

        var hdrSupportTile = BuildLosslessSwitchTile("HDR 支持", "保留 HDR 宽色域输出", currentParams.HdrSupport, true, tileRadius, on =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { HdrSupport = on }, debounce: false);
        }, out var hdrSupportToggle);
        var gsyncTile = BuildLosslessSwitchTile("G-Sync / VRR", "适配可变刷新率防撕裂", currentParams.GsyncSupport, true, tileRadius, on =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { GsyncSupport = on }, debounce: false);
        }, out var gsyncToggle);
        flagsStack.Children.Add(BuildTwoColGrid(hdrSupportTile, gsyncTile));

        var drawFpsTile = BuildLosslessSwitchTile("显示 FPS 计数器", "在画面角落叠加帧率", currentParams.DrawFps, true, tileRadius, on =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { DrawFps = on }, debounce: false);
        }, out var drawFpsToggle);
        var clipCursorTile = BuildLosslessSwitchTile("限制鼠标在窗口内", "防止多屏时鼠标滑出", currentParams.ClipCursor, true, tileRadius, on =>
        {
            if (suppressControlEvents) return;
            CommitParams(currentParams with { ClipCursor = on }, debounce: false);
        }, out var clipCursorToggle);
        flagsStack.Children.Add(BuildTwoColGrid(drawFpsTile, clipCursorTile));

        var multiDispTile = BuildLosslessSwitchTile("多显示器模式", "允许在多块屏幕间切换捕获",
            currentParams.MultiDisplayMode, true, tileRadius, on =>
            {
                if (suppressControlEvents) return;
                CommitParams(currentParams with { MultiDisplayMode = on }, debounce: false);
            }, out var multiDispToggle);
        flagsStack.Children.Add(multiDispTile);

        lsfgHost.Children.Add(CreateDetailCard(flagsStack));

        void ApplyDependentStates()
        {
            var fgEnabled = !string.Equals(currentParams.FrameGeneration, "Off", StringComparison.OrdinalIgnoreCase);
            var adaptive = string.Equals(currentParams.LsfgMode, "Adaptive", StringComparison.OrdinalIgnoreCase);
            var scaleEnabled = !string.Equals(currentParams.ScalingType, "Off", StringComparison.OrdinalIgnoreCase);

            fgModeCombo.IsEnabled = fgEnabled;
            var prevAdaptive = targetTile.Visibility == Visibility.Visible;
            multTile.Visibility = !adaptive ? Visibility.Visible : Visibility.Collapsed;
            targetTile.Visibility = adaptive ? Visibility.Visible : Visibility.Collapsed;
            multSlider.IsEnabled = fgEnabled;
            multTile.Opacity = fgEnabled ? 1.0 : 0.52;
            targetSlider.IsEnabled = fgEnabled;
            targetTile.Opacity = fgEnabled ? 1.0 : 0.52;
            flowScaleSlider.IsEnabled = fgEnabled;
            flowScaleTile.Opacity = fgEnabled ? 1.0 : 0.52;
            perfToggle.IsEnabled = fgEnabled;
            perfSwitchTile.Opacity = fgEnabled ? 1.0 : 0.52;

            scaleModeCombo.IsEnabled = scaleEnabled;
            sharpSlider.IsEnabled = scaleEnabled;
            sharpTile.Opacity = scaleEnabled ? 1.0 : 0.52;

            if (prevAdaptive != adaptive)
                InvalidateDisplayNavRows();
        }
        applyDependentStatesRef = ApplyDependentStates;

        void ApplyAllParamsToControls(LosslessScalingService.ProfileParams p)
        {
            suppressControlEvents = true;
            try
            {
                SelectLosslessComboByTag(fgAlgoCombo, p.FrameGeneration);
                SelectLosslessComboByTag(fgModeCombo, p.LsfgMode);
                var clampedMult = Math.Clamp(p.LsfgMultiplier, 2, 10);
                multSlider.Value = clampedMult;
                multValText.Text = $"×{clampedMult}";
                var clampedTarget = Math.Clamp(p.LsfgTarget, 30, 240);
                targetSlider.Value = clampedTarget;
                targetValText.Text = $"{clampedTarget} FPS";
                var clampedFlow = Math.Clamp(p.FlowScale, 25, 100);
                flowScaleSlider.Value = clampedFlow;
                flowScaleValText.Text = $"{clampedFlow}%";
                perfToggle.IsOn = p.PerformanceMode;

                SelectLosslessComboByTag(scaleTypeCombo, p.ScalingType);
                SelectLosslessComboByTag(scaleModeCombo, p.ScalingMode);
                var clampedSharp = Math.Clamp(p.Sharpness, 0, 10);
                sharpSlider.Value = clampedSharp;
                sharpValText.Text = clampedSharp.ToString();

                SelectLosslessComboByTag(capApiCombo, p.CaptureApi);
                SelectLosslessComboByTag(syncModeCombo, p.SyncMode);
                SelectLosslessComboByTag(queueCombo, Math.Clamp(p.QueueTarget, 0, 2).ToString());
                SelectLosslessComboByTag(latencyCombo, LatencyTagFor(p.MaxFrameLatency));

                hdrSupportToggle.IsOn = p.HdrSupport;
                gsyncToggle.IsOn = p.GsyncSupport;
                drawFpsToggle.IsOn = p.DrawFps;
                clipCursorToggle.IsOn = p.ClipCursor;
                multiDispToggle.IsOn = p.MultiDisplayMode;

                ApplyDependentStates();
            }
            finally { suppressControlEvents = false; }
        }
        applyAllParamsRef = ApplyAllParamsToControls;

        // 底部「完成并返回」按钮
        var doneBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 44,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Accent,
            Foreground = LauncherPageTheme.OnAccent,
            BorderBrush = LauncherPageTheme.Accent,
            BorderThickness = new Thickness(1, 1, 1, 2),
            Content = new TextBlock
            {
                Text = "完成并返回画面卡片",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.OnAccent
            }
        };
        AutomationProperties.SetName(doneBtn, "完成并返回画面卡片");
        doneBtn.Click += (_, _) =>
        {
            if (string.Equals(currentEngine, LosslessScalingService.EngineFrayxel, StringComparison.OrdinalIgnoreCase))
                SaveFrayxelProfile(currentFrayxel);
            else
                CommitParams(currentParams, debounce: false, allowWhenClosed: true);
            CloseDisplayLosslessSettings(deferRebuild: true);
        };
        host.Children.Add(doneBtn);

        return backBtn;
    }

    private static StackPanel BuildLosslessSubCardTitle(string title, string glyph) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        Children =
        {
            new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 6)),
                Background = LauncherPageTheme.AccentTint,
                BorderBrush = LauncherPageTheme.AccentBorder,
                BorderThickness = new Thickness(1),
                Child = new FontIcon
                {
                    Glyph = glyph,
                    FontSize = 11.5,
                    Foreground = LauncherPageTheme.Accent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            },
            new TextBlock { Text = title, FontSize = 13.4, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink, VerticalAlignment = VerticalAlignment.Center }
        }
    };

    private static Grid BuildTwoColGrid(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private StackPanel BuildLosslessCombo(
        string label,
        IReadOnlyList<(string Tag, string Label)> options,
        string selectedTag,
        Action<string> onChanged,
        out ComboBox combo,
        bool enabled = true)
    {
        combo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = enabled,
            Tag = GameThemeVisuals.PanelOptionTag
        };
        AttachComboCloseGuard(combo);
        var selectedIdx = 0;
        for (var i = 0; i < options.Count; i++)
        {
            combo.Items.Add(new ComboBoxItem { Content = options[i].Label, Tag = options[i].Tag });
            if (string.Equals(options[i].Tag, selectedTag, StringComparison.OrdinalIgnoreCase))
                selectedIdx = i;
        }
        combo.SelectedIndex = selectedIdx;
        AutomationProperties.SetName(combo, label);
        var capturedCombo = combo;
        combo.SelectionChanged += (_, _) =>
        {
            if (capturedCombo.SelectedItem is ComboBoxItem { Tag: string tag })
                onChanged(tag);
        };

        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock
                {
                    Text = label,
                    FontSize = 11.5,
                    Foreground = LauncherPageTheme.MutedInk,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                },
                combo
            }
        };
    }

    private Border BuildLosslessSliderTile(
        string label,
        int min,
        int max,
        int step,
        int initial,
        Func<int, string> format,
        bool enabled,
        CornerRadius radius,
        Action<int> onChanged,
        out Slider slider,
        out TextBlock valText)
    {
        var clamped = Math.Clamp(initial, min, max);
        valText = new TextBlock
        {
            Text = format(clamped),
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            Foreground = LauncherPageTheme.Accent,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        var header = new Grid { ColumnSpacing = 6 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(valText, 1);
        header.Children.Add(valText);

        slider = new Slider
        {
            Maximum = max,
            Minimum = min,
            StepFrequency = step,
            SmallChange = step,
            LargeChange = Math.Max(step, (max - min) / 6),
            Value = clamped,
            IsEnabled = enabled,
            IsThumbToolTipEnabled = false,
            Margin = new Thickness(0, -2, 0, -4)
        };
        AutomationProperties.SetName(slider, label);
        var capturedValText = valText;
        slider.ValueChanged += (_, e) =>
        {
            var v = (int)Math.Round(e.NewValue);
            capturedValText.Text = format(v);
            onChanged(v);
        };

        var capturedSlider = slider;
        _displaySliderSteppers[slider] = delta =>
        {
            if (!capturedSlider.IsEnabled) return;
            var next = Math.Clamp((int)Math.Round(capturedSlider.Value) + delta * step, min, max);
            if (next == (int)Math.Round(capturedSlider.Value)) return;
            capturedSlider.Value = next;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
        };

        return new Border
        {
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = radius,
            Padding = new Thickness(11, 8, 11, 6),
            Opacity = enabled ? 1.0 : 0.52,
            Child = new StackPanel { Spacing = 2, Children = { header, slider } }
        };
    }

    private static Border BuildLosslessSwitchTile(
        string title,
        string subtitle,
        bool isOn,
        bool enabled,
        CornerRadius radius,
        Action<bool> onToggled,
        out ToggleSwitch toggle)
    {
        toggle = new ToggleSwitch
        {
            IsOn = isOn,
            IsEnabled = enabled,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = GameThemeVisuals.PanelOptionTag
        };
        AutomationProperties.SetName(toggle, title);
        var capturedToggle = toggle;
        toggle.Toggled += (_, _) => onToggled(capturedToggle.IsOn);

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = subtitle, FontSize = 10.5, Foreground = LauncherPageTheme.MutedInk, TextTrimming = TextTrimming.CharacterEllipsis }
            }
        });
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);

        return new Border
        {
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = radius,
            Padding = new Thickness(11, 8, 10, 8),
            Opacity = enabled ? 1.0 : 0.52,
            Child = grid
        };
    }
}
