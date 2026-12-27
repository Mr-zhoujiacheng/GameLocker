using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

/// <summary>
/// 绯红暗刃（Obsidian Katana）专属视觉引擎：
/// 曜石黑金属渐变磁贴 + 顶部居中灼亮绯红刃光 + 柔光反射与玻璃内倒角 +
/// 双翼隐匿机箱外框 + 四角亮绯精控选框。
/// </summary>
internal static class CrimsonBladeVisuals
{
    internal static readonly Color CarbonDark = Color.FromArgb(255, 11, 11, 16);
    internal static readonly Color CarbonTop = Color.FromArgb(255, 29, 24, 35);
    internal static readonly Color CarbonBottom = Color.FromArgb(255, 13, 12, 19);
    internal static readonly Color CarbonHousing = Color.FromArgb(244, 18, 16, 24);
    internal static readonly Color BladeRed = Color.FromArgb(255, 255, 59, 92);
    internal static readonly Color BladeHot = Color.FromArgb(255, 255, 152, 172);
    internal static readonly Color EmberOrange = Color.FromArgb(255, 255, 138, 91);
    internal static readonly Color SteelEdge = Color.FromArgb(255, 168, 59, 78);
    internal static readonly Color SeamRed = Color.FromArgb(148, 255, 59, 92);

    private static readonly SolidColorBrush HousingBrush = new(CarbonHousing);
    private static readonly SolidColorBrush BladeBrush = new(BladeRed);
    private static readonly SolidColorBrush HotBrush = new(BladeHot);
    private static readonly SolidColorBrush EmberBrush = new(EmberOrange);
    private static readonly SolidColorBrush SteelEdgeBrush = new(SteelEdge);

    /// <summary>将标准磁贴改造为曜黑暗刃磁贴：深邃曜石黑金属质感 + 顶部发光绯红刃光 + 柔光反射。</summary>
    internal static void MountTile(Border tile)
    {
        if (tile is not { Background: { } faceBrush, Child: { } content }) return;
        var padding = tile.Padding;
        var radius = TileStyle.IsSquareRadius ? 0.0 : (tile.CornerRadius.TopLeft > 0 ? tile.CornerRadius.TopLeft : 6.0);
        tile.Child = null;
        tile.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        tile.BorderThickness = new Thickness(0);
        tile.Padding = new Thickness(0);
        tile.Child = new BladeTileFace(faceBrush, content, padding, radius);
    }

    internal static bool HasFace(Border tile) => tile.Child is BladeTileFace;

    internal static void SetTileOutline(Border tile, Color color, double thickness)
    {
        if (tile.Child is BladeTileFace face)
            face.SetOutline(color, thickness);
    }

    internal static LinearGradientBrush CreateObsidianEdgeBrush(bool focused)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1)
        };
        if (focused)
        {
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 255, 122, 146), Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 255, 59, 92), Offset = 0.45 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xD8, 168, 38, 66), Offset = 1 });
        }
        else
        {
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xC8, 255, 59, 92), Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x7C, 124, 46, 66), Offset = 0.42 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x64, 54, 34, 46), Offset = 1 });
        }
        return brush;
    }

    /// <summary>
    /// 整窗 / 弹窗 / 抽屉暗刃外框：零留白贴齐四边，
    /// 右上与左下内置隐匿碳黑进气护翼 + 顶部居中双刃对称徽章（◄ ◆ ►）+
    /// 右下四道斜切散热红缝 + 左右中轴隐匿三角定位刺。
    /// </summary>
    internal static Grid CreateFrame(Thickness margin, bool compact = false)
    {
        var root = new Grid { IsHitTestVisible = false, Margin = margin };

        var wings = new Path { Fill = HousingBrush, Stroke = SteelEdgeBrush, StrokeThickness = 1 };
        var outerWire = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x90, 168, 59, 78), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xD8, 255, 59, 92), Offset = 0.5 },
                    new GradientStop { Color = Color.FromArgb(0x96, 168, 59, 78), Offset = 1 }
                }
            }
        };
        var bladeEdges = new Path { Stroke = BladeBrush, StrokeThickness = 1.8 };
        var centerCrest = new Path { Fill = BladeBrush };
        var crestCore = new Path { Fill = HotBrush };
        var louvers = new Path { Fill = BladeBrush };
        var sidePips = new Path { Fill = EmberBrush };

        root.Children.Add(wings);
        root.Children.Add(outerWire);
        root.Children.Add(bladeEdges);
        root.Children.Add(centerCrest);
        root.Children.Add(crestCore);
        root.Children.Add(louvers);
        root.Children.Add(sidePips);

        root.SizeChanged += (_, e) =>
        {
            var w = Math.Floor(e.NewSize.Width);
            var h = Math.Floor(e.NewSize.Height);
            if (w < 48 || h < 36) return;

            var wingW = Math.Min(w * 0.24, compact ? 76.0 : 112.0);
            var wingH = compact ? 18.0 : 24.0;
            var drop = compact ? 5.0 : 6.0;

            // 右上 + 左下不对称隐匿碳纤维护翼（与机甲的左上/右下正交区分）
            wings.Data = new PathGeometry
            {
                Figures =
                {
                    Closed(new(w, 0), new(w - wingW, 0), new(w - wingW + 10, drop),
                        new(w - drop - 4, drop), new(w - drop, drop + 4), new(w - drop, wingH),
                        new(w, wingH + 8)),
                    Closed(new(0, h), new(wingW, h), new(wingW - 10, h - drop),
                        new(drop + 4, h - drop), new(drop, h - drop - 4), new(drop, h - wingH),
                        new(0, h - wingH - 8))
                }
            };

            // 右上 + 左下发光刀锋折线
            bladeEdges.Data = new PathGeometry
            {
                Figures =
                {
                    Trace(new(w - wingW + 6, 1.5), new(w - 1.5, 1.5), new(w - 1.5, wingH + 2)),
                    Trace(new(wingW - 6, h - 1.5), new(1.5, h - 1.5), new(1.5, h - wingH - 2))
                }
            };

            // 顶部居中双刃对称徽章（左斜刃 + 中央菱核 + 右斜刃）
            var cx = Math.Floor(w * 0.5);
            var span = compact ? 30.0 : 42.0;
            centerCrest.Data = new PathGeometry
            {
                Figures =
                {
                    Closed(new(cx - span, 1), new(cx - 8, 1), new(cx - 12, 4.5), new(cx - span + 5, 4.5)),
                    Closed(new(cx + 8, 1), new(cx + span, 1), new(cx + span - 5, 4.5), new(cx + 12, 4.5))
                }
            };
            crestCore.Data = new PathGeometry
            {
                Figures =
                {
                    Closed(new(cx, 0.5), new(cx + 4.5, 3.0), new(cx, 5.5), new(cx - 4.5, 3.0))
                }
            };

            // 右下四道斜切散热红缝
            var louverGeo = new PathGeometry();
            var count = compact ? 3 : 4;
            var startX = w - 12 - count * 7.5;
            var baseY = h - 6.0;
            for (var i = 0; i < count; i++)
            {
                var sx = startX + i * 7.5;
                louverGeo.Figures.Add(Closed(
                    new(sx + 2.6, baseY), new(sx + 5.6, baseY),
                    new(sx + 3.0, baseY + 4.2), new(sx, baseY + 4.2)));
            }
            louvers.Data = louverGeo;

            // 左右边缘垂直中轴微细定位刺（仅在较高窗口显示）
            var midY = Math.Floor(h * 0.5);
            sidePips.Data = h >= 140
                ? new PathGeometry
                {
                    Figures =
                    {
                        Closed(new(1, midY - 5), new(4.5, midY), new(1, midY + 5)),
                        Closed(new(w - 1, midY - 5), new(w - 4.5, midY), new(w - 1, midY + 5))
                    }
                }
                : null;
        };

        return root;
    }

    /// <summary>设置卡片右上角双斜切暗刃金属角标。</summary>
    internal static Canvas CreateCardTag()
    {
        var canvas = new Canvas
        {
            Name = "CrimsonCardSlash",
            Width = 28,
            Height = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -6, 3, 0),
            IsHitTestVisible = false
        };
        canvas.Children.Add(new Path
        {
            Fill = BladeBrush,
            Data = new PathGeometry
            {
                Figures =
                {
                    Closed(new(4, 0), new(18, 0), new(14, 5), new(0, 5)),
                    Closed(new(20, 0), new(27, 0), new(24, 5), new(17, 5))
                }
            }
        });
        return canvas;
    }

    /// <summary>专属暗刃选框：外圈绯红柔光晕 + 利落绯红锋刃框 + 四角亮绯精控角标。</summary>
    internal static Canvas CreateFocusOverlay()
    {
        var host = new Canvas { IsHitTestVisible = false };
        var outerGlow = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 59, 92)),
            BorderThickness = new Thickness(4)
        };
        var rimBorder = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = CreateObsidianEdgeBrush(focused: true),
            BorderThickness = new Thickness(2)
        };
        var cornerBlades = new Path
        {
            Stroke = HotBrush,
            StrokeThickness = 2.0,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        host.Children.Add(outerGlow);
        host.Children.Add(rimBorder);
        host.Children.Add(cornerBlades);
        return host;
    }

    internal static void PositionFocusOverlay(Canvas host, double width, double height)
    {
        if (host.Children.Count < 3 || width < 8 || height < 8) return;
        var outerGlow = (Border)host.Children[0];
        var rimBorder = (Border)host.Children[1];
        var cornerBlades = (Path)host.Children[2];

        var r = TileStyle.IsSquareRadius ? 0.0 : 6.0;
        outerGlow.Width = width + 8;
        outerGlow.Height = height + 8;
        outerGlow.CornerRadius = new CornerRadius(r > 0 ? r + 3 : 0);
        Canvas.SetLeft(outerGlow, -4);
        Canvas.SetTop(outerGlow, -4);

        rimBorder.Width = width + 2;
        rimBorder.Height = height + 2;
        rimBorder.CornerRadius = new CornerRadius(r > 0 ? r + 1 : 0);
        Canvas.SetLeft(rimBorder, -1);
        Canvas.SetTop(rimBorder, -1);

        var w = width + 4;
        var h = height + 4;
        var arm = Math.Clamp(Math.Min(w, h) * 0.16, 7, 15);
        var inset = r > 0 ? 2.5 : 1.0;
        cornerBlades.Data = new PathGeometry
        {
            Figures =
            {
                Trace(new(inset, inset + arm), new(inset, inset), new(inset + arm, inset)),
                Trace(new(w - inset - arm, inset), new(w - inset, inset), new(w - inset, inset + arm)),
                Trace(new(w - inset, h - inset - arm), new(w - inset, h - inset), new(w - inset - arm, h - inset)),
                Trace(new(inset + arm, h - inset), new(inset, h - inset), new(inset, h - inset - arm))
            }
        };
        Canvas.SetLeft(cornerBlades, -2);
        Canvas.SetTop(cornerBlades, -2);
    }

    private sealed class BladeTileFace : Grid
    {
        private readonly Border _outer;
        private readonly Border _crimsonMist;
        private readonly Border _topBlade;
        private readonly Border _bottomAccent;
        private readonly bool _isCover;

        internal BladeTileFace(Brush background, UIElement content, Thickness padding, double radius)
        {
            _isCover = background is ImageBrush;

            // 顶部极柔和绯红 OLED 反光雾（封面磁贴克制降透明，不抢画面）
            _crimsonMist = new Border
            {
                CornerRadius = new CornerRadius(Math.Max(0, radius - 1)),
                Opacity = _isCover ? 0.30 : 0.78,
                IsHitTestVisible = false,
                Background = new RadialGradientBrush
                {
                    Center = new Point(0.5, 0.0),
                    GradientOrigin = new Point(0.5, 0.0),
                    RadiusX = 0.82,
                    RadiusY = 0.56,
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0x2E, 255, 59, 92), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(0x0E, 255, 59, 92), Offset = 0.52 },
                        new GradientStop { Color = Color.FromArgb(0x00, 255, 59, 92), Offset = 1 }
                    }
                }
            };

            // 精致内倒角玻璃微光（1px 上亮下暗，增强曜黑金属立体质感）
            var innerBevel = new Border
            {
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(Math.Max(0, radius - 1)),
                BorderThickness = new Thickness(0.8),
                IsHitTestVisible = false,
                BorderBrush = new LinearGradientBrush
                {
                    StartPoint = new Point(0.5, 0),
                    EndPoint = new Point(0.5, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0x24, 255, 224, 232), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(0x06, 255, 255, 255), Offset = 0.45 },
                        new GradientStop { Color = Color.FromArgb(0x00, 255, 255, 255), Offset = 1 }
                    }
                }
            };

            // 顶部居中绯红刃光条（核心视觉标志：两头渐隐、中央灼亮）
            _topBlade = new Border
            {
                Height = 2.0,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(1),
                Opacity = 0.90,
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0x00, 255, 59, 92), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(0xE0, 255, 59, 92), Offset = 0.22 },
                        new GradientStop { Color = Color.FromArgb(0xFF, 255, 174, 190), Offset = 0.50 },
                        new GradientStop { Color = Color.FromArgb(0xE0, 255, 59, 92), Offset = 0.78 },
                        new GradientStop { Color = Color.FromArgb(0x00, 255, 59, 92), Offset = 1 }
                    }
                }
            };

            // 右下角极克制暗刃微细指示条（封面磁贴隐藏，保证纯图干净）
            _bottomAccent = new Border
            {
                Width = 14,
                Height = 2.0,
                CornerRadius = new CornerRadius(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 8, 5),
                Opacity = _isCover ? 0.0 : 0.72,
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0xCC, 255, 59, 92), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(0xE0, 255, 148, 87), Offset = 1 }
                    }
                }
            };

            var faceGrid = new Grid();
            faceGrid.Children.Add(_crimsonMist);
            faceGrid.Children.Add(innerBevel);
            faceGrid.Children.Add(new Border { Padding = padding, Child = content });
            faceGrid.Children.Add(_topBlade);
            faceGrid.Children.Add(_bottomAccent);

            _outer = new Border
            {
                Background = background,
                CornerRadius = new CornerRadius(radius),
                BorderThickness = new Thickness(1.2),
                BorderBrush = CreateObsidianEdgeBrush(focused: false),
                Child = faceGrid
            };

            Children.Add(_outer);

            SizeChanged += (_, e) =>
            {
                var w = Math.Floor(e.NewSize.Width);
                if (w < 18) return;
                var inset = w < 100 ? 6.0 : 12.0;
                _topBlade.Margin = new Thickness(inset, 0, inset, 0);
                _bottomAccent.Visibility = !_isCover && w >= 64 ? Visibility.Visible : Visibility.Collapsed;
            };
        }

        internal void SetOutline(Color color, double thickness)
        {
            var focused = thickness > 1.4;
            _outer.BorderBrush = CreateObsidianEdgeBrush(focused);
            _outer.BorderThickness = new Thickness(focused ? 2.0 : 1.2);
            _topBlade.Opacity = focused ? 1.0 : 0.90;
            _crimsonMist.Opacity = _isCover
                ? (focused ? 0.45 : 0.30)
                : (focused ? 1.0 : 0.78);
            if (!_isCover)
                _bottomAccent.Opacity = focused ? 1.0 : 0.72;
        }
    }

    private static PathFigure Closed(Point first, params Point[] rest)
    {
        var f = new PathFigure { StartPoint = first, IsClosed = true, IsFilled = true };
        foreach (var p in rest) f.Segments.Add(new LineSegment { Point = p });
        return f;
    }

    private static PathFigure Trace(Point first, params Point[] rest)
    {
        var f = new PathFigure { StartPoint = first, IsClosed = false, IsFilled = false };
        foreach (var p in rest) f.Segments.Add(new LineSegment { Point = p });
        return f;
    }
}
