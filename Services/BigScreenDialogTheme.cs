using GameLocker.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker.Services;

/// <summary>
/// 全屏大屏幕模式（PlayStation 5 / Xbox Series X|S / Nintendo Switch 2）专属弹窗色板与外观工具。
/// 与桌面启动器的 TileTheme 彻底解耦，确保全屏模式内所有弹窗（添加游戏、安装与管理、详情、奖杯、回忆、新闻、壁纸预览等）
/// 严格匹配当前全屏主机主题的配色、圆角、暗/浅模式、焦点光环与底部手柄提示风格。
/// </summary>
internal sealed class BigScreenDialogPalette
{
    public required BigScreenTheme Theme { get; init; }
    public required bool IsLight { get; init; }
    public ElementTheme ElementTheme => IsLight ? ElementTheme.Light : ElementTheme.Dark;

    public required double DialogCornerRadius { get; init; }
    public required double CardCornerRadius { get; init; }
    public required double ControlCornerRadius { get; init; }
    public required double PillCornerRadius { get; init; }
    public required double BadgeCornerRadius { get; init; }

    public required Brush DialogBackground { get; init; }
    public required Brush DialogBorder { get; init; }
    public required SolidColorBrush SmokeFill { get; init; }

    public required SolidColorBrush Ink { get; init; }
    public required SolidColorBrush MutedInk { get; init; }
    public required SolidColorBrush Accent { get; init; }
    public required SolidColorBrush AccentTint { get; init; }
    public required SolidColorBrush AccentBorder { get; init; }
    public required SolidColorBrush OnAccent { get; init; }
    public required SolidColorBrush Surface { get; init; }
    public required SolidColorBrush Card { get; init; }
    public required SolidColorBrush Border { get; init; }
    public required SolidColorBrush InputBg { get; init; }
    public required SolidColorBrush InputHoverBg { get; init; }
    public required SolidColorBrush InputFocusBg { get; init; }

    public required SolidColorBrush Success { get; init; }
    public required SolidColorBrush Warning { get; init; }
    public required SolidColorBrush Danger { get; init; }
    public required SolidColorBrush Gold { get; init; }
    public required SolidColorBrush WarmAccent { get; init; }
    public required SolidColorBrush LilacAccent { get; init; }

    public required Color FocusColor { get; init; }
    public required SolidColorBrush FocusBrush { get; init; }

    public required FontFamily HeadingFont { get; init; }
    public required FontFamily BodyFont { get; init; }

    public double ScaleRadius(double baseRadius) => Theme switch
    {
        BigScreenTheme.Xbox => Math.Clamp(Math.Round(baseRadius * 0.72), 4.0, 10.0),
        BigScreenTheme.Switch => Math.Clamp(Math.Round(baseRadius * 1.15), 6.0, 16.0),
        _ => Math.Clamp(Math.Round(baseRadius * 1.2), 6.0, 18.0)
    };

    public Grid CreateDialogFrame()
    {
        var frame = new Grid { IsHitTestVisible = false };
        var r = new CornerRadius(DialogCornerRadius);

        switch (Theme)
        {
            case BigScreenTheme.Xbox:
                frame.Children.Add(new Border
                {
                    CornerRadius = r,
                    BorderThickness = new Thickness(1),
                    BorderBrush = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(0, 1),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF) },
                            new GradientStop { Offset = 0.35, Color = Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) },
                            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) }
                        }
                    }
                });
                // Xbox 标志性顶部翡翠绿微光饰条
                frame.Children.Add(new Border
                {
                    Height = 2,
                    Margin = new Thickness(18, 0, 18, 0),
                    CornerRadius = new CornerRadius(1),
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 0),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x2E, 0xD8, 0x52) },
                            new GradientStop { Offset = 0.25, Color = Color.FromArgb(0xD8, 0x2E, 0xD8, 0x52) },
                            new GradientStop { Offset = 0.75, Color = Color.FromArgb(0xD8, 0x2E, 0xD8, 0x52) },
                            new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, 0x2E, 0xD8, 0x52) }
                        }
                    }
                });
                frame.Children.Add(new Border
                {
                    CornerRadius = r,
                    Background = new RadialGradientBrush
                    {
                        Center = new Point(0.5, 0.0),
                        GradientOrigin = new Point(0.5, 0.0),
                        RadiusX = 0.65,
                        RadiusY = 0.28,
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x1C, 0x2E, 0xD8, 0x52) },
                            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x2E, 0xD8, 0x52) }
                        }
                    }
                });
                break;

            case BigScreenTheme.Switch:
                frame.Children.Add(new Border
                {
                    CornerRadius = r,
                    BorderThickness = new Thickness(1.2),
                    BorderBrush = new SolidColorBrush(IsLight
                        ? Color.FromArgb(0x22, 0x00, 0x00, 0x00)
                        : Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF))
                });
                // Switch 2 顶部双色红蓝细光带（克制精致）
                frame.Children.Add(new Border
                {
                    Height = 3,
                    Margin = new Thickness(28, 0, 28, 0),
                    CornerRadius = new CornerRadius(0, 0, 2, 2),
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 0),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x00, 0xB8, 0xE6) },
                            new GradientStop { Offset = 0.22, Color = Color.FromArgb(0xE8, 0x00, 0xB8, 0xE6) },
                            new GradientStop { Offset = 0.50, Color = Color.FromArgb(0xE8, 0x1A, 0x90, 0xE8) },
                            new GradientStop { Offset = 0.78, Color = Color.FromArgb(0xE0, 0xFF, 0x3B, 0x4E) },
                            new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, 0xFF, 0x3B, 0x4E) }
                        }
                    }
                });
                break;

            default:
                // PlayStation 5 深空玻璃高光描边 + 顶部柔白冰蓝光带
                frame.Children.Add(new Border
                {
                    CornerRadius = r,
                    BorderThickness = new Thickness(1),
                    BorderBrush = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(0, 1),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x58, 0xFF, 0xFF, 0xFF) },
                            new GradientStop { Offset = 0.42, Color = Color.FromArgb(0x22, 0x80, 0xD0, 0xFF) },
                            new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) }
                        }
                    }
                });
                frame.Children.Add(new Border
                {
                    Height = 1.5,
                    Margin = new Thickness(26, 0, 26, 0),
                    CornerRadius = new CornerRadius(1),
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 0),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF) },
                            new GradientStop { Offset = 0.30, Color = Color.FromArgb(0xB8, 0x8E, 0xDC, 0xFF) },
                            new GradientStop { Offset = 0.70, Color = Color.FromArgb(0xB8, 0x8E, 0xDC, 0xFF) },
                            new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF) }
                        }
                    }
                });
                frame.Children.Add(new Border
                {
                    CornerRadius = r,
                    Background = new RadialGradientBrush
                    {
                        Center = new Point(0.18, 0.0),
                        GradientOrigin = new Point(0.18, 0.0),
                        RadiusX = 0.62,
                        RadiusY = 0.30,
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x20, 0x60, 0xC8, 0xFF) },
                            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF) }
                        }
                    }
                });
                break;
        }

        return frame;
    }
}

internal static class BigScreenDialogTheme
{
    private static readonly FontFamily DefaultHeadingFont = new("Segoe UI Variable Display");
    private static readonly FontFamily DefaultBodyFont = new("Segoe UI Variable Text");

    internal static BigScreenDialogPalette Current => For(SettingsService.Current.BigScreenTheme);

    internal static BigScreenDialogPalette For(BigScreenTheme theme) => theme switch
    {
        BigScreenTheme.Xbox => CreateXbox(),
        BigScreenTheme.Switch => SwitchThemeClock.IsDaytimeNow() ? CreateSwitchLight() : CreateSwitchDark(),
        _ => CreatePlayStation()
    };

    private static BigScreenDialogPalette CreatePlayStation()
    {
        var accentColor = Color.FromArgb(0xFF, 0x60, 0xC8, 0xFF);
        return new BigScreenDialogPalette
        {
            Theme = BigScreenTheme.PlayStation,
            IsLight = false,
            DialogCornerRadius = 20,
            CardCornerRadius = 14,
            ControlCornerRadius = 10,
            PillCornerRadius = 8,
            BadgeCornerRadius = 10,
            DialogBackground = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x11, 0x1C, 0x33) },
                    new GradientStop { Offset = 0.52, Color = Color.FromArgb(0xFF, 0x0A, 0x11, 0x22) },
                    new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x06, 0x0B, 0x16) }
                }
            },
            DialogBorder = new SolidColorBrush(Color.FromArgb(0x3C, 0x90, 0xD2, 0xFF)),
            SmokeFill = new SolidColorBrush(Color.FromArgb(0xC2, 0x03, 0x06, 0x0E)),
            Ink = new SolidColorBrush(Color.FromArgb(0xFF, 0xF6, 0xFA, 0xFF)),
            MutedInk = new SolidColorBrush(Color.FromArgb(0xC4, 0xC8, 0xDC, 0xF5)),
            Accent = new SolidColorBrush(accentColor),
            AccentTint = new SolidColorBrush(Color.FromArgb(0x28, 0x60, 0xC8, 0xFF)),
            AccentBorder = new SolidColorBrush(Color.FromArgb(0x7C, 0x60, 0xC8, 0xFF)),
            OnAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0x08, 0x10, 0x1C)),
            Surface = new SolidColorBrush(Color.FromArgb(0xFF, 0x13, 0x1E, 0x35)),
            Card = new SolidColorBrush(Color.FromArgb(0xFF, 0x0D, 0x15, 0x27)),
            Border = new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)),
            InputBg = new SolidColorBrush(Color.FromArgb(0xFF, 0x0E, 0x17, 0x2A)),
            InputHoverBg = new SolidColorBrush(Color.FromArgb(0xFF, 0x15, 0x22, 0x3B)),
            InputFocusBg = new SolidColorBrush(Color.FromArgb(0xFF, 0x18, 0x27, 0x44)),
            Success = new SolidColorBrush(Color.FromArgb(0xFF, 0x4C, 0xD9, 0x9A)),
            Warning = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xB8, 0x4D)),
            Danger = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x6B, 0x7A)),
            Gold = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xD8, 0x73)),
            WarmAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xB8, 0x7A)),
            LilacAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0xC4, 0xA8, 0xFF)),
            FocusColor = accentColor,
            FocusBrush = new SolidColorBrush(Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF)),
            HeadingFont = DefaultHeadingFont,
            BodyFont = DefaultBodyFont
        };
    }

    private static BigScreenDialogPalette CreateXbox()
    {
        var accentColor = Color.FromArgb(0xFF, 0x2E, 0xD8, 0x52);
        return new BigScreenDialogPalette
        {
            Theme = BigScreenTheme.Xbox,
            IsLight = false,
            DialogCornerRadius = 10,
            CardCornerRadius = 8,
            ControlCornerRadius = 6,
            PillCornerRadius = 5,
            BadgeCornerRadius = 6,
            DialogBackground = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x1D, 0x22, 0x27) },
                    new GradientStop { Offset = 0.50, Color = Color.FromArgb(0xFF, 0x14, 0x18, 0x1C) },
                    new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x0F, 0x12, 0x15) }
                }
            },
            DialogBorder = new SolidColorBrush(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF)),
            SmokeFill = new SolidColorBrush(Color.FromArgb(0xC6, 0x05, 0x08, 0x0A)),
            Ink = new SolidColorBrush(Color.FromArgb(0xFF, 0xF6, 0xFA, 0xFC)),
            MutedInk = new SolidColorBrush(Color.FromArgb(0xC0, 0xB8, 0xC9, 0xD4)),
            Accent = new SolidColorBrush(accentColor),
            AccentTint = new SolidColorBrush(Color.FromArgb(0x26, 0x2E, 0xD8, 0x52)),
            AccentBorder = new SolidColorBrush(Color.FromArgb(0x8A, 0x2E, 0xD8, 0x52)),
            OnAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0x07, 0x13, 0x0B)),
            Surface = new SolidColorBrush(Color.FromArgb(0xFF, 0x20, 0x26, 0x2C)),
            Card = new SolidColorBrush(Color.FromArgb(0xFF, 0x16, 0x1B, 0x1F)),
            Border = new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)),
            InputBg = new SolidColorBrush(Color.FromArgb(0xFF, 0x17, 0x1C, 0x21)),
            InputHoverBg = new SolidColorBrush(Color.FromArgb(0xFF, 0x20, 0x27, 0x2E)),
            InputFocusBg = new SolidColorBrush(Color.FromArgb(0xFF, 0x25, 0x2D, 0x35)),
            Success = new SolidColorBrush(Color.FromArgb(0xFF, 0x34, 0xE0, 0x62)),
            Warning = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xC4, 0x4D)),
            Danger = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x6B, 0x6B)),
            Gold = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xD6, 0x5C)),
            WarmAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xAE, 0x6B)),
            LilacAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0xA8, 0xC0, 0xFF)),
            FocusColor = accentColor,
            FocusBrush = new SolidColorBrush(accentColor),
            HeadingFont = DefaultHeadingFont,
            BodyFont = DefaultBodyFont
        };
    }

    private static BigScreenDialogPalette CreateSwitchLight()
    {
        var accentColor = Color.FromArgb(0xFF, 0x1A, 0x90, 0xE8);
        return new BigScreenDialogPalette
        {
            Theme = BigScreenTheme.Switch,
            IsLight = true,
            DialogCornerRadius = 18,
            CardCornerRadius = 13,
            ControlCornerRadius = 10,
            PillCornerRadius = 8,
            BadgeCornerRadius = 10,
            DialogBackground = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0xF7, 0xF8, 0xFA) },
                    new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0xEE, 0xF1, 0xF6) }
                }
            },
            DialogBorder = new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00)),
            SmokeFill = new SolidColorBrush(Color.FromArgb(0x88, 0x12, 0x17, 0x20)),
            Ink = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x22, 0x2A)),
            MutedInk = new SolidColorBrush(Color.FromArgb(0xFF, 0x5A, 0x64, 0x74)),
            Accent = new SolidColorBrush(accentColor),
            AccentTint = new SolidColorBrush(Color.FromArgb(0x18, 0x1A, 0x90, 0xE8)),
            AccentBorder = new SolidColorBrush(Color.FromArgb(0x80, 0x1A, 0x90, 0xE8)),
            OnAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            Surface = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            Card = new SolidColorBrush(Color.FromArgb(0xFF, 0xEA, 0xEF, 0xF5)),
            Border = new SolidColorBrush(Color.FromArgb(0x1E, 0x00, 0x00, 0x00)),
            InputBg = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            InputHoverBg = new SolidColorBrush(Color.FromArgb(0xFF, 0xFA, 0xFC, 0xFF)),
            InputFocusBg = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            Success = new SolidColorBrush(Color.FromArgb(0xFF, 0x15, 0x80, 0x3D)),
            Warning = new SolidColorBrush(Color.FromArgb(0xFF, 0xD9, 0x77, 0x06)),
            Danger = new SolidColorBrush(Color.FromArgb(0xFF, 0xDC, 0x26, 0x26)),
            Gold = new SolidColorBrush(Color.FromArgb(0xFF, 0xCA, 0x8A, 0x04)),
            WarmAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0xEA, 0x58, 0x0C)),
            LilacAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0x7C, 0x3A, 0xED)),
            FocusColor = accentColor,
            FocusBrush = new SolidColorBrush(accentColor),
            HeadingFont = DefaultHeadingFont,
            BodyFont = DefaultBodyFont
        };
    }

    private static BigScreenDialogPalette CreateSwitchDark()
    {
        var accentColor = Color.FromArgb(0xFF, 0x32, 0xD6, 0xF5);
        return new BigScreenDialogPalette
        {
            Theme = BigScreenTheme.Switch,
            IsLight = false,
            DialogCornerRadius = 18,
            CardCornerRadius = 13,
            ControlCornerRadius = 10,
            PillCornerRadius = 8,
            BadgeCornerRadius = 10,
            DialogBackground = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x26, 0x29, 0x32) },
                    new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x1B, 0x1D, 0x24) }
                }
            },
            DialogBorder = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            SmokeFill = new SolidColorBrush(Color.FromArgb(0xBE, 0x08, 0x0A, 0x10)),
            Ink = new SolidColorBrush(Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFA)),
            MutedInk = new SolidColorBrush(Color.FromArgb(0xFF, 0xA6, 0xB0, 0xC2)),
            Accent = new SolidColorBrush(accentColor),
            AccentTint = new SolidColorBrush(Color.FromArgb(0x24, 0x32, 0xD6, 0xF5)),
            AccentBorder = new SolidColorBrush(Color.FromArgb(0x88, 0x32, 0xD6, 0xF5)),
            OnAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0x12, 0x16, 0x1E)),
            Surface = new SolidColorBrush(Color.FromArgb(0xFF, 0x2C, 0x30, 0x3A)),
            Card = new SolidColorBrush(Color.FromArgb(0xFF, 0x20, 0x23, 0x2B)),
            Border = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            InputBg = new SolidColorBrush(Color.FromArgb(0xFF, 0x21, 0x24, 0x2D)),
            InputHoverBg = new SolidColorBrush(Color.FromArgb(0xFF, 0x2A, 0x2E, 0x39)),
            InputFocusBg = new SolidColorBrush(Color.FromArgb(0xFF, 0x30, 0x35, 0x42)),
            Success = new SolidColorBrush(Color.FromArgb(0xFF, 0x34, 0xE0, 0x7A)),
            Warning = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xC2, 0x52)),
            Danger = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x66, 0x78)),
            Gold = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xD8, 0x73)),
            WarmAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xB8, 0x7A)),
            LilacAccent = new SolidColorBrush(Color.FromArgb(0xFF, 0xC4, 0xA8, 0xFF)),
            FocusColor = accentColor,
            FocusBrush = new SolidColorBrush(accentColor),
            HeadingFont = DefaultHeadingFont,
            BodyFont = DefaultBodyFont
        };
    }
}
