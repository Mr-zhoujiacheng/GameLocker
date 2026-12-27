using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

internal static class MechaConsole
{
    internal static readonly Color Focus = ColorOf(0xFFFFBE55);
    private static readonly SolidColorBrush Edge = Paint(0xD8D95248);
    private static readonly SolidColorBrush Armor = Paint(0xF2DC3838);
    private static readonly SolidColorBrush Ridge = Paint(0xE8FF6B57);
    private static readonly SolidColorBrush Carbon = Paint(0xF51B212E);
    private static readonly SolidColorBrush Recess = Paint(0xF60E121A);
    private static readonly SolidColorBrush Fastener = Paint(0xDEC7D4E5);
    private static readonly SolidColorBrush Signal = new(Focus);
    private static readonly SolidColorBrush Warning = Paint(0xF5FF8C3B);

    internal static void MountTile(Border tile)
    {
        if (tile is not { Background: LinearGradientBrush paint, Width: > 24, Height: > 24, Child: { } content } ||
            !double.IsFinite(tile.Width) || !double.IsFinite(tile.Height)) return;

        var padding = tile.Padding;
        tile.Child = null;
        tile.Background = null;
        tile.BorderThickness = new Thickness(0);
        tile.Padding = new Thickness(0);
        tile.Child = new TileFace(tile.Width, tile.Height, paint, content, padding);
    }

    internal static bool HasFace(Border tile) => tile.Child is TileFace;

    internal static void SetTileOutline(Border tile, Color color, double thickness)
    {
        if (GameThemeVisuals.HomeSlot(tile) is { } slot)
        {
            slot.SetOutline(color, thickness);
            return;
        }
        if (tile.Child is TileFace face)
        {
            face.SetOutline(color, thickness);
            return;
        }
        if (PopComicVisuals.HasFace(tile))
        {
            PopComicVisuals.SetTileOutline(tile, color, thickness);
            return;
        }
        if (RetroCrtVisuals.HasFace(tile))
        {
            RetroCrtVisuals.SetTileOutline(tile, color, thickness);
            return;
        }
        if (CrimsonBladeVisuals.HasFace(tile))
        {
            CrimsonBladeVisuals.SetTileOutline(tile, color, thickness);
            return;
        }
        if (AuroraPrismVisuals.HasFace(tile))
        {
            AuroraPrismVisuals.SetTileOutline(tile, color, thickness);
            return;
        }
        if (tile.BorderBrush is SolidColorBrush existing)
        {
            if (existing.Color != color) existing.Color = color;
        }
        else
        {
            tile.BorderBrush = new SolidColorBrush(color);
        }
        if (tile.BorderThickness.Left != thickness || tile.BorderThickness.Top != thickness
            || tile.BorderThickness.Right != thickness || tile.BorderThickness.Bottom != thickness)
        {
            tile.BorderThickness = new Thickness(thickness);
        }
    }

    internal static Path CreateFocusFrame() => new()
    {
        IsHitTestVisible = false, Fill = null, Stroke = Signal, StrokeThickness = 2.1,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };

    internal static void PositionFocusFrame(Path cursor, double width, double height)
    {
        var frame = new PathGeometry();
        var cut = CornerCut(width, height);
        var arm = Math.Min(15, Math.Min(width, height) * 0.23);
        frame.Figures.Add(Trace(new(2, cut + arm), new(2, cut + 3), new(cut + 3, 2), new(cut + arm, 2)));
        frame.Figures.Add(Trace(new(width - 2, height - cut - arm), new(width - 2, height - cut - 2),
            new(width - cut - 2, height - 2), new(width - cut - arm, height - 2)));
        frame.Figures.Add(Trace(new(cut + arm + 3, 2), new(cut + arm + 5, 5), new(cut + arm + 10, 5)));
        frame.Figures.Add(Trace(new(width - cut - arm - 3, height - 2), new(width - cut - arm - 5, height - 5),
            new(width - cut - arm - 10, height - 5)));
        cursor.Data = frame;
    }

    internal static Grid CreateChassis(bool compact = false)
    {
        // 整窗 / 弹窗机甲外框：外缘红色装甲边框贴齐窗口最外沿（0 留白），装甲护肩向内 45° 斜切
        var root = new Grid { IsHitTestVisible = false };
        var housing = Shape(new PathGeometry(), Carbon);
        var plates = Shape(new PathGeometry(), Armor);
        var outerBorder = new Border
        {
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0)
        };
        var seams = Stroke(Ridge, 1);
        var bolts = Shape(new PathGeometry(), Fastener);
        var caution = Shape(new PathGeometry(), Warning);
        root.Children.Add(housing);
        root.Children.Add(plates);
        root.Children.Add(outerBorder);
        root.Children.Add(seams);
        root.Children.Add(bolts);
        root.Children.Add(caution);
        root.SizeChanged += (_, e) =>
        {
            var width = Math.Floor(e.NewSize.Width);
            var height = Math.Floor(e.NewSize.Height);
            if (width < 64 || height < 48) return;
            var arm = Math.Min(width * 0.24, compact ? 92 : 132);
            var depth = compact ? 4 : 5;
            var sideDrop = compact ? 22 : 28;
            housing.Data = new PathGeometry
            {
                Figures =
                {
                    ClosedFigure(new(0, 0), new(arm + 16, 0), new(arm + 8, depth + 3),
                        new(depth + 6, depth + 3), new(depth + 3, depth + 6), new(depth + 3, sideDrop),
                        new(0, sideDrop + 6)),
                    ClosedFigure(new(width, height), new(width - arm - 16, height),
                        new(width - arm - 8, height - depth - 3), new(width - depth - 6, height - depth - 3),
                        new(width - depth - 3, height - depth - 6), new(width - depth - 3, height - sideDrop),
                        new(width, height - sideDrop - 6))
                }
            };
            plates.Data = new PathGeometry
            {
                Figures =
                {
                    ClosedFigure(new(1, 1), new(arm + 4, 1), new(arm - depth + 1, depth + 1),
                        new(depth + 4, depth + 1), new(depth + 1, depth + 4), new(depth + 1, sideDrop - 5),
                        new(1, sideDrop)),
                    ClosedFigure(new(width - 1, height - 1), new(width - arm - 4, height - 1),
                        new(width - arm + depth - 1, height - depth - 1),
                        new(width - depth - 4, height - depth - 1),
                        new(width - depth - 1, height - depth - 4),
                        new(width - depth - 1, height - sideDrop + 5),
                        new(width - 1, height - sideDrop))
                }
            };
            seams.Data = new PathGeometry
            {
                Figures =
                {
                    Trace(new(2, sideDrop - 6), new(2, 2), new(arm - 6, 2)),
                    Trace(new(width - arm + 6, height - 2), new(width - 2, height - 2),
                        new(width - 2, height - sideDrop + 6))
                }
            };
            bolts.Data = new PathGeometry
            {
                Figures =
                {
                    Rivet(14, depth * 0.5 + 1, 1.3), Rivet(arm - 12, depth * 0.5 + 1, 1.3),
                    Rivet(width - 14, height - depth * 0.5 - 1, 1.3), Rivet(width - arm + 12, height - depth * 0.5 - 1, 1.3)
                }
            };
            caution.Data = DiagonalMarks(Math.Max(6, width - arm - 32), height - 6, 3, 4);
        };
        return root;
    }

    internal static Grid CreateCardMount()
    {
        var mount = new Grid { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, -6, 0, 0) };
        mount.Children.Add(Shape(Figure(new(0, 8), new(7, 0), new(34, 0), new(28, 6), new(10, 6), new(8, 8)), Carbon));
        mount.Children.Add(Shape(Figure(new(3, 6), new(8, 1), new(29, 1), new(26, 4), new(10, 4), new(8, 6)), Armor));
        mount.Children.Add(Shape(new PathGeometry { Figures = { Rivet(12, 2.5, 1), Rivet(23, 2.5, 1) } }, Fastener));
        return mount;
    }

    internal static void DrawSettingsCardPlate(Grid root)
    {
        root.IsHitTestVisible = false;
        var housing = Shape(new PathGeometry(), Carbon);
        var face = Shape(new PathGeometry(), LauncherPageTheme.Card);
        var latch = Shape(new PathGeometry(), Recess);
        var seams = Stroke(Ridge, 0.9);
        var bolts = Shape(new PathGeometry(), Fastener);
        housing.Stroke = Edge;
        housing.StrokeThickness = 1;
        // 装饰按最终尺寸绘制，不反过来撑开分类入口。
        var chrome = new Canvas { Children = { housing, face, latch, seams, bolts } };
        root.Children.Add(chrome);
        root.SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            var height = e.NewSize.Height;
            if (width < 70 || height < 30) return;
            var right = width - 0.75;
            var bottom = height - 0.75;
            var middle = height / 2;
            var cut = CornerCut(width, height);
            housing.Data = Outline(width, height, 0.75, cut);
            face.Data = Outline(width, height, 3.5, cut - 2);
            latch.Data = Figure(new(right - 31, middle - 9), new(right - 26, middle - 14),
                new(right - 7, middle - 14), new(right - 4, middle - 11), new(right - 4, middle + 9),
                new(right - 10, middle + 14), new(right - 26, middle + 14), new(right - 31, middle + 9));
            seams.Data = new PathGeometry
            {
                Figures =
                {
                    Trace(new(3, cut + 15), new(3, cut + 3), new(cut + 3, 3), new(cut + 21, 3), new(cut + 25, 6)),
                    Trace(new(right - 29, middle - 8), new(right - 25, middle - 12), new(right - 8, middle - 12)),
                    Trace(new(right - 43, bottom - 3), new(right - cut - 2, bottom - 3),
                        new(right - 3, bottom - cut - 2), new(right - 3, bottom - cut - 10))
                }
            };
            bolts.Data = new PathGeometry
            {
                Figures = { Rivet(cut + 6, 7, 1), Rivet(right - 12, middle + 10, 1) }
            };
        };
    }

    private sealed class TileFace : Grid
    {
        private readonly Path _outline;
        private readonly SolidColorBrush _outlineBrush = new(Microsoft.UI.Colors.Transparent);

        internal TileFace(double width, double height, Brush front, UIElement content, Thickness padding)
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var structure = new Grid { IsHitTestVisible = false };
            var cut = CornerCut(width, height);
            structure.Children.Add(Plate(width, height, 0.75, cut, Carbon, Edge, 1));
            structure.Children.Add(Plate(width, height, 3.5, cut - 2, front, null, 0));
            var shoulder = Math.Min(width * 0.55, 64);
            var seam = Stroke(Ridge, 1);
            seam.Data = new PathGeometry { Figures = { Trace(new(3, cut + 12), new(3, cut + 3),
                new(cut + 3, 3), new(shoulder, 3), new(shoulder + 3, 6)) } };
            structure.Children.Add(seam);

            var ventLeft = width - Math.Min(width * 0.34, 33);
            structure.Children.Add(Shape(Figure(new(ventLeft, 3), new(width - 6, 3), new(width - 4, 6),
                new(width - 4, 12), new(ventLeft + 5, 12), new(ventLeft, 7)), Recess));
            structure.Children.Add(Shape(DiagonalMarks(ventLeft + 6, 6, width >= 60 ? 3 : 1, 3), Edge));
            structure.Children.Add(Shape(new PathGeometry
            {
                Figures = { Rivet(cut + 7, 6, 1.2), Rivet(width - cut - 7, height - 6, 1.2) }
            }, Fastener));
            if (width >= 56)
            {
                var latch = width - cut - 14;
                structure.Children.Add(Shape(Figure(new(latch - 8, height - 3), new(latch - 4, height - 7),
                    new(latch + 3, height - 7), new(latch - 1, height - 3)), Warning));
            }
            _outline = Plate(width, height, 1.4, cut, null, _outlineBrush, 1);
            structure.Children.Add(_outline);
            Children.Add(structure);
            Children.Add(new Border { Padding = padding, Margin = new Thickness(3, 4, 3, 3), Child = content });
        }

        internal void SetOutline(Color color, double thickness)
        {
            _outlineBrush.Color = thickness > 1.4 ? color : Microsoft.UI.Colors.Transparent;
            _outline.StrokeThickness = thickness <= 2 ? 0.8 : 2.6;
        }
    }

    private static Path Plate(double width, double height, double inset, double cut, Brush? fill, Brush? stroke, double weight)
    {
        var path = Shape(Outline(width, height, inset, cut), fill);
        path.Stroke = stroke;
        path.StrokeThickness = weight;
        return path;
    }

    private static PathGeometry Outline(double width, double height, double inset, double cut)
    {
        var right = width - inset;
        var bottom = height - inset;
        cut = Math.Min(cut, Math.Max(1, Math.Min(right - inset, bottom - inset) * 0.45));
        const double heel = 4;
        return Figure(new(inset, inset + cut), new(inset + cut, inset), new(right - heel, inset),
            new(right, inset + heel), new(right, bottom - cut), new(right - cut, bottom),
            new(inset + heel, bottom), new(inset, bottom - heel));
    }

    private static Path Stroke(Brush brush, double thickness) => new()
    {
        Stroke = brush, StrokeThickness = thickness, HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
    };

    private static Path Shape(Geometry geometry, Brush? brush) => new()
    {
        Data = geometry, Fill = brush, HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top
    };

    private static PathGeometry Figure(Point first, params Point[] remaining)
        => new() { Figures = { ClosedFigure(first, remaining) } };

    private static PathFigure ClosedFigure(Point first, params Point[] remaining)
    {
        var figure = new PathFigure { StartPoint = first, IsClosed = true };
        foreach (var point in remaining) figure.Segments.Add(new LineSegment { Point = point });
        return figure;
    }

    private static PathFigure Trace(Point first, params Point[] remaining)
    {
        var figure = new PathFigure { StartPoint = first, IsFilled = false };
        foreach (var point in remaining) figure.Segments.Add(new LineSegment { Point = point });
        return figure;
    }

    private static PathGeometry DiagonalMarks(double x, double y, int count, double height)
    {
        var marks = new PathGeometry();
        for (var index = 0; index < count; index++)
        {
            var left = x + index * (height + 3);
            marks.Figures.Add(ClosedFigure(new(left, y), new(left + 4, y),
                new(left + 4 - height, y + height), new(left - height, y + height)));
        }
        return marks;
    }

    private static PathFigure Rivet(double x, double y, double radius) =>
        ClosedFigure(new(x - radius, y), new(x, y - radius), new(x + radius, y), new(x, y + radius));

    private static double CornerCut(double width, double height) => Math.Min(15, Math.Min(width, height) * 0.17);

    private static SolidColorBrush Paint(uint argb) => new(ColorOf(argb));

    private static Color ColorOf(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}

public sealed class MechaSettingsCardPlate : Grid
{
    public MechaSettingsCardPlate() => MechaConsole.DrawSettingsCardPlate(this);
}
