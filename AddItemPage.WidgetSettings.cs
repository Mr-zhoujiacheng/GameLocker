using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace GameLocker;

public sealed partial class AddItemPage
{
    private sealed record WidgetChoice(string Title, Button Button, TextBlock Value);
    private sealed record InlineWidgetChoice(ComboBox Source, int Index);

    private readonly Dictionary<ComboBox, WidgetChoice> _widgetChoices = [];
    private readonly Dictionary<ComboBox, RadioButton[]> _widgetInlineGroups = [];
    private readonly Dictionary<RadioButton, InlineWidgetChoice> _widgetInlineChoices = [];
    private readonly Dictionary<int, Button> _editCategoryTabs = [];
    private readonly List<Button> _widgetChoiceRows = [];
    private readonly List<(object Item, int Index)> _widgetChoiceItems = [];
    private ComboBox? _widgetChoiceSource;
    private int _widgetChoiceCursor = -1;
    private bool _singleColumnWidgetLayout;
    private bool _widgetSettingsInitialized;

    private static SolidColorBrush WidgetChoiceSelectedBackground => LauncherPageTheme.AccentTint;
    private static SolidColorBrush WidgetChoiceSelectedBorder => LauncherPageTheme.AccentBorder;

    private void InitializeWidgetSettings()
    {
        if (_widgetSettingsInitialized) return;
        _widgetSettingsInitialized = true;

        var hosts = FindWidgetChoiceHosts(SectionExtraBody).Concat(FindWidgetChoiceHosts(SectionAdvancedBody))
            .ToDictionary(pair => pair.Source, pair => pair.Host);
        InstallInlineWidgetChoice(PerfFrameLimitBackendCombo, hosts[PerfFrameLimitBackendCombo], "全局锁帧技术");
        InstallInlineWidgetChoice(TranslateEngineCombo, hosts[TranslateEngineCombo], "翻译引擎");
        InstallInlineWidgetChoice(LosslessEngineCombo, hosts[LosslessEngineCombo], "帧生成引擎");

        (ComboBox Source, string Title)[] choices =
        [
            (LosslessProfileCombo, "同步配置"),
            (LosslessFgAlgoCombo, "帧生成算法"),
            (LosslessFgModeCombo, "生成模式"),
            (FrayxelQualityCombo, "合成档位"),
            (FrayxelModeCombo, "生成模式"),
            (LosslessScalingTypeCombo, "缩放算法"),
            (LosslessScalingModeCombo, "缩放模式"),
            (LosslessCaptureApiCombo, "捕获 API"),
            (LosslessSyncModeCombo, "同步模式"),
            (LosslessQueueTargetCombo, "队列目标"),
            (LosslessMaxLatencyCombo, "最大帧延迟"),
            (OptiVersionCombo, "OptiScaler 版本"), (OptiVersionTagCombo, "具体版本"),
            (OptiDllCombo, "注入 DLL 名"), (OptiUpscalerCombo, "画质提升"),
            (OptiFsr4PresetCombo, "FSR4 画质档"), (OptiFsr4FilesCombo, "FSR4 文件"),
            (OptiFsr4VersionCombo, "FSR4 具体版本"), (OptiFgInputCombo, "帧生成输入"),
            (OptiFgOutputCombo, "帧生成输出"), (OptiFgMultiplierCombo, "帧生成倍数"),
            (OptiRestoreCombo, "已备份的游戏"), (ProxyNodeCombo, "节点"),
            (TranslateSourceCombo, "识别语言（源）"), (TranslateTargetCombo, "目标语言"),
        ];
        foreach (var (source, title) in choices) InstallWidgetChoice(source, hosts[source], title);
    }

    // 导航时 WinUI 尚未为折叠页建立可视父节点。直接沿表单声明的容器查找。
    private static IEnumerable<(ComboBox Source, Panel Host)> FindWidgetChoiceHosts(UIElement element)
    {
        if (element is Border { Child: { } child })
        {
            foreach (var match in FindWidgetChoiceHosts(child)) yield return match;
        }
        if (element is not Panel panel) yield break;
        foreach (var entry in panel.Children)
        {
            if (entry is ComboBox source) yield return (source, panel);
            else foreach (var match in FindWidgetChoiceHosts(entry)) yield return match;
        }
    }

    private Button CreateWidgetSettingButton() =>
        new() { Style = (Style)Resources["WidgetSettingButtonStyle"] };

    private void UpdateEditCategoryTabs()
    {
        var visible = !_browsing && _visiblePages.Count > 1;
        EditCategoryTabRail.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        EditCategoryTabs.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;

        if (!_editCategoryTabs.Keys.SequenceEqual(_visiblePages))
        {
            EditCategoryTabs.Children.Clear();
            EditCategoryTabs.ColumnDefinitions.Clear();
            _editCategoryTabs.Clear();
            var tabStyle = (Style)Resources["CategoryTabButtonStyle"];
            foreach (var page in _visiblePages)
            {
                var tab = new Button { Style = tabStyle };
                tab.Click += (_, _) => SwitchPage(page);
                Grid.SetColumn(tab, _editCategoryTabs.Count);
                EditCategoryTabs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                EditCategoryTabs.Children.Add(tab);
                _editCategoryTabs.Add(page, tab);
            }
        }

        foreach (var (page, tab) in _editCategoryTabs)
        {
            var selected = page == _pageIndex;
            tab.Content = new TextBlock
            {
                Text = PageTitleOf(page),
                FontSize = 13.5,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            };
            AutomationProperties.SetName(tab, PageTitleOf(page));
            StyleCategoryTab(tab, selected);
        }
    }

    private static void StyleCategoryTab(Button button, bool selected)
    {
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        if (selected)
        {
            button.Background = WidgetChoiceSelectedBackground;
            button.Foreground = LauncherPageTheme.Ink;
        }
        else
        {
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.ForegroundProperty);
        }
        AutomationProperties.SetItemStatus(button, selected ? "当前已选" : "");
    }

    private static void StyleWidgetSelection(Button button, bool selected)
    {
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        if (selected)
        {
            button.Background = WidgetChoiceSelectedBackground;
            button.BorderBrush = WidgetChoiceSelectedBorder;
        }
        else
        {
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.BorderBrushProperty);
        }
        AutomationProperties.SetItemStatus(button, selected ? "当前已选" : "");
    }

    // 由原控件继续承载配置值及 SelectionChanged 处理。界面和导航使用卡片。
    private static void PlaceWidgetChoice(ComboBox source, Panel host, FrameworkElement replacement, string title)
    {
        var index = host.Children.IndexOf(source);
        if (index > 0 && host.Children[index - 1] is TextBlock label && label.Text == title)
            label.Visibility = Visibility.Collapsed;

        source.Visibility = Visibility.Collapsed;
        source.IsTabStop = false;
        if (host is Grid)
        {
            Grid.SetRow(replacement, Grid.GetRow(source));
            Grid.SetColumn(replacement, Grid.GetColumn(source));
            Grid.SetRowSpan(replacement, Grid.GetRowSpan(source));
            Grid.SetColumnSpan(replacement, Grid.GetColumnSpan(source));
        }
        replacement.Margin = source.Margin;
        host.Children.Insert(index + 1, replacement);
    }

    private void InstallInlineWidgetChoice(ComboBox source, Panel host, string title)
    {
        var group = new StackPanel { Spacing = 8 };
        group.Children.Add(new TextBlock { Text = title, Style = (Style)Resources["EditFieldLabelStyle"] });
        var grid = new Grid { ColumnSpacing = 8 };
        var radios = new RadioButton[source.Items.Count];
        for (var index = 0; index < radios.Length; index++)
        {
            var label = WidgetOptionLabel(source.Items[index]);
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (source.Items[index] is ComboBoxItem { Content: Panel original }
                && original.Children.OfType<Image>().FirstOrDefault() is { } icon)
                content.Children.Add(new Image { Source = icon.Source, Width = 20, Height = 20 });
            content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var radio = new RadioButton { Content = content, GroupName = source.Name, Padding = new Thickness(10, 0, 8, 0) };
            AutomationProperties.SetName(radio, label);
            _widgetInlineChoices.Add(radio, new InlineWidgetChoice(source, index));
            radio.Click += (_, _) => CommitInlineWidgetChoice(radio);
            Grid.SetColumn(radio, index);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(radio);
            radios[index] = radio;
        }
        group.Children.Add(grid);
        PlaceWidgetChoice(source, host, group, title);
        _widgetInlineGroups.Add(source, radios);

        void SyncSelection()
        {
            for (var i = 0; i < radios.Length; i++) radios[i].IsChecked = source.SelectedIndex == i;
        }
        source.SelectionChanged += (_, _) => SyncSelection();
        SyncSelection();
    }

    private void CommitInlineWidgetChoice(RadioButton radio)
    {
        var choice = _widgetInlineChoices[radio];
        FocusWidgetFormControl(radio);
        CommitWidgetOption(choice.Source, choice.Index);
    }

    private void FocusWidgetFormControl(Control control)
    {
        var index = Array.IndexOf(_formControls, control);
        if (index >= 0) FocusForm(_formIndex = index);
    }

    private void InstallWidgetChoice(ComboBox source, Panel host, string title)
    {
        var value = new TextBlock
        {
            FontSize = 13, Opacity = 0.73, TextWrapping = TextWrapping.Wrap,
            MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 12, Opacity = 0.63, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(value, 1);
        Grid.SetColumn(chevron, 2);
        content.Children.Add(label);
        content.Children.Add(value);
        content.Children.Add(chevron);
        var button = CreateWidgetSettingButton();
        button.Content = content;
        button.Click += (_, _) => OpenWidgetChoice(source);
        PlaceWidgetChoice(source, host, button, title);

        var choice = new WidgetChoice(title, button, value);
        _widgetChoices.Add(source, choice);
        source.SelectionChanged += (_, _) => SyncWidgetChoice(source, choice);
        source.RegisterPropertyChangedCallback(IsEnabledProperty, (_, _) => SyncWidgetChoice(source, choice));
        SyncWidgetChoice(source, choice);
    }

    private static string WidgetOptionLabel(object? item) => item switch
    {
        ProxyNodeOption node => node.Label,
        ComboBoxItem { Content: Panel panel } => panel.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "",
        ComboBoxItem entry => entry.Content?.ToString() ?? "",
        _ => item?.ToString() ?? "",
    };

    private static void SyncWidgetChoice(ComboBox source, WidgetChoice choice)
    {
        var label = WidgetOptionLabel(source.SelectedItem);
        choice.Value.Text = label.Length != 0 ? label : source.PlaceholderText is { Length: > 0 } prompt ? prompt : "请选择";
        choice.Button.IsEnabled = source.IsEnabled;
        AutomationProperties.SetName(choice.Button, $"{choice.Title}，{choice.Value.Text}");
    }

    private IEnumerable<Control> WidgetNavigationControls(Control control) =>
        control is ComboBox source && _widgetInlineGroups.TryGetValue(source, out var radios) ? radios : [control];

    private void OpenWidgetChoice(ComboBox source)
    {
        if (_pageSwitching || _widgetChoiceSource is not null || !source.IsEnabled) return;
        if (ReferenceEquals(source, LosslessProfileCombo)) ReloadLosslessProfiles(CurrentLosslessProfile());

        EndTextEditing(focusCursor: false);
        _glow?.Hide();
        _widgetChoiceSource = source;
        WidgetChoiceTitle.Text = _widgetChoices[source].Title;
        WidgetChoiceOverlay.Visibility = Visibility.Visible;
        PopulateWidgetChoiceRows();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
    }

    private void PopulateWidgetChoiceRows()
    {
        if (_widgetChoiceSource is not { } source) return;
        WidgetChoiceRows.Children.Clear();
        _widgetChoiceRows.Clear();
        _widgetChoiceItems.Clear();
        _widgetChoiceCursor = -1;
        for (var index = 0; index < source.Items.Count; index++)
        {
            var item = source.Items[index];
            if (item is ComboBoxItem { IsEnabled: false }) continue;
            var row = CreateWidgetSettingButton();
            var selected = index == source.SelectedIndex;
            var label = WidgetOptionLabel(item);
            var content = new Grid { ColumnSpacing = 12 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var delayText = (item as ProxyNodeOption)?.DelayText;
            if (!string.IsNullOrEmpty(delayText))
            {
                var latency = new TextBlock { Text = delayText, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(latency, 1);
                content.Children.Add(latency);
            }
            var mark = new FontIcon { Glyph = "\uE73E", FontSize = 14, Opacity = selected ? 1 : 0 };
            Grid.SetColumn(mark, 2);
            content.Children.Add(mark);
            row.Content = content;
            AutomationProperties.SetName(row, string.IsNullOrEmpty(delayText) ? label : $"{label}，{delayText}");
            StyleWidgetSelection(row, selected);
            var cursor = _widgetChoiceRows.Count;
            row.Click += (_, _) => ConfirmWidgetChoice(cursor);
            row.GotFocus += (_, _) => HighlightWidgetChoiceRow(cursor);
            _widgetChoiceRows.Add(row);
            _widgetChoiceItems.Add((item, index));
            WidgetChoiceRows.Children.Add(row);
        }
        if (_widgetChoiceRows.Count == 0)
        {
            WidgetChoiceRows.Children.Add(new TextBlock { Text = "暂无可选项", Opacity = 0.72, Margin = new Thickness(4) });
            WidgetChoiceOverlay.UpdateLayout();
            WidgetChoiceBackButton.Focus(FocusState.Programmatic);
            return;
        }
        var current = _widgetChoiceItems.FindIndex(entry => entry.Index == source.SelectedIndex);
        WidgetChoiceOverlay.UpdateLayout();
        MoveWidgetChoiceCursor(Math.Max(0, current));
    }

    private void HighlightWidgetChoiceRow(int index)
    {
        if (_widgetChoiceCursor >= 0 && _widgetChoiceCursor != index)
        {
            var previous = _widgetChoiceRows[_widgetChoiceCursor];
            if (_widgetChoiceItems[_widgetChoiceCursor].Index == _widgetChoiceSource?.SelectedIndex)
                previous.BorderBrush = WidgetChoiceSelectedBorder;
            else
                previous.ClearValue(Control.BorderBrushProperty);
        }
        _widgetChoiceCursor = index;
        _widgetChoiceRows[index].BorderBrush = CursorBrush;
    }

    private void MoveWidgetChoiceCursor(int index)
    {
        if (_widgetChoiceRows.Count == 0) return;
        index = Math.Clamp(index, 0, _widgetChoiceRows.Count - 1);
        var row = _widgetChoiceRows[index];
        HighlightWidgetChoiceRow(index);
        row.Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_widgetChoiceSource is not null && _widgetChoiceCursor >= 0
                && ReferenceEquals(_widgetChoiceRows[_widgetChoiceCursor], row))
                SelectionGlow.ScrollIntoView(WidgetChoiceScroll, row);
        });
    }

    private void ConfirmWidgetChoice(int cursor)
    {
        if (_widgetChoiceSource is not { } source || cursor < 0 || cursor >= _widgetChoiceItems.Count) return;
        var entry = _widgetChoiceItems[cursor];
        // 异步刷新可能已经替换列表。按对象重找，避免提交到同一位置的新条目。
        var index = source.Items.IndexOf(entry.Item);
        if (index < 0)
        {
            PopulateWidgetChoiceRows();
            return;
        }
        CloseWidgetChoice();
        CommitWidgetOption(source, index);
    }

    private void CommitWidgetOption(ComboBox source, int index)
    {
        if (source.SelectedIndex == index) return;
        source.SelectedIndex = index;
        MarkDirty();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void CloseWidgetChoice(bool restoreFocus = true)
    {
        if (_widgetChoiceSource is not { } source) return;
        _widgetChoiceSource = null;
        _widgetChoiceCursor = -1;
        WidgetChoiceOverlay.Visibility = Visibility.Collapsed;
        WidgetChoiceRows.Children.Clear();
        _widgetChoiceRows.Clear();
        _widgetChoiceItems.Clear();
        var index = Array.IndexOf(_formControls, source);
        if (!restoreFocus || index < 0) return;
        FocusForm(_formIndex = index);
        _widgetChoices[source].Button.Focus(FocusState.Programmatic);
    }

    private void OnWidgetChoiceBackClick(object sender, RoutedEventArgs e) => CloseWidgetChoice();

    private void OnWidgetChoiceKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Up: MoveWidgetChoiceCursor(_widgetChoiceCursor - 1); break;
            case VirtualKey.Down: MoveWidgetChoiceCursor(_widgetChoiceCursor + 1); break;
            case VirtualKey.Escape: CloseWidgetChoice(); break;
            // 实体手柄由 MainWindow 转发，避免 WinUI 同时触发按钮或滚动。
            case VirtualKey.GamepadA:
            case VirtualKey.GamepadB:
            case VirtualKey.GamepadDPadUp:
            case VirtualKey.GamepadDPadDown:
            case VirtualKey.GamepadDPadLeft:
            case VirtualKey.GamepadDPadRight:
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void HandleWidgetChoiceGamepad(GamepadButtons buttons)
    {
        if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View)) CloseWidgetChoice();
        else if (buttons.HasFlag(GamepadButtons.DPadUp)) MoveWidgetChoiceCursor(_widgetChoiceCursor - 1);
        else if (buttons.HasFlag(GamepadButtons.DPadDown)) MoveWidgetChoiceCursor(_widgetChoiceCursor + 1);
        else if (buttons.HasFlag(GamepadButtons.A)) ConfirmWidgetChoice(_widgetChoiceCursor);
    }

    private void LayoutProjectSettings(double formWidth)
    {
        if (_isWidget) return;

        var width = formWidth - CardFront.Padding.Left - CardFront.Padding.Right
            - CardFront.BorderThickness.Left - CardFront.BorderThickness.Right;
        SectionLaunchBody.Visibility = _isGroup ? Visibility.Collapsed : Visibility.Visible;
        LayoutOptionGrid(ProjectBasicCards, !_isGroup && width >= 620 ? 2 : 1);
        LayoutOptionGrid(IconCoverSection, width >= 560 ? 2 : 1);
    }

    private void LayoutWidgetSettings(double width)
    {
        if (!_isWidget) return;

        var contentWidth = Math.Max(0, width - CardFront.Padding.Left - CardFront.Padding.Right
            - CardFront.BorderThickness.Left - CardFront.BorderThickness.Right);
        var contentHeight = EditorContentHeight();
        var split = contentWidth >= 760;
        var halfWidth = split ? (contentWidth - 12) / 2 : contentWidth;
        var cardWidth = halfWidth - 34;

        if (PhotoSettingsPanel.Visibility == Visibility.Visible)
        {
            var photoSplit = contentWidth >= 510;
            LayoutWidgetCards(PhotoSettingsPanel, photoSplit, contentHeight, 1,
                [(0, 0, 1, 1), (0, 1, 1, 1)]);
            if (photoSplit)
                PhotoSettingsPanel.ColumnDefinitions[0].Width = new GridLength(1.5, GridUnitType.Star);
            else
                PhotoSettingsPanel.RowDefinitions[0].Height = GridLength.Auto;

            var previewWidth = photoSplit ? (contentWidth - 12) / 2.5 : contentWidth;
            var previewBudget = photoSplit ? contentHeight - 62 : contentHeight * 0.44;
            PhotoSettingsPreviewViewport.Height = PreviewHeight(previewWidth - 34, previewBudget);
        }

        var splitSections = contentWidth >= 660;
        var sectionWidth = splitSections ? (contentWidth - 12) / 2 : contentWidth;
        if (WallpaperRow.Visibility == Visibility.Visible)
        {
            LayoutWidgetCards(WallpaperRow, splitSections, 0, 2,
                [(0, 0, 1, 1), (0, 1, 2, 1), (1, 0, 1, 1)]);
            WpPreview.Height = PreviewHeight((sectionWidth - 34) * 9 / 16, contentHeight * 0.42);
        }
        if (KeyboardRow.Visibility == Visibility.Visible)
            LayoutOptionGrid(KeyboardRow, splitSections ? 2 : 1);
        if (FileTransferRow.Visibility == Visibility.Visible)
            LayoutOptionGrid(FileTransferRow, splitSections ? 2 : 1);
        if (LosslessRow.Visibility == Visibility.Visible)
        {
            LayoutOptionGrid(LosslessPathAndProfile, contentWidth >= 720 ? 2 : 1);
            LayoutOptionGrid(LosslessFgGrid, contentWidth >= 620 ? 2 : 1);
            LayoutOptionGrid(LosslessRenderGrid, contentWidth >= 720 ? 2 : 1);
            LayoutOptionGrid(LosslessFlagsGrid, contentWidth >= 560 ? 2 : 1);
            LayoutOptionGrid(FrayxelParamsGrid, contentWidth >= 620 ? 2 : 1);
            LayoutOptionGrid(FrayxelFlagsGrid, contentWidth >= 560 ? 2 : 1);
        }
        if (BackupRow.Visibility == Visibility.Visible && _backupSettingsSplit != splitSections)
        {
            _backupSettingsSplit = splitSections;
            LayoutSettingsGrid(BackupRow, !splitSections, [(0, 0, 1), (1, 0, 2), (0, 1, 1)]);
            BackupKeepCard.Margin = splitSections ? new Thickness(0) : new Thickness(0, 12, 0, 0);
        }
        if (SystemOptionsPanel.Visibility == Visibility.Visible)
            LayoutOptionGrid(SystemShortcutGrid, contentWidth >= 780 ? 4 : contentWidth >= 290 ? 2 : 1);
        if (PerformanceOptionsPanel.Visibility == Visibility.Visible)
        {
            LayoutOptionGrid(PerformanceOptionsPanel, splitSections ? 2 : 1);
            LayoutOptionGrid(PerformanceShortcutGrid, sectionWidth >= 425 ? 3 : sectionWidth >= 305 ? 2 : 1);
        }
        if (ProxyRow.Visibility == Visibility.Visible)
            LayoutWidgetCards(ProxyRow, splitSections, 0, 2,
                [(0, 0, 2, 1), (0, 1, 1, 1), (1, 1, 1, 1)]);
        if (ScreenTranslateRow.Visibility == Visibility.Visible)
            LayoutWidgetCards(ScreenTranslateRow, splitSections, 0, 2,
                [(0, 0, 1, 1), (0, 1, 1, 1), (1, 0, 1, 2)]);

        if (MonitorRow.Visibility == Visibility.Visible)
        {
            LayoutWidgetCards(MonitorRow, split, contentHeight, 2,
                [(0, 0, 1, 1), (0, 1, 1, 1), (1, 0, 1, 2)]);

            LayoutOptionGrid(MonitorColorsGrid, cardWidth >= 436 ? 3 : 2);
            var metricsWidth = contentWidth - 34;
            LayoutOptionGrid(MonitorMetricsGrid, Math.Clamp((int)(metricsWidth / 150), 2, 6));
        }

        if (GamepadMapRow.Visibility == Visibility.Visible)
        {
            LayoutWidgetCards(GamepadMapRow, split, contentHeight, 2,
                [(0, 0, 2, 1), (0, 1, 1, 1), (1, 1, 1, 1)]);
            foreach (var row in GamepadMapRow.RowDefinitions) row.Height = GridLength.Auto;
            if (split)
            {
                GamepadMapRow.ColumnDefinitions[0].Width = new GridLength(1.25, GridUnitType.Star);
            }
        }

        if (OptiScalerRow.Visibility == Visibility.Visible)
        {
            LayoutWidgetCards(OptiScalerRow, split, contentHeight, 3,
                [(0, 0, 1, 2), (1, 0, 1, 1), (1, 1, 1, 1), (2, 0, 1, 1), (2, 1, 1, 1)]);
            OptiScalerRow.RowDefinitions[0].Height = GridLength.Auto;
            LayoutOptionGrid(OptiGuideActions, contentWidth >= 460 ? 4 : 2, sizeToContent: true);
        }

        var singleColumn = cardWidth < 510;
        if (_singleColumnWidgetLayout == singleColumn) return;
        _singleColumnWidgetLayout = singleColumn;
        LayoutSettingsGrid(OptiVersionGrid, singleColumn, [(0, 0, 1), (0, 1, 1), (1, 0, 2)]);
        LayoutSettingsGrid(OptiPictureGrid, singleColumn, [(0, 0, 1), (0, 1, 1), (1, 0, 2)]);
        LayoutSettingsGrid(OptiFrameGrid, singleColumn, [(0, 0, 2), (1, 0, 1), (1, 1, 1), (2, 0, 1)]);
        LayoutSettingsGrid(OptiFsr4SettingsGrid, singleColumn, [(0, 0, 1), (0, 1, 1), (1, 0, 2)]);
    }

    private static void LayoutWidgetCards(Grid grid, bool split, double minHeight, int wideRows,
        (int Row, int Column, int RowSpan, int ColumnSpan)[] wide)
    {
        if (Math.Abs(grid.MinHeight - minHeight) >= 1) grid.MinHeight = minHeight;
        var columns = split ? 2 : 1;
        if (grid.ColumnDefinitions.Count == columns) return;

        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (var column = 0; column < columns; column++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rows = split ? wideRows : grid.Children.Count;
        for (var row = 0; row < rows; row++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < grid.Children.Count; i++)
        {
            var card = (FrameworkElement)grid.Children[i];
            var cell = wide[i];
            Grid.SetRow(card, split ? cell.Row : i);
            Grid.SetColumn(card, split ? cell.Column : 0);
            Grid.SetRowSpan(card, split ? cell.RowSpan : 1);
            Grid.SetColumnSpan(card, split ? cell.ColumnSpan : 1);
        }
    }

    private static void LayoutOptionGrid(Grid grid, int columns, bool sizeToContent = false)
    {
        if (grid.ColumnDefinitions.Count == columns) return;

        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (var i = 0; i < columns; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = sizeToContent ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < grid.Children.Count; i++)
        {
            if (i % columns == 0)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var option = (FrameworkElement)grid.Children[i];
            Grid.SetRow(option, i / columns);
            Grid.SetColumn(option, i % columns);
        }
    }

    private static void LayoutSettingsGrid(Grid grid, bool singleColumn, (int Row, int Column, int Span)[] wide)
    {
        var rowCount = singleColumn ? grid.Children.Count : wide.Max(cell => cell.Row) + 1;
        grid.RowDefinitions.Clear();
        for (var i = 0; i < rowCount; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnSpacing = singleColumn ? 0 : 12;
        grid.ColumnDefinitions[1].Width = singleColumn ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        for (var i = 0; i < grid.Children.Count; i++)
        {
            var cell = (FrameworkElement)grid.Children[i];
            Grid.SetRow(cell, singleColumn ? i : wide[i].Row);
            Grid.SetColumn(cell, singleColumn ? 0 : wide[i].Column);
            Grid.SetColumnSpan(cell, singleColumn ? 1 : wide[i].Span);
        }
    }

}
