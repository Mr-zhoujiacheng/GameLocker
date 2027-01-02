using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using GameLocker.Services;
using GameLocker.Models;

namespace GameLocker.Controls;

/// <summary>
/// 底部手柄按键提示条：按键用图标徽章表示（A/B/X/Y 为对应颜色的圆形按键，
/// LB/RB/L3/R3 等为控制器上实际印字的胶囊徽章，方向键为十字、View/Menu 为图形），
/// 说明文字缩小、单行居中、背景透明。通过 SetHints("A:启动|X:添加") 一行配置。
/// </summary>
public sealed partial class GamepadHintBar : UserControl
{
    /// <summary>默认整体缩放系数（统一缩小徽章与文字），页面可用 Scale 单独放大</summary>
    private const double DefaultScale = 0.85;

    private double _scale = DefaultScale;
    /// <summary>只作用于说明文字的额外缩放（不动徽章），主页提示条据此单独放大字号</summary>
    private double _textScale = 1;
    private Brush? _homeLabelBrush;
    private Brush? _homeKeycapBrush;
    private bool _flatHomeKeycaps;
    private TileTheme? _panelTheme;
    private TileTheme? _typographyTheme;
    private BigScreenTheme? _bigScreenTheme;
    private FontFamily? _renderedHintFont;
    private bool _cyberPopupStyle;
    private FontFamily HintFont => _bigScreenTheme is not null
        ? new FontFamily("Segoe UI Variable Text")
        : GameThemeVisuals.HintFont(_typographyTheme ?? SettingsService.Current.EffectiveTileTheme);
    private double? PanelKeycapRadius => _panelTheme switch
    {
        TileTheme.PixelArcade or TileTheme.RetroCrt => 0,
        TileTheme.PopComic => 3,
        TileTheme.CrimsonObsidian => 2,
        TileTheme.NeonCyber or TileTheme.AuroraEmerald or TileTheme.BigScreenXbox => 4,
        TileTheme.NightVoyage or TileTheme.MechaWorkshop => 1,
        TileTheme.BigScreenPlayStation or TileTheme.BigScreenSwitch => 9,
        _ => null
    };
    private bool UsesPanelKeycaps => _cyberPopupStyle || PanelKeycapRadius is not null;
    private string _currentHints = "";
    private HeaderHintPanel? _headerPanel;

    public GamepadHintBar()
    {
        InitializeComponent();
        // 平板模式：每次连接视觉树（含缓存页返回）按设置隐藏提示条；触屏模式的图标本身就是操作入口，必须保留
        Loaded += (_, _) =>
        {
            Visibility = SettingsService.Current.TabletMode && !TouchMode ? Visibility.Collapsed : Visibility.Visible;
            if (!ReferenceEquals(_renderedHintFont, HintFont)) SetHints(_currentHints);
        };
    }

    /// <summary>缩放系数：徽章直径与说明文字一起放大/缩小（默认 0.85，主页悬浮提示条用 1.0）</summary>
    public static readonly DependencyProperty BadgeScaleProperty = DependencyProperty.Register(
        nameof(BadgeScale), typeof(double), typeof(GamepadHintBar),
        new PropertyMetadata(DefaultScale, (d, e) =>
        {
            var bar = (GamepadHintBar)d;
            var value = (double)e.NewValue;
            bar._scale = value > 0 ? value : DefaultScale;
            bar.SetHints(bar.Hints);
        }));

    public double BadgeScale
    {
        get => (double)GetValue(BadgeScaleProperty);
        set => SetValue(BadgeScaleProperty, value);
    }

    /// <summary>说明文字的额外缩放：只放大/缩小文字，键帽直径不变（默认 1，主页提示条用 &gt;1）</summary>
    public static readonly DependencyProperty TextScaleProperty = DependencyProperty.Register(
        nameof(TextScale), typeof(double), typeof(GamepadHintBar),
        new PropertyMetadata(1.0, (d, e) =>
        {
            var bar = (GamepadHintBar)d;
            var value = (double)e.NewValue;
            bar._textScale = value > 0 ? value : 1;
            bar.SetHints(bar.Hints);
        }));

    public double TextScale
    {
        get => (double)GetValue(TextScaleProperty);
        set => SetValue(TextScaleProperty, value);
    }

    /// <summary>XAML 声明式配置入口（等价于调用 SetHints）</summary>
    public static readonly DependencyProperty HintsProperty = DependencyProperty.Register(
        nameof(Hints), typeof(string), typeof(GamepadHintBar),
        new PropertyMetadata("", (d, e) => ((GamepadHintBar)d).SetHints((string)e.NewValue)));

    public string Hints
    {
        get => (string)GetValue(HintsProperty);
        set => SetValue(HintsProperty, value);
    }

    /// <summary>触屏模式：图标放大为可点按的徽章，并在平板模式下也保持显示</summary>
    public static readonly DependencyProperty TouchModeProperty = DependencyProperty.Register(
        nameof(TouchMode), typeof(bool), typeof(GamepadHintBar),
        new PropertyMetadata(false, (d, e) =>
        {
            var bar = (GamepadHintBar)d;
            bar.Visibility = SettingsService.Current.TabletMode && !(bool)e.NewValue
                ? Visibility.Collapsed : Visibility.Visible;
            bar.SetHints(bar.Hints);
        }));

    public bool TouchMode
    {
        get => (bool)GetValue(TouchModeProperty);
        set => SetValue(TouchModeProperty, value);
    }

    /// <summary>触屏徽章样式：true=可点按的胶囊底座（弹窗内使用），false=极简单行（页面使用）</summary>
    public static readonly DependencyProperty CapsuleChipsProperty = DependencyProperty.Register(
        nameof(CapsuleChips), typeof(bool), typeof(GamepadHintBar),
        new PropertyMetadata(false, (d, e) =>
        {
            var bar = (GamepadHintBar)d;
            bar.SetHints(bar.Hints);
        }));

    public bool CapsuleChips
    {
        get => (bool)GetValue(CapsuleChipsProperty);
        set => SetValue(CapsuleChipsProperty, value);
    }

    /// <summary>高亮键帽：键帽加彩色光晕、胶囊加亮边，说明文字提亮（主页悬浮提示条使用）</summary>
    public static readonly DependencyProperty HighlightProperty = DependencyProperty.Register(
        nameof(Highlight), typeof(bool), typeof(GamepadHintBar),
        new PropertyMetadata(false, (d, e) => ((GamepadHintBar)d).SetHints(((GamepadHintBar)d).Hints)));

    public bool Highlight
    {
        get => (bool)GetValue(HighlightProperty);
        set => SetValue(HighlightProperty, value);
    }

    /// <summary>键帽拟物风：按键画成带 3D 底缘的实体键帽（A/B/X/Y 用按键本色，其余深灰），
    /// 与像素/街机主题同一套语言。默认开启——所有页面与弹窗（含触屏胶囊）统一键帽。</summary>
    public static readonly DependencyProperty KeycapStyleProperty = DependencyProperty.Register(
        nameof(KeycapStyle), typeof(bool), typeof(GamepadHintBar),
        new PropertyMetadata(true, (d, e) => ((GamepadHintBar)d).SetHints(((GamepadHintBar)d).Hints)));

    public bool KeycapStyle
    {
        get => (bool)GetValue(KeycapStyleProperty);
        set => SetValue(KeycapStyleProperty, value);
    }

    /// <summary>触屏点按某个图标（参数为按键标识 A/B/X/Y/DPAD/VIEW/MENU/LB/RB/L3/R3），
    /// 弹窗据此执行与手柄按键完全相同的指令</summary>
    public event Action<string>? HintTapped;

    /// <summary>把提示条按键标识转成手柄按键位：DPAD 图标按"下一项"处理（触屏点按即循环选择）</summary>
    public static GamepadButtons ToGamepadButtons(string key) => key.ToUpperInvariant() switch
    {
        "A" => GamepadButtons.A,
        "B" => GamepadButtons.B,
        "X" => GamepadButtons.X,
        "Y" => GamepadButtons.Y,
        "DPAD" => GamepadButtons.DPadDown,
        "VIEW" => GamepadButtons.View,
        "MENU" => GamepadButtons.Menu,
        "LT" => GamepadButtons.LeftTrigger,
        "RT" => GamepadButtons.RightTrigger,
        "LB" => GamepadButtons.LeftShoulder,
        "RB" => GamepadButtons.RightShoulder,
        "L3" => GamepadButtons.LeftThumb,
        "R3" => GamepadButtons.RightThumb,
        _ => GamepadButtons.None
    };

    internal void SetHomeStyle(Brush labelBrush, Color keycapColor, bool flatKeycaps, TileTheme theme = default)
    {
        _homeLabelBrush = labelBrush;
        _homeKeycapBrush = new SolidColorBrush(Color.FromArgb(0xE8, keycapColor.R, keycapColor.G, keycapColor.B));
        _flatHomeKeycaps = flatKeycaps;
        _panelTheme = theme;
        _typographyTheme = theme;
        SetHints(Hints);
    }

    public static readonly DependencyProperty UseLauncherThemeProperty = DependencyProperty.Register(
        nameof(UseLauncherTheme), typeof(bool), typeof(GamepadHintBar),
        new PropertyMetadata(false, (d, _) => ((GamepadHintBar)d).SetHints(((GamepadHintBar)d).Hints)));

    public bool UseLauncherTheme
    {
        get => (bool)GetValue(UseLauncherThemeProperty);
        set => SetValue(UseLauncherThemeProperty, value);
    }

    public static readonly DependencyProperty CompactHeaderProperty = DependencyProperty.Register(
        nameof(CompactHeader), typeof(bool), typeof(GamepadHintBar),
        new PropertyMetadata(false, (d, _) => ((GamepadHintBar)d).SetHints(((GamepadHintBar)d).Hints)));

    public bool CompactHeader
    {
        get => (bool)GetValue(CompactHeaderProperty);
        set => SetValue(CompactHeaderProperty, value);
    }

    internal Func<string, bool>? CanTapHeaderHint { get; set; }

    internal void ApplyTypography(TileTheme theme)
    {
        _typographyTheme = theme;
        if (!ReferenceEquals(_renderedHintFont, HintFont)) SetHints(_currentHints);
    }

    internal void ApplyPanelStyle(TileTheme theme, bool popup = false)
    {
        if (_bigScreenTheme is not null) return;
        var cyberPopup = popup && theme == TileTheme.Cyberpunk;
        if (_panelTheme == theme && _cyberPopupStyle == cyberPopup)
        {
            ApplyTypography(theme);
            return;
        }
        _panelTheme = theme;
        _typographyTheme = theme;
        _cyberPopupStyle = cyberPopup;
        SetHints(_currentHints);
    }

    internal void ApplyBigScreenTheme(BigScreenTheme theme)
    {
        _bigScreenTheme = theme;
        _panelTheme = null;
        _cyberPopupStyle = false;
        SetHints(_currentHints);
    }

    private bool TryResolveConsoleHintTheme(out BigScreenTheme bsTheme)
    {
        if (_bigScreenTheme is { } explicitBs)
        {
            bsTheme = explicitBs;
            return true;
        }
        if (_panelTheme is { } pt && AppSettings.TryGetBigScreenTheme(pt, out bsTheme))
            return true;
        if (_typographyTheme is { } tt && AppSettings.TryGetBigScreenTheme(tt, out bsTheme))
            return true;
        if (AppSettings.TryGetBigScreenTheme(SettingsService.Current.EffectiveTileTheme, out bsTheme))
            return true;
        bsTheme = default;
        return false;
    }

    /// <summary>用竖线分隔的多组 "键:说明" 配置提示内容，说明可省略（只显示按键图标）；键名为中文时渲染为文字胶囊徽章</summary>
    public void SetHints(string spec)
    {
        _currentHints = spec;
        _renderedHintFont = HintFont;
        if (CompactHeader)
        {
            RenderHeaderHints(spec);
            return;
        }
        if (!ReferenceEquals(Content, RootPanel)) Content = RootPanel;
        RootPanel.Children.Clear();
        if (TouchMode)
        {
            RootPanel.Spacing = CapsuleChips ? 12 : 7;
            foreach (var part in spec.Split('|'))
            {
                var kv = part.Split(':', 2);
                var key = kv[0].Trim();
                var label = kv.Length > 1 ? kv[1].Trim() : "";
                RootPanel.Children.Add(BuildTouchChip(key, label));
            }
            return;
        }
        RootPanel.Spacing = (Highlight ? 9 : 7) * _scale;
        var labelBrush = UseLauncherTheme ? LauncherPageTheme.Ink : _homeLabelBrush;
        var keycapBrush = UseLauncherTheme ? LauncherPageTheme.Keycap : _homeKeycapBrush;
        var hasConsoleTheme = TryResolveConsoleHintTheme(out var consoleBs);
        var consoleSwitchLight = consoleBs == BigScreenTheme.Switch && SwitchThemeClock.IsDaytimeNow();
        foreach (var part in spec.Split('|'))
        {
            var kv = part.Split(':', 2);
            var key = kv[0].Trim();
            var label = kv.Length > 1 ? kv[1].Trim() : "";
            var badgeElement = hasConsoleTheme && IsConsoleSingleBadgeKey(key)
                ? BuildBigScreenKeyBadge(consoleBs, key, consoleSwitchLight, diameter: Math.Round(21.0 * _scale))
                : BuildBadge(key, _scale, Highlight, KeycapStyle, keycapBrush, _flatHomeKeycaps, PanelKeycapRadius);
            RootPanel.Children.Add(badgeElement);
            if (label.Length > 0)
            {
                var text = new TextBlock
                {
                    Text = label,
                    FontSize = (Highlight ? 12.5 : 11) * _scale * _textScale,
                    FontFamily = HintFont,
                    FontWeight = Highlight ? FontWeights.SemiBold : FontWeights.Normal,
                    Opacity = Highlight ? 0.95 : 0.75,
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (labelBrush is not null) text.Foreground = labelBrush;
                RootPanel.Children.Add(text);
            }
        }
    }

    private static bool IsConsoleSingleBadgeKey(string key) =>
        key.Trim().ToUpperInvariant() is "A" or "B" or "X" or "Y" or "DPAD" or "UD" or "LR" or "LB" or "RB" or "LT" or "RT" or "L3" or "R3" or "VIEW" or "MENU";

    private void RenderHeaderHints(string spec)
    {
        var panel = _headerPanel ??= new HeaderHintPanel();
        if (!ReferenceEquals(Content, panel)) Content = panel;
        panel.Children.Clear();
        foreach (var part in spec.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = part.Split(':', 2, StringSplitOptions.TrimEntries);
            var key = fields[0];
            if (key.Length == 0) continue;
            panel.Children.Add(BuildHeaderHint(key, fields.Length > 1 ? fields[1] : ""));
        }
    }

    private FrameworkElement BuildHeaderHint(string key, string label)
    {
        var keyLabel = key.ToUpperInvariant() switch
        {
            "DPAD" => "✚",
            "UD" => "↕",
            "LR" => "↔",
            "VIEW" => "View",
            "MENU" => "Menu",
            var name => name.Replace("/", " / ")
        };
        var emphasized = key is "A" or "X";
        var arcade = _panelTheme == TileTheme.PixelArcade;
        var arcadeAction = arcade && emphasized;
        var row = new Grid
        {
            ColumnSpacing = 5,
            MinHeight = TouchMode ? (SettingsService.Current.TabletMode ? 44 : 32) : 20
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (TryResolveConsoleHintTheme(out var headerConsole) && IsConsoleSingleBadgeKey(key))
        {
            row.Children.Add(BuildBigScreenKeyBadge(headerConsole, key,
                headerConsole == BigScreenTheme.Switch && SwitchThemeClock.IsDaytimeNow(), diameter: 19.0));
        }
        else
        {
            var capLabel = new TextBlock
            {
                Text = keyLabel, FontSize = 11, FontWeight = FontWeights.SemiBold,
                FontFamily = key == "DPAD" ? GameThemeVisuals.HintFont(default) : HintFont,
                Foreground = arcadeAction ? LauncherPageTheme.OnAccent : emphasized ? LauncherPageTheme.Accent : LauncherPageTheme.Ink,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(new Border
            {
                MinWidth = 18,
                MinHeight = 18,
                Padding = new Thickness(4, 0, 4, 0),
                BorderThickness = PanelKeycapRadius == 1 ? new Thickness(1, 1, 1, 2) : new Thickness(1),
                BorderBrush = emphasized ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
                Background = arcadeAction ? LauncherPageTheme.Accent : emphasized ? LauncherPageTheme.AccentTint
                    : PanelKeycapRadius is not null ? LauncherPageTheme.Keycap : LauncherPageTheme.Surface,
                CornerRadius = new CornerRadius(PanelKeycapRadius ?? 4),
                VerticalAlignment = VerticalAlignment.Center,
                Child = capLabel
            });
        }
        if (label.Length > 0)
        {
            var text = new TextBlock
            {
                Text = label, FontSize = 12, FontFamily = HintFont, TextWrapping = TextWrapping.Wrap,
                Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
        }

        if (!TouchMode || CanTapHeaderHint?.Invoke(key) == false) return row;
        var button = new Button
        {
            Content = row, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0), Padding = new Thickness(2, 0, 2, 0),
            MinWidth = 0, MinHeight = row.MinHeight, CornerRadius = new CornerRadius(5),
            IsTabStop = false, AllowFocusOnInteraction = false
        };
        AutomationProperties.SetName(button, key == "DPAD" ? $"方向键 {label}" : $"{key} {label}");
        button.Click += (_, _) => HintTapped?.Invoke(key);
        return button;
    }

    /// <summary>触屏徽章：弹窗用"放大图标 + 下方说明"的可点按胶囊；页面用与主页一致的极简单行</summary>
    private FrameworkElement BuildTouchChip(string key, string label)
    {
        if (CapsuleChips)
            return BuildCapsuleChip(key, label);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = _homeLabelBrush is not null ? 4.5 : 7,
            VerticalAlignment = VerticalAlignment.Center
        };
        var keycapBrush = _homeKeycapBrush ?? (UseLauncherTheme || UsesPanelKeycaps ? LauncherPageTheme.Keycap : null);
        var flat = _homeKeycapBrush is not null ? _flatHomeKeycaps : UsesPanelKeycaps;
        var badgeScale = _homeLabelBrush is not null ? _scale : 1.0;
        var badgeElement = TryResolveConsoleHintTheme(out var touchConsole) && IsConsoleSingleBadgeKey(key)
            ? BuildBigScreenKeyBadge(touchConsole, key, touchConsole == BigScreenTheme.Switch && SwitchThemeClock.IsDaytimeNow(), diameter: Math.Round(21.0 * badgeScale))
            : BuildBadge(key, badgeScale, false, KeycapStyle, keycapBrush, flat, PanelKeycapRadius);
        row.Children.Add(badgeElement);
        if (label.Length > 0)
            row.Children.Add(BuildTouchLabel(label, _homeLabelBrush is not null ? 10.5 : 11));
        row.Tapped += (_, _) => HintTapped?.Invoke(key);
        return row;
    }

    /// <summary>弹窗内的胶囊徽章：放大的按键图标 + 下方说明，整个区域（含内边距）都是点按热区</summary>
    private FrameworkElement BuildCapsuleChip(string key, string label)
    {
        if (_bigScreenTheme is { } bsTheme)
            return BuildBigScreenCapsuleChip(bsTheme, key, label);
        if (_panelTheme is { } panelTheme && AppSettings.TryGetBigScreenTheme(panelTheme, out var derivedBs))
            return BuildBigScreenCapsuleChip(derivedBs, key, label);

        var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(BuildBadge(key, 1.7, false, KeycapStyle,
            UseLauncherTheme || UsesPanelKeycaps ? LauncherPageTheme.Keycap : null,
            UsesPanelKeycaps, PanelKeycapRadius));
        if (label.Length > 0)
        {
            var text = BuildTouchLabel(label, 11.5);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(text);
        }
        var chip = new Border
        {
            // 贴着弹窗底边的两组底角改为直角，让徽章背景融进窗口下边缘
            CornerRadius = UsesPanelKeycaps ? new CornerRadius(_panelTheme == TileTheme.NeonCyber ? 6 : 0) : new CornerRadius(14, 14, 0, 0),
            Background = UseLauncherTheme || UsesPanelKeycaps ? LauncherPageTheme.Surface
                : new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            Padding = new Thickness(10, 6, 10, 2),
            Child = stack
        };
        chip.Tapped += (_, _) => HintTapped?.Invoke(key);
        return chip;
    }

    /// <summary>全屏大屏主题弹窗专属底部操作胶囊（与 PS5 / Xbox / Switch 2 昼夜底栏按键风格完全一致）</summary>
    private FrameworkElement BuildBigScreenCapsuleChip(BigScreenTheme theme, string key, string label)
    {
        var isSwitch = theme == BigScreenTheme.Switch;
        var isSwitchLight = isSwitch && SwitchThemeClock.IsDaytimeNow();
        var isXbox = theme == BigScreenTheme.Xbox;
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        row.Children.Add(BuildBigScreenKeyBadge(theme, key, isSwitchLight));
        if (label.Length > 0)
        {
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = key is "A" or "X" ? FontWeights.SemiBold : FontWeights.Medium,
                FontFamily = HintFont,
                Foreground = new SolidColorBrush(isSwitchLight
                    ? Color.FromArgb(0xFF, 0x1E, 0x22, 0x2A)
                    : Color.FromArgb(0xEE, 0xF2, 0xF7, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var chip = new Border
        {
            CornerRadius = new CornerRadius(isXbox ? 7 : 15),
            Background = new SolidColorBrush(isSwitchLight
                ? Color.FromArgb(0xFF, 0xE6, 0xEB, 0xF2)
                : isSwitch
                    ? Color.FromArgb(0xFF, 0x2E, 0x32, 0x3E)
                    : isXbox
                        ? Color.FromArgb(0xFF, 0x23, 0x29, 0x30)
                        : Color.FromArgb(0x52, 0x1D, 0x2B, 0x48)),
            BorderBrush = new SolidColorBrush(isSwitchLight
                ? Color.FromArgb(0x18, 0x00, 0x00, 0x00)
                : isSwitch
                    ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
                    : isXbox
                        ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)
                        : Color.FromArgb(0x2E, 0x80, 0xD0, 0xFF)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 5.5, 13, 5.5),
            Margin = new Thickness(0, 2, 0, 4),
            Child = row
        };
        chip.Tapped += (_, _) => HintTapped?.Invoke(key);
        return chip;
    }

    private FrameworkElement BuildBigScreenKeyBadge(BigScreenTheme theme, string key, bool isSwitchLight, double diameter = 22.0)
    {
        var upper = key.Trim().ToUpperInvariant();
        var isSwitch = theme == BigScreenTheme.Switch;
        var isXbox = theme == BigScreenTheme.Xbox;
        var d = diameter;
        var displayText = upper switch
        {
            "LB" when isSwitch => "L",
            "RB" when isSwitch => "R",
            "LB" when !isXbox => "L1",
            "RB" when !isXbox => "R1",
            "LT" when isSwitch => "ZL",
            "RT" when isSwitch => "ZR",
            "LT" when !isXbox => "L2",
            "RT" when !isXbox => "R2",
            "VIEW" when isSwitch => "−",
            "MENU" when isSwitch => "+",
            _ => upper
        };
        var isWideLabel = displayText.Length > 2;

        Border badge;
        Color glyphColor;

        if (isSwitch)
        {
            badge = new Border
            {
                MinWidth = d,
                Width = isWideLabel ? double.NaN : d,
                Height = d,
                Padding = isWideLabel ? new Thickness(6, 0, 6, 0) : new Thickness(0),
                CornerRadius = new CornerRadius(d / 2),
                Background = new SolidColorBrush(isSwitchLight
                    ? Color.FromArgb(0xFF, 0x1D, 0x20, 0x26)
                    : Color.FromArgb(0xFA, 0xF6, 0xF8, 0xFA)),
                VerticalAlignment = VerticalAlignment.Center
            };
            glyphColor = isSwitchLight ? White : Color.FromArgb(0xFF, 0x22, 0x25, 0x2D);
        }
        else if (isXbox)
        {
            var (top, bot, fg) = upper switch
            {
                "A" => (Color.FromArgb(0xFF, 0x36, 0xD8, 0x62), Color.FromArgb(0xFF, 0x0E, 0x7E, 0x28), White),
                "B" => (Color.FromArgb(0xFF, 0xF5, 0x54, 0x54), Color.FromArgb(0xFF, 0xB8, 0x1E, 0x1E), White),
                "X" => (Color.FromArgb(0xFF, 0x42, 0xA2, 0xF8), Color.FromArgb(0xFF, 0x16, 0x5C, 0xB8), White),
                "Y" => (Color.FromArgb(0xFF, 0xFF, 0xD6, 0x42), Color.FromArgb(0xFF, 0xC8, 0x90, 0x08), Color.FromArgb(0xFF, 0x12, 0x14, 0x18)),
                _ => (Color.FromArgb(0xFF, 0x3A, 0x42, 0x4A), Color.FromArgb(0xFF, 0x24, 0x2A, 0x30), White)
            };
            badge = new Border
            {
                MinWidth = d,
                Width = isWideLabel ? double.NaN : d,
                Height = d,
                Padding = isWideLabel ? new Thickness(6, 0, 6, 0) : new Thickness(0),
                CornerRadius = new CornerRadius(d / 2),
                Background = new RadialGradientBrush
                {
                    Center = new Windows.Foundation.Point(0.36, 0.28),
                    GradientOrigin = new Windows.Foundation.Point(0.36, 0.28),
                    RadiusX = 0.78, RadiusY = 0.78,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0, Color = top },
                        new GradientStop { Offset = 1, Color = bot }
                    }
                },
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0.8),
                VerticalAlignment = VerticalAlignment.Center
            };
            glyphColor = fg;
        }
        else
        {
            // PlayStation 5：A 实心纯白，B/X/Y 精致描边圆环，其余柔透白环
            if (upper == "A")
            {
                badge = new Border
                {
                    Width = d, Height = d, CornerRadius = new CornerRadius(d / 2),
                    Background = new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                glyphColor = Color.FromArgb(0xFF, 0x0A, 0x10, 0x1C);
            }
            else
            {
                var (borderCol, fgCol) = upper switch
                {
                    "B" => (Color.FromArgb(0x88, 0xFF, 0x75, 0x75), Color.FromArgb(0xFF, 0xFF, 0x86, 0x86)),
                    "X" => (Color.FromArgb(0x88, 0x5C, 0xC0, 0xFF), Color.FromArgb(0xFF, 0x78, 0xCE, 0xFF)),
                    "Y" => (Color.FromArgb(0x88, 0xFF, 0xD2, 0x5E), Color.FromArgb(0xFF, 0xFF, 0xDC, 0x78)),
                    _ => (Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF))
                };
                badge = new Border
                {
                    MinWidth = d,
                    Width = isWideLabel ? double.NaN : d,
                    Height = d,
                    Padding = isWideLabel ? new Thickness(6, 0, 6, 0) : new Thickness(0),
                    CornerRadius = new CornerRadius(d / 2),
                    Background = new SolidColorBrush(Color.FromArgb(0x36, 0x10, 0x18, 0x2A)),
                    BorderBrush = new SolidColorBrush(borderCol),
                    BorderThickness = new Thickness(1.3),
                    VerticalAlignment = VerticalAlignment.Center
                };
                glyphColor = fgCol;
            }
        }

        var crossLen = Math.Round(d * 0.45);
        if (upper == "DPAD")
        {
            var cross = new Grid();
            cross.Children.Add(new Rectangle { Width = crossLen, Height = 2.0, RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(glyphColor), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            cross.Children.Add(new Rectangle { Width = 2.0, Height = crossLen, RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(glyphColor), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            badge.Child = cross;
        }
        else if (upper is "UD" or "LR")
        {
            badge.Child = BuildDoubleArrow(vertical: upper == "UD", size: Math.Round(d * 0.56), strokeColor: glyphColor);
        }
        else
        {
            badge.Child = new TextBlock
            {
                Text = displayText,
                FontSize = displayText.Length > 1 ? Math.Max(7.5, d * 0.38) : Math.Max(9.5, d * 0.52),
                FontWeight = FontWeights.Bold,
                FontFamily = HintFont,
                Foreground = new SolidColorBrush(glyphColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -0.5, 0, 0)
            };
        }
        return badge;
    }

    private TextBlock BuildTouchLabel(string label, double fontSize)
    {
        var hasCustom = _homeLabelBrush is not null;
        var themed = hasCustom || UseLauncherTheme || UsesPanelKeycaps;
        var text = new TextBlock
        {
            Text = label,
            FontSize = fontSize * _textScale,
            FontFamily = HintFont,
            Opacity = hasCustom ? 0.86 : (themed ? 1 : 0.75),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (hasCustom) text.Foreground = _homeLabelBrush;
        else if (themed) text.Foreground = LauncherPageTheme.Ink;
        return text;
    }

    /// <summary>按按键标识生成对应徽章：所有按键一律同直径圆形（字母、十字、肩键、摇杆、View/Menu），
    /// "LB/RB" 这类"A 或 B"的组合键拆成并排两个圆；只有中文等非按键文字才退回胶囊。
    /// keycap=true 时改画键帽拟物徽章（KeycapBadge）。</summary>
    private FrameworkElement BuildBadge(string key, double scale = DefaultScale, bool highlight = false,
        bool keycap = false, Brush? neutralKeycap = null, bool flatKeycaps = false, double? panelRadius = null)
    {
        var parts = key.ToUpperInvariant()
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return Pill(key, scale: scale, highlight: highlight);
        if (parts.Length == 1) return BuildKeyBadge(parts[0], scale, highlight, keycap, neutralKeycap, flatKeycaps, panelRadius);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 1.5 * scale,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        foreach (var part in parts) row.Children.Add(BuildKeyBadge(part, scale, highlight, keycap, neutralKeycap, flatKeycaps, panelRadius));
        return row;
    }

    private FrameworkElement BuildKeyBadge(string key, double scale, bool highlight, bool keycap,
        Brush? neutralKeycap, bool flatKeycaps, double? panelRadius)
        => keycap ? KeycapBadge(key, scale, neutralKeycap, flatKeycaps, panelRadius) : key switch
        {
        "A" => LetterCircle("A", ColorFromRgb(0x10, 0x7C, 0x10), scale, highlight),            // 绿
        "B" => LetterCircle("B", ColorFromRgb(0xD8, 0x3B, 0x01), scale, highlight),            // 红
        "X" => LetterCircle("X", ColorFromRgb(0x00, 0x78, 0xD4), scale, highlight),            // 蓝
        "Y" => LetterCircle("Y", ColorFromRgb(0xFF, 0xB9, 0x00), scale, highlight, true),      // 黄（深字）
        "DPAD" => CrossCircle(scale, highlight),                                              // ✚ 十字方向键
        "VIEW" => GlyphCircle("\uE713", 0.62, scale, highlight),                               // 齿轮（View=设置）
        "MENU" => GlyphCircle("\uE700", 0.62, scale, highlight),                               // ≡ 菜单
        "UD" => ArrowCircle(vertical: true, scale, highlight),                                  // ↕ 矢量双箭头
        "LR" => ArrowCircle(vertical: false, scale, highlight),                                 // ↔ 矢量双箭头
        "RS" => StickCircle(scale, highlight),                                                // 右摇杆
        "LB" or "RB" or "L3" or "R3" => WordCircle(key, scale, highlight),                     // 两字母按键盘位
        _ => Pill(key, scale: scale, highlight: highlight)                                     // 中文等文字仍是胶囊
    };

    /// <summary>键帽拟物徽章：方形键帽 + 底部错位的暗色层形成 3D 厚度。
    /// A/B/X/Y 用手柄按键本色（Y 配深色字），十字/L3 等用深灰键帽 —— 和像素猫娘同一套街机语言。</summary>
    private FrameworkElement KeycapBadge(string key, double scale, Brush? neutralKeycap, bool flat, double? panelRadius)
    {
        var arcadeAction = panelRadius == 0 && key is ("A" or "X");
        var side = 22 * scale;
        var edge = flat ? 0 : Math.Max(2, 2.5 * scale);
        var fill = key switch
        {
            "A" => Color.FromArgb(0xE8, 0x10, 0x7C, 0x10),
            "B" => Color.FromArgb(0xE8, 0xD8, 0x3B, 0x01),
            "X" => Color.FromArgb(0xE8, 0x00, 0x78, 0xD4),
            "Y" => Color.FromArgb(0xE8, 0xFF, 0xB9, 0x00),
            _ => Color.FromArgb(0xE8, 0x3A, 0x3A, 0x40)
        };
        var radius = new CornerRadius(panelRadius ?? side * (flat ? 0.16 : 0.28));
        var grid = new Grid { Width = side, Height = side + edge, VerticalAlignment = VerticalAlignment.Center };

        // 底缘：同形状暗色层往下错 edge，形成"键帽有厚度"的错觉
        if (!flat)
            grid.Children.Add(new Border
            {
                Width = side,
                Height = side,
                CornerRadius = radius,
                Background = new SolidColorBrush(Color.FromArgb(0x55, 0x00, 0x00, 0x00)),
                VerticalAlignment = VerticalAlignment.Bottom
            });

        var cap = new Border
        {
            Width = side,
            Height = side,
            CornerRadius = radius,
            Background = arcadeAction ? LauncherPageTheme.Accent : !flat && key is ("A" or "B" or "X" or "Y")
                ? new SolidColorBrush(fill) : neutralKeycap ?? new SolidColorBrush(fill),
            BorderBrush = panelRadius is not null ? LauncherPageTheme.Border : null,
            BorderThickness = panelRadius is not null ? new Thickness(1, 1, 1, panelRadius == 1 ? 2 : 1) : new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top
        };

        if (key == "DPAD")
        {
            // 十字键：两条线段几何居中，不受字体基线影响
            var arm = side * 0.52;
            var thick = Math.Max(1.5, side * 0.12);
            var cross = new Grid();
            cross.Children.Add(new Rectangle
            {
                Width = arm, Height = thick, RadiusX = thick / 2, RadiusY = thick / 2,
                Fill = new SolidColorBrush(White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            cross.Children.Add(new Rectangle
            {
                Width = thick, Height = arm, RadiusX = thick / 2, RadiusY = thick / 2,
                Fill = new SolidColorBrush(White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            cap.Child = cross;
        }
        else if (key is "UD" or "LR")
        {
            cap.Child = BuildDoubleArrow(vertical: key == "UD", size: side * 0.60);
        }
        else if (key is "VIEW" or "MENU")
        {
            var glyph = key == "VIEW" ? "\uE713" : "\uE700";
            cap.Child = new TextBlock
            {
                Text = glyph,
                FontSize = side * 0.58,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Foreground = new SolidColorBrush(White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else if (key == "RS")
        {
            // 右摇杆：小圆环 + 中心点
            var ringSize = side * 0.6;
            cap.Child = new Border
            {
                Width = ringSize,
                Height = ringSize,
                CornerRadius = new CornerRadius(ringSize / 2),
                BorderBrush = new SolidColorBrush(White),
                BorderThickness = new Thickness(Math.Max(1, side * 0.07)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Border
                {
                    Width = side * 0.2,
                    Height = side * 0.2,
                    CornerRadius = new CornerRadius(side * 0.1),
                    Background = new SolidColorBrush(White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }
        else
        {
            // 字母 / 两字母键帽字：Y 按键本色偏亮，配深色字
            var dark = !flat && key == "Y";
            cap.Child = new TextBlock
            {
                Text = key,
                FontSize = side * (key.Length > 1 ? 0.36 : 0.5),
                FontWeight = FontWeights.Bold,
                FontFamily = HintFont,
                Foreground = arcadeAction ? LauncherPageTheme.OnAccent
                    : new SolidColorBrush(dark ? Color.FromArgb(0xFF, 0x20, 0x20, 0x20) : White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -side * 0.03, 0, 0)
            };
        }

        grid.Children.Add(cap);
        return grid;
    }

    /// <summary>圆形底座：固定直径、无内边距，内容在正中</summary>
    private static Border BadgeCircle(double scale, bool highlight, Color? fill = null)
    {
        var d = 18 * scale;
        return new Border
        {
            Width = d,
            Height = d,
            CornerRadius = new CornerRadius(d / 2),
            Background = new SolidColorBrush(fill ??
                Color.FromArgb(highlight ? (byte)0x1F : (byte)0x33, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
    }

    /// <summary>字母圆章（A/B/X/Y）：字形盒压成 1 em 再居中，视觉上才是正中间</summary>
    private FrameworkElement LetterCircle(string text, Color fill, double scale, bool highlight,
        bool darkText = false) =>
        Fill(BadgeCircle(scale, highlight, fill), MakeText(text, 11 * scale,
            darkText ? Color.FromArgb(0xFF, 0x20, 0x20, 0x20) : White, FontWeights.Bold));

    /// <summary>两字母圆章（LB/RB/L3/R3）：字号缩到能塞进圆里，同样居中</summary>
    private FrameworkElement WordCircle(string text, double scale, bool highlight) =>
        Fill(BadgeCircle(scale, highlight), MakeText(text, 7.4 * scale, White, FontWeights.Bold));

    /// <summary>图标圆章（View/Menu/上下左右）：MDL2 字形居中</summary>
    private static FrameworkElement GlyphCircle(string glyph, double emRatio, double scale, bool highlight) =>
        Fill(BadgeCircle(scale, highlight), new TextBlock
        {
            Text = glyph,
            FontSize = 18 * scale * emRatio,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Foreground = new SolidColorBrush(White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });

    /// <summary>上下/左右双箭头圆章：矢量绘制，不依赖 MDL2 字体字形</summary>
    private static FrameworkElement ArrowCircle(bool vertical, double scale, bool highlight) =>
        Fill(BadgeCircle(scale, highlight), BuildDoubleArrow(vertical, 18 * scale * 0.62));

    private static FrameworkElement BuildDoubleArrow(bool vertical, double size, Color? strokeColor = null)
    {
        var geometry = new PathGeometry();
        if (vertical)
        {
            // 中轴 + 上下箭头（16×16 坐标系）
            geometry.Figures.Add(StrokeFigure(new(8, 2.8), new(8, 13.2)));
            geometry.Figures.Add(StrokeFigure(new(4.4, 6.2), new(8, 2.4), new(11.6, 6.2)));
            geometry.Figures.Add(StrokeFigure(new(4.4, 9.8), new(8, 13.6), new(11.6, 9.8)));
        }
        else
        {
            geometry.Figures.Add(StrokeFigure(new(2.8, 8), new(13.2, 8)));
            geometry.Figures.Add(StrokeFigure(new(6.2, 4.4), new(2.4, 8), new(6.2, 11.6)));
            geometry.Figures.Add(StrokeFigure(new(9.8, 4.4), new(13.6, 8), new(9.8, 11.6)));
        }

        var path = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geometry,
            Stroke = new SolidColorBrush(strokeColor ?? White),
            StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        var canvas = new Canvas { Width = 16, Height = 16 };
        canvas.Children.Add(path);
        return new Viewbox
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas
        };

        static PathFigure StrokeFigure(params Windows.Foundation.Point[] pts)
        {
            var fig = new PathFigure { StartPoint = pts[0], IsClosed = false };
            for (var i = 1; i < pts.Length; i++) fig.Segments.Add(new LineSegment { Point = pts[i] });
            return fig;
        }
    }

    /// <summary>十字键：两条线段画出来的"＋"，几何居中，不受字体基线影响</summary>
    private static FrameworkElement CrossCircle(double scale, bool highlight)
    {
        var circle = BadgeCircle(scale, highlight);
        var d = 18 * scale;
        var arm = d * 0.52;
        var thick = Math.Max(1.2, d * 0.11);
        var cross = new Grid();
        cross.Children.Add(new Rectangle
        {
            Width = arm, Height = thick, RadiusX = thick / 2, RadiusY = thick / 2,
            Fill = new SolidColorBrush(White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        cross.Children.Add(new Rectangle
        {
            Width = thick, Height = arm, RadiusX = thick / 2, RadiusY = thick / 2,
            Fill = new SolidColorBrush(White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        return Fill(circle, cross);
    }

    /// <summary>右摇杆：圆环 + 中心点，外框同样是圆章</summary>
    private static FrameworkElement StickCircle(double scale, bool highlight)
    {
        var d = 18 * scale;
        var ringSize = d * 0.62;
        var ring = new Border
        {
            Width = ringSize,
            Height = ringSize,
            CornerRadius = new CornerRadius(ringSize / 2),
            BorderBrush = new SolidColorBrush(White),
            BorderThickness = new Thickness(Math.Max(1, d * 0.075)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Border
            {
                Width = d * 0.22,
                Height = d * 0.22,
                CornerRadius = new CornerRadius(d * 0.11),
                Background = new SolidColorBrush(White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        return Fill(BadgeCircle(scale, highlight), ring);
    }

    /// <summary>把内容塞进圆章：Grid 铺满，内容自带居中对齐</summary>
    private static FrameworkElement Fill(Border circle, FrameworkElement content)
    {
        circle.Child = content;
        return circle;
    }

    /// <summary>圆章里的文字：靠居中对齐 + 一点上移补偿（字体行盒的降部留白会让字看着偏下）</summary>
    private TextBlock MakeText(string text, double fontSize, Color color,
        Windows.UI.Text.FontWeight weight) => new()
    {
        Text = text,
        FontSize = fontSize,
        FontWeight = weight,
        FontFamily = HintFont,
        Foreground = new SolidColorBrush(color),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, -fontSize * 0.05, 0, 0)
    };


    private static Color ColorFromRgb(byte r, byte g, byte b) => Color.FromArgb(0xFF, r, g, b);

    /// <summary>白色（Windows.UI/Microsoft.UI 两个 Colors 类同名，避免歧义直接构造）</summary>
    private static readonly Color White = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);

    /// <summary>胶囊徽章（中文等非按键文字）：半透明底 + 居中文字</summary>
    private Border Pill(string content, double scale = DefaultScale, bool highlight = false)
    {
        return new Border
        {
            Padding = new Thickness(5 * scale, 0.5 * scale, 5 * scale, 1.5 * scale),
            CornerRadius = new CornerRadius(9 * scale),
            // 主页提示条（highlight）：极淡底、无描边，靠文字本身醒目
            Background = new SolidColorBrush(Color.FromArgb(highlight ? (byte)0x1F : (byte)0x33, 0xFF, 0xFF, 0xFF)),
            BorderBrush = null,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = content,
                FontSize = 10 * scale,
                FontWeight = FontWeights.SemiBold,
                FontFamily = HintFont,
                Foreground = new SolidColorBrush(White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }
}
