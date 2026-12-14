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
    private readonly List<Button> _trainerOptionButtons = [];

    private void ResetTrainerViewState()
    {
        CancelTrainerOperations();
        StopTrainerMonitor();
        _trainerBusy = false;
        _trainerRunning = false;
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
        _trainerOptionButtons.Clear();
    }

    private void CancelTrainerOperations()
    {
        var prev = Interlocked.Exchange(ref _trainerCts, null);
        if (prev is null) return;
        try { prev.Cancel(); }
        catch { }
        finally { prev.Dispose(); }
    }

    private void StopTrainerMonitor()
    {
        _trainerMonitorTimer?.Stop();
        _trainerMonitorTimer = null;
    }

    private void StartTrainerMonitor(GameLibraryEntry game)
    {
        StopTrainerMonitor();
        if (_currentTrainerRecord is not { } record) return;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.IsRepeating = true;
        timer.Tick += async (_, _) =>
        {
            if (_game?.Id != game.Id || _currentTrainerRecord is null) { StopTrainerMonitor(); return; }
            if (_trainerBusy) return;
            var exePath = _currentTrainerRecord.ExePath;
            var running = await Task.Run(() => GameLibraryTrainerService.IsTrainerRunning(exePath));
            if (_trainerBusy || _game?.Id != game.Id || _currentTrainerRecord?.ExePath != exePath) return;
            if (running != _trainerRunning)
            {
                _trainerRunning = running;
                if (!running) GameLibraryTrainerService.ClearActiveHotkeys(game.Id);
                ApplyTrainerRunningVisuals();
                ApplyTrainerOptionsEnabledState();
                if (!running && CurrentDetailCardId == GameLibraryCardIds.Trainer)
                    RebuildTrainerSectionOnly(focusContent: false);
            }
        };
        _trainerMonitorTimer = timer;
        timer.Start();
    }

    private Control BuildTrainerSection(StackPanel body, GameLibraryEntry game)
    {
        body.Children.Add(BuildCompactHeroStrip(game));
        var content = new StackPanel { Spacing = 12, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, -40, 0, 0) };
        var primary = BuildTrainerCard(content, game);
        body.Children.Add(content);
        return primary;
    }

    private void RebuildTrainerSectionOnly(bool focusContent = true)
    {
        var trainerIndex = FindDetailSectionIndex(GameLibraryCardIds.Trainer);
        if (_game is not { } game || trainerIndex < 0) return;
        RestoreDetailCursorVisual();
        _detailCursor = null;
        _detailCursorOnNavBar = false;

        var section = _detailSections[trainerIndex];
        var body = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(0, 0, 0, DetailNavigation.Height + 24)
        };
        section.PrimaryFocusTarget = BuildTrainerSection(body, game);
        section.View.Content = body;
        var currentTheme = SettingsService.Current.TileTheme;
        GameThemeVisuals.ApplyPanelDetailsTo(body, currentTheme);
        GameThemeVisuals.ApplyTypography(body, currentTheme);
        section.View.ChangeView(null, 0, null, disableAnimation: true);
        if (focusContent && _detailSection == trainerIndex) FocusDetailContent();
    }

    private Control BuildTrainerCard(StackPanel host, GameLibraryEntry game)
    {
        StopTrainerMonitor();
        var theme = SettingsService.Current.TileTheme;
        var btnRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10));
        var record = GameLibraryTrainerService.LoadForGame(game);
        _currentTrainerRecord = record;
        _trainerRunning = record is not null && GameLibraryTrainerService.IsTrainerRunning(record.ExePath);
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
                _trainerBusy = true;
                try
                {
                    if (_trainerRunning) await StopCurrentTrainerAsync(game);
                    else await LaunchCurrentTrainerAsync(game);
                }
                finally { if (_game?.Id == game.Id) _trainerBusy = false; }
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
                Text = "点击「自动获取修改器」后，系统会解析修改器功能和快捷键。用方向键选中项目，按 A 触发功能或打开数字键盘编辑数值。",
                FontSize = 12,
                LineHeight = 19,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap
            });
            host.Children.Add(CreateDetailCard(guide));
            return primaryBtn;
        }

        var optionsHeader = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        optionsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        optionsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        optionsHeader.Children.Add(CreateSectionHeader(record.Options.Count > 0 ? $"功能与热键（{record.Options.Count}）" : "功能与热键", "\uE765"));
        var tipText = new TextBlock
        {
            Text = _trainerRunning ? "按 A 触发或编辑" : "请先启动修改器",
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        _trainerOptionsTipText = tipText;
        Grid.SetColumn(tipText, 1);
        optionsHeader.Children.Add(tipText);
        host.Children.Add(optionsHeader);

        _trainerOptionButtons.Clear();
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
            var optionGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            optionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var rowCount = (record.Options.Count + 1) / 2;
            for (var r = 0; r < rowCount; r++)
                optionGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (var i = 0; i < record.Options.Count; i++)
            {
                var option = record.Options[i];
                var cell = BuildTrainerOptionRow(game, record, option, activeKeys.Contains(option.Hotkey));
                _trainerOptionButtons.Add(cell);
                Grid.SetRow(cell, i / 2);
                Grid.SetColumn(cell, i % 2);
                optionGrid.Children.Add(cell);
            }
            host.Children.Add(optionGrid);
            ApplyTrainerOptionsEnabledState();
        }

        StartTrainerMonitor(game);
        return primaryBtn;
    }

    private Button BuildTrainerOptionRow(GameLibraryEntry game, GameLibraryTrainerRecord record, TrainerOptionItem option, bool isActive)
    {
        var theme = SettingsService.Current.TileTheme;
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

        var topLine = new Grid { ColumnSpacing = 6 };
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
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
            }
        }
        ApplyRowVisual(isActive);

        var rowBtn = new Button
        {
            Content = bodyStack,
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
        AutomationProperties.SetName(rowBtn, $"{(option.IsValueEdit ? "编辑数值" : "触发修改器")} {option.Hotkey} {option.DisplayLabel}");
        if (!string.IsNullOrWhiteSpace(option.Note))
            ToolTipService.SetToolTip(rowBtn, option.Note);

        rowBtn.Click += async (_, _) =>
        {
            if (_trainerBusy) return;
            await TriggerTrainerOptionAsync(game, record, option, ApplyRowVisual);
        };
        return rowBtn;
    }

    private void ApplyTrainerRunningVisuals()
    {
        if (_trainerPrimaryButton is null || _trainerPrimaryGlyph is null || _trainerPrimaryTitle is null || _trainerPrimarySubtext is null)
            return;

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
            var white = new SolidColorBrush(Microsoft.UI.Colors.White);
            _trainerPrimaryButton.Background = new SolidColorBrush(Color.FromArgb(255, 210, 52, 68));
            _trainerPrimaryButton.Foreground = white;
            _trainerPrimaryGlyph.Glyph = "\uE711";
            _trainerPrimaryGlyph.Foreground = white;
            _trainerPrimaryTitle.Text = "关闭修改器";
            _trainerPrimaryTitle.Foreground = white;
            _trainerPrimarySubtext.Text = "修改器运行中 · 按下方列表直接触发热键";
            _trainerPrimarySubtext.Foreground = white;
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
        _trainerStatusBanner.BorderBrush = isError ? LauncherPageTheme.Warning : LauncherPageTheme.AccentBorder;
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
        foreach (var btn in _trainerOptionButtons)
        {
            btn.IsEnabled = enabled;
            btn.Opacity = enabled ? 1.0 : 0.42;
        }
        if (_trainerOptionsTipText is not null)
        {
            _trainerOptionsTipText.Text = enabled ? "按 A 触发或编辑" : "请先启动修改器";
            _trainerOptionsTipText.Foreground = enabled ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        }
    }

    private async Task LaunchCurrentTrainerAsync(GameLibraryEntry game)
    {
        if (_currentTrainerRecord is not { } record) return;
        SetTrainerBanner(null);
        var err = await GameLibraryTrainerService.LaunchTrainerAsync(game, record.ExePath);
        if (_game?.Id != game.Id || _currentTrainerRecord?.ExePath != record.ExePath) return;
        if (err is not null)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            SetTrainerBanner($"无法启动修改器：{err}", isError: true);
            return;
        }
        _trainerRunning = true;
        ApplyTrainerRunningVisuals();
        ApplyTrainerOptionsEnabledState();
    }

    private async Task StopCurrentTrainerAsync(GameLibraryEntry game)
    {
        if (_currentTrainerRecord is not { } record) return;
        await GameLibraryTrainerService.StopTrainerAsync(record.ExePath);
        if (_game?.Id != game.Id || _currentTrainerRecord?.ExePath != record.ExePath) return;
        GameLibraryTrainerService.ClearActiveHotkeys(game.Id);
        _trainerRunning = false;
        ApplyTrainerRunningVisuals();
        ApplyTrainerOptionsEnabledState();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        RebuildTrainerSectionOnly(focusContent: true);
        SetTrainerBanner("已关闭修改器");
    }

    private async Task<(bool SendHotkey, string? CustomBanner)> EditTrainerValueAsync(GameLibraryEntry game, GameLibraryTrainerRecord record,
        TrainerOptionItem option, int pid)
    {
        TrainerValueEditor.Field[] fields;
        try
        {
            fields = await Task.Run(() => TrainerWindowHost.Values(pid));
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[修改器] 读取数值框异常，将尝试直接触发热键：{ex.Message}");
            fields = [];
        }
        if (!IsLoaded || _game?.Id != game.Id || App.Main?.IsCurrentPage(this) != true || !_trainerRunning)
            return (false, null);

        // 若修改器为纯自绘窗口（无 Win32 控件也无 UIA 数值框），不再反复弹“找不到窗口”打断手柄操作：
        // 有可用热键时按 A 直接触发原热键并给出清晰提示。
        if (fields.Length == 0)
        {
            if (!string.IsNullOrWhiteSpace(option.Hotkey))
                return (true, $"已触发 {option.Hotkey} · {option.DisplayLabel}（该修改器未公开数值框，已直接发送热键）");
            SetTrainerBanner("此修改器未公开可读取的数值框且无可用热键", isError: true);
            return (false, null);
        }

        var edits = record.Options.Where(o => o.IsValueEdit).ToList();
        var selected = TrainerValueEditor.Match(fields, option.Hotkey, option.RawLabel, edits.IndexOf(option), edits.Count, option.LocalizedLabel);
        if (selected < 0 && fields.Length == 1) selected = 0;

        static string InitialNumberText(string raw) =>
            TrainerValueEditor.TryExtractNumber(raw, out var n, out _) ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : raw;

        var picker = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "请选择对应的数值框",
            ItemsSource = fields.Select((f, i) => $"{i + 1} · {(f.Caption.Length == 0 ? "数值框" : f.Caption)}  ({(f.Value.Length == 0 ? "空" : f.Value)})").ToArray(),
            SelectedIndex = selected
        };
        var input = CreateDialogTextBox(selected < 0 ? "" : InitialNumberText(fields[selected].Value), "输入整数或小数");
        input.MaxLength = 30;
        var hasHotkey = !string.IsNullOrWhiteSpace(option.Hotkey);
        var trigger = new CheckBox
        {
            Content = hasHotkey ? $"写入后立即触发热键  {option.Hotkey}" : "无关联热键（仅写入数值）",
            IsChecked = hasHotkey,
            IsEnabled = hasHotkey
        };

        var labelLower = (option.RawLabel + " " + option.DisplayLabel).ToLowerInvariant();
        var isDecimalOption = labelLower.Contains("multiplier") || labelLower.Contains("speed")
            || labelLower.Contains("倍率") || labelLower.Contains("速度")
            || (selected >= 0 && fields[selected].Value.Contains('.'));
        decimal[] steps = isDecimalOption ? [-1m, -0.5m, -0.1m, 0.1m, 0.5m, 1m] : [-1000m, -100m, -10m, 10m, 100m, 1000m];
        var shoulderStep = isDecimalOption ? 0.5m : 100m;

        var replace = true;
        void AdjustBy(decimal delta)
        {
            var current = TrainerValueEditor.TryExtractNumber(input.Text, out var parsed, out _) ? parsed : 0m;
            var next = current + delta;
            if (isDecimalOption && current >= 0m && next < 0m) next = 0m;
            input.Text = next.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            replace = false;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        }

        // 手柄快捷步进条（支持方向键 + A，也支持任意位置按 LB / RB 快捷增减）
        var stepBar = new Grid { ColumnSpacing = 5 };
        for (var i = 0; i < steps.Length; i++)
        {
            stepBar.ColumnDefinitions.Add(new ColumnDefinition());
            var delta = steps[i];
            var stepBtn = new Button
            {
                Content = delta > 0 ? $"+{delta.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)}" : delta.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 34,
                Padding = new Thickness(2),
                FontSize = 12,
                CornerRadius = new CornerRadius(8)
            };
            stepBtn.Click += (_, _) => AdjustBy(delta);
            Grid.SetColumn(stepBtn, i);
            stepBar.Children.Add(stepBtn);
        }

        // 醒目的「写入并触发」主按钮：光标默认停在此按钮（已匹配时），按 LB/RB 调好数值后直接按 A 即可触发！
        var applyBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 40,
            CornerRadius = new CornerRadius(10),
            Background = LauncherPageTheme.Accent,
            Foreground = LauncherPageTheme.OnAccent,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold
        };
        void UpdateApplyButtonText()
        {
            applyBtn.Content = trigger.IsChecked == true && hasHotkey
                ? $"写入数值并触发 {option.Hotkey}（按 A）"
                : "确认写入数值（按 A）";
        }
        UpdateApplyButtonText();

        var pad = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (var i = 0; i < 4; i++) pad.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 4; i++) pad.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] keys = ["7", "8", "9", "⌫", "4", "5", "6", "清空", "1", "2", "3", "±", "0", "."];
        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            var button = new Button
            {
                Content = key, HorizontalAlignment = HorizontalAlignment.Stretch, Height = 34,
                Padding = new Thickness(3), CornerRadius = new CornerRadius(8)
            };
            button.Click += (_, _) =>
            {
                var text = input.Text;
                input.Text = key switch
                {
                    "⌫" => text.Length == 0 ? "" : text[..^1],
                    "清空" => "",
                    "±" => text.StartsWith('-') ? text[1..] : "-" + text,
                    "." => replace || text.Length == 0 ? "0." : text.Contains('.') || text.Contains(',') ? text : text + ".",
                    _ => replace ? key : text + key
                };
                replace = false;
            };
            Grid.SetRow(button, i / 4);
            Grid.SetColumn(button, i == 13 ? 3 : i % 4);
            if (i == 12) Grid.SetColumnSpan(button, 3);
            pad.Children.Add(button);
        }

        var shoulderHint = new TextBlock
        {
            Text = $"手柄快捷调值：LB -{shoulderStep.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} / RB +{shoulderStep.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} · 选中下方按钮按 A 或随时按 X 立即生效",
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        };

        var dialog = new ContentDialog
        {
            Title = CreateDialogHeader("编辑数值", option.DisplayLabel, "\uE70F"),
            Content = new StackPanel
            {
                Spacing = 8, MinWidth = DialogContentWidth,
                Children = { picker, input, stepBar, applyBtn, pad, trigger, shoulderHint }
            },
            PrimaryButtonText = "写入", CloseButtonText = "取消"
        };
        applyBtn.Click += (_, _) => ConfirmDialogPrimary(dialog);
        trigger.Checked += (_, _) => UpdateApplyButtonText();
        trigger.Unchecked += (_, _) => UpdateApplyButtonText();
        void Validate()
        {
            var ok = picker.SelectedIndex >= 0 && TrainerValueEditor.TryNumber(input.Text, out _);
            dialog.IsPrimaryButtonEnabled = ok;
            applyBtn.IsEnabled = ok;
        }
        input.TextChanged += (_, _) => { if (input.FocusState != FocusState.Unfocused) replace = false; Validate(); };
        input.GotFocus += (_, _) => input.SelectAll();
        picker.SelectionChanged += (_, _) =>
        {
            input.Text = picker.SelectedIndex < 0 ? "" : InitialNumberText(fields[picker.SelectedIndex].Value);
            replace = true;
            Validate();
        };
        Validate();

        _dialogPreferredInitialControl = selected >= 0 && applyBtn.IsEnabled ? applyBtn : picker;
        _dialogExtraGamepadHandler = buttons =>
        {
            if (buttons.HasFlag(GamepadButtons.LeftShoulder))
            {
                AdjustBy(-shoulderStep);
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.RightShoulder))
            {
                AdjustBy(shoulderStep);
                return true;
            }
            return false;
        };

        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary || picker.SelectedIndex < 0
            || !TrainerValueEditor.TryNumber(input.Text, out var value) || !IsLoaded || _game?.Id != game.Id)
            return (false, null);

        var field = fields[picker.SelectedIndex];
        await Task.Run(() =>
        {
            if (!GameLibraryTrainerService.FindRunningTrainerPids(record.ExePath).Contains(pid))
                throw new InvalidOperationException("修改器已退出，请重新启动");
            TrainerWindowHost.Values(pid, field.Id, value);
        });
        if (trigger.IsChecked == true && hasHotkey)
            return (true, $"{option.DisplayLabel} 已写入 {value} 并触发 {option.Hotkey}");

        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        SetTrainerBanner($"{option.DisplayLabel} 已写入 {value}");
        return (false, null);
    }

    private bool _trainerOptionPending;
    private async Task TriggerTrainerOptionAsync(
        GameLibraryEntry game,
        GameLibraryTrainerRecord record,
        TrainerOptionItem option,
        Action<bool, bool> applyVisual)
    {
        if (!_trainerRunning || _trainerOptionPending) return;
        _trainerOptionPending = true;
        try
        {
            var pids = await Task.Run(() => GameLibraryTrainerService.FindRunningTrainerPids(record.ExePath));
            if (pids.Count == 0)
            {
                _trainerRunning = false;
                GameLibraryTrainerService.ClearActiveHotkeys(game.Id);
                ApplyTrainerRunningVisuals();
                ApplyTrainerOptionsEnabledState();
                SetTrainerBanner("修改器尚未运行，请先点击「启动修改器」", isError: true);
                return;
            }

            string? editBanner = null;
            if (option.IsValueEdit)
            {
                if (pids.Count != 1) throw new InvalidOperationException("检测到多个修改器实例，请只保留一个");
                var editResult = await EditTrainerValueAsync(game, record, option, pids.Single());
                if (!editResult.SendHotkey) return;
                editBanner = editResult.CustomBanner;
            }
            if (!IsLoaded || _game?.Id != game.Id || App.Main?.IsCurrentPage(this) != true) return;
            var sent = await GameLibraryTrainerService.SendHotkeyAsync(option.Hotkey);
            if (!sent)
            {
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                SetTrainerBanner($"未能发送热键「{option.Hotkey}」，请检查按键与修改器权限", isError: true);
                return;
            }

            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            if (option.IsValueEdit)
            {
                applyVisual(false, true);
                SetTrainerBanner(editBanner ?? $"已发送 {option.Hotkey} · {option.DisplayLabel}");
                _ = Task.Delay(1100).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => applyVisual(false, false)));
            }
            else
            {
                var nextOn = GameLibraryTrainerService.ToggleActiveHotkeyState(game.Id, option.Hotkey, isValueEdit: false);
                applyVisual(nextOn, false);
                SetTrainerBanner(nextOn
                    ? $"已开启 {option.Hotkey} · {option.DisplayLabel}"
                    : $"已切换关闭 {option.Hotkey} · {option.DisplayLabel}");
            }
        }
        catch (Exception ex)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            SetTrainerBanner($"修改器操作失败：{ex.Message}", isError: true);
        }
        finally { _trainerOptionPending = false; }
    }

    private async Task AutoFetchTrainerAsync(GameLibraryEntry game, bool forcePicker)
    {
        if (_trainerBusy) return;
        CancelTrainerOperations();
        var cts = new CancellationTokenSource();
        _trainerCts = cts;
        var token = cts.Token;
        _trainerBusy = true;

        try
        {
            SetTrainerBanner($"正在搜索「{game.MatchName}」对应的风灵月影修改器…");
            var (bestUrl, bestName, candidates) = await GameLibraryTrainerService.SearchForGameAsync(game, token);
            if (token.IsCancellationRequested || _game?.Id != game.Id) return;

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
                if (chosen is null || token.IsCancellationRequested || _game?.Id != game.Id) return;
                targetUrl = chosen.Value.Url;
                targetName = chosen.Value.Name;
            }
            else
            {
                SetTrainerBanner($"未在风灵月影找到「{game.MatchName}」，可手动搜索或选择本地修改器", isError: true);
                var manual = await PromptManualTrainerSearchAsync(game, token);
                if (manual is null || token.IsCancellationRequested || _game?.Id != game.Id) return;
                targetUrl = manual.Value.Url;
                targetName = manual.Value.Name;
            }

            var downloaded = await GameLibraryTrainerService.DownloadAndParseAsync(
                game,
                targetUrl,
                targetName,
                (msg, prog) => DispatcherQueue.TryEnqueue(() => SetTrainerBanner(msg, prog)),
                token);

            if (token.IsCancellationRequested || _game?.Id != game.Id) return;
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
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            SetTrainerBanner($"获取修改器失败：{ex.Message}", isError: true);
        }
        finally
        {
            _trainerBusy = false;
        }
    }

    private async Task<TrainerCandidate?> ShowTrainerCandidatePickerAsync(GameLibraryEntry game, IReadOnlyList<TrainerCandidate> candidates)
    {
        var theme = SettingsService.Current.TileTheme;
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
            || string.IsNullOrWhiteSpace(box.Text))
            return null;

        SetTrainerBanner($"正在搜索「{box.Text.Trim()}」…");
        var entries = await TrainerService.GetTrainerIndexAsync(token);
        var (bestUrl, bestName, candidates) = TrainerService.MatchEntriesForKeys(entries, [box.Text.Trim()]);
        if (candidates.Count > 0)
            return await ShowTrainerCandidatePickerAsync(game, candidates);
        if (!string.IsNullOrWhiteSpace(bestUrl))
            return new TrainerCandidate(bestName ?? box.Text.Trim(), bestUrl, 100, 100);
        SetTrainerBanner($"未找到与「{box.Text.Trim()}」匹配的修改器", isError: true);
        return null;
    }

    private async Task RefreshTrainerOptionsAsync(GameLibraryEntry game)
    {
        if (_trainerBusy || _currentTrainerRecord is not { } current) return;
        CancelTrainerOperations();
        var cts = new CancellationTokenSource();
        _trainerCts = cts;
        var token = cts.Token;
        _trainerBusy = true;

        try
        {
            var updated = await GameLibraryTrainerService.RefreshOptionsFromPageAsync(
                game,
                current,
                msg => DispatcherQueue.TryEnqueue(() => SetTrainerBanner(msg)),
                token);
            if (token.IsCancellationRequested || _game?.Id != game.Id) return;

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
            SetTrainerBanner($"刷新参数失败：{ex.Message}", isError: true);
        }
        finally
        {
            _trainerBusy = false;
        }
    }

    private async Task PickLocalTrainerAsync(GameLibraryEntry game)
    {
        try
        {
            var file = await Picker(".exe").PickSingleFileAsync();
            if (file is null || _game?.Id != game.Id) return;
            GameLibraryTrainerService.BindLocalTrainer(game, file.Path);
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            RebuildTrainerSectionOnly(focusContent: true);
            SetTrainerBanner("已绑定本地修改器，可点击刷新自动匹配参数或启动后扫描热键");
        }
        catch (Exception ex)
        {
            SetTrainerBanner($"绑定失败：{ex.Message}", isError: true);
        }
    }

    private async Task OpenTrainerManageDialogAsync(GameLibraryEntry game)
    {
        if (_dialog is not null || XamlRoot is null) return;
        var theme = SettingsService.Current.TileTheme;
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
            CancelTrainerOperations();
            var cts = new CancellationTokenSource();
            _trainerCts = cts;
            _trainerBusy = true;
            try
            {
                var chosen = await PromptManualTrainerSearchAsync(game, cts.Token);
                if (chosen is null || _game?.Id != game.Id) return;
                var downloaded = await GameLibraryTrainerService.DownloadAndParseAsync(
                    game,
                    chosen.Value.Url,
                    chosen.Value.Name,
                    (msg, prog) => DispatcherQueue.TryEnqueue(() => SetTrainerBanner(msg, prog)),
                    cts.Token);
                if (downloaded is not null && _game?.Id == game.Id)
                {
                    RebuildTrainerSectionOnly(focusContent: true);
                    SetTrainerBanner($"已切换修改器并解析 {downloaded.Options.Count} 项快捷键");
                }
            }
            catch (Exception ex) { SetTrainerBanner($"操作失败：{ex.Message}", isError: true); }
            finally { _trainerBusy = false; }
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
        if (nextAction is not null) await nextAction();
    }
}
