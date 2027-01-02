using GameLocker.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

/// <summary>
/// 三大主机全屏专属软件主题视觉引擎（PlayStation 5 / Xbox Series X|S / Nintendo Switch 2）：
/// 提供各自极具辨识度的主机硬件语言——整窗外框、专属焦点光环、磁贴质感面、卡片角标与顶栏主机徽章。
/// </summary>
internal static class ConsoleThemeVisuals
{
    // ---- PlayStation 5 色板（午夜蓝宝石玻璃 + 冰蓝呼吸光带 + △ ○ × □ 几何符号） ----
    internal static readonly Color PsBlue = Color.FromArgb(0xFF, 0x60, 0xC8, 0xFF);
    internal static readonly Color PsIce = Color.FromArgb(0xFF, 0xE2, 0xF5, 0xFF);
    internal static readonly Color PsSapphireTop = Color.FromArgb(0xFF, 0x16, 0x2A, 0x4E);
    internal static readonly Color PsSapphireBottom = Color.FromArgb(0xFF, 0x09, 0x12, 0x24);

    // ---- Xbox Series X|S 色板（Fluent 哑光炭黑 + Xbox 翡翠绿 Guide 导轨 + 顶部散热圆孔矩阵） ----
    internal static readonly Color XboxGreen = Color.FromArgb(0xFF, 0x2E, 0xD8, 0x52);
    internal static readonly Color XboxMint = Color.FromArgb(0xFF, 0x64, 0xF6, 0x86);
    internal static readonly Color XboxCarbonTop = Color.FromArgb(0xFF, 0x1D, 0x25, 0x2B);
    internal static readonly Color XboxCarbonBottom = Color.FromArgb(0xFF, 0x10, 0x15, 0x19);

    // ---- Nintendo Switch 2 色板（日间纯净白 / 夜间深岩灰 + 双侧 Joy-Con 霓虹青 / 霓虹红导轨） ----
    internal static readonly Color SwitchCyanDay = Color.FromArgb(0xFF, 0x00, 0xA8, 0xE8);
    internal static readonly Color SwitchCyanNight = Color.FromArgb(0xFF, 0x32, 0xD6, 0xF5);
    internal static readonly Color SwitchRedDay = Color.FromArgb(0xFF, 0xFF, 0x3B, 0x4E);
    internal static readonly Color SwitchRedNight = Color.FromArgb(0xFF, 0xFF, 0x52, 0x5E);

    private const string XboxNexusPathData =
        "M369.9 318.2c44.3 54.3 64.7 98.8 54.4 118.7-7.9 15.1-56.7 44.6-92.6 55.9-29.6 9.3-68.4 13.3-100.4 10.2-38.2-3.7-76.9-17.4-110.1-39C93.3 445.8 87 438.3 87 423.4c0-29.9 32.9-82.3 89.2-142.1 32-33.9 76.5-73.7 81.4-72.6 9.4 2.1 84.3 75.1 112.3 109.5z" +
        "M188.6 143.8c-29.7-26.9-58.1-53.9-86.4-63.4-15.2-5.1-16.3-4.8-28.7 8.1-29.2 30.4-53.5 79.7-60.3 122.4-5.4 34.2-6.1 43.8-4.2 60.5 5.6 50.5 17.3 85.4 40.5 120.9 9.5 14.6 12.1 17.3 9.3 9.9-4.2-11-.3-37.5 9.5-64 14.3-39 53.9-112.9 120.3-194.4z" +
        "m311.6 63.5C483.3 127.3 432.7 77 425.6 77c-7.3 0-24.2 6.5-36 13.9-23.3 14.5-41 31.4-64.3 52.8C367.7 197 427.5 283.1 448.2 346c6.8 20.7 9.7 41.1 7.4 52.3-1.7 8.5-1.7 8.5 1.4 4.6 6.1-7.7 19.9-31.3 25.4-43.5 7.4-16.2 15-40.2 18.6-58.7 4.3-22.5 3.9-70.8-.8-93.4z" +
        "M141.3 43C189 40.5 251 77.5 255.6 78.4c.7.1 10.4-4.2 21.6-9.7 63.9-31.1 94-25.8 107.4-25.2-63.9-39.3-152.7-50-233.9-11.7-23.4 11.1-24 11.9-9.4 11.2z";

    // ==================== 1. 整窗 / 弹窗 / 抽屉专属主机外框 ====================

    internal static Grid CreateFrame(TileTheme theme, double radius, bool compact) => theme switch
    {
        TileTheme.BigScreenXbox => CreateXboxFrame(radius, compact),
        TileTheme.BigScreenSwitch => CreateSwitchFrame(radius, compact),
        _ => CreatePlayStationFrame(radius, compact)
    };

    /// <summary>
    /// PlayStation 5 整窗外框：
    /// 蓝宝石通透玻璃描边 + 顶部标志性 DualSense 蓝光呼吸灯带 + 顶部柔和向下蓝光晕染 +
    /// 精致 △ ○ × □ 几何符号微标 + 底部冰蓝玻璃反光沿。
    /// </summary>
    private static Grid CreatePlayStationFrame(double radius, bool compact)
    {
        var chrome = new Grid { IsHitTestVisible = false };

        chrome.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1.1),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x98, 0x9C, 0xDE, 0xFF), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x3A, 0x42, 0x76, 0xB4), Offset = 0.48 },
                    new GradientStop { Color = Color.FromArgb(0x78, 0x60, 0xC8, 0xFF), Offset = 1 }
                }
            }
        });

        // 顶部柔和 DualSense 蓝光向下漫反射氛围
        chrome.Children.Add(new Border
        {
            Height = compact ? 18 : 26,
            Margin = new Thickness(16, 1, 16, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.0),
                GradientOrigin = new Point(0.5, 0.0),
                RadiusX = 0.46,
                RadiusY = 1.0,
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x34, 0x60, 0xC8, 0xFF), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF), Offset = 1 }
                }
            }
        });

        // 顶部中央 PS5 光柱呼吸灯条
        chrome.Children.Add(new Border
        {
            Width = compact ? 156 : 228,
            Height = 2.4,
            Margin = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(1.2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xCC, 0x60, 0xC8, 0xFF), Offset = 0.25 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0xE6, 0xF8, 0xFF), Offset = 0.50 },
                    new GradientStop { Color = Color.FromArgb(0xCC, 0x60, 0xC8, 0xFF), Offset = 0.75 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF), Offset = 1 }
                }
            }
        });

        // 底部柔和冰蓝玻璃地平线反光
        var edgeInset = Math.Max(14, radius + 8);
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(edgeInset, 0, edgeInset, 1),
            Height = 1.2,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x6C, 0x8C, 0xDC, 0xFF), Offset = 0.50 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF), Offset = 1 }
                }
            }
        });

        // 右下角极简 PlayStation △ ○ × □ 几何微标
        var symbols = CreatePsSymbolsStrip(size: compact ? 6.5 : 7.5, spacing: compact ? 5 : 6, opacity: 0.44);
        symbols.HorizontalAlignment = HorizontalAlignment.Right;
        symbols.VerticalAlignment = VerticalAlignment.Bottom;
        symbols.Margin = new Thickness(0, 0, compact ? 10 : 14, compact ? 6 : 8);
        chrome.Children.Add(symbols);

        return chrome;
    }

    /// <summary>
    /// Xbox Series X|S 整窗外框：
    /// Fluent 哑光炭黑外沿 + 顶部居中翡翠绿 Guide 导轨灯条 + 四角微绿精密标线 +
    /// 右下角 Xbox Series X 标志性顶部圆形散热孔阵（4×2 绿芯微孔）。
    /// </summary>
    private static Grid CreateXboxFrame(double radius, bool compact)
    {
        var chrome = new Grid { IsHitTestVisible = false };

        chrome.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x96, 0x2E, 0xD8, 0x52), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x4A, 0x3A, 0x4E, 0x42), Offset = 0.28 },
                    new GradientStop { Color = Color.FromArgb(0x42, 0x26, 0x30, 0x2A), Offset = 1 }
                }
            }
        });

        // 顶部 Xbox Guide 翡翠绿指示灯带
        chrome.Children.Add(new Border
        {
            Width = compact ? 96 : 144,
            Height = 3,
            Margin = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x00, 0x2E, 0xD8, 0x52), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xEC, 0x2E, 0xD8, 0x52), Offset = 0.16 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0x6A, 0xFA, 0x8C), Offset = 0.50 },
                    new GradientStop { Color = Color.FromArgb(0xEC, 0x2E, 0xD8, 0x52), Offset = 0.84 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0x2E, 0xD8, 0x52), Offset = 1 }
                }
            }
        });

        // 四角精控 Fluent 绿色短标角线
        var corners = new Path
        {
            Stroke = new SolidColorBrush(Color.FromArgb(0xB8, 0x2E, 0xD8, 0x52)),
            StrokeThickness = 1.6,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        chrome.Children.Add(corners);
        chrome.SizeChanged += (_, e) =>
        {
            var w = Math.Floor(e.NewSize.Width);
            var h = Math.Floor(e.NewSize.Height);
            if (w < 48 || h < 48) return;
            var inset = radius > 0 ? Math.Max(3.0, radius * 0.42) : 2.0;
            var arm = compact ? 10.0 : 14.0;
            corners.Data = new PathGeometry
            {
                Figures =
                {
                    OpenFigure(new(inset, inset + arm), new(inset, inset), new(inset + arm, inset)),
                    OpenFigure(new(w - inset - arm, inset), new(w - inset, inset), new(w - inset, inset + arm)),
                    OpenFigure(new(w - inset, h - inset - arm), new(w - inset, h - inset), new(w - inset - arm, h - inset)),
                    OpenFigure(new(inset + arm, h - inset), new(inset, h - inset), new(inset, h - inset - arm))
                }
            };
        };

        // 右下角 Xbox Series X 经典散热孔阵（4×2 微型绿芯圆孔）
        var vents = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, compact ? 10 : 14, compact ? 6 : 8),
            ColumnSpacing = 3.5,
            RowSpacing = 3.5,
            Opacity = 0.72
        };
        for (var c = 0; c < 4; c++) vents.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var r = 0; r < 2; r++) vents.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var r = 0; r < 2; r++)
        {
            for (var c = 0; c < 4; c++)
            {
                var dot = new Ellipse
                {
                    Width = 3.4,
                    Height = 3.4,
                    Fill = new SolidColorBrush(Color.FromArgb(0xD8, 0x0B, 0x10, 0x12)),
                    Stroke = new SolidColorBrush((r + c) % 2 == 0
                        ? Color.FromArgb(0xA0, 0x2E, 0xD8, 0x52)
                        : Color.FromArgb(0x52, 0x8A, 0xA8, 0x96)),
                    StrokeThickness = 0.85
                };
                Grid.SetRow(dot, r);
                Grid.SetColumn(dot, c);
                vents.Children.Add(dot);
            }
        }
        chrome.Children.Add(vents);

        return chrome;
    }

    /// <summary>
    /// Nintendo Switch 2 整窗外框（标志性红蓝 Joy-Con 配色，昼夜自适应）：
    /// 整圈左霓虹蓝→右霓虹红渐变边缘线框 + 左右完整 Joy-Con 握柄侧沿与 L/R 肩键圆角包边 +
    /// 柔和左蓝/右红内沿微光 + 顶部/底部双色红蓝对接指示条。
    /// </summary>
    private static Grid CreateSwitchFrame(double radius, bool compact)
    {
        var day = SwitchThemeClock.IsDaytimeNow();
        var blue = day ? SwitchCyanDay : SwitchCyanNight;
        var red = day ? SwitchRedDay : SwitchRedNight;
        var mid = day
            ? Color.FromArgb(0xB0, 0xD8, 0xE6, 0xF5)
            : Color.FromArgb(0x88, 0x8A, 0xA2, 0xC4);
        var chrome = new Grid { IsHitTestVisible = false };

        // 1) 整圈红蓝双色渐变边缘线框（左半边 Switch 蓝 ↔ 右半边 Switch 红）
        chrome.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(compact ? 1.5 : 1.9),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xF0, blue.R, blue.G, blue.B), Offset = 0.00 },
                    new GradientStop { Color = Color.FromArgb(0xC8, blue.R, blue.G, blue.B), Offset = 0.36 },
                    new GradientStop { Color = mid, Offset = 0.50 },
                    new GradientStop { Color = Color.FromArgb(0xC8, red.R, red.G, red.B), Offset = 0.64 },
                    new GradientStop { Color = Color.FromArgb(0xF0, red.R, red.G, red.B), Offset = 1.00 }
                }
            }
        });

        // 2) 左右微弱红蓝内沿氛围光（轻柔贴边，绝不遮挡内容，强化红蓝双 Joy-Con 握持氛围）
        var glowW = compact ? 10.0 : 16.0;
        var glowAlpha = (byte)(day ? 0x16 : 0x22);
        chrome.Children.Add(new Border
        {
            Width = glowW,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(radius, 0, 0, radius),
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(glowAlpha, blue.R, blue.G, blue.B), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x00, blue.R, blue.G, blue.B), Offset = 1 }
                }
            }
        });
        chrome.Children.Add(new Border
        {
            Width = glowW,
            HorizontalAlignment = HorizontalAlignment.Right,
            CornerRadius = new CornerRadius(0, radius, radius, 0),
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(1, 0),
                EndPoint = new Point(0, 0),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(glowAlpha, red.R, red.G, red.B), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x00, red.R, red.G, red.B), Offset = 1 }
                }
            }
        });

        // 3) 左右完整 Joy-Con 握柄侧沿 + 上下 L/R 肩键式转角红蓝包边
        var railThickness = compact ? 2.4 : 3.2;
        var leftJoyConEdge = new Path
        {
            Stroke = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xFF, blue.R, blue.G, blue.B), Offset = 0.0 },
                    new GradientStop { Color = Color.FromArgb(0xE8, 0x38, 0xD8, 0xFF), Offset = 0.5 },
                    new GradientStop { Color = Color.FromArgb(0xFF, blue.R, blue.G, blue.B), Offset = 1.0 }
                }
            },
            StrokeThickness = railThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var rightJoyConEdge = new Path
        {
            Stroke = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xFF, red.R, red.G, red.B), Offset = 0.0 },
                    new GradientStop { Color = Color.FromArgb(0xEE, 0xFF, 0x5E, 0x6C), Offset = 0.5 },
                    new GradientStop { Color = Color.FromArgb(0xFF, red.R, red.G, red.B), Offset = 1.0 }
                }
            },
            StrokeThickness = railThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        chrome.Children.Add(leftJoyConEdge);
        chrome.Children.Add(rightJoyConEdge);

        chrome.SizeChanged += (_, e) =>
        {
            var w = Math.Floor(e.NewSize.Width);
            var h = Math.Floor(e.NewSize.Height);
            if (w < 48 || h < 48) return;
            var inset = railThickness * 0.5;
            var r = Math.Clamp(radius, 0, Math.Min(w, h) * 0.22);
            var shoulder = Math.Clamp(w * 0.14, compact ? 22.0 : 38.0, compact ? 52.0 : 92.0);
            var armX = Math.Max(r + 6, shoulder);

            // 左 Joy-Con 蓝边：上肩键横臂 → 左上圆角 → 整条左侧边 → 左下圆角 → 下肩键横臂
            var leftFig = new PathFigure { StartPoint = new Point(armX, inset), IsClosed = false, IsFilled = false };
            if (r > inset + 1)
            {
                leftFig.Segments.Add(new LineSegment { Point = new Point(r, inset) });
                leftFig.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(inset, inset), Point2 = new Point(inset, r) });
                leftFig.Segments.Add(new LineSegment { Point = new Point(inset, h - r) });
                leftFig.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(inset, h - inset), Point2 = new Point(r, h - inset) });
                leftFig.Segments.Add(new LineSegment { Point = new Point(armX, h - inset) });
            }
            else
            {
                leftFig.Segments.Add(new LineSegment { Point = new Point(inset, inset) });
                leftFig.Segments.Add(new LineSegment { Point = new Point(inset, h - inset) });
                leftFig.Segments.Add(new LineSegment { Point = new Point(armX, h - inset) });
            }
            leftJoyConEdge.Data = new PathGeometry { Figures = { leftFig } };

            // 右 Joy-Con 红边：上肩键横臂 → 右上圆角 → 整条右侧边 → 右下圆角 → 下肩键横臂
            var rightFig = new PathFigure { StartPoint = new Point(w - armX, inset), IsClosed = false, IsFilled = false };
            if (r > inset + 1)
            {
                rightFig.Segments.Add(new LineSegment { Point = new Point(w - r, inset) });
                rightFig.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(w - inset, inset), Point2 = new Point(w - inset, r) });
                rightFig.Segments.Add(new LineSegment { Point = new Point(w - inset, h - r) });
                rightFig.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(w - inset, h - inset), Point2 = new Point(w - r, h - inset) });
                rightFig.Segments.Add(new LineSegment { Point = new Point(w - armX, h - inset) });
            }
            else
            {
                rightFig.Segments.Add(new LineSegment { Point = new Point(w - inset, inset) });
                rightFig.Segments.Add(new LineSegment { Point = new Point(w - inset, h - inset) });
                rightFig.Segments.Add(new LineSegment { Point = new Point(w - armX, h - inset) });
            }
            rightJoyConEdge.Data = new PathGeometry { Figures = { rightFig } };
        };

        // 4) 顶部居中 Switch 红蓝对接指示双条 + 底部微光呼应条
        var topBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Margin = new Thickness(0, 1.5, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top
        };
        var segW = compact ? 30.0 : 48.0;
        topBar.Children.Add(new Border
        {
            Width = segW,
            Height = 2.8,
            CornerRadius = new CornerRadius(1.4),
            Background = new SolidColorBrush(Color.FromArgb(0xF2, blue.R, blue.G, blue.B))
        });
        topBar.Children.Add(new Border
        {
            Width = segW,
            Height = 2.8,
            CornerRadius = new CornerRadius(1.4),
            Background = new SolidColorBrush(Color.FromArgb(0xF2, red.R, red.G, red.B))
        });
        chrome.Children.Add(topBar);

        var bottomBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 0, 0, 1.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Opacity = 0.72
        };
        var botSegW = compact ? 22.0 : 34.0;
        bottomBar.Children.Add(new Border
        {
            Width = botSegW,
            Height = 2.0,
            CornerRadius = new CornerRadius(1.0),
            Background = new SolidColorBrush(Color.FromArgb(0xD8, blue.R, blue.G, blue.B))
        });
        bottomBar.Children.Add(new Border
        {
            Width = botSegW,
            Height = 2.0,
            CornerRadius = new CornerRadius(1.0),
            Background = new SolidColorBrush(Color.FromArgb(0xD8, red.R, red.G, red.B))
        });
        chrome.Children.Add(bottomBar);

        return chrome;
    }

    // ==================== 2. 专属三大主机焦点选框（SelectionGlow & 主页磁贴共用） ====================

    internal static Canvas CreateFocusOverlay(TileTheme theme) => theme switch
    {
        TileTheme.BigScreenXbox => CreateXboxFocusOverlay(),
        TileTheme.BigScreenSwitch => CreateSwitchFocusOverlay(),
        _ => CreatePs5FocusOverlay()
    };

    internal static void PositionFocusOverlay(Canvas host, TileTheme theme, double width, double height, double radius)
    {
        switch (theme)
        {
            case TileTheme.BigScreenXbox:
                PositionXboxFocusOverlay(host, width, height, radius);
                break;
            case TileTheme.BigScreenSwitch:
                PositionSwitchFocusOverlay(host, width, height, radius);
                break;
            default:
                PositionPs5FocusOverlay(host, width, height, radius);
                break;
        }
    }

    /// <summary>PS5 Control Center 焦点环：外层冰蓝柔雾光晕 + 锐利纯白→天蓝渐变内环 + 顶部玻璃高光条。</summary>
    private static Canvas CreatePs5FocusOverlay()
    {
        var host = new Canvas { IsHitTestVisible = false };
        var halo = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x48, 0x60, 0xC8, 0xFF)),
            BorderThickness = new Thickness(4)
        };
        var ring = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0x7A, 0xDA, 0xFF), Offset = 0.50 },
                    new GradientStop { Color = Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF), Offset = 1 }
                }
            },
            BorderThickness = new Thickness(2.1)
        };
        var sheen = new Border
        {
            Height = 2.0,
            CornerRadius = new CornerRadius(1),
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF), Offset = 0.50 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Offset = 1 }
                }
            }
        };
        host.Children.Add(halo);
        host.Children.Add(ring);
        host.Children.Add(sheen);
        return host;
    }

    private static void PositionPs5FocusOverlay(Canvas host, double width, double height, double radius)
    {
        if (host.Children.Count < 3 || width < 8 || height < 8) return;
        var halo = (Border)host.Children[0];
        var ring = (Border)host.Children[1];
        var sheen = (Border)host.Children[2];

        var r = Math.Clamp(radius > 0 ? radius : 12, 4, 22);
        halo.Width = width + 7;
        halo.Height = height + 7;
        halo.CornerRadius = new CornerRadius(r + 3.5);
        Canvas.SetLeft(halo, -3.5);
        Canvas.SetTop(halo, -3.5);

        // 主亮环与顶部玻璃高光条严格贴齐控件自身边界内侧，避免贴近滚动视口边缘时被裁切
        ring.Width = width;
        ring.Height = height;
        ring.CornerRadius = new CornerRadius(r);
        Canvas.SetLeft(ring, 0);
        Canvas.SetTop(ring, 0);

        var sheenW = Math.Clamp(width * 0.42, 24, 96);
        sheen.Width = sheenW;
        Canvas.SetLeft(sheen, (width - sheenW) * 0.5);
        Canvas.SetTop(sheen, 0);
    }

    /// <summary>Xbox Guide 焦点框：外层翡翠微晕 + 2.5px 利落 Xbox 绿硬朗选框 + 左侧标志性竖向翡翠绿指示条。</summary>
    private static Canvas CreateXboxFocusOverlay()
    {
        var host = new Canvas { IsHitTestVisible = false };
        var halo = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x42, 0x2E, 0xD8, 0x52)),
            BorderThickness = new Thickness(3.5)
        };
        var ring = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new SolidColorBrush(XboxGreen),
            BorderThickness = new Thickness(2.5)
        };
        var guidePill = new Border
        {
            Width = 3.5,
            CornerRadius = new CornerRadius(1.75),
            Background = new SolidColorBrush(XboxMint)
        };
        host.Children.Add(halo);
        host.Children.Add(ring);
        host.Children.Add(guidePill);
        return host;
    }

    private static void PositionXboxFocusOverlay(Canvas host, double width, double height, double radius)
    {
        if (host.Children.Count < 3 || width < 8 || height < 8) return;
        var halo = (Border)host.Children[0];
        var ring = (Border)host.Children[1];
        var guidePill = (Border)host.Children[2];

        var r = Math.Clamp(radius > 0 ? Math.Min(radius, 8) : 6, 3, 10);
        halo.Width = width + 7;
        halo.Height = height + 7;
        halo.CornerRadius = new CornerRadius(r + 3.5);
        Canvas.SetLeft(halo, -3.5);
        Canvas.SetTop(halo, -3.5);

        ring.Width = width;
        ring.Height = height;
        ring.CornerRadius = new CornerRadius(r);
        Canvas.SetLeft(ring, 0);
        Canvas.SetTop(ring, 0);

        // 仅在较高卡片/按钮上展示左侧 Xbox Guide 绿条，避免小图标按钮显得拥挤
        if (height >= 36 && width >= 64)
        {
            var pillH = Math.Clamp(height * 0.44, 14, 34);
            guidePill.Height = pillH;
            guidePill.Visibility = Visibility.Visible;
            Canvas.SetLeft(guidePill, 3.5);
            Canvas.SetTop(guidePill, (height - pillH) * 0.5);
        }
        else
        {
            guidePill.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Nintendo Switch 2 焦点环：外层天青柔晕 + 标志性 3.2px 天青→水青渐变圆角框 + 内侧纯白/暗炭分离细线。</summary>
    private static Canvas CreateSwitchFocusOverlay()
    {
        var day = SwitchThemeClock.IsDaytimeNow();
        var host = new Canvas { IsHitTestVisible = false };
        var halo = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x42, 0x1C, 0xBA, 0xF0)),
            BorderThickness = new Thickness(4)
        };
        var ring = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xFF, 0x1C, 0x82, 0xE6), Offset = 0.0 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0x1C, 0xBA, 0xF0), Offset = 0.55 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0x26, 0xDC, 0xEE), Offset = 1.0 }
                }
            },
            BorderThickness = new Thickness(3.2)
        };
        var keyline = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new SolidColorBrush(day
                ? Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0xD8, 0x1B, 0x1E, 0x26)),
            BorderThickness = new Thickness(1.2)
        };
        host.Children.Add(halo);
        host.Children.Add(ring);
        host.Children.Add(keyline);
        return host;
    }

    private static void PositionSwitchFocusOverlay(Canvas host, double width, double height, double radius)
    {
        if (host.Children.Count < 3 || width < 8 || height < 8) return;
        var halo = (Border)host.Children[0];
        var ring = (Border)host.Children[1];
        var keyline = (Border)host.Children[2];

        var r = Math.Clamp(radius > 0 ? radius : 12, 4, 24);
        halo.Width = width + 7;
        halo.Height = height + 7;
        halo.CornerRadius = new CornerRadius(r + 3.5);
        Canvas.SetLeft(halo, -3.5);
        Canvas.SetTop(halo, -3.5);

        // 标志性 Switch 2 天青粗框贴齐控件自身边界内侧，内侧细线收进主框内沿，贴着视口边缘也绝不被平切
        ring.Width = width;
        ring.Height = height;
        ring.CornerRadius = new CornerRadius(r);
        Canvas.SetLeft(ring, 0);
        Canvas.SetTop(ring, 0);

        const double inset = 3.0;
        keyline.Width = Math.Max(0, width - inset * 2);
        keyline.Height = Math.Max(0, height - inset * 2);
        keyline.CornerRadius = new CornerRadius(Math.Max(0, r - inset));
        Canvas.SetLeft(keyline, inset);
        Canvas.SetTop(keyline, inset);
    }

    // ==================== 3. 主页磁贴专属主机硬件质感封装 ====================

    internal static void MountTile(Border tile, TileTheme theme)
    {
        if (tile is not { Background: { } faceBrush, Child: { } content }) return;
        var padding = tile.Padding;
        var radius = TileStyle.IsSquareRadius
            ? 0.0
            : theme switch
            {
                TileTheme.BigScreenXbox => 6.0,
                TileTheme.BigScreenSwitch => 14.0,
                _ => 15.0
            };
        tile.Child = null;
        tile.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        tile.BorderThickness = new Thickness(0);
        tile.Padding = new Thickness(0);
        tile.CornerRadius = new CornerRadius(radius);
        tile.Child = new ConsoleTileFace(theme, faceBrush, content, padding, radius);
    }

    internal static bool HasFace(Border tile) => tile.Child is ConsoleTileFace;

    private sealed class ConsoleTileFace : Grid
    {
        internal ConsoleTileFace(TileTheme theme, Brush faceBrush, UIElement content, Thickness padding, double radius)
        {
            var isSwitch = theme == TileTheme.BigScreenSwitch;
            var isXbox = theme == TileTheme.BigScreenXbox;
            var switchDay = isSwitch && SwitchThemeClock.IsDaytimeNow();

            // Switch 2 标志性底部柔雾悬空投影
            if (isSwitch)
            {
                Children.Add(new Border
                {
                    Margin = new Thickness(2, 4, 2, -2),
                    CornerRadius = new CornerRadius(radius + 1),
                    Background = new SolidColorBrush(switchDay
                        ? Color.FromArgb(0x1C, 0x00, 0x00, 0x00)
                        : Color.FromArgb(0x4E, 0x00, 0x00, 0x00)),
                    IsHitTestVisible = false
                });
            }

            var surface = new Grid { CornerRadius = new CornerRadius(radius) };
            surface.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(radius),
                Background = faceBrush
            });

            if (theme == TileTheme.BigScreenPlayStation)
            {
                // PS5 蓝宝石微光漫反射 + 顶部柔和玻璃反光沿
                surface.Children.Add(new Border
                {
                    IsHitTestVisible = false,
                    Background = new RadialGradientBrush
                    {
                        Center = new Point(0.18, 0.14),
                        GradientOrigin = new Point(0.18, 0.14),
                        RadiusX = 0.78,
                        RadiusY = 0.78,
                        GradientStops =
                        {
                            new GradientStop { Color = Color.FromArgb(0x28, 0x60, 0xC8, 0xFF), Offset = 0 },
                            new GradientStop { Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF), Offset = 1 }
                        }
                    }
                });
                surface.Children.Add(new Border
                {
                    Height = 1.2,
                    Margin = new Thickness(Math.Max(8, radius), 0.5, Math.Max(8, radius), 0),
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 0),
                        GradientStops =
                        {
                            new GradientStop { Color = Color.FromArgb(0x00, 0xE2, 0xF5, 0xFF), Offset = 0 },
                            new GradientStop { Color = Color.FromArgb(0x9A, 0xE2, 0xF5, 0xFF), Offset = 0.50 },
                            new GradientStop { Color = Color.FromArgb(0x00, 0xE2, 0xF5, 0xFF), Offset = 1 }
                        }
                    }
                });
            }
            else if (isXbox)
            {
                // Xbox Fluent 顶部斜角柔光 + 底沿利落翡翠微线
                surface.Children.Add(new Border
                {
                    IsHitTestVisible = false,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 1),
                        GradientStops =
                        {
                            new GradientStop { Color = Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF), Offset = 0 },
                            new GradientStop { Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Offset = 0.45 }
                        }
                    }
                });
                surface.Children.Add(new Border
                {
                    Height = 2.2,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 0),
                        GradientStops =
                        {
                            new GradientStop { Color = Color.FromArgb(0x00, 0x2E, 0xD8, 0x52), Offset = 0 },
                            new GradientStop { Color = Color.FromArgb(0xB8, 0x2E, 0xD8, 0x52), Offset = 0.28 },
                            new GradientStop { Color = Color.FromArgb(0xB8, 0x2E, 0xD8, 0x52), Offset = 0.72 },
                            new GradientStop { Color = Color.FromArgb(0x00, 0x2E, 0xD8, 0x52), Offset = 1 }
                        }
                    }
                });
            }

            surface.Children.Add(new Border { Padding = padding, Child = content });

            surface.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(radius),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                BorderBrush = new SolidColorBrush(theme switch
                {
                    TileTheme.BigScreenXbox => Color.FromArgb(0x40, 0x62, 0x9C, 0x74),
                    TileTheme.BigScreenSwitch => switchDay
                        ? Color.FromArgb(0x20, 0x1E, 0x26, 0x36)
                        : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF),
                    _ => Color.FromArgb(0x52, 0x98, 0xDC, 0xFF)
                })
            });

            Children.Add(surface);
        }
    }

    // ==================== 4. 设置页 / 子页卡片专属角标与顶栏主机徽章 ====================

    internal static FrameworkElement? CreateCardMarker(TileTheme theme) => theme switch
    {
        TileTheme.BigScreenPlayStation => CreatePs5CardMarker(),
        TileTheme.BigScreenXbox => CreateXboxCardMarker(),
        TileTheme.BigScreenSwitch => CreateSwitchCardMarker(),
        _ => null
    };

    private static FrameworkElement CreatePs5CardMarker()
    {
        var strip = CreatePsSymbolsStrip(size: 5.5, spacing: 4, opacity: 0.50);
        strip.Name = "ConsoleCardMarker";
        strip.HorizontalAlignment = HorizontalAlignment.Right;
        strip.VerticalAlignment = VerticalAlignment.Top;
        strip.Margin = new Thickness(0, -4, 2, 0);
        strip.IsHitTestVisible = false;
        return strip;
    }

    private static FrameworkElement CreateXboxCardMarker()
    {
        // Xbox Guide 风格右上角 3 枚微型绿芯散热圆点 + 翡翠小导轨
        var row = new StackPanel
        {
            Name = "ConsoleCardMarker",
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -5, 2, 0),
            IsHitTestVisible = false
        };
        row.Children.Add(new Border
        {
            Width = 14,
            Height = 2.6,
            CornerRadius = new CornerRadius(1.3),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x2E, 0xD8, 0x52))
        });
        for (var i = 0; i < 3; i++)
        {
            row.Children.Add(new Ellipse
            {
                Width = 3,
                Height = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(Color.FromArgb((byte)(0xC0 - i * 0x24), 0x2E, 0xD8, 0x52))
            });
        }
        return row;
    }

    private static FrameworkElement CreateSwitchCardMarker()
    {
        var day = SwitchThemeClock.IsDaytimeNow();
        var cyan = day ? SwitchCyanDay : SwitchCyanNight;
        var red = day ? SwitchRedDay : SwitchRedNight;
        var row = new StackPanel
        {
            Name = "ConsoleCardMarker",
            Orientation = Orientation.Horizontal,
            Spacing = 2.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -5, 2, 0),
            IsHitTestVisible = false
        };
        row.Children.Add(new Border
        {
            Width = 10,
            Height = 3.2,
            CornerRadius = new CornerRadius(1.6),
            Background = new SolidColorBrush(Color.FromArgb(0xD8, cyan.R, cyan.G, cyan.B))
        });
        row.Children.Add(new Border
        {
            Width = 10,
            Height = 3.2,
            CornerRadius = new CornerRadius(1.6),
            Background = new SolidColorBrush(Color.FromArgb(0xD8, red.R, red.G, red.B))
        });
        return row;
    }

    /// <summary>生成三大主机顶栏标志徽章（设置主页与设置子页标题旁展示，一眼辨认当前主机模式）。</summary>
    internal static FrameworkElement? CreateHeaderEmblem(TileTheme theme)
    {
        switch (theme)
        {
            case TileTheme.BigScreenPlayStation:
            {
                var box = new Border
                {
                    Height = 24,
                    Padding = new Thickness(8, 0, 8, 0),
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(0x30, 0x60, 0xC8, 0xFF)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x6C, 0x80, 0xD4, 0xFF)),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = CreatePsSymbolsStrip(size: 7.5, spacing: 5, opacity: 0.96)
                };
                return box;
            }

            case TileTheme.BigScreenXbox:
            {
                var circle = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(13),
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x12, 0x20, 0x17)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xD8, 0x2E, 0xD8, 0x52)),
                    BorderThickness = new Thickness(1.4),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new Viewbox
                    {
                        Width = 14.5,
                        Height = 14.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new Path
                        {
                            Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0x3C, 0xF0, 0x6A)),
                            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), XboxNexusPathData)
                        }
                    }
                };
                return circle;
            }

            case TileTheme.BigScreenSwitch:
            {
                var day = SwitchThemeClock.IsDaytimeNow();
                var cyan = day ? SwitchCyanDay : SwitchCyanNight;
                var red = day ? SwitchRedDay : SwitchRedNight;
                var badge = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(13),
                    Background = new SolidColorBrush(day
                        ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)
                        : Color.FromArgb(0xFF, 0x2D, 0x31, 0x3D)),
                    BorderBrush = new SolidColorBrush(day
                        ? Color.FromArgb(0x22, 0x00, 0x00, 0x00)
                        : Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1.1),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var pair = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 2,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                pair.Children.Add(new Border
                {
                    Width = 5.2,
                    Height = 14,
                    CornerRadius = new CornerRadius(2.8, 1, 1, 2.8),
                    Background = new SolidColorBrush(cyan),
                    Child = new Ellipse
                    {
                        Width = 2.2, Height = 2.2,
                        Fill = new SolidColorBrush(Microsoft.UI.Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 2.5, 0, 0)
                    }
                });
                pair.Children.Add(new Border
                {
                    Width = 5.2,
                    Height = 14,
                    CornerRadius = new CornerRadius(1, 2.8, 2.8, 1),
                    Background = new SolidColorBrush(red),
                    Child = new Ellipse
                    {
                        Width = 2.2, Height = 2.2,
                        Fill = new SolidColorBrush(Microsoft.UI.Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, 0, 2.5)
                    }
                });
                badge.Child = pair;
                return badge;
            }

            default:
                return null;
        }
    }

    // ---- PlayStation △ ○ × □ 矢量徽标绘制 ----

    internal static StackPanel CreatePsSymbolsStrip(double size = 7.0, double spacing = 5.0, double opacity = 0.85)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = spacing,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = opacity,
            IsHitTestVisible = false
        };
        var stroke = Math.Max(1.0, size * 0.17);
        var triColor = new SolidColorBrush(Color.FromArgb(0xFF, 0x62, 0xE6, 0xB8));
        var cirColor = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x7A, 0x86));
        var crsColor = new SolidColorBrush(Color.FromArgb(0xFF, 0x7A, 0xCE, 0xFF));
        var sqColor = new SolidColorBrush(Color.FromArgb(0xFF, 0xE2, 0x8C, 0xFF));

        // △
        row.Children.Add(new Path
        {
            Width = size,
            Height = size,
            Stroke = triColor,
            StrokeThickness = stroke,
            StrokeLineJoin = PenLineJoin.Round,
            Data = ClosedFigure(new(size * 0.5, 0.7), new(size - 0.7, size - 0.7), new(0.7, size - 0.7))
        });
        // ○
        row.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = cirColor,
            StrokeThickness = stroke
        });
        // ×
        row.Children.Add(new Path
        {
            Width = size,
            Height = size,
            Stroke = crsColor,
            StrokeThickness = stroke,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = new PathGeometry
            {
                Figures =
                {
                    OpenFigure(new Point(1.0, 1.0), new Point(size - 1.0, size - 1.0)),
                    OpenFigure(new Point(size - 1.0, 1.0), new Point(1.0, size - 1.0))
                }
            }
        });
        // □
        row.Children.Add(new Rectangle
        {
            Width = size - 0.6,
            Height = size - 0.6,
            RadiusX = 1.0,
            RadiusY = 1.0,
            Stroke = sqColor,
            StrokeThickness = stroke
        });
        return row;
    }

    private static PathFigure OpenFigure(Point first, params Point[] points)
    {
        var fig = new PathFigure { StartPoint = first, IsClosed = false, IsFilled = false };
        foreach (var p in points) fig.Segments.Add(new LineSegment { Point = p });
        return fig;
    }

    private static PathGeometry ClosedFigure(Point first, params Point[] points)
    {
        var fig = new PathFigure { StartPoint = first, IsClosed = true, IsFilled = false };
        foreach (var p in points) fig.Segments.Add(new LineSegment { Point = p });
        return new PathGeometry { Figures = { fig } };
    }
}
