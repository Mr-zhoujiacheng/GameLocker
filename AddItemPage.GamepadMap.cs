using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static GameLocker.Controls.GamepadMapVisuals;

namespace GameLocker;

public sealed partial class AddItemPage
{
    private readonly Canvas _widgetMapCanvas = new() { Width = 460, Height = 296 };
    private readonly Dictionary<GamepadButtons, Button> _widgetRules = [];
    private MappingTargetKind _widgetOutputKind;

    private void HighlightQuickOutputs(GamepadMapping? mapping)
    {
        static void Highlight(UIElement item, bool active)
        {
            var chip = (Button)item;
            chip.Background = active ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            chip.Foreground = active ? LauncherPageTheme.Accent : LauncherPageTheme.Ink;
            chip.BorderBrush = active ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            chip.BorderThickness = new Thickness(1, 1, 1, active ? 2 : 1);
        }
        for (var i = 0; i < QuickGameKeys.Length; i++)
        {
            var key = QuickGameKeys[i];
            Highlight(GamepadMapQuickKeys.Children[i], mapping?.TargetKind == MappingTargetKind.Key &&
                mapping.TargetKey == key.Vk && mapping.TargetMods == key.Mods);
        }
        for (var i = 0; i < QuickMouseButtons.Length; i++)
            Highlight(GamepadMapQuickMouse.Children[i], mapping?.TargetKind == MappingTargetKind.Mouse &&
                mapping.TargetMouse == QuickMouseButtons[i].Code);
    }

    private void InitializeWidgetMapping()
    {
        GamepadMapStage.Content = CreateDarkDiagramStageBorder(new Viewbox
        {
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            MaxWidth = 720, Child = _widgetMapCanvas
        });
        foreach (var (source, label) in PresetExtraSources)
            AddChip(GamepadMapPresets, label.Split('（')[0], label, () => SelectGamepadMapSource(source));
        foreach (var (vk, mods, label, tip) in QuickGameKeys)
            AddChip(GamepadMapQuickKeys, label, tip, () => SetWidgetKey(vk, mods));
        foreach (var (code, label) in QuickMouseButtons)
            AddChip(GamepadMapQuickMouse, label, label, () =>
            {
                CancelWidgetCapture();
                if (EnsureMap() is not { } m) return;
                m.TargetKind = MappingTargetKind.Mouse;
                m.TargetMouse = code;
                MarkDirty();
                RefreshGamepadMapAll();
            });
        static void AddChip(Grid grid, string label, string hint, Action action)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = label, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis },
                Padding = new Thickness(3, 5, 3, 5), HorizontalAlignment = HorizontalAlignment.Stretch,
                MinHeight = 34, CornerRadius = new CornerRadius(7), Tag = action
            };
            ToolTipService.SetToolTip(button, hint);
            button.Click += (_, _) => action();
            grid.Children.Add(button);
        }
        GamepadMapEditor.SizeChanged += (_, e) =>
        {
            GamepadMapKeyboardLabel.Visibility = e.NewSize.Width < 288 ? Visibility.Collapsed : Visibility.Visible;
            GamepadMapCalibrationActions.Orientation = e.NewSize.Width < 260 ? Orientation.Vertical : Orientation.Horizontal;
            var columns = e.NewSize.Width >= 264 ? 4 : 3;
            LayoutOptionGrid(GamepadMapQuickKeys, columns);
            LayoutOptionGrid(GamepadMapQuickMouse, columns);
        };
        LayoutOptionGrid(GamepadMapQuickKeys, 4);
        LayoutOptionGrid(GamepadMapQuickMouse, 4);
        LayoutOptionGrid(GamepadMapPresets, 3);
    }

    private static Viewbox WidgetRuleContent(GamepadButtons source, GamepadMapping? mapping)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(BuildGamepadSourceChips(source));
        row.Children.Add(new FontIcon { Glyph = "\uE72A", FontSize = 12, Foreground = LauncherPageTheme.MutedInk });
        row.Children.Add(mapping != null && GamepadMapDiagram.HasTarget(mapping)
            ? BuildTargetOutputBadge(mapping) : BuildUnboundOutputBadge());
        return new Viewbox { Child = row, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
    }

    private void RefreshWidgetRules()
    {
        var rules = (_pendingGamepadMappings ?? []).Where(GamepadMapDiagram.HasTarget).ToArray();
        GamepadMapCount.Text = $"已设规则 · {rules.Length}";
        GamepadMapDevice.Text = GamepadBrandProfiles.Get(_gamepadMapDiagram.Brand).DisplayName;
        if (!_mappingCapturing) GamepadMapPickHint.Text = "点选图中按键，或录入手柄单键和组合键。";
        foreach (var key in _widgetRules.Keys.Where(k => rules.All(r => r.Source != k)).ToArray())
        {
            GamepadMapRules.Children.Remove(_widgetRules[key]);
            _widgetRules.Remove(key);
        }
        foreach (var m in rules)
        {
            if (!_widgetRules.TryGetValue(m.Source, out var row))
            {
                var source = m.Source;
                Action edit = () => SelectGamepadMapSource(source);
                row = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), Tag = edit
                };
                row.Click += (_, _) => edit();
                GamepadMapRules.Children.Add(row);
                _widgetRules.Add(source, row);
            }
            row.Content = WidgetRuleContent(m.Source, m);
            row.Background = m.Source == _selectedMapSource ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            row.BorderBrush = m.Source == _selectedMapSource ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            AutomationProperties.SetName(row, $"编辑 {GamepadService.Describe(m.Source)} → {GamepadMapDiagram.TargetTextOf(m)}");
        }
    }

    private void OnWidgetExtraSources(object sender, RoutedEventArgs e)
    {
        GamepadMapPresets.Visibility = GamepadMapPresets.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        GamepadMapExtra.Content = GamepadMapPresets.Visibility == Visibility.Visible ? "收起预设" : "摇杆与组合键";
        RebuildFormControls();
    }

    private void OnWidgetPickSource(object sender, RoutedEventArgs e)
    {
        if (_mappingCapturing && _captureMode == CaptureMode.MapSource) { CancelWidgetCapture(); return; }
        CancelWidgetCapture();
        StartCapture(CaptureMode.MapSource);
        GamepadMapPick.Content = "取消录入";
        GamepadMapPickHint.Text = "按下手柄键，全部松开后确认。按 Esc 取消。";
    }

    private void CancelWidgetCapture()
    {
        if (_calibratingBackButton != GamepadButtons.None)
        {
            StopBackButtonCalibration();
            RefreshGamepadMapEditor();
        }
        if (!_mappingCapturing || _captureMode == CaptureMode.Mapping) return;
        _pendingKey = _pendingPad = 0;
        EndMappingCapture();
    }

    private void SetWidgetKey(int key, int mods)
    {
        CancelWidgetCapture();
        if (EnsureMap() is not { } m) return;
        m.TargetKind = MappingTargetKind.Key;
        m.TargetKey = key;
        m.TargetMods = mods;
        MarkDirty();
        RefreshGamepadMapAll();
    }

    private void BeginWidgetKeyCapture(bool showKeyboard)
    {
        if (_mappingCapturing && _captureMode == CaptureMode.MapTargetKey && !showKeyboard)
        {
            CancelWidgetCapture();
            return;
        }
        var mapping = EnsureMap();
        if (mapping is null) return;
        StartCapture(CaptureMode.MapTargetKey, mapping);
        if (showKeyboard)
        {
            OnScreenKeyboard.ShowForKeyCapture(true, (vk, mods) =>
                DispatcherQueue.TryEnqueue(() => CommitCapturedKeyboardKey(CaptureMode.MapTargetKey, mapping, vk, mods)));
        }
    }
}
