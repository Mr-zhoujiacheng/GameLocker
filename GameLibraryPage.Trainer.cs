using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Path = System.IO.Path;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private CancellationTokenSource? _trainerCts;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _trainerMonitorTimer;
    private bool _trainerBusy;
    private bool _trainerRunning;
    private bool _trainerPollInFlight;
    private bool _trainerNeedsVerify;
    private int _trainerPollSeq;
    private int _trainerOpSeq;
    private GameLibraryTrainerRecord? _currentTrainerRecord;
    private Button? _trainerPrimaryButton;
    private FontIcon? _trainerPrimaryGlyph;
    private TextBlock? _trainerPrimaryTitle;
    private TextBlock? _trainerPrimarySubtext;
    private Ellipse? _trainerStateDot;
    private TextBlock? _trainerStateText;
    private Border? _trainerStatusBanner;
    private TextBlock? _trainerStatusText;
    private ProgressBar? _trainerProgressBar;
    private TextBlock? _trainerOptionsTipText;
    private TextBlock? _trainerSliderTipText;
    private sealed class TrainerEditableBinding(
        TrainerOptionItem option,
        int editOrdinal,
        int editTotal,
        Slider slider,
        Border hostCard,
        TextBlock valueText,
        Action<bool, bool> applyVisual,
        int decimals,
        string unitSuffix)
    {
        public TrainerOptionItem Option { get; } = option;
        public int EditOrdinal { get; } = editOrdinal;
        public int EditTotal { get; } = editTotal;
        public Slider Slider { get; } = slider;
        public Border HostCard { get; } = hostCard;
        public TextBlock ValueText { get; } = valueText;
        public Action<bool, bool> ApplyVisual { get; } = applyVisual;
        public int Decimals { get; set; } = decimals;
        public string UnitSuffix { get; set; } = unitSuffix;
        public long? FieldId { get; set; }
        public bool SyncingFromTrainer { get; set; }
        public int PulseSeq { get; set; }
    }

    private static readonly Dictionary<string, double> RememberedTrainerSliderValues = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<(Button Button, Action<bool, bool> ApplyVisual)> _trainerOptionButtons = [];
    private readonly List<TrainerEditableBinding> _trainerEditableBindings = [];

    private void ResetTrainerViewState()
    {
        CancelTrainerOperations();
        StopTrainerMonitor();
        _trainerBusy = false;
        _trainerRunning = false;
        _trainerNeedsVerify = false;
        _trainerOptionPending = false;
        _currentTrainerRecord = null;
        _trainerPrimaryButton = null;
        _trainerPrimaryGlyph = null;
        _trainerPrimaryTitle = null;
        _trainerPrimarySubtext = null;
        _trainerStateDot = null;
        _trainerStateText = null;
        _trainerStatusBanner = null;
        _trainerStatusText = null;
        _trainerProgressBar = null;
        _trainerOptionsTipText = null;
        _trainerSliderTipText = null;
        _trainerOptionButtons.Clear();
        _trainerEditableBindings.Clear();
    }

    private void CancelTrainerOperations()
    {
        _trainerOpSeq++;
        var prev = Interlocked.Exchange(ref _trainerCts, null);
        if (prev is null) return;
        try { prev.Cancel(); }
        catch { }
        finally { prev.Dispose(); }
    }

    private void StopTrainerMonitor()
    {
        _trainerPollSeq++;
        _trainerPollInFlight = false;
        _trainerMonitorTimer?.Stop();
        _trainerMonitorTimer = null;
    }

    private void OnTrainerSectionActivated()
    {
        if (_game is not { } game) return;
        if (_trainerNeedsVerify)
        {
            _trainerNeedsVerify = false;
            var opSeq = _trainerOpSeq;
            var expectedExe = _currentTrainerRecord?.ExePath;
            _ = Task.Run(() => GameLibraryTrainerService.LoadForGame(game)).ContinueWith(t =>
            {
                if (t.IsFaulted || t.IsCanceled) return;
                var verified = t.Result;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_game?.Id != game.Id || _trainerBusy || opSeq != _trainerOpSeq) return;
                    if (!string.Equals(verified?.ExePath, expectedExe, StringComparison.OrdinalIgnoreCase))
                    {
                        _currentTrainerRecord = verified;
                        RebuildTrainerSectionOnly(focusContent: CurrentDetailCardId == GameLibraryCardIds.Trainer && !_detailCursorOnNavBar);
                        if (CurrentDetailCardId == GameLibraryCardIds.Trainer && _currentTrainerRecord is not null)
                        {
                            StartTrainerMonitor(game);
                            _ = PollTrainerRunningStateAsync(game);
                        }
                    }
                });
            }, TaskScheduler.Default);
        }
        if (_currentTrainerRecord is null) return;
        if (_trainerMonitorTimer is null)
            StartTrainerMonitor(game);
        else if (!_trainerMonitorTimer.IsRunning)
            _trainerMonitorTimer.Start();
        _ = PollTrainerRunningStateAsync(game);
    }

    private void ResetTrainerOptionVisuals()
    {
        foreach (var (_, applyVisual) in _trainerOptionButtons)
            applyVisual(false, false);
        foreach (var binding in _trainerEditableBindings)
        {
            binding.PulseSeq++;
            binding.ApplyVisual(false, false);
        }
    }

    private async Task PollTrainerRunningStateAsync(GameLibraryEntry game)
    {
        if (_trainerBusy || _trainerPollInFlight) return;
        if (_game?.Id != game.Id || _currentTrainerRecord is not { } record) return;
        var exePath = record.ExePath;
        var pollSeq = ++_trainerPollSeq;
        _trainerPollInFlight = true;
        try
        {
            var running = await Task.Run(() => GameLibraryTrainerService.IsTrainerRunning(exePath));
            if (_trainerBusy || _game?.Id != game.Id || _currentTrainerRecord?.ExePath != exePath || pollSeq != _trainerPollSeq) return;
            if (running != _trainerRunning)
            {
                _trainerRunning = running;
                if (!running)
                {
                    GameLibraryTrainerService.ClearActiveHotkeys(game.Id);
                    ResetTrainerOptionVisuals();
                }
                ApplyTrainerRunningVisuals();
                ApplyTrainerOptionsEnabledState();
                if (running && _trainerEditableBindings.Count > 0)
                    _ = SyncTrainerEditableFieldsAsync(game, record);
            }
        }
        finally
        {
            if (pollSeq == _trainerPollSeq)
                _trainerPollInFlight = false;
        }
    }

    private void StartTrainerMonitor(GameLibraryEntry game)
    {
        StopTrainerMonitor();
        if (_currentTrainerRecord is null) return;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.IsRepeating = true;
        timer.Tick += (_, _) =>
        {
            if (_game?.Id != game.Id || _currentTrainerRecord is null) { StopTrainerMonitor(); return; }
            if (CurrentDetailCardId != GameLibraryCardIds.Trainer)
            {
                timer.Stop();
                return;
            }
            _ = PollTrainerRunningStateAsync(game);
        };
        _trainerMonitorTimer = timer;
        if (CurrentDetailCardId == GameLibraryCardIds.Trainer)
            timer.Start();
    }

    private Control BuildTrainerSection(StackPanel body, GameLibraryEntry game)
    {
        body.Children.Add(BuildCompactHeroStrip(game));
        var content = CreateDetailContentStack();
        var primary = BuildTrainerCard(content, game);
        body.Children.Add(content);
        return primary;
    }

    private void RebuildTrainerSectionOnly(bool focusContent = true)
    {
        var trainerIndex = FindDetailSectionIndex(GameLibraryCardIds.Trainer);
        if (_game is not { } game || trainerIndex < 0) return;
        var section = _detailSections[trainerIndex];
        if (!section.IsBuilt && _detailSection != trainerIndex) return;
        if (_detailSection == trainerIndex)
        {
            RestoreDetailCursorVisual();
            _detailCursor = null;
            _detailCursorOnNavBar = false;
        }

        var body = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(0, 0, 0, DetailNavigation.Height + 24)
        };
        section.PrimaryFocusTarget = BuildTrainerSection(body, game);
        section.IsBuilt = true;
        section.CachedNavRows = null;
        section.View.Content = body;
        var currentTheme = SettingsService.Current.EffectiveTileTheme;
        GameThemeVisuals.ApplyPanelDetailsTo(body, currentTheme);
        GameThemeVisuals.ApplyTypography(body, currentTheme);
        section.View.ChangeView(null, 0, null, disableAnimation: true);
        if (focusContent && _detailSection == trainerIndex) FocusDetailContent();
    }

    private Control BuildTrainerCard(StackPanel host, GameLibraryEntry game)
    {
        StopTrainerMonitor();
        _trainerOptionsTipText = null;
        _trainerSliderTipText = null;
        var theme = SettingsService.Current.EffectiveTileTheme;
        var btnRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10));
        var record = GameLibraryTrainerService.TryLoadCachedForGame(game.Id);
        _currentTrainerRecord = record;
        _trainerNeedsVerify = true;
        _trainerRunning = record is not null && CardTrainerSession.RunningPid(record.ExePath) is not null;
        if (!_trainerRunning)
            GameLibraryTrainerService.ClearActiveHotkeys(game.Id);

        // 1. 顶部主操作栏：未下载 -> 自动获取修改器 + 本地选择；已下载 -> 启动/关闭修改器 + 刷新参数 + 管理
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (record is not null)
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var primaryGlyph = new FontIcon
        {
            Glyph = record is null ? "\uE896" : (_trainerRunning ? "\uE711" : "\uE768"),
            FontSize = 14,
            Foreground = LauncherPageTheme.OnAccent,
            VerticalAlignment = VerticalAlignment.Center
        };
        var primaryTitle = new TextBlock
        {
            Text = record is null ? "自动获取修改器" : (_trainerRunning ? "关闭修改器" : "启动修改器"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.OnAccent,
            VerticalAlignment = VerticalAlignment.Center
        };
        var primarySubtext = new TextBlock
        {
            Text = record is null
                ? "搜索风灵月影并自动解析快捷键"
                : (_trainerRunning ? "修改器运行中 · 按下方列表直接触发热键" : (record.DisplayName ?? Path.GetFileNameWithoutExtension(record.ExePath))),
            FontSize = 10.5,
            Foreground = LauncherPageTheme.OnAccent,
            Opacity = 0.84,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var primaryContent = new StackPanel
        {
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { primaryGlyph, primaryTitle }
                },
                primarySubtext
            }
        };
        var primaryBtn = new Button
        {
            Content = primaryContent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MinHeight = 48,
            Padding = new Thickness(14, 7, 14, 7),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Accent,
            Foreground = LauncherPageTheme.OnAccent,
            BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(primaryBtn, record is null ? "自动获取修改器" : (_trainerRunning ? "关闭修改器" : "启动修改器"));
        primaryBtn.Click += async (_, _) =>
        {
            if (_currentTrainerRecord is null)
                await AutoFetchTrainerAsync(game, forcePicker: false);
            else if (!_trainerBusy)
            {
                var stopping = _trainerRunning;
                var opSeq = ++_trainerOpSeq;
                _trainerBusy = true;
                ApplyTrainerBusyVisuals(stopping ? "正在关闭…" : "正在启动…");
                try
                {
                    if (stopping) await StopCurrentTrainerAsync(game, opSeq);
                    else await LaunchCurrentTrainerAsync(game, opSeq);
                }
                finally
                {
                    if (_trainerOpSeq == opSeq)
                    {
                        _trainerBusy = false;
                        if (_game?.Id == game.Id) ApplyTrainerRunningVisuals();
                    }
                }
            }
        };
        _trainerPrimaryButton = primaryBtn;
        _trainerPrimaryGlyph = primaryGlyph;
        _trainerPrimaryTitle = primaryTitle;
        _trainerPrimarySubtext = primarySubtext;
        ApplyTrainerRunningVisuals();
        topRow.Children.Add(primaryBtn);

        if (record is null)
        {
            var localBtn = new Button
            {
                MinWidth = 48,
                MinHeight = 48,
                Padding = new Thickness(12, 7, 12, 7),
                CornerRadius = btnRadius,
                Background = LauncherPageTheme.Card,
                Foreground = LauncherPageTheme.Ink,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Content = new FontIcon { Glyph = "\uE8DA", FontSize = 15, Foreground = LauncherPageTheme.Ink }
            };
            AutomationProperties.SetName(localBtn, "选择本地修改器");
            ToolTipService.SetToolTip(localBtn, "选择本地修改器 .exe");
            localBtn.Click += async (_, _) => await PickLocalTrainerAsync(game);
            Grid.SetColumn(localBtn, 1);
            topRow.Children.Add(localBtn);
        }
        else
        {
            var refreshBtn = new Button
            {
                MinWidth = 48,
                MinHeight = 48,
                Padding = new Thickness(12, 7, 12, 7),
                CornerRadius = btnRadius,
                Background = LauncherPageTheme.Card,
                Foreground = LauncherPageTheme.Ink,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Content = new FontIcon { Glyph = "\uE72C", FontSize = 15, Foreground = LauncherPageTheme.Ink }
            };
            AutomationProperties.SetName(refreshBtn, "刷新修改器参数");
            ToolTipService.SetToolTip(refreshBtn, "重新读取修改器功能与快捷键");
            refreshBtn.Click += async (_, _) => await RefreshTrainerOptionsAsync(game);
            Grid.SetColumn(refreshBtn, 1);
            topRow.Children.Add(refreshBtn);

            var manageBtn = new Button
            {
                MinWidth = 48,
                MinHeight = 48,
                Padding = new Thickness(12, 7, 12, 7),
                CornerRadius = btnRadius,
                Background = LauncherPageTheme.Card,
                Foreground = LauncherPageTheme.Ink,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Content = new FontIcon { Glyph = "\uE713", FontSize = 15, Foreground = LauncherPageTheme.Ink }
            };
            AutomationProperties.SetName(manageBtn, "管理修改器");
            ToolTipService.SetToolTip(manageBtn, "更换版本、打开目录或解除绑定");
            manageBtn.Click += async (_, _) => await OpenTrainerManageDialogAsync(game);
            Grid.SetColumn(manageBtn, 2);
            topRow.Children.Add(manageBtn);
        }

        host.Children.Add(topRow);

        // 2. 动态状态与下载进度提示栏（空闲时折叠，下载/触发快捷键时显示）
        var statusText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Height = 4,
            Foreground = LauncherPageTheme.Accent,
            Visibility = Visibility.Collapsed
        };
        var statusBanner = new Border
        {
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8)),
            Padding = new Thickness(11, 8, 11, 8),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Spacing = 6, Children = { statusText, progressBar } }
        };
        _trainerStatusBanner = statusBanner;
        _trainerStatusText = statusText;
        _trainerProgressBar = progressBar;
        host.Children.Add(statusBanner);

        // 3. 状态信息条（运行状态 + 版本参数摘要）
        var stateDot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = record is null ? LauncherPageTheme.MutedInk : (_trainerRunning ? LauncherPageTheme.Success : LauncherPageTheme.Accent),
            VerticalAlignment = VerticalAlignment.Center
        };
        var stateText = new TextBlock
        {
            Text = record is null ? "未下载修改器" : (_trainerRunning ? "修改器运行中" : "已就绪（未启动）"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center
        };
        _trainerStateDot = stateDot;
        _trainerStateText = stateText;

        var infoHeader = new Grid { ColumnSpacing = 8 };
        infoHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        infoHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        infoHeader.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { stateDot, stateText }
        });

        var versionLabel = new TextBlock
        {
            Text = record?.VersionSummary ?? (record is not null ? Path.GetFileName(record.ExePath) : "FLiNG 风灵月影"),
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(versionLabel, 1);
        infoHeader.Children.Add(versionLabel);
        host.Children.Add(CreateDetailCard(infoHeader));

        // 4. 修改器功能与快捷键列表
        if (record is null)
        {
            var guide = new StackPanel { Spacing = 6 };
            guide.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    new FontIcon { Glyph = "\uE90F", FontSize = 14, Foreground = LauncherPageTheme.Accent, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "掌机手柄直控修改器", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink }
                }
            });
            guide.Children.Add(new TextBlock
            {
                Text = "点击「自动获取修改器」后，系统会解析修改器功能和快捷键。开关项按 A 触发；数值项直接用滑块（←/→）调值后按 A 发送热键。",
                FontSize = 12,
                LineHeight = 19,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap
            });
            host.Children.Add(CreateDetailCard(guide));
            return primaryBtn;
        }

        var toggleOptions = record.Options.Where(o => !o.IsValueEdit).ToList();
        var editOptions = record.Options.Where(o => o.IsValueEdit).ToList();

        var optionsHeader = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        optionsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        optionsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var toggleTitle = record.Options.Count == 0
            ? "功能与热键"
            : editOptions.Count > 0 && toggleOptions.Count > 0
                ? $"快捷开关（{toggleOptions.Count}）"
                : $"功能与热键（{record.Options.Count}）";
        optionsHeader.Children.Add(CreateSectionHeader(toggleTitle, "\uE765"));
        var tipText = new TextBlock
        {
            Text = _trainerRunning
                ? (editOptions.Count > 0 ? "按 A 触发 · 底部滑块调值" : "按 A 触发开关")
                : "请先启动修改器",
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(tipText, 1);
        optionsHeader.Children.Add(tipText);
        if (toggleOptions.Count > 0 || record.Options.Count == 0)
        {
            _trainerOptionsTipText = tipText;
            host.Children.Add(optionsHeader);
        }

        _trainerOptionButtons.Clear();
        _trainerEditableBindings.Clear();
        if (record.Options.Count == 0)
        {
            var emptyStack = new StackPanel { Spacing = 8 };
            emptyStack.Children.Add(new TextBlock
            {
                Text = "尚未读取到该修改器的功能参数。点击下方按钮自动从风灵月影页面匹配参数，或先启动修改器再扫描窗口中的快捷键列表。",
                FontSize = 12,
                LineHeight = 19,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap
            });
            var scanBtn = SecondaryIconButton("立即读取修改器参数", "\uE72C", () => RefreshTrainerOptionsAsync(game));
            scanBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            emptyStack.Children.Add(scanBtn);
            host.Children.Add(CreateDetailCard(emptyStack));
        }
        else
        {
            var activeKeys = GameLibraryTrainerService.GetActiveHotkeys(game.Id);

            // 1) 上半区：所有快捷开关整齐按两列网格排列（奇数最后一项自动跨两列拉齐，避免留空洞）
            if (toggleOptions.Count > 0)
            {
                var toggleGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
                toggleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                toggleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var rowCount = (toggleOptions.Count + 1) / 2;
                for (var r = 0; r < rowCount; r++)
                    toggleGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                for (var i = 0; i < toggleOptions.Count; i++)
                {
                    var option = toggleOptions[i];
                    var (cell, applyVisual) = BuildTrainerOptionRow(game, record, option, activeKeys.Contains(option.Hotkey));
                    _trainerOptionButtons.Add((cell, applyVisual));
                    var row = i / 2;
                    var col = i % 2;
                    Grid.SetRow(cell, row);
                    Grid.SetColumn(cell, col);
                    if (col == 0 && i == toggleOptions.Count - 1)
                        Grid.SetColumnSpan(cell, 2);
                    toggleGrid.Children.Add(cell);
                }

                host.Children.Add(toggleGrid);
            }

            // 2) 最下方：所有数值编辑滑块统一集中排布，视觉规整不打断上方开关矩阵
            if (editOptions.Count > 0)
            {
                var editHeader = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, toggleOptions.Count > 0 ? 6 : 2, 0, 0) };
                editHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                editHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                editHeader.Children.Add(CreateSectionHeader($"数值调节（{editOptions.Count}）", "\uE9E9"));
                var sliderTip = new TextBlock
                {
                    Text = _trainerRunning ? "←/→ 调值 · 按 A 生效" : "请先启动修改器",
                    FontSize = 11,
                    Foreground = LauncherPageTheme.MutedInk,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _trainerSliderTipText = sliderTip;
                Grid.SetColumn(sliderTip, 1);
                editHeader.Children.Add(sliderTip);
                host.Children.Add(editHeader);

                var sliderStack = new StackPanel { Spacing = 8 };
                var editTotal = editOptions.Count;
                for (var editOrdinal = 0; editOrdinal < editTotal; editOrdinal++)
                {
                    var binding = BuildTrainerEditableSliderCard(game, record, editOptions[editOrdinal], editOrdinal, editTotal);
                    _trainerEditableBindings.Add(binding);
                    sliderStack.Children.Add(binding.HostCard);
                }
                host.Children.Add(sliderStack);
            }

            ApplyTrainerOptionsEnabledState();
            if (_trainerRunning && _trainerEditableBindings.Count > 0)
                _ = SyncTrainerEditableFieldsAsync(game, record);
        }

        StartTrainerMonitor(game);
        return primaryBtn;
    }

    private static string TrainerSliderMemoryKey(Guid gameId, TrainerOptionItem option) =>
        $"{gameId:N}|{option.Hotkey}|{option.RawLabel}";

    private static (double Min, double Max, double Step, double DefaultValue, int Decimals, string Suffix) ResolveTrainerSliderSpec(
        TrainerOptionItem option, double? liveValue = null, string? liveSuffix = null)
    {
        var label = (option.RawLabel + " " + option.DisplayLabel).ToLowerInvariant();
        var isMultiplier = label.Contains("multiplier") || label.Contains("speed") || label.Contains("rate")
            || label.Contains("gravity") || label.Contains("jump")
            || label.Contains("倍率") || label.Contains("速度") || label.Contains("掉率")
            || label.Contains("伤害") || label.Contains("防御") || label.Contains("跳跃") || label.Contains("重力")
            || string.Equals(liveSuffix, "x", StringComparison.OrdinalIgnoreCase);

        if (isMultiplier)
        {
            var def = liveValue is > 0 ? liveValue.Value : 2.0;
            var max = Math.Max(20.0, Math.Ceiling(def * 2.0));
            return (0.1, max, 0.1, Math.Clamp(def, 0.1, max), 1, string.IsNullOrEmpty(liveSuffix) ? "x" : liveSuffix);
        }

        var isLargeCurrency = label.Contains("money") || label.Contains("gold") || label.Contains("coin")
            || label.Contains("soul") || label.Contains("rune") || label.Contains("credit")
            || label.Contains("exp") || label.Contains("xp") || label.Contains("gil") || label.Contains("zenny")
            || label.Contains("金钱") || label.Contains("金币") || label.Contains("经验")
            || label.Contains("魂") || label.Contains("卢恩") || label.Contains("信用")
            || label.Contains("货币") || label.Contains("银币") || label.Contains("灵蕴");

        if (isLargeCurrency)
        {
            var def = liveValue is >= 0 ? liveValue.Value : 10000.0;
            var max = Math.Max(100000.0, Math.Ceiling(def * 2.0 / 1000.0) * 1000.0);
            var step = max >= 1000000 ? 1000.0 : 100.0;
            return (0.0, max, step, Math.Clamp(def, 0.0, max), 0, liveSuffix ?? "");
        }

        var rawVal = liveValue is >= 0 ? liveValue.Value : 999.0;
        var smallRange = liveValue is > 0 and <= 100;
        var attrMax = smallRange ? 999.0 : Math.Max(9999.0, Math.Ceiling(rawVal * 2.0 / 100.0) * 100.0);
        var attrStep = smallRange ? 1.0 : 10.0;
        return (0.0, attrMax, attrStep, Math.Clamp(rawVal, 0.0, attrMax), 0, liveSuffix ?? "");
    }

    private static string FormatTrainerSliderValue(double value, int decimals, string suffix)
    {
        var rounded = Math.Round((decimal)value, decimals);
        var text = decimals > 0
            ? rounded.ToString($"0.{new string('#', decimals)}", System.Globalization.CultureInfo.InvariantCulture)
            : rounded.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(suffix) ? text : text + suffix;
    }

    private TrainerEditableBinding BuildTrainerEditableSliderCard(
        GameLibraryEntry game,
        GameLibraryTrainerRecord record,
        TrainerOptionItem option,
        int editOrdinal,
        int editTotal)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var rowRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10));
        var keyRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));
        var memKey = TrainerSliderMemoryKey(game.Id, option);
        double? remembered = RememberedTrainerSliderValues.TryGetValue(memKey, out var savedVal) ? savedVal : null;
        var spec = ResolveTrainerSliderSpec(option, remembered);

        var keyText = new TextBlock
        {
            Text = option.Hotkey,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            FontFamily = GameThemeVisuals.HintFont(theme),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var keyBadge = new Border
        {
            Padding = new Thickness(7, 2.5, 7, 2.5),
            CornerRadius = keyRadius,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = keyText
        };

        var titleText = new TextBlock
        {
            Text = option.DisplayLabel,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var valueText = new TextBlock
        {
            Text = FormatTrainerSliderValue(spec.DefaultValue, spec.Decimals, spec.Suffix),
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            FontFamily = new FontFamily("Consolas"),
            Foreground = LauncherPageTheme.Accent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var valuePill = new Border
        {
            MinWidth = 54,
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = keyRadius,
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = valueText
        };

        var stateDot = new Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center };
        var stateLabel = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var statePill = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            MinWidth = 0,
            MinHeight = 24,
            CornerRadius = keyRadius,
            Padding = new Thickness(7, 2, 7, 2),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            IsTabStop = false,
            AllowFocusOnInteraction = false,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { stateDot, stateLabel }
            }
        };
        AutomationProperties.SetName(statePill, $"应用并发送 {option.DisplayLabel} 数值");

        var topLine = new Grid { ColumnSpacing = 7 };
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topLine.Children.Add(keyBadge);
        Grid.SetColumn(titleText, 1);
        topLine.Children.Add(titleText);
        Grid.SetColumn(valuePill, 2);
        topLine.Children.Add(valuePill);
        Grid.SetColumn(statePill, 3);
        topLine.Children.Add(statePill);

        var slider = new Slider
        {
            Minimum = spec.Min,
            Maximum = spec.Max,
            StepFrequency = spec.Step,
            SmallChange = spec.Step,
            LargeChange = spec.Step * 5,
            Value = spec.DefaultValue,
            IsThumbToolTipEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, -2)
        };
        AutomationProperties.SetName(slider, $"滑块调整 {option.DisplayLabel}，按 A 发送热键 {option.Hotkey}");

        var rangeRow = new Grid();
        rangeRow.Children.Add(new TextBlock
        {
            Text = FormatTrainerSliderValue(spec.Min, spec.Decimals, spec.Suffix),
            FontSize = 9.5,
            FontFamily = new FontFamily("Consolas"),
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.72
        });
        rangeRow.Children.Add(new TextBlock
        {
            Text = FormatTrainerSliderValue(spec.Max, spec.Decimals, spec.Suffix),
            FontSize = 9.5,
            FontFamily = new FontFamily("Consolas"),
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.72,
            HorizontalAlignment = HorizontalAlignment.Right
        });

        var bodyStack = new StackPanel { Spacing = 4 };
        bodyStack.Children.Add(topLine);
        var subLine = !string.IsNullOrWhiteSpace(option.Note)
            ? option.Note
            : (!string.Equals(option.DisplayLabel, option.RawLabel, StringComparison.OrdinalIgnoreCase) ? option.RawLabel : null);
        if (!string.IsNullOrWhiteSpace(subLine))
        {
            bodyStack.Children.Add(new TextBlock
            {
                Text = subLine,
                FontSize = 10,
                Foreground = LauncherPageTheme.MutedInk,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        bodyStack.Children.Add(slider);
        bodyStack.Children.Add(rangeRow);

        var hostCard = new Border
        {
            Padding = new Thickness(11, 9, 11, 8),
            CornerRadius = rowRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = bodyStack
        };

        void SyncCardHighlight(bool highlighted)
        {
            hostCard.BorderBrush = highlighted ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
        }
        slider.GotFocus += (_, _) => SyncCardHighlight(true);
        slider.LostFocus += (_, _) => SyncCardHighlight(false);
        hostCard.PointerEntered += (_, _) => SyncCardHighlight(true);
        hostCard.PointerExited += (_, _) => SyncCardHighlight(slider.FocusState != FocusState.Unfocused);

        void ApplyRowVisual(bool active, bool pulsing = false)
        {
            if (active || pulsing)
            {
                keyBadge.Background = LauncherPageTheme.Accent;
                keyBadge.BorderBrush = LauncherPageTheme.Accent;
                keyText.Foreground = LauncherPageTheme.OnAccent;

                statePill.Background = LauncherPageTheme.AccentTint;
                statePill.BorderBrush = LauncherPageTheme.AccentBorder;
                stateDot.Fill = LauncherPageTheme.Accent;
                stateLabel.Foreground = LauncherPageTheme.Accent;
                stateLabel.Text = "已发送";
            }
            else
            {
                keyBadge.Background = LauncherPageTheme.Surface;
                keyBadge.BorderBrush = LauncherPageTheme.AccentBorder;
                keyText.Foreground = LauncherPageTheme.Accent;

                statePill.Background = LauncherPageTheme.Surface;
                statePill.BorderBrush = LauncherPageTheme.Border;
                stateDot.Fill = LauncherPageTheme.Accent;
                stateLabel.Foreground = LauncherPageTheme.Ink;
                stateLabel.Text = "按 A 发送";
            }
        }
        ApplyRowVisual(false);

        var binding = new TrainerEditableBinding(
            option, editOrdinal, editTotal, slider, hostCard, valueText, ApplyRowVisual, spec.Decimals, spec.Suffix);

        slider.ValueChanged += (_, args) =>
        {
            valueText.Text = FormatTrainerSliderValue(args.NewValue, binding.Decimals, binding.UnitSuffix);
            if (!binding.SyncingFromTrainer)
                RememberedTrainerSliderValues[memKey] = args.NewValue;
        };

        // 手柄选中滑块后左右调值，按 A 直接写入并发送热键；触屏/鼠标拖动后点击右上角“按 A 发送”胶囊同样生效
        Action triggerAction = () =>
        {
            if (!_trainerBusy) _ = TriggerTrainerSliderOptionAsync(game, record, binding);
        };
        slider.Tag = triggerAction;
        statePill.Click += (_, _) =>
        {
            if (_trainerRunning) triggerAction();
        };

        return binding;
    }

    private (Button Button, Action<bool, bool> ApplyVisual) BuildTrainerOptionRow(
        GameLibraryEntry game, GameLibraryTrainerRecord record, TrainerOptionItem option, bool isActive)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var rowRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10));
        var keyRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));

        var keyText = new TextBlock
        {
            Text = option.Hotkey,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            FontFamily = GameThemeVisuals.HintFont(theme),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var keyBadge = new Border
        {
            Padding = new Thickness(7, 2.5, 7, 2.5),
            CornerRadius = keyRadius,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = keyText
        };

        var stateDot = new Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center };
        var stateLabel = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var statePill = new Border
        {
            CornerRadius = keyRadius,
            Padding = new Thickness(6, 2, 6, 2),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { stateDot, stateLabel }
            }
        };

        keyText.TextTrimming = TextTrimming.CharacterEllipsis;
        keyText.MaxLines = 1;
        keyBadge.HorizontalAlignment = HorizontalAlignment.Left;

        var topLine = new Grid { ColumnSpacing = 6 };
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topLine.Children.Add(keyBadge);
        Grid.SetColumn(statePill, 1);
        topLine.Children.Add(statePill);

        var titleText = new TextBlock
        {
            Text = option.DisplayLabel,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            LineHeight = 17,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var bodyStack = new StackPanel { Spacing = 5 };
        bodyStack.Children.Add(topLine);
        bodyStack.Children.Add(titleText);

        var subLine = !string.IsNullOrWhiteSpace(option.Note)
            ? option.Note
            : (!string.Equals(option.DisplayLabel, option.RawLabel, StringComparison.OrdinalIgnoreCase) ? option.RawLabel : null);
        if (!string.IsNullOrWhiteSpace(subLine))
        {
            bodyStack.Children.Add(new TextBlock
            {
                Text = subLine,
                FontSize = 10,
                Foreground = LauncherPageTheme.MutedInk,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        Button? rowBtnRef = null;
        void ApplyRowVisual(bool active, bool pulsing = false)
        {
            if (active || pulsing)
            {
                keyBadge.Background = LauncherPageTheme.Accent;
                keyBadge.BorderBrush = LauncherPageTheme.Accent;
                keyText.Foreground = LauncherPageTheme.OnAccent;

                statePill.Background = LauncherPageTheme.AccentTint;
                statePill.BorderBrush = LauncherPageTheme.AccentBorder;
                stateDot.Fill = LauncherPageTheme.Accent;
                stateLabel.Foreground = LauncherPageTheme.Accent;
                stateLabel.Text = option.IsValueEdit ? "已发送" : "已开启";

                if (rowBtnRef is not null)
                {
                    rowBtnRef.Background = LauncherPageTheme.AccentTint;
                    rowBtnRef.BorderBrush = LauncherPageTheme.AccentBorder;
                }
            }
            else
            {
                keyBadge.Background = LauncherPageTheme.Surface;
                keyBadge.BorderBrush = LauncherPageTheme.AccentBorder;
                keyText.Foreground = LauncherPageTheme.Accent;

                statePill.Background = LauncherPageTheme.Surface;
                statePill.BorderBrush = LauncherPageTheme.Border;
                stateDot.Fill = LauncherPageTheme.MutedInk;
                stateLabel.Foreground = LauncherPageTheme.MutedInk;
                stateLabel.Text = option.IsValueEdit ? "编辑" : "触发";

                if (rowBtnRef is not null)
                {
                    rowBtnRef.Background = LauncherPageTheme.Card;
                    rowBtnRef.BorderBrush = LauncherPageTheme.Border;
                }
            }
        }

        var rowBtn = new Button
        {
            Content = bodyStack,
            MinHeight = 64,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10, 8, 10, 9),
            CornerRadius = rowRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        rowBtnRef = rowBtn;
        ApplyRowVisual(isActive);
        AutomationProperties.SetName(rowBtn, $"{(option.IsValueEdit ? "编辑数值" : "触发修改器")} {option.Hotkey} {option.DisplayLabel}");
        if (!string.IsNullOrWhiteSpace(option.Note))
            ToolTipService.SetToolTip(rowBtn, option.Note);

        rowBtn.Click += async (_, _) =>
        {
            if (_trainerBusy) return;
            await TriggerTrainerOptionAsync(game, record, option, ApplyRowVisual);
        };
        return (rowBtn, ApplyRowVisual);
    }

    private void ApplyTrainerBusyVisuals(string busyTitle)
    {
        if (_trainerPrimaryButton is not null)
            _trainerPrimaryButton.IsEnabled = false;
        if (_trainerPrimaryTitle is not null)
            _trainerPrimaryTitle.Text = busyTitle;
    }

    private void ApplyTrainerRunningVisuals()
    {
        if (_trainerPrimaryButton is null || _trainerPrimaryGlyph is null || _trainerPrimaryTitle is null || _trainerPrimarySubtext is null)
            return;

        _trainerPrimaryButton.IsEnabled = !_trainerBusy;

        if (_currentTrainerRecord is null)
        {
            _trainerPrimaryButton.Background = LauncherPageTheme.Accent;
            _trainerPrimaryButton.Foreground = LauncherPageTheme.OnAccent;
            _trainerPrimaryGlyph.Glyph = "\uE896";
            _trainerPrimaryGlyph.Foreground = LauncherPageTheme.OnAccent;
            _trainerPrimaryTitle.Text = "自动获取修改器";
            _trainerPrimaryTitle.Foreground = LauncherPageTheme.OnAccent;
            _trainerPrimarySubtext.Text = "搜索风灵月影并自动解析快捷键";
            _trainerPrimarySubtext.Foreground = LauncherPageTheme.OnAccent;
            AutomationProperties.SetName(_trainerPrimaryButton, "自动获取修改器");
        }
        else if (_trainerRunning)
        {
            var stopBg = LauncherPageTheme.Danger;
            var stopFg = LauncherPageTheme.OnAccent;
            _trainerPrimaryButton.Background = stopBg;
            _trainerPrimaryButton.Foreground = stopFg;
            _trainerPrimaryGlyph.Glyph = "\uE711";
            _trainerPrimaryGlyph.Foreground = stopFg;
            _trainerPrimaryTitle.Text = "关闭修改器";
            _trainerPrimaryTitle.Foreground = stopFg;
            _trainerPrimarySubtext.Text = "修改器运行中 · 按下方列表直接触发热键";
            _trainerPrimarySubtext.Foreground = stopFg;
            AutomationProperties.SetName(_trainerPrimaryButton, "关闭修改器");
        }
        else
        {
            _trainerPrimaryButton.Background = LauncherPageTheme.Accent;
            _trainerPrimaryButton.Foreground = LauncherPageTheme.OnAccent;
            _trainerPrimaryGlyph.Glyph = "\uE768";
            _trainerPrimaryGlyph.Foreground = LauncherPageTheme.OnAccent;
            _trainerPrimaryTitle.Text = "启动修改器";
            _trainerPrimaryTitle.Foreground = LauncherPageTheme.OnAccent;
            _trainerPrimarySubtext.Text = _currentTrainerRecord.DisplayName ?? Path.GetFileNameWithoutExtension(_currentTrainerRecord.ExePath);
            _trainerPrimarySubtext.Foreground = LauncherPageTheme.OnAccent;
            AutomationProperties.SetName(_trainerPrimaryButton, "启动修改器");
        }

        if (_trainerStateDot is not null && _trainerStateText is not null)
        {
            _trainerStateDot.Fill = _currentTrainerRecord is null
                ? LauncherPageTheme.MutedInk
                : (_trainerRunning ? LauncherPageTheme.Success : LauncherPageTheme.Accent);
            _trainerStateText.Text = _currentTrainerRecord is null
                ? "未下载修改器"
                : (_trainerRunning ? "修改器运行中" : "已就绪（未启动）");
        }
    }

    private void SetTrainerBanner(string? text, double? progress = null, bool isError = false)
    {
        if (_trainerStatusBanner is null || _trainerStatusText is null || _trainerProgressBar is null) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            _trainerStatusBanner.Visibility = Visibility.Collapsed;
            _trainerProgressBar.Visibility = Visibility.Collapsed;
            return;
        }
        _trainerStatusBanner.Visibility = Visibility.Visible;
        _trainerStatusBanner.BorderBrush = isError ? LauncherPageTheme.Danger : LauncherPageTheme.AccentBorder;
        _trainerStatusText.Text = text;
        if (progress is { } value)
        {
            _trainerProgressBar.IsIndeterminate = false;
            _trainerProgressBar.Value = Math.Clamp(value, 0, 1);
            _trainerProgressBar.Visibility = Visibility.Visible;
        }
        else
        {
            _trainerProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyTrainerOptionsEnabledState()
    {
        var enabled = _trainerRunning;
        foreach (var (btn, _) in _trainerOptionButtons)
        {
            btn.IsEnabled = enabled;
            // WinUI Disabled 态本身会柔化前景，不再叠加极低 0.42 透明度导致未启动时看不清热键列表
            btn.Opacity = enabled ? 1.0 : 0.76;
        }
        foreach (var item in _trainerEditableBindings)
        {
            item.Slider.IsEnabled = enabled;
            item.HostCard.Opacity = enabled ? 1.0 : 0.72;
        }
        var trainerIndex = FindDetailSectionIndex(GameLibraryCardIds.Trainer);
        if (trainerIndex >= 0 && trainerIndex < _detailSections.Length)
            _detailSections[trainerIndex].CachedNavRows = null;
        if (_trainerOptionsTipText is not null)
        {
            _trainerOptionsTipText.Text = enabled
                ? (_trainerEditableBindings.Count > 0 ? "按 A 触发 · 底部滑块调值" : "按 A 触发开关")
                : "请先启动修改器";
            _trainerOptionsTipText.Foreground = enabled ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        }
        if (_trainerSliderTipText is not null)
        {
            _trainerSliderTipText.Text = enabled ? "←/→ 调值 · 按 A 生效" : "请先启动修改器";
            _trainerSliderTipText.Foreground = enabled ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        }
    }

    private async Task LaunchCurrentTrainerAsync(GameLibraryEntry game, int opSeq)
    {
        if (_currentTrainerRecord is not { } record) return;
        SetTrainerBanner(null);
        var err = await GameLibraryTrainerService.LaunchTrainerAsync(game, record.ExePath);
        if (_game?.Id != game.Id || _trainerOpSeq != opSeq || _currentTrainerRecord?.ExePath != record.ExePath) return;
        // 若启动修改器触发了 UAC 授权导致窗口失焦，立刻把焦点交回仍处于显示状态的卡包
        if (App.Main is { IsShown: true } main && !main.IsLauncherForeground)
            main.RaiseAboveDock();
        if (err is not null)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            SetTrainerBanner($"无法启动修改器：{err}", isError: true);
            return;
        }
        _trainerRunning = true;
        ApplyTrainerRunningVisuals();
        ApplyTrainerOptionsEnabledState();
        if (_trainerEditableBindings.Count > 0)
            _ = SyncTrainerEditableFieldsAsync(game, record);
    }

    private async Task SyncTrainerEditableFieldsAsync(GameLibraryEntry game, GameLibraryTrainerRecord record)
    {
        var opSeq = _trainerOpSeq;
        try
        {
            var pids = await Task.Run(() => GameLibraryTrainerService.FindRunningTrainerPids(record.ExePath));
            if (!IsLoaded || _game?.Id != game.Id || _trainerOpSeq != opSeq || _currentTrainerRecord?.ExePath != record.ExePath || !_trainerRunning) return;
            if (pids.Count != 1) return;
            var pid = pids.Single();
            var fields = await Task.Run(() =>
            {
                try { return TrainerWindowHost.Values(pid); }
                catch { return []; }
            });
            if (fields.Length == 0 || !IsLoaded || _game?.Id != game.Id || _trainerOpSeq != opSeq || _currentTrainerRecord?.ExePath != record.ExePath || !_trainerRunning) return;

            foreach (var binding in _trainerEditableBindings)
            {
                var matchedIdx = TrainerValueEditor.Match(
                    fields, binding.Option.Hotkey, binding.Option.RawLabel,
                    binding.EditOrdinal, binding.EditTotal, binding.Option.LocalizedLabel);
                if (matchedIdx < 0 && fields.Length == 1 && binding.EditTotal == 1) matchedIdx = 0;
                if (matchedIdx < 0 || matchedIdx >= fields.Length) continue;

                var field = fields[matchedIdx];
                binding.FieldId = field.Id;
                if (!TrainerValueEditor.TryExtractNumber(field.Value, out var liveNum, out var liveSuffix))
                    continue;
                var memKey = TrainerSliderMemoryKey(game.Id, binding.Option);
                var targetVal = RememberedTrainerSliderValues.TryGetValue(memKey, out var saved)
                    ? saved
                    : (double)liveNum;
                var spec = ResolveTrainerSliderSpec(binding.Option, (double)liveNum, liveSuffix);
                binding.SyncingFromTrainer = true;
                try
                {
                    binding.Decimals = spec.Decimals;
                    binding.UnitSuffix = spec.Suffix;
                    binding.Slider.Minimum = spec.Min;
                    binding.Slider.Maximum = Math.Max(spec.Max, Math.Ceiling(targetVal * 1.5));
                    binding.Slider.StepFrequency = spec.Step;
                    binding.Slider.SmallChange = spec.Step;
                    binding.Slider.LargeChange = spec.Step * 5;
                    binding.Slider.Value = Math.Clamp(targetVal, binding.Slider.Minimum, binding.Slider.Maximum);
                    binding.ValueText.Text = FormatTrainerSliderValue(binding.Slider.Value, binding.Decimals, binding.UnitSuffix);
                }
                finally { binding.SyncingFromTrainer = false; }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[修改器] 同步滑块初始值失败：{ex.Message}");
        }
    }

    private async Task TriggerTrainerSliderOptionAsync(
        GameLibraryEntry game,
        GameLibraryTrainerRecord record,
        TrainerEditableBinding binding)
    {
        if (!_trainerRunning || _trainerOptionPending) return;
        var opSeq = _trainerOpSeq;
        _trainerOptionPending = true;
        try
        {
            var pids = await Task.Run(() => GameLibraryTrainerService.FindRunningTrainerPids(record.ExePath));
            if (!IsLoaded || _game?.Id != game.Id || _trainerOpSeq != opSeq || _currentTrainerRecord?.ExePath != record.ExePath) return;
            if (pids.Count == 0)
            {
                _trainerRunning = false;
                GameLibraryTrainerService.ClearActiveHotkeys(game.Id);
                ResetTrainerOptionVisuals();
                ApplyTrainerRunningVisuals();
                ApplyTrainerOptionsEnabledState();
                SetTrainerBanner("修改器尚未运行，请先点击「启动修改器」", isError: true);
                return;
            }

            var value = Math.Round((decimal)binding.Slider.Value, binding.Decimals);
            var formattedValue = FormatTrainerSliderValue((double)value, binding.Decimals, binding.UnitSuffix);
            var wroteValue = false;

            if (pids.Count == 1)
            {
                var pid = pids.Single();
                wroteValue = await Task.Run(() =>
                {
                    try
                    {
                        var fieldId = binding.FieldId;
                        if (fieldId is null)
                        {
                            var fields = TrainerWindowHost.Values(pid);
                            var idx = TrainerValueEditor.Match(
                                fields, binding.Option.Hotkey, binding.Option.RawLabel,
                                binding.EditOrdinal, binding.EditTotal, binding.Option.LocalizedLabel);
                            if (idx < 0 && fields.Length == 1 && binding.EditTotal == 1) idx = 0;
                            if (idx >= 0 && idx < fields.Length)
                            {
                                fieldId = fields[idx].Id;
                                binding.FieldId = fieldId;
                            }
                        }
                        if (fieldId is { } id)
                        {
                            TrainerWindowHost.Values(pid, id, value);
                            return true;
                        }
                    }
                    catch (Exception ex)
                    {
                        binding.FieldId = null;
                        DebugLog.Write($"[修改器] 滑块写入数值失败，回退为仅发送热键：{ex.Message}");
                    }
                    return false;
                });
            }

            if (!IsLoaded || _game?.Id != game.Id || _trainerOpSeq != opSeq || _currentTrainerRecord?.ExePath != record.ExePath || App.Main?.IsCurrentPage(this) != true) return;
            var sent = await GameLibraryTrainerService.SendHotkeyAsync(binding.Option.Hotkey);
            if (!IsLoaded || _game?.Id != game.Id || _trainerOpSeq != opSeq || _currentTrainerRecord?.ExePath != record.ExePath) return;
            if (!sent)
            {
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                SetTrainerBanner($"未能发送热键「{binding.Option.Hotkey}」，请检查按键与修改器权限", isError: true);
                return;
            }

            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            var pulseSeq = ++binding.PulseSeq;
            binding.ApplyVisual(false, true);
            SetTrainerBanner(wroteValue
                ? $"已写入 {formattedValue} 并发送 {binding.Option.Hotkey} · {binding.Option.DisplayLabel}"
                : $"已发送 {binding.Option.Hotkey} · {binding.Option.DisplayLabel}（滑块值 {formattedValue}）");
            _ = Task.Delay(1100).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
            {
                if (_game?.Id == game.Id && binding.PulseSeq == pulseSeq)
                    binding.ApplyVisual(false, false);
            }));
        }
        catch (Exception ex)
        {
            if (_game?.Id == game.Id && _trainerOpSeq == opSeq)
            {
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                SetTrainerBanner($"修改器操作失败：{ex.Message}", isError: true);
            }
        }
        finally
        {
            if (_trainerOpSeq == opSeq)
                _trainerOptionPending = false;
        }
    }

    private async Task StopCurrentTrainerAsync(GameLibraryEntry game, int opSeq)
    {
        if (_currentTrainerRecord is not { } record) return;
        await GameLibraryTrainerService.StopTrainerAsync(record.ExePath);
        if (_game?.Id != game.Id || _trainerOpSeq != opSeq || _currentTrainerRecord?.ExePath != record.ExePath) return;
        GameLibraryTrainerService.ClearActiveHotkeys(game.Id);
        _trainerRunning = false;
        ResetTrainerOptionVisuals();
        ApplyTrainerRunningVisuals();
        ApplyTrainerOptionsEnabledState();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        SetTrainerBanner("已关闭修改器");
    }

    private bool _trainerOptionPending;
    private async Task TriggerTrainerOptionAsync(
        GameLibraryEntry game,
        GameLibraryTrainerRecord record,
        TrainerOptionItem option,
        Action<bool, bool> applyVisual)
    {
        if (!_trainerRunning || _trainerOptionPending) return;
        var opSeq = _trainerOpSeq;
        _trainerOptionPending = true;
        try
        {
            var pids = await Task.Run(() => GameLibraryTrainerService.FindRunningTrainerPids(record.ExePath));
            if (!IsLoaded || _game?.Id != game.Id || _trainerOpSeq != opSeq || _currentTrainerRecord?.ExePath != record.ExePath) return;
            if (pids.Count == 0)
            {
                _trainerRunning = false;
                GameLibraryTrainerService.ClearActiveHotkeys(game.Id);
                ResetTrainerOptionVisuals();
                ApplyTrainerRunningVisuals();
                ApplyTrainerOptionsEnabledState();
                SetTrainerBanner("修改器尚未运行，请先点击「启动修改器」", isError: true);
                return;
            }

            if (App.Main?.IsCurrentPage(this) != true) return;
            var sent = await GameLibraryTrainerService.SendHotkeyAsync(option.Hotkey);
            if (!IsLoaded || _game?.Id != game.Id || _trainerOpSeq != opSeq || _currentTrainerRecord?.ExePath != record.ExePath) return;
            if (!sent)
            {
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                SetTrainerBanner($"未能发送热键「{option.Hotkey}」，请检查按键与修改器权限", isError: true);
                return;
            }

            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            var nextOn = GameLibraryTrainerService.ToggleActiveHotkeyState(game.Id, option.Hotkey, isValueEdit: false);
            applyVisual(nextOn, false);
            SetTrainerBanner(nextOn
                ? $"已开启 {option.Hotkey} · {option.DisplayLabel}"
                : $"已切换关闭 {option.Hotkey} · {option.DisplayLabel}");
        }
        catch (Exception ex)
        {
            if (_game?.Id == game.Id && _trainerOpSeq == opSeq)
            {
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                SetTrainerBanner($"修改器操作失败：{ex.Message}", isError: true);
            }
        }
        finally
        {
            if (_trainerOpSeq == opSeq)
                _trainerOptionPending = false;
        }
    }

    private async Task AutoFetchTrainerAsync(GameLibraryEntry game, bool forcePicker)
    {
        if (_trainerBusy) return;
        CancelTrainerOperations();
        var opSeq = _trainerOpSeq;
        var cts = new CancellationTokenSource();
        _trainerCts = cts;
        var token = cts.Token;
        _trainerBusy = true;
        if (_trainerPrimaryButton is not null) _trainerPrimaryButton.IsEnabled = false;

        try
        {
            SetTrainerBanner($"正在搜索「{game.MatchName}」对应的风灵月影修改器…");
            var (bestUrl, bestName, candidates) = await GameLibraryTrainerService.SearchForGameAsync(game, token);
            if (token.IsCancellationRequested || _game?.Id != game.Id || _trainerOpSeq != opSeq) return;

            string? targetUrl = null;
            string? targetName = null;

            if (!forcePicker && !string.IsNullOrWhiteSpace(bestUrl))
            {
                targetUrl = bestUrl;
                targetName = bestName;
            }
            else if (candidates.Count > 0)
            {
                SetTrainerBanner(null);
                var chosen = await ShowTrainerCandidatePickerAsync(game, candidates);
                if (chosen is null || token.IsCancellationRequested || _game?.Id != game.Id || _trainerOpSeq != opSeq) return;
                targetUrl = chosen.Value.Url;
                targetName = chosen.Value.Name;
            }
            else
            {
                SetTrainerBanner($"未在风灵月影找到「{game.MatchName}」，可手动搜索或选择本地修改器", isError: true);
                var manual = await PromptManualTrainerSearchAsync(game, token);
                if (manual is null || token.IsCancellationRequested || _game?.Id != game.Id || _trainerOpSeq != opSeq) return;
                targetUrl = manual.Value.Url;
                targetName = manual.Value.Name;
            }

            var downloaded = await GameLibraryTrainerService.DownloadAndParseAsync(
                game,
                targetUrl,
                targetName,
                (msg, prog) => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested && _game?.Id == game.Id && _trainerOpSeq == opSeq)
                        SetTrainerBanner(msg, prog);
                }),
                token);

            if (token.IsCancellationRequested || _game?.Id != game.Id || _trainerOpSeq != opSeq) return;
            if (downloaded is null)
            {
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                SetTrainerBanner("下载修改器失败，请检查网络或稍后重试", isError: true);
                return;
            }

            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            RebuildTrainerSectionOnly(focusContent: true);
            SetTrainerBanner(downloaded.Options.Count > 0
                ? $"下载完成，已解析 {downloaded.Options.Count} 项快捷键，按 A 即可触发"
                : "修改器下载完成，点击「启动修改器」即可使用");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && _game?.Id == game.Id && _trainerOpSeq == opSeq)
            {
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                SetTrainerBanner($"获取修改器失败：{ex.Message}", isError: true);
            }
        }
        finally
        {
            if (_trainerOpSeq == opSeq)
            {
                _trainerBusy = false;
                if (_game?.Id == game.Id) ApplyTrainerRunningVisuals();
            }
        }
    }

    private async Task<TrainerCandidate?> ShowTrainerCandidatePickerAsync(GameLibraryEntry game, IReadOnlyList<TrainerCandidate> candidates)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = DialogMaxScrollHeight(196),
            Padding = new Thickness(4)
        };
        foreach (var cand in candidates)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(4, 5, 4, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = cand.Name,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = LauncherPageTheme.Ink,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            var badge = new Border
            {
                CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6)),
                Padding = new Thickness(8, 2.5, 8, 2.5),
                Background = LauncherPageTheme.AccentTint,
                BorderBrush = LauncherPageTheme.AccentBorder,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = $"匹配 {cand.Percent}%",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Accent
                }
            };
            Grid.SetColumn(badge, 1);
            row.Children.Add(badge);
            list.Items.Add(row);
        }
        list.SelectedIndex = 0;

        var pickerHost = new Border
        {
            MinWidth = DialogContentWidth,
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10)),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = list
        };
        var dialog = new ContentDialog
        {
            Title = CreateDialogHeader("选择风灵月影版本", $"{game.DisplayName} · 共找到 {candidates.Count} 个候选版本", "\uE896"),
            Content = pickerHost,
            PrimaryButtonText = "下载",
            CloseButtonText = "取消"
        };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary || list.SelectedIndex < 0)
            return null;
        return candidates[list.SelectedIndex];
    }

    private async Task<TrainerCandidate?> PromptManualTrainerSearchAsync(GameLibraryEntry game, CancellationToken token)
    {
        var box = CreateDialogTextBox(game.MatchName, "输入英文原名，例如 Elden Ring…");
        var searchBody = new StackPanel
        {
            Spacing = 10,
            MinWidth = DialogContentWidth,
            Children =
            {
                CreateDialogSectionCard(
                    "风灵月影索引搜索",
                    "英文原名或 Steam 商店标题命中率最高",
                    "\uE721",
                    CreateDialogLabeledField("游戏名称", box, "推荐英文名"))
            }
        };
        var searchDialog = new ContentDialog
        {
            Title = CreateDialogHeader("手动搜索修改器", game.DisplayName, "\uE721"),
            Content = searchBody,
            PrimaryButtonText = "搜索",
            CloseButtonText = "取消"
        };
        if (await ShowDialogAsync(searchDialog) != ContentDialogResult.Primary
            || token.IsCancellationRequested
            || _game?.Id != game.Id
            || string.IsNullOrWhiteSpace(box.Text))
            return null;

        var query = box.Text.Trim();
        SetTrainerBanner($"正在搜索「{query}」…");
        var entries = await TrainerService.GetTrainerIndexAsync(token);
        if (token.IsCancellationRequested || _game?.Id != game.Id) return null;
        var (bestUrl, bestName, candidates) = TrainerService.MatchEntriesForKeys(entries, [query]);
        if (candidates.Count > 0)
        {
            var picked = await ShowTrainerCandidatePickerAsync(game, candidates);
            return token.IsCancellationRequested || _game?.Id != game.Id ? null : picked;
        }
        if (!string.IsNullOrWhiteSpace(bestUrl))
            return new TrainerCandidate(bestName ?? query, bestUrl, 100, 100);
        SetTrainerBanner($"未找到与「{query}」匹配的修改器", isError: true);
        return null;
    }

    private async Task RefreshTrainerOptionsAsync(GameLibraryEntry game)
    {
        if (_trainerBusy || _currentTrainerRecord is not { } current) return;
        CancelTrainerOperations();
        var opSeq = _trainerOpSeq;
        var cts = new CancellationTokenSource();
        _trainerCts = cts;
        var token = cts.Token;
        _trainerBusy = true;
        if (_trainerPrimaryButton is not null) _trainerPrimaryButton.IsEnabled = false;

        try
        {
            var updated = await GameLibraryTrainerService.RefreshOptionsFromPageAsync(
                game,
                current,
                msg => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested && _game?.Id == game.Id && _trainerOpSeq == opSeq)
                        SetTrainerBanner(msg);
                }),
                token);
            if (token.IsCancellationRequested || _game?.Id != game.Id || _trainerOpSeq != opSeq) return;

            if (updated is null)
            {
                SetTrainerBanner("未读取到参数：可尝试先启动修改器后再点击刷新，或点右侧管理重新匹配版本", isError: true);
                return;
            }

            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            RebuildTrainerSectionOnly(focusContent: true);
            SetTrainerBanner($"已更新 {updated.Options.Count} 项修改器快捷键");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && _game?.Id == game.Id && _trainerOpSeq == opSeq)
                SetTrainerBanner($"刷新参数失败：{ex.Message}", isError: true);
        }
        finally
        {
            if (_trainerOpSeq == opSeq)
            {
                _trainerBusy = false;
                if (_game?.Id == game.Id) ApplyTrainerRunningVisuals();
            }
        }
    }

    private async Task PickLocalTrainerAsync(GameLibraryEntry game)
    {
        if (_trainerBusy) return;
        var opSeq = ++_trainerOpSeq;
        _trainerBusy = true;
        try
        {
            var file = await Picker(".exe").PickSingleFileAsync();
            if (file is null || _game?.Id != game.Id || _trainerOpSeq != opSeq) return;
            await Task.Run(() => GameLibraryTrainerService.BindLocalTrainer(game, file.Path));
            if (_game?.Id != game.Id || _trainerOpSeq != opSeq) return;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            RebuildTrainerSectionOnly(focusContent: true);
            SetTrainerBanner("已绑定本地修改器，可点击刷新自动匹配参数或启动后扫描热键");
        }
        catch (Exception ex)
        {
            if (_game?.Id == game.Id && _trainerOpSeq == opSeq)
                SetTrainerBanner($"绑定失败：{ex.Message}", isError: true);
        }
        finally
        {
            if (_trainerOpSeq == opSeq)
            {
                _trainerBusy = false;
                if (_game?.Id == game.Id) ApplyTrainerRunningVisuals();
            }
        }
    }

    private async Task OpenTrainerManageDialogAsync(GameLibraryEntry game)
    {
        if (_dialog is not null || XamlRoot is null) return;
        var theme = SettingsService.Current.EffectiveTileTheme;
        Func<Task>? nextAction = null;
        ContentDialog? dialog = null;

        Button DialogItem(string label, string subtitle, string glyph, Func<Task> action, bool danger = false) =>
            CreateDialogActionTile(label, subtitle, glyph, () =>
            {
                nextAction = action;
                dialog?.Hide();
                return Task.CompletedTask;
            }, danger: danger);

        var stack = new StackPanel { Spacing = 8, MinWidth = DialogContentWidth };
        if (_currentTrainerRecord is { } rec)
        {
            var exists = File.Exists(rec.ExePath);
            var pathTop = new Grid { ColumnSpacing = 8 };
            pathTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pathTop.Children.Add(new TextBlock
            {
                Text = "当前绑定程序",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.Ink,
                VerticalAlignment = VerticalAlignment.Center
            });
            var statusPill = new Border
            {
                CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6)),
                Padding = new Thickness(7, 2, 7, 2),
                Background = LauncherPageTheme.Card,
                BorderBrush = exists ? LauncherPageTheme.Success : LauncherPageTheme.Warning,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = exists ? "文件有效" : "文件缺失",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = exists ? LauncherPageTheme.Success : LauncherPageTheme.Warning
                }
            };
            Grid.SetColumn(statusPill, 1);
            pathTop.Children.Add(statusPill);

            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10)),
                Padding = new Thickness(12, 10, 12, 10),
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        pathTop,
                        new Border
                        {
                            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 7)),
                            Padding = new Thickness(9, 6, 9, 6),
                            Background = LauncherPageTheme.Card,
                            BorderBrush = LauncherPageTheme.Border,
                            BorderThickness = new Thickness(1),
                            Child = new TextBlock
                            {
                                Text = rec.ExePath,
                                FontSize = 11,
                                Foreground = LauncherPageTheme.MutedInk,
                                TextWrapping = TextWrapping.Wrap,
                                IsTextSelectionEnabled = true
                            }
                        }
                    }
                }
            });
        }

        stack.Children.Add(DialogItem("重新匹配风灵月影版本", "重新拉取候选列表并下载", "\uE896", () => AutoFetchTrainerAsync(game, forcePicker: true)));
        stack.Children.Add(DialogItem("手动输入英文名搜索", "自定义关键词精确检索修改器", "\uE721", async () =>
        {
            if (_trainerBusy) return;
            CancelTrainerOperations();
            var opSeq = _trainerOpSeq;
            var cts = new CancellationTokenSource();
            _trainerCts = cts;
            var token = cts.Token;
            _trainerBusy = true;
            if (_trainerPrimaryButton is not null) _trainerPrimaryButton.IsEnabled = false;
            try
            {
                var chosen = await PromptManualTrainerSearchAsync(game, token);
                if (chosen is null || token.IsCancellationRequested || _game?.Id != game.Id || _trainerOpSeq != opSeq) return;
                var downloaded = await GameLibraryTrainerService.DownloadAndParseAsync(
                    game,
                    chosen.Value.Url,
                    chosen.Value.Name,
                    (msg, prog) => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!token.IsCancellationRequested && _game?.Id == game.Id && _trainerOpSeq == opSeq)
                            SetTrainerBanner(msg, prog);
                    }),
                    token);
                if (token.IsCancellationRequested || _game?.Id != game.Id || _trainerOpSeq != opSeq) return;
                if (downloaded is not null)
                {
                    RebuildTrainerSectionOnly(focusContent: true);
                    SetTrainerBanner($"已切换修改器并解析 {downloaded.Options.Count} 项快捷键");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested && _game?.Id == game.Id && _trainerOpSeq == opSeq)
                    SetTrainerBanner($"操作失败：{ex.Message}", isError: true);
            }
            finally
            {
                if (_trainerOpSeq == opSeq)
                {
                    _trainerBusy = false;
                    if (_game?.Id == game.Id) ApplyTrainerRunningVisuals();
                }
            }
        }));
        stack.Children.Add(DialogItem("选择本地修改器 (.exe)", "手动绑定硬盘中已有的修改器程序", "\uE8DA", () => PickLocalTrainerAsync(game)));
        stack.Children.Add(DialogItem("打开修改器下载目录", "在资源管理器中查看已下载文件", "\uE8B7", () =>
        {
            TrainerService.OpenTrainersFolder();
            return Task.CompletedTask;
        }));

        if (_currentTrainerRecord is not null)
        {
            stack.Children.Add(new Border { Height = 1, Background = LauncherPageTheme.Border, Opacity = 0.28, Margin = new Thickness(0, 2, 0, 2) });
            stack.Children.Add(DialogItem("解除修改器绑定", "仅解除关联，不删除本地程序文件", "\uE74D", () =>
            {
                GameLibraryTrainerService.RemoveForGame(game.Id);
                RebuildTrainerSectionOnly(focusContent: true);
                return Task.CompletedTask;
            }, danger: true));
        }

        dialog = new ContentDialog
        {
            Title = CreateDialogHeader("修改器管理", game.DisplayName, "\uE713"),
            Content = new ScrollViewer { Content = stack, MaxHeight = DialogMaxScrollHeight(168) },
            CloseButtonText = "关闭"
        };
        await ShowDialogAsync(dialog);
        if (nextAction is not null && _game?.Id == game.Id) await nextAction();
    }
}
