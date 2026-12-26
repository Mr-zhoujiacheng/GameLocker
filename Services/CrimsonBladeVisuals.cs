using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

/// <summary>
/// 绯红暗刃（Stealth Carbon &amp; Katana Blade）专属视觉引擎：
/// 不对称 45° 双斜切多边形磁贴（右上+左下锋刃切角）+ 微细碳纤维斜纹 +
/// 右上发光绯红刀锋倒角 + 双翼隐匿机箱外框 + 不对称双刃战术选框。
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
    private static readonly SolidColorBrush WeaveBrush = new(Color.FromArgb(0x16, 255, 255, 255));
    private static readonly SolidColorBrush SubtleRailBrush = new(Color.FromArgb(0x3A, 255, 59, 92));

    /// <summary>将标准磁贴改造为不对称双斜切（右上/左下 45° 刀锋切角）碳纤维战术磁贴。</summary>
    internal static void MountTile(Border tile)
    {
        if (tile is not { Background: { } faceBrush, Child: { } content }) return;
        var padding = tile.Padding;
        tile.Child = null;
        tile.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        tile.BorderThickness = new Thickness(0);
        tile.Padding = new Thickness(0);
        tile.CornerRadius = new CornerRadius(0);
        tile.Child = new BladeTileFace(faceBrush, content, padding);
    }

    internal static bool HasFace(Border tile) => tile.Child is BladeTileFace;

    internal static void SetTileOutline(Border tile, Color color, double thickness)
    {
        if (tile.Child is BladeTileFace face)
            face.SetOutline(color, thickness);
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

    /// <summary>专属暗刃选框：不对称斜切双刃角标（右上/左下粗红刀锋 + 左上/右下细精控线）+ 左侧灼红光轨。</summary>
    internal static Canvas CreateFocusOverlay()
    {
        var host = new Canvas { IsHitTestVisible = false };
        var subtleOutline = new Path
        {
            Stroke = SubtleRailBrush,
            StrokeThickness = 1.2,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var blades = new Path
        {
            Stroke = BladeBrush,
            StrokeThickness = 2.4,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var hotSlash = new Path
        {
            Fill = HotBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        host.Children.Add(subtleOutline);
        host.Children.Add(blades);
        host.Children.Add(hotSlash);
        return host;
    }

    internal static void PositionFocusOverlay(Canvas host, double width, double height)
    {
        if (host.Children.Count < 3 || width < 8 || height < 8) return;
        var subtleOutline = (Path)host.Children[0];
        var blades = (Path)host.Children[1];
        var hotSlash = (Path)host.Children[2];

        var w = width + 4;
        var h = height + 4;
        var cut = Math.Clamp(Math.Min(w, h) * 0.16, 5, 11);
        var arm = Math.Clamp(Math.Min(w, h) * 0.28, 10, 24);

        subtleOutline.Data = BuildBladePolygon(w, h, 0.8, cut);
        Canvas.SetLeft(subtleOutline, -2);
        Canvas.SetTop(subtleOutline, -2);

        // 右上斜切刀锋 + 左下斜切刀锋 + 其余两角短准星
        blades.Data = new PathGeometry
        {
            Figures =
            {
                Trace(new(w - cut - arm, 1), new(w - cut, 1), new(w - 1, cut), new(w - 1, cut + arm)),
                Trace(new(cut + arm, h - 1), new(cut, h - 1), new(1, h - cut), new(1, h - cut - arm)),
                Trace(new(1, Math.Min(10, arm * 0.6)), new(1, 1), new(Math.Min(10, arm * 0.6), 1)),
                Trace(new(w - 1, h - Math.Min(10, arm * 0.6)), new(w - 1, h - 1), new(w - Math.Min(10, arm * 0.6), h - 1))
            }
        };
        Canvas.SetLeft(blades, -2);
        Canvas.SetTop(blades, -2);

        // 左侧垂直高亮刀锋能量条
        var railH = Math.Clamp(h * 0.38, 10, 26);
        var railY = (h - railH) * 0.5;
        hotSlash.Data = new PathGeometry
        {
            Figures =
            {
                Closed(new(0, railY + 2), new(3, railY), new(3, railY + railH - 2), new(0, railY + railH))
            }
        };
        Canvas.SetLeft(hotSlash, -3);
        Canvas.SetTop(hotSlash, -2);
    }

    private static PathGeometry BuildBladePolygon(double width, double height, double inset, double cut)
    {
        var l = inset;
        var t = inset;
        var r = width - inset;
        var b = height - inset;
        cut = Math.Min(cut, Math.Max(2, Math.Min(r - l, b - t) * 0.34));
        const double micro = 2.0;
        // 右上大斜切 + 左下大斜切，左上与右下为利落极微切角
        return new PathGeometry
        {
            Figures =
            {
                Closed(
                    new(l + micro, t),
                    new(r - cut, t),
                    new(r, t + cut),
                    new(r, b - micro),
                    new(r - micro, b),
                    new(l + cut, b),
                    new(l, b - cut),
                    new(l, t + micro))
            }
        };
    }

    private static GeometryGroup BuildCarbonWeave(double width, double height, double inset, double cut)
    {
        var group = new GeometryGroup();
        var step = 12.0;
        var maxSpan = width + height;
        for (var d = step; d < maxSpan; d += step)
        {
            var x1 = Math.Max(inset + 2, d - (height - inset - 2));
            var y1 = d - x1;
            var y2 = Math.Max(inset + 2, d - (width - inset - 2));
            var x2 = d - y2;
            if (x2 <= x1 + 4 || y1 <= y2 + 4) continue;
            // 裁离右上与左下切角外部区域，保持碳纹严格落在多边形内
            if (x1 > width - cut - inset && y2 < cut + inset) continue;
            if (x2 < cut + inset && y1 > height - cut - inset) continue;
            group.Children.Add(new LineGeometry { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2) });
        }
        return group;
    }

    private sealed class BladeTileFace : Grid
    {
        private readonly Path _plate;
        private readonly Path _weave;
        private readonly Path _katanaBevel;
        private readonly Path _bottomNotch;
        private readonly SolidColorBrush _strokeBrush = new(SteelEdge);
        private readonly SolidColorBrush _bevelBrush = new(BladeRed);

        internal BladeTileFace(Brush background, UIElement content, Thickness padding)
        {
            _plate = new Path
            {
                Fill = background,
                Stroke = _strokeBrush,
                StrokeThickness = 1.2,
                IsHitTestVisible = false
            };
            _weave = new Path
            {
                Stroke = WeaveBrush,
                StrokeThickness = 0.8,
                IsHitTestVisible = false
            };
            _katanaBevel = new Path
            {
                Stroke = _bevelBrush,
                StrokeThickness = 2.0,
                IsHitTestVisible = false
            };
            _bottomNotch = new Path
            {
                Fill = EmberBrush,
                Opacity = 0.82,
                IsHitTestVisible = false
            };

            Children.Add(_plate);
            Children.Add(_weave);
            Children.Add(_katanaBevel);
            Children.Add(_bottomNotch);
            Children.Add(new Border
            {
                Padding = padding,
                Margin = new Thickness(3, 3, 4, 3),
                Child = content
            });

            SizeChanged += (_, e) =>
            {
                var w = Math.Floor(e.NewSize.Width);
                var h = Math.Floor(e.NewSize.Height);
                if (w < 18 || h < 18) return;
                var cut = Math.Clamp(Math.Min(w, h) * 0.22, 6, 15);
                _plate.Data = BuildBladePolygon(w, h, 0.8, cut);
                _weave.Data = w >= 48 && h >= 48 ? BuildCarbonWeave(w, h, 3, cut) : null;
                // 右上发光刀锋倒角沿
                _katanaBevel.Data = new PathGeometry
                {
                    Figures =
                    {
                        Trace(new(w - cut - Math.Min(14, w * 0.2), 1.4), new(w - cut + 0.5, 1.4),
                            new(w - 1.4, cut - 0.5), new(w - 1.4, cut + Math.Min(10, h * 0.16)))
                    }
                };
                // 左下角微细战术指示块
                _bottomNotch.Data = w >= 42
                    ? new PathGeometry
                    {
                        Figures =
                        {
                            Closed(new(cut + 3, h - 4), new(cut + 12, h - 4),
                                new(cut + 10, h - 1.6), new(cut + 1, h - 1.6))
                        }
                    }
                    : null;
            };
        }

        internal void SetOutline(Color color, double thickness)
        {
            var focused = thickness > 1.4;
            _strokeBrush.Color = focused ? color : SteelEdge;
            _plate.StrokeThickness = focused ? 2.2 : 1.2;
            _bevelBrush.Color = focused ? BladeHot : BladeRed;
            _katanaBevel.StrokeThickness = focused ? 2.6 : 2.0;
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
