using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GameLocker;

/// <summary>
/// 「系统」设置页（顶栏 + 底栏）：采用与常规设置一致的两列手柄磁贴网格。
/// 所有改动即时落盘并调用 <see cref="StatusBarHost.ApplyAsync"/> / <see cref="DockHost.ApplyAsync"/>。
/// 手柄：方向=二维网格移动光标，A=切换/循环/录制，B=返回设置主页。
/// </summary>
public sealed partial class StatusBarSettingsPage : Page, ISettingsGamepad
{
    private readonly List<Button> _rows = [];
    private readonly List<Action> _activate = [];
    private readonly List<Button> _topTiles = [];
    private readonly List<Button> _topControlTiles = [];
    private readonly List<Button> _dockTiles = [];

    private readonly DispatcherTimer _applyDebounce = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private int _index;
    private bool _ready;
    private GamepadButtons _capturedCombo;
    private Button? _clearDockKey;
    private TextBlock? _comboText;
    private Button? _comboButton;
    /// <summary>录制阶段：0=空闲，1=5 秒录制窗口</summary>
    private int _comboPhase;
    private int _comboSecondsLeft;
    private int _liveKeyMods;
    private long _captureStartedAtMs;
    private string _captureModPreview = "";
    private DispatcherTimer? _comboTimer;
    private bool _topControlsExpanded;
    private TextBlock? _topControlsLabel;
    private FontIcon? _topControlsChevron;

    private static SolidColorBrush FocusBrush => LauncherPageTheme.Accent;
    private static SolidColorBrush IdleBrush => LauncherPageTheme.Border;
    private SelectionGlow? _glow;

    private const double TwoColumnMinWidth = 400;

    public StatusBarSettingsPage()
    {
        InitializeComponent();
        IsTabStop = true;
        FocusRing.Attach(this);
        PreviewKeyDown += OnCapturePreviewKeyDown;
        PreviewKeyUp += OnCapturePreviewKeyUp;
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, themeBrush: LauncherPageTheme.Accent);

        Build();
        ContentScroll.SizeChanged += (_, _) => LayoutGrids();

        _applyDebounce.Tick += (_, _) =>
        {
            _applyDebounce.Stop();
            ApplyNow();
        };

        var now = DateTime.Now;
        PreviewDate.Text = $"周{"日一二三四五六"[(int)now.DayOfWeek]} {now:M/dd}";

        Loaded += (_, _) =>
        {
            _ready = true;
            LayoutGrids();
            UpdatePreview();
            UpdateStatus();
            UpdateCursor();
        };
        Unloaded += (_, _) =>
        {
            _ready = false;
            FinishComboCapture();
            _applyDebounce.Stop();
        };
    }

    private void Build()
    {
        var s = SettingsService.Current;

        // 总开关通栏主控卡
        ToggleSwitch? master = null;
        master = AddWideToggle("启用系统", "打开后隐藏任务栏，顶栏跟随任务栏所在的上/下边缘", "\uE950",
            s.SystemEnabled, v =>
            {
                if (v && !TaskbarEdgeService.CanUse(out var message))
                {
                    FloatingToastService.Show(message, warning: true);
                    if (master is not null) master.IsOn = false;
                    return;
                }
                SettingsService.Update(x =>
                {
                    x.SystemEnabled = v;
                    x.DockTaskbarMode = 0;
                });
                if (!v) FinishComboCapture();
                App.Main?.SyncKeyboardHook();
                UpdateMasterGate(v);
                if (SettingsService.Current.StartMenuMode) App.Main?.ApplySidebarLayout();
            });

        var currentTop = !TaskbarEdgeService.TryGet(out var edge, out _) || edge == TaskbarEdge.Top;

        // ═══ 顶栏设置（2×3 磁贴） ═══
        AddCycleTile(_topTiles, "顶栏位置", "同步 Windows 任务栏位置", "\uE8A9",
            ["上", "下"], currentTop ? 0 : 1,
            v => _ = SetTaskbarDirectionAsync(v == 0));

        AddCycleTile(_topTiles, "顶栏大小", "大尺寸同步大任务栏高度", "\uE740",
            ["小", "大"], s.StatusBarLarge ? 1 : 0,
            v => SettingsService.Update(x => x.StatusBarLarge = v == 1));

        AddCycleTile(_topTiles, "顶栏主题", "深浅玻璃 / 纯色 / 渐变 / 高透", "\uE793",
            DockThemes.Names, Math.Clamp(s.StatusBarTheme, 0, DockThemes.All.Length - 1),
            v => SettingsService.Update(x => x.StatusBarTheme = v));

        AddToggleTile(_topTiles, "窗口边缘染色", "前台应用最大化时自动取色", "\uE790",
            s.StatusBarFollowWindowColor, v => SettingsService.Update(x => x.StatusBarFollowWindowColor = v));

        AddToggleTile(_topTiles, "控制中心", "关闭则改用 Windows 自带", "\uE713",
            s.StatusBarCustomControlCenter, v => SettingsService.Update(x => x.StatusBarCustomControlCenter = v));

        BuildTopControlsGroup(s);

        // ═══ 底栏设置（2×3 磁贴） ═══
        AddCycleTile(_dockTiles, "底栏主题", "深浅玻璃 / 纯色 / 渐变 / 高透", "\uE771",
            DockThemes.Names, Math.Clamp(s.DockTheme, 0, DockThemes.All.Length - 1),
            v => SettingsService.Update(x => x.DockTheme = v));

        AddCycleTile(_dockTiles, "图标大小", "底栏高度随图标自动缩放", "\uE740",
            ["小", "中", "大"],
            Array.IndexOf([AppSettings.DockIconSmall, AppSettings.DockIconMedium, AppSettings.DockIconLarge],
                AppSettings.DockIconPreset(s.DockIconSize)),
            v => SettingsService.Update(x => x.DockIconSize = v switch
            {
                0 => AppSettings.DockIconSmall,
                1 => AppSettings.DockIconMedium,
                _ => AppSettings.DockIconLarge
            }));

        AddToggleTile(_dockTiles, "悬停放大", "鼠标经过时图标弹簧放大", "\uE8A3",
            s.DockMagnify, v => SettingsService.Update(x => x.DockMagnify = v));

        AddToggleTile(_dockTiles, "按压反馈", "按下图标时轻微缩小反馈", "\uE7FC",
            s.DockPressFeedback, v => SettingsService.Update(x => x.DockPressFeedback = v));

        AddToggleTile(_dockTiles, "自动隐藏", "鼠标离开后收起至边缘触发带", "\uE8AB",
            s.DockAutoHide, v => SettingsService.Update(x => x.DockAutoHide = v));

        AddComboTile(_dockTiles);

        UpdateMasterGate(s.SystemEnabled);
    }

    private void UpdateMasterGate(bool enabled)
    {
        for (var i = 1; i < _rows.Count; i++)
        {
            _rows[i].IsEnabled = enabled;
            _rows[i].Opacity = enabled ? 1 : 0.45;
        }
        if (!enabled && _index > 0)
        {
            _index = 0;
            UpdateCursor();
        }
    }

    private async Task SetTaskbarDirectionAsync(bool top)
    {
        var (ok, message) = await TaskbarPositionService.SetEdgeAsync(top);
        if (!ok) FloatingToastService.Show(message, warning: true);
        else await StatusBarHost.ApplyAsync();
    }

    private void BuildTopControlsGroup(AppSettings s)
    {
        _topControlsLabel = new TextBlock
        {
            Text = "展开",
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        _topControlsChevron = new FontIcon
        {
            Glyph = "\uE70D",
            FontSize = 9.5,
            Foreground = LauncherPageTheme.Accent,
            Opacity = 0.8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var pillContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        pillContent.Children.Add(_topControlsLabel);
        pillContent.Children.Add(_topControlsChevron);

        var pill = new Border
        {
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 3, 7, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = pillContent
        };

        AddTile(_topTiles, "顶栏控件", "自定义时间 / 电量 / 网络等 9 项", "\uE71D", pill, ToggleTopControls);

        // 9 个顶栏子控件：展开后以紧凑 2 列开关磁贴展示
        AddToggleTile(_topControlTiles, "时间日期", "左侧显示当前时间与日期", "\uE787",
            s.StatusBarShowClock, v => SettingsService.Update(x => x.StatusBarShowClock = v), compact: true);
        AddToggleTile(_topControlTiles, "电量", "百分比与充电标识；台式机隐藏", "\uE850",
            s.StatusBarShowBattery, v => SettingsService.Update(x => x.StatusBarShowBattery = v), compact: true);
        AddToggleTile(_topControlTiles, "网络", "Wi-Fi / 有线 / 离线状态", "\uE701",
            s.StatusBarShowNetwork, v => SettingsService.Update(x => x.StatusBarShowNetwork = v), compact: true);
        AddToggleTile(_topControlTiles, "输入法", "显示中/EN；读取不到时隐藏", "\uE765",
            s.StatusBarShowIme, v => SettingsService.Update(x => x.StatusBarShowIme = v), compact: true);
        AddToggleTile(_topControlTiles, "通知", "显示新通知数，点击打开通知中心", "\uEA8F",
            s.StatusBarShowNotifications, v => SettingsService.Update(x => x.StatusBarShowNotifications = v), compact: true);
        AddToggleTile(_topControlTiles, "专注模式", "开启后通知段静音免打扰", "\uE7ED",
            s.StatusBarFocusMode, v => SettingsService.Update(x => x.StatusBarFocusMode = v), compact: true);
        AddToggleTile(_topControlTiles, "托盘图标", "点击展开或收起系统托盘", "\uE8B7",
            s.StatusBarShowTray, v => SettingsService.Update(x => x.StatusBarShowTray = v), compact: true);
        AddToggleTile(_topControlTiles, "控制中心入口", "Wi-Fi / 蓝牙 / 音量 / 亮度", "\uE890",
            s.StatusBarShowControlCenter, v => SettingsService.Update(x => x.StatusBarShowControlCenter = v), compact: true);
        AddToggleTile(_topControlTiles, "资源监视", "CPU / 内存，点击开任务管理器", "\uE9D9",
            s.StatusBarShowResources, v => SettingsService.Update(x => x.StatusBarShowResources = v), compact: true);
    }

    private void ToggleTopControls()
    {
        _topControlsExpanded = !_topControlsExpanded;
        TopControlsContainer.Visibility = _topControlsExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (_topControlsLabel is not null) _topControlsLabel.Text = _topControlsExpanded ? "收起" : "展开";
        if (_topControlsChevron is not null)
            _topControlsChevron.Glyph = _topControlsExpanded ? "\uE70E" : "\uE70D";
        if (_ready)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_ready) UpdateCursor();
            });
        }
    }

    private void AddComboTile(List<Button> bucket)
    {
        _comboText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _comboButton = new Button
        {
            Content = "录制",
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            MinHeight = 26,
            Padding = new Thickness(9, 2, 9, 2),
            CornerRadius = new CornerRadius(7),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            Foreground = LauncherPageTheme.Accent,
            VerticalAlignment = VerticalAlignment.Center,
            IsTabStop = false,
            AllowFocusOnInteraction = false
        };
        _comboButton.Click += (_, _) => StartComboCapture();

        _clearDockKey = new Button
        {
            Content = "×",
            FontSize = 11,
            MinHeight = 26,
            MinWidth = 24,
            Padding = new Thickness(5, 1, 5, 1),
            CornerRadius = new CornerRadius(7),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            IsTabStop = false,
            AllowFocusOnInteraction = false
        };
        ToolTipService.SetToolTip(_clearDockKey, "清除底栏键盘快捷键");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_clearDockKey, "清除底栏键盘快捷键");
        _clearDockKey.Click += (_, _) => SaveDockKey(default);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(_comboButton);
        actions.Children.Add(_clearDockKey);

        AddTile(bucket, "呼出组合键", null, "\uE7A7", actions, StartComboCapture, customSubtitle: _comboText);
        RefreshDockShortcut();
    }

    private void RefreshDockShortcut()
    {
        var settings = SettingsService.Current;
        var key = settings.DockShortcut;
        if (_comboText != null)
            _comboText.Text = FormatCombo(settings.DockSummonCombo)
                + (key.Key == 0 ? " · 长按 1 秒" : " / " + KeySendService.Describe(key.Key, key.Mods));
        if (_clearDockKey != null)
            _clearDockKey.Visibility = key.Key == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SaveDockKey(KeyboardShortcut key)
    {
        if (SettingsService.Current.GetKeyboardShortcuts(includeDisabled: true).Match(key, ShortcutAction.Dock) != null)
        {
            FloatingToastService.Show("该按键已用于其他快捷操作，请换一个按键", warning: true);
            return;
        }
        SettingsService.Update(s => s.DockShortcut = key);
        App.Main?.SyncKeyboardHook();
        RefreshDockShortcut();
    }

    private void StartComboCapture()
    {
        if (_comboPhase != 0)
        {
            FinishComboCapture();
            return;
        }

        _comboPhase = 1;
        _comboSecondsLeft = 5;
        _capturedCombo = GamepadButtons.None;
        _liveKeyMods = 0;
        _captureModPreview = "";
        _captureStartedAtMs = Environment.TickCount64;
        DebugLog.Write($"[系统] 开始录制呼出组合键 cursor={_index}");
        if (_clearDockKey != null) _clearDockKey.Visibility = Visibility.Collapsed;
        App.Main?.KeyboardHook.BeginCapture(
            (vk, mods) => DispatcherQueue.TryEnqueue(() => CommitCapturedDockKey(vk, mods)),
            () => DispatcherQueue.TryEnqueue(FinishComboCapture),
            preview => DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsCapturing) return;
                _captureModPreview = preview;
                UpdateComboText();
            }));
        OnScreenKeyboard.SetKeyCaptureCallback((vk, mods) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsCapturing) return;
                if (vk == 0x1B) FinishComboCapture();
                else CommitCapturedDockKey(vk, mods);
            }));
        UpdateComboText();
        if (_comboButton is not null) _comboButton.Content = "取消";
        Focus(FocusState.Programmatic);

        _comboTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _comboTimer.Tick -= OnComboTick;
        _comboTimer.Tick += OnComboTick;
        _comboTimer.Start();
    }

    private void CommitCapturedDockKey(int vk, int mods)
    {
        if (!IsCapturing || vk == 0) return;
        FinishComboCapture();
        SaveDockKey(new(vk, mods));
    }

    private void OnCapturePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsCapturing) return;
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            FinishComboCapture();
            e.Handled = true;
            return;
        }
        if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out var extraMods))
            return;
        if (e.KeyStatus.WasKeyDown && vk is 0x0D or 0x20 && Environment.TickCount64 - _captureStartedAtMs < 400)
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;
        var mod = KeySendService.ModFlag(vk);
        if (mod != 0)
        {
            _liveKeyMods |= mod;
            _captureModPreview = DescribeModsPreview(_liveKeyMods);
            UpdateComboText();
            return;
        }
        CommitCapturedDockKey(vk, _liveKeyMods | extraMods);
    }

    private void OnCapturePreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!IsCapturing) return;
        if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out _))
            return;
        var mod = KeySendService.ModFlag(vk);
        if (mod != 0)
        {
            _liveKeyMods &= ~mod;
            _captureModPreview = DescribeModsPreview(_liveKeyMods);
            UpdateComboText();
            e.Handled = true;
        }
    }

    private static string DescribeModsPreview(int mods)
    {
        var parts = new List<string>(4);
        if ((mods & KeySendService.ModCtrl) != 0) parts.Add("Ctrl");
        if ((mods & KeySendService.ModShift) != 0) parts.Add("Shift");
        if ((mods & KeySendService.ModAlt) != 0) parts.Add("Alt");
        if ((mods & KeySendService.ModWin) != 0) parts.Add("Win");
        return parts.Count > 0 ? string.Join("+", parts) + " + …" : "";
    }

    private void UpdateComboText()
    {
        if (_comboText is null) return;
        if (!string.IsNullOrEmpty(_captureModPreview))
        {
            _comboText.Text = $"{_captureModPreview} · {_comboSecondsLeft} 秒（Esc 取消）";
            return;
        }
        _comboText.Text = _capturedCombo == GamepadButtons.None
            ? $"按手柄或键盘 · {_comboSecondsLeft} 秒（Esc 取消）"
            : $"{FormatCombo(_capturedCombo)}（剩 {_comboSecondsLeft} 秒）";
    }

    private void OnComboTick(object? sender, object e)
    {
        if (_comboPhase != 1) return;
        _comboSecondsLeft--;
        if (_comboSecondsLeft > 0)
        {
            UpdateComboText();
            return;
        }

        var captured = _capturedCombo;
        FinishComboCapture();
        if (captured == GamepadButtons.None) return;
        if (captured == SettingsService.Current.SummonCombo)
            FloatingToastService.Show("该组合已是启动器呼出键，请重新录制", warning: true);
        else
            ApplyDockCombo(captured);
    }

    private void ApplyDockCombo(GamepadButtons combo)
    {
        if (SettingsService.Current.DockSummonCombo == combo) return;
        SettingsService.Update(x => x.DockSummonCombo = combo);
        App.Main?.Gamepad.SetDockSummonCombo(combo);
        DebugLog.Write($"[系统] 底栏呼出组合键改为 {FormatCombo(combo)}");
    }

    private void FinishComboCapture()
    {
        if (!IsCapturing) return;
        OnScreenKeyboard.SetKeyCaptureCallback(null);
        App.Main?.KeyboardHook.EndCapture();
        _comboTimer?.Stop();
        _comboPhase = 0;
        _comboSecondsLeft = 0;
        _liveKeyMods = 0;
        _captureModPreview = "";
        _capturedCombo = GamepadButtons.None;
        if (_comboButton is not null) _comboButton.Content = "录制";
        RefreshDockShortcut();
    }

    private static string FormatCombo(GamepadButtons combo)
    {
        if (combo == GamepadButtons.None) return "未设置";
        var names = new List<string>();
        if (combo.HasFlag(GamepadButtons.LeftThumb)) names.Add("LS");
        if (combo.HasFlag(GamepadButtons.RightThumb)) names.Add("RS");
        if (combo.HasFlag(GamepadButtons.LeftTrigger)) names.Add("LT");
        if (combo.HasFlag(GamepadButtons.RightTrigger)) names.Add("RT");
        if (combo.HasFlag(GamepadButtons.LeftShoulder)) names.Add("LB");
        if (combo.HasFlag(GamepadButtons.RightShoulder)) names.Add("RB");
        if (combo.HasFlag(GamepadButtons.Menu)) names.Add("Start");
        if (combo.HasFlag(GamepadButtons.View)) names.Add("Select");
        if (combo.HasFlag(GamepadButtons.A)) names.Add("A");
        if (combo.HasFlag(GamepadButtons.B)) names.Add("B");
        if (combo.HasFlag(GamepadButtons.X)) names.Add("X");
        if (combo.HasFlag(GamepadButtons.Y)) names.Add("Y");
        return names.Count == 0 ? combo.ToString() : string.Join("+", names);
    }

    /// <summary>通栏主控开关卡片（启用系统）</summary>
    private ToggleSwitch AddWideToggle(string title, string subtitle, string glyph, bool initial, Action<bool> apply)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = initial,
            Style = (Style)Resources["CleanToggleStyle"],
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            IsHitTestVisible = false,
            IsTabStop = false,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconGlyph = new FontIcon
        {
            Glyph = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 15
        };
        var iconPlate = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = iconGlyph
        };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink
        });
        text.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        });

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(iconPlate);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Grid.SetColumn(toggle, 2);
        grid.Children.Add(toggle);

        var row = new Button
        {
            Style = (Style)Resources["WideRowStyle"],
            BorderBrush = IdleBrush,
            Content = grid
        };
        row.Click += OnRowClicked;
        _rows.Add(row);
        _activate.Add(() => toggle.IsOn = !toggle.IsOn);
        MasterHost.Children.Add(row);

        void Sync()
        {
            var on = toggle.IsOn;
            iconPlate.Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            iconPlate.BorderBrush = on ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            iconGlyph.Foreground = on ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        }
        Sync();
        toggle.Toggled += (_, _) =>
        {
            Sync();
            apply(toggle.IsOn);
            ApplyNow();
        };
        return toggle;
    }

    /// <summary>两列开关磁贴（与常规页开关磁贴同款版式）</summary>
    private ToggleSwitch AddToggleTile(List<Button> bucket, string title, string subtitle, string glyph, bool initial,
        Action<bool> apply, bool compact = false)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = initial,
            Style = (Style)Resources["CleanToggleStyle"],
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            IsHitTestVisible = false,
            IsTabStop = false,
            VerticalAlignment = VerticalAlignment.Center
        };

        var (_, iconPlate, iconGlyph) = AddTile(bucket, title, subtitle, glyph, toggle, () => toggle.IsOn = !toggle.IsOn, compact: compact);
        void Sync()
        {
            var on = toggle.IsOn;
            iconPlate.Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            iconPlate.BorderBrush = on ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            iconGlyph.Foreground = on ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        }
        Sync();
        toggle.Toggled += (_, _) =>
        {
            Sync();
            apply(toggle.IsOn);
            ApplyNow();
        };
        return toggle;
    }

    /// <summary>两列循环选项磁贴（顶栏位置/大小/主题、底栏主题/图标大小）</summary>
    private void AddCycleTile(List<Button> bucket, string title, string subtitle, string glyph, string[] labels,
        int initial, Action<int> apply)
    {
        var index = Math.Clamp(initial, 0, labels.Length - 1);
        var value = new TextBlock
        {
            Text = labels[index],
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(value);
        content.Children.Add(new FontIcon
        {
            Glyph = "\uE76C",
            FontSize = 9.5,
            Foreground = LauncherPageTheme.Accent,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center
        });

        var pill = new Border
        {
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 3, 7, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = content
        };

        AddTile(bucket, title, subtitle, glyph, pill, () =>
        {
            index = (index + 1) % labels.Length;
            value.Text = labels[index];
            apply(index);
            ApplyNow();
        });
    }

    /// <summary>构建与常规页一致的磁贴卡片：上行「圆角图标徽章 + 右侧控件」，下行「标题 + 简述」</summary>
    private (Button Tile, Border IconPlate, FontIcon IconGlyph) AddTile(
        List<Button> bucket, string title, string? subtitle, string glyph,
        FrameworkElement rightControl, Action activate, bool compact = false, TextBlock? customSubtitle = null)
    {
        var iconGlyph = new FontIcon
        {
            Glyph = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = compact ? 13.5 : 14.5,
            Foreground = LauncherPageTheme.Accent
        };
        var iconPlate = new Border
        {
            Width = compact ? 28 : 30,
            Height = compact ? 28 : 30,
            CornerRadius = new CornerRadius(8),
            Background = LauncherPageTheme.AccentTint,
            BorderThickness = new Thickness(1),
            BorderBrush = LauncherPageTheme.AccentBorder,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = iconGlyph
        };

        var topBar = new Grid();
        topBar.Children.Add(iconPlate);
        rightControl.HorizontalAlignment = HorizontalAlignment.Right;
        rightControl.VerticalAlignment = VerticalAlignment.Center;
        topBar.Children.Add(rightControl);

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Bottom };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = compact ? 13.5 : 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (customSubtitle is not null)
        {
            text.Children.Add(customSubtitle);
        }
        else if (!string.IsNullOrEmpty(subtitle))
        {
            text.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11.5,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        var body = new Grid { RowSpacing = compact ? 5 : 6 };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(topBar);
        Grid.SetRow(text, 1);
        body.Children.Add(text);

        var tile = new Button
        {
            Style = (Style)Resources["TileCardStyle"],
            MinHeight = compact ? 70 : 78,
            BorderBrush = IdleBrush,
            Content = body
        };
        tile.Click += OnRowClicked;

        _rows.Add(tile);
        _activate.Add(activate);
        bucket.Add(tile);
        return (tile, iconPlate, iconGlyph);
    }

    private void LayoutGrids()
    {
        if (ContentScroll is null) return;
        var avail = ContentScroll.ViewportWidth;
        if (avail <= 0) return;
        var two = avail >= TwoColumnMinWidth;

        LayoutBucket(TopTileGrid, _topTiles, two);
        LayoutBucket(TopControlsGrid, _topControlTiles, two);
        LayoutBucket(DockTileGrid, _dockTiles, two);

        if (_ready)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_ready) UpdateCursor();
            });
        }
    }

    private static void LayoutBucket(Grid grid, List<Button> tiles, bool two)
    {
        grid.ColumnDefinitions[1].Width = two ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        grid.ColumnSpacing = two ? 9 : 0;
        var rowCount = two ? (tiles.Count + 1) / 2 : tiles.Count;
        while (grid.RowDefinitions.Count < rowCount)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (grid.RowDefinitions.Count > rowCount)
            grid.RowDefinitions.RemoveAt(grid.RowDefinitions.Count - 1);

        for (var i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            if (!grid.Children.Contains(tile)) grid.Children.Add(tile);
            var spanTwo = two && tiles.Count % 2 == 1 && i == tiles.Count - 1;
            Grid.SetRow(tile, two ? i / 2 : i);
            Grid.SetColumn(tile, two && !spanTwo ? i % 2 : 0);
            Grid.SetColumnSpan(tile, spanTwo ? 2 : 1);
        }
    }

    private void OnRowClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button row) return;
        for (var node = e.OriginalSource as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not Button sourceButton) continue;
            if (!ReferenceEquals(sourceButton, row)) return;
            break;
        }
        var index = _rows.IndexOf(row);
        if (index < 0) return;
        _index = index;
        UpdateCursor();
        _activate[index]();
    }

    private async void ApplyNow()
    {
        try
        {
            await StatusBarHost.ApplyAsync();
            await DockHost.ApplyAsync();
            if (SettingsService.Current.StartMenuMode && App.Main is { IsShown: true } main) main.ApplySidebarLayout();
            UpdatePreview();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            StatusText.Text = "应用失败：" + ex.Message;
            DebugLog.Write("[顶栏2] 应用设置失败：" + ex.Message);
        }
    }

    private void UpdatePreview()
    {
        var s = SettingsService.Current;
        PreviewBar.Height = s.StatusBarLarge ? 48 : 40;

        switch (Math.Clamp(s.StatusBarBackdropMode, 0, 3))
        {
            case 0:
                PreviewBar.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0x10, 0x10, 0x14));
                break;
            case 1:
                PreviewBar.Background = new SolidColorBrush(ParseColor(s.StatusBarColor));
                break;
            case 2:
                PreviewBar.Background = new SolidColorBrush(ParseColor(s.StatusBarColor, true));
                break;
            default:
                PreviewBar.Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Color = ParseColor(s.StatusBarColor), Offset = 0 },
                        new GradientStop { Color = ParseColor(s.StatusBarColor2), Offset = 1 }
                    }
                };
                break;
        }

        var textColor = ParseColor(s.StatusBarTextColor);
        if (PreviewBar.Child is Grid g)
        {
            foreach (var inner in g.Children)
                ApplyPreviewForeground(inner, textColor);
        }
    }

    private static void ApplyPreviewForeground(object element, Windows.UI.Color color)
    {
        switch (element)
        {
            case TextBlock t:
                t.Foreground = new SolidColorBrush(color);
                break;
            case FontIcon f:
                f.Foreground = new SolidColorBrush(color);
                break;
            case StackPanel p:
                foreach (var child in p.Children) ApplyPreviewForeground(child, color);
                break;
            case Border b when b.Child is not null:
                ApplyPreviewForeground(b.Child, color);
                break;
        }
    }

    private void UpdateStatus()
    {
        var s = SettingsService.Current;
        Windows.UI.Color color;
        string text;

        if (!s.SystemEnabled)
        {
            text = "未启用";
            color = Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x8A, 0x92);
        }
        else if (StatusBarHost.IsVisible)
        {
            text = "已显示";
            color = Windows.UI.Color.FromArgb(0xFF, 0x6F, 0xE3, 0xA0);
        }
        else
        {
            text = "已开启 · 待显示";
            color = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xD1, 0x66);
        }

        StatusText.Text = text;
        StatusDot.Fill = new SolidColorBrush(color);
        PreviewBar.Opacity = s.SystemEnabled ? 1 : 0.45;
    }

    private static Windows.UI.Color ParseColor(string? value, bool forceOpaque = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return Microsoft.UI.Colors.Transparent;
        var hex = value.Trim().TrimStart('#');
        try
        {
            var a = 0xFF;
            if (hex.Length == 8)
            {
                a = Convert.ToByte(hex[..2], 16);
                hex = hex[2..];
            }
            var r = Convert.ToByte(hex[..2], 16);
            var g = Convert.ToByte(hex.Substring(2, 2), 16);
            var b = Convert.ToByte(hex.Substring(4, 2), 16);
            return Windows.UI.Color.FromArgb(forceOpaque ? (byte)0xFF : (byte)a, r, g, b);
        }
        catch
        {
            return Microsoft.UI.Colors.Transparent;
        }
    }

    private void UpdateCursor()
    {
        FocusRing.HideCurrent(XamlRoot);
        for (var i = 0; i < _rows.Count; i++)
            _rows[i].BorderBrush = i == _index ? FocusBrush : IdleBrush;
        if (_index >= 0 && _index < _rows.Count) _glow?.Show(_rows[_index]);
        else _glow?.Hide();
        if (_index < 0 || _index >= _rows.Count) return;

        var row = _rows[_index];
        ContentScroll.UpdateLayout();
        if (_index == 0)
            ContentScroll.ChangeView(null, 0, null, disableAnimation: true);
        else if (_index == _rows.Count - 1)
            ContentScroll.ChangeView(null, ContentScroll.ScrollableHeight, null, disableAnimation: true);
        else
            SelectionGlow.ScrollIntoView(ContentScroll, row, topMargin: 44, bottomMargin: 44);
    }

    // ═══ 二维空间手柄导航（与常规页完全一致） ═══
    private readonly List<List<(int idx, double x, double y)>> _navRows = [];

    private void BuildNavRows()
    {
        _navRows.Clear();
        var pts = new List<(int idx, double x, double y)>();
        for (var i = 0; i < _rows.Count; i++)
        {
            if (!IsRowVisible(_rows[i])) continue;
            if (!TryCenter(_rows[i], out var x, out var y)) continue;
            pts.Add((i, x, y));
        }
        pts.Sort((a, b) => a.y.CompareTo(b.y));

        const double tol = 36;
        for (var k = 0; k < pts.Count;)
        {
            var rowY = pts[k].y;
            var row = new List<(int idx, double x, double y)>();
            while (k < pts.Count && pts[k].y - rowY <= tol) row.Add(pts[k++]);
            row.Sort((a, b) => a.x.CompareTo(b.x));
            _navRows.Add(row);
        }
    }

    private (int row, int col) LocateCurrent()
    {
        for (var r = 0; r < _navRows.Count; r++)
            for (var c = 0; c < _navRows[r].Count; c++)
                if (_navRows[r][c].idx == _index) return (r, c);
        return (-1, -1);
    }

    private void MoveRow(int delta)
    {
        BuildNavRows();
        var (ri, ci) = LocateCurrent();
        if (ri < 0) return;
        var target = ri + delta;
        if (target < 0 || target >= _navRows.Count) return;
        var row = _navRows[target];
        var curX = _navRows[ri][ci].x;
        var best = row[0];
        var bd = Math.Abs(row[0].x - curX);
        foreach (var p in row)
        {
            var d = Math.Abs(p.x - curX);
            if (d < bd) { bd = d; best = p; }
        }
        _index = best.idx;
        UpdateCursor();
    }

    private void MoveCol(int delta)
    {
        BuildNavRows();
        var (ri, ci) = LocateCurrent();
        if (ri < 0) return;
        var row = _navRows[ri];
        var nc = ci + delta;
        if (nc < 0 || nc >= row.Count) return;
        _index = row[nc].idx;
        UpdateCursor();
    }

    private bool TryCenter(Control c, out double x, out double y)
    {
        x = y = 0;
        if (c.ActualWidth <= 0 || c.ActualHeight <= 0) return false;
        try
        {
            var r = c.TransformToVisual(ContentScroll)
                     .TransformBounds(new Windows.Foundation.Rect(0, 0, c.ActualWidth, c.ActualHeight));
            x = r.X + r.Width / 2;
            y = r.Y + r.Height / 2;
            return true;
        }
        catch { return false; }
    }

    public void HandleGamepad(GamepadButtons buttons)
    {
        if (!_ready || _rows.Count == 0 || _comboPhase != 0) return;

        if (buttons.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (buttons.HasFlag(GamepadButtons.DPadLeft)) MoveCol(-1);
        else if (buttons.HasFlag(GamepadButtons.DPadRight)) MoveCol(1);
        else if (buttons.HasFlag(GamepadButtons.A))
        {
            if (_index < 0 || _index >= _rows.Count || !_rows[_index].IsEnabled) return;
            _activate[_index]();
        }
    }

    private bool IsRowVisible(Button row)
    {
        if (!row.IsEnabled) return false;
        if (row.Visibility != Visibility.Visible) return false;
        if (!_topControlsExpanded && _topControlTiles.Contains(row)) return false;
        return true;
    }

    public bool IsCapturing => _comboPhase != 0;

    public void CaptureButtons(GamepadButtons pressed)
    {
        if (_comboPhase != 1 || pressed == GamepadButtons.None) return;
        _capturedCombo |= pressed;
        UpdateComboText();
    }

    public void NotifyAllReleased()
    {
    }
}
