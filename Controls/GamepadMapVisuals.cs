using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker.Controls;

// 游戏卡片与全局组件共用键位、手柄图背景和规则键帽。
internal static class GamepadMapVisuals
{
    internal static readonly (GamepadButtons Source, string Label)[] PresetExtraSources =
    [
        (GamepadButtons.RightStickUp, "右摇杆↑"),
        (GamepadButtons.RightStickDown, "右摇杆↓"),
        (GamepadButtons.RightStickLeft, "右摇杆←"),
        (GamepadButtons.RightStickRight, "右摇杆→"),
        (GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder, "LB+RB（双肩键）"),
        (GamepadButtons.LeftTrigger | GamepadButtons.RightTrigger, "LT+RT（双扳机）"),
        (GamepadButtons.View | GamepadButtons.Menu, "Select+Start"),
        (GamepadButtons.LeftShoulder | GamepadButtons.A, "LB+A"),
        (GamepadButtons.LeftShoulder | GamepadButtons.B, "LB+B"),
        (GamepadButtons.LeftShoulder | GamepadButtons.X, "LB+X"),
        (GamepadButtons.LeftShoulder | GamepadButtons.Y, "LB+Y"),
        (GamepadButtons.LeftTrigger | GamepadButtons.A, "LT+A")
    ];

    internal static readonly (int Vk, int Mods, string ShortLabel, string Tip)[] QuickGameKeys =
    [
        (0x20, 0, "空格", "跳跃 / 确认 (Space)"),
        (0x10, 0, "Shift", "冲刺 / 闪避 (Shift)"),
        (0x11, 0, "Ctrl", "下蹲 / 潜行 (Ctrl)"),
        (0x12, 0, "Alt", "步行 / 自由视角 (Alt)"),
        (0x1B, 0, "Esc", "暂停 / 菜单 (Esc)"),
        (0x09, 0, "Tab", "背包 / 计分板 (Tab)"),
        (0x0D, 0, "Enter", "确认 / 聊天 (Enter)"),
        (0x4D, 0, "M", "地图 (M)"),
        (0x45, 0, "E", "互动 / 拾取 (E)"),
        (0x46, 0, "F", "交互 / 处决 (F)"),
        (0x74, 0, "F5", "快速存档 (F5)"),
        (0x78, 0, "F9", "快速读档 (F9)")
    ];

    internal static readonly (int Code, string ShortLabel)[] QuickMouseButtons =
    [
        (KeySendService.MouseLeft, "左键"),
        (KeySendService.MouseRight, "右键"),
        (KeySendService.MouseMiddle, "中键"),
        (KeySendService.MouseWheelUp, "滚轮上"),
        (KeySendService.MouseWheelDown, "滚轮下"),
        (KeySendService.MouseX1, "侧键1"),
        (KeySendService.MouseX2, "侧键2")
    ];

    internal static Border CreateDarkDiagramStageBorder(UIElement child)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var radius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 12));
        return new Border
        {
            RequestedTheme = ElementTheme.Dark,
            CornerRadius = radius,
            Padding = new Thickness(10, 12, 10, 12),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x42, 0x9E, 0xC2, 0xF0)),
            Background = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.44),
                GradientOrigin = new Point(0.5, 0.44),
                RadiusX = 0.72,
                RadiusY = 0.78,
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFA, 0x1D, 0x27, 0x3A) },
                    new GradientStop { Offset = 0.62, Color = Color.FromArgb(0xFC, 0x12, 0x19, 0x26) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFE, 0x0B, 0x10, 0x19) }
                }
            },
            Child = child
        };
    }

    internal static StackPanel BuildGamepadSourceChips(GamepadButtons combo)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (combo == GamepadButtons.None)
        {
            row.Children.Add(CreateSingleGamepadChip(GamepadButtons.None, "未选键"));
            return row;
        }

        var brand = GamepadBrandProfiles.ResolveActive();
        var parts = new List<(GamepadButtons Flag, string Name)>();
        (GamepadButtons Flag, string Name)[] names =
        [
            (GamepadButtons.LeftTrigger, "LT"), (GamepadButtons.RightTrigger, "RT"),
            (GamepadButtons.LeftShoulder, "LB"), (GamepadButtons.RightShoulder, "RB"),
            (GamepadButtons.BackLeft, GamepadBrandProfiles.BackButtonLongLabel(brand, GamepadButtons.BackLeft)),
            (GamepadButtons.BackRight, GamepadBrandProfiles.BackButtonLongLabel(brand, GamepadButtons.BackRight)),
            (GamepadButtons.BackLeft2, GamepadBrandProfiles.BackButtonLongLabel(brand, GamepadButtons.BackLeft2)),
            (GamepadButtons.BackRight2, GamepadBrandProfiles.BackButtonLongLabel(brand, GamepadButtons.BackRight2)),
            (GamepadButtons.A, "A"), (GamepadButtons.B, "B"),
            (GamepadButtons.X, "X"), (GamepadButtons.Y, "Y"),
            (GamepadButtons.Menu, "Start"), (GamepadButtons.View, "Select"),
            (GamepadButtons.Guide, "Guide"),
            (GamepadButtons.LeftThumb, "L3"), (GamepadButtons.RightThumb, "R3"),
            (GamepadButtons.RightStickUp, "右摇杆↑"), (GamepadButtons.RightStickDown, "右摇杆↓"),
            (GamepadButtons.RightStickLeft, "右摇杆←"), (GamepadButtons.RightStickRight, "右摇杆→"),
            (GamepadButtons.DPadUp, "十字键↑"), (GamepadButtons.DPadDown, "十字键↓"),
            (GamepadButtons.DPadLeft, "十字键←"), (GamepadButtons.DPadRight, "十字键→")
        ];
        foreach (var item in names)
            if (combo.HasFlag(item.Flag)) parts.Add(item);

        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                row.Children.Add(new TextBlock
                {
                    Text = "+",
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = LauncherPageTheme.MutedInk,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            row.Children.Add(CreateSingleGamepadChip(parts[i].Flag, parts[i].Name));
        }
        return row;
    }

    internal static Border CreateSingleGamepadChip(GamepadButtons button, string text)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var light = LauncherAppearance.UsesLightPages(theme);
        var radius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));

        var isBackButton = GamepadService.IsSingleBackButton(button);
        var tint = button switch
        {
            GamepadButtons.A => Color.FromArgb(0xFF, 0x34, 0xD3, 0x99),
            GamepadButtons.B => Color.FromArgb(0xFF, 0xFB, 0x71, 0x85),
            GamepadButtons.X => Color.FromArgb(0xFF, 0x60, 0xA5, 0xFA),
            GamepadButtons.Y => Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24),
            _ when isBackButton => Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8),
            _ => LauncherPageTheme.Accent.Color
        };

        var isFaceButton = button is GamepadButtons.A or GamepadButtons.B or GamepadButtons.X or GamepadButtons.Y || isBackButton;
        var bg = isFaceButton
            ? new SolidColorBrush(Color.FromArgb(light ? (byte)0x22 : (byte)0x2C, tint.R, tint.G, tint.B))
            : LauncherPageTheme.Surface;
        var border = isFaceButton
            ? new SolidColorBrush(Color.FromArgb(0x88, tint.R, tint.G, tint.B))
            : LauncherPageTheme.AccentBorder;
        var fg = isFaceButton
            ? new SolidColorBrush(light ? DarkenColor(tint, 0.62) : tint)
            : LauncherPageTheme.Ink;

        return new Border
        {
            MinWidth = 24,
            Padding = new Thickness(7, 2.5, 7, 2.5),
            CornerRadius = radius,
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1, 1, 1, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                FontFamily = GameThemeVisuals.HintFont(theme),
                Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    internal static Color DarkenColor(Color c, double factor) =>
        Color.FromArgb(0xFF,
            (byte)Math.Clamp(c.R * factor, 0, 255),
            (byte)Math.Clamp(c.G * factor, 0, 255),
            (byte)Math.Clamp(c.B * factor, 0, 255));

    internal static Border BuildTargetOutputBadge(GamepadMapping mapping)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var radius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));
        var isMouse = mapping.TargetKind == MappingTargetKind.Mouse;
        var glyph = mapping.TargetKind == MappingTargetKind.Pad ? "\uE7FC" : isMouse ? "\uE962" : "\uE765";
        var label = GamepadMapDiagram.TargetTextOf(mapping);

        return new Border
        {
            Padding = new Thickness(8, 2.5, 8, 2.5),
            CornerRadius = radius,
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1, 1, 1, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = glyph,
                        FontSize = 11,
                        Foreground = LauncherPageTheme.Accent,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = label,
                        FontSize = 12,
                        FontWeight = FontWeights.Bold,
                        FontFamily = GameThemeVisuals.HintFont(theme),
                        Foreground = LauncherPageTheme.Ink,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
    }

    internal static Border BuildUnboundOutputBadge()
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var radius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));
        return new Border
        {
            Padding = new Thickness(8, 2.5, 8, 2.5),
            CornerRadius = radius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "尚未设置输出",
                FontSize = 11.5,
                Foreground = LauncherPageTheme.MutedInk,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }
}
