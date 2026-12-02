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
    internal static readonly Color Focus = ColorOf(0xFFFF8A4D);
    private static readonly SolidColorBrush Edge = Paint(0x9E829AAD);
    private static readonly SolidColorBrush Ceramic = Paint(0xFFD6DEE0);
    private static readonly SolidColorBrush Vent = Paint(0xFF485C69);
    private static readonly SolidColorBrush Heel = Paint(0xA0577286);
    private static readonly SolidColorBrush Amber = new(Focus);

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
        tile.BorderBrush = new SolidColorBrush(color);
        tile.BorderThickness = new Thickness(thickness);
    }

    internal static Path CreateFocusFrame() => new()
    {
        IsHitTestVisible = false, Fill = null, Stroke = Amber, StrokeThickness = 2.2,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };

    internal static void PositionFocusFrame(Path cursor, double width, double height)
    {
        var frame = new PathGeometry();
        var cut = CornerCut(width, height);
        AddBracket(new(2, 15), new(2, 2), new(22, 2));
        AddBracket(new(width - 2, height - cut - 6), new(width - 2, height - cut),
            new(width - cut, height - 2), new(width - cut - 14, height - 2));
        cursor.Data = frame;

        void AddBracket(Point first, params Point[] points)
        {
            var figure = new PathFigure { StartPoint = first, IsFilled = false };
            foreach (var point in points) figure.Segments.Add(new LineSegment { Point = point });
            frame.Figures.Add(figure);
        }
    }

    internal static Grid CreateChassis(bool compact = false)
    {
        var root = new Grid { IsHitTestVisible = false };
        var frame = new Canvas { IsHitTestVisible = false };
        var outer = Shape(new PathGeometry(), null);
        outer.Stroke = Paint(0xF019242D);
        outer.StrokeThickness = compact ? 2 : 3;
        var inner = Shape(new PathGeometry(), null);
        inner.Stroke = Edge;
        inner.StrokeThickness = 1;
        var shoulder = Shape(new PathGeometry(), Ceramic);
        var fastener = Shape(new PathGeometry(), Vent);
        var latch = Shape(new PathGeometry(), Amber);
        frame.Children.Add(outer);
        frame.Children.Add(inner);
        frame.Children.Add(shoulder);
        frame.Children.Add(fastener);
        frame.Children.Add(latch);
        root.Children.Add(frame);
        root.SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            var height = e.NewSize.Height;
            if (width < 64 || height < 48) return;
            var cut = compact ? 9 : 16;
            outer.Data = Outline(width, height, 2, cut);
            inner.Data = Outline(width, height, compact ? 3.5 : 5, cut);
            var cap = Math.Min(width * 0.22, compact ? 82 : 124);
            var depth = compact ? 5 : 8;
            shoulder.Data = new PathGeometry
            {
                Figures =
                {
                    ClosedFigure(new(1, 2), new(cap, 2), new(cap - 7, depth + 2), new(12, depth + 2),
                        new(6, depth + 8), new(1, depth + 8)),
                    ClosedFigure(new(width - 2, height - cut - 16), new(width - 2, height - cut),
                        new(width - cut, height - 2), new(width - cap, height - 2),
                        new(width - cap + 8, height - depth - 2), new(width - cut - 3, height - depth - 2),
                        new(width - depth - 2, height - cut - 4))
                }
            };
            fastener.Data = new PathGeometry
            {
                Figures =
                {
                    ClosedFigure(new(16, 3), new(22, 3), new(19, depth + 1), new(13, depth + 1)),
                    ClosedFigure(new(26, 3), new(32, 3), new(29, depth + 1), new(23, depth + 1))
                }
            };
            latch.Data = Figure(new(width - 44, height - 5), new(width - cut - 4, height - 5),
                new(width - cut, height - 9), new(width - 40, height - 9));
        };
        return root;
    }

    internal static Grid CreateCardMount()
    {
        var mount = new Grid { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-7, -7, 0, 0) };
        mount.Children.Add(Shape(Figure(new(0, 0), new(45, 0), new(39, 6), new(7, 6), new(2, 11), new(0, 11)), Ceramic));
        mount.Children.Add(Shape(Figure(new(9, 2), new(15, 2), new(13, 4), new(7, 4)), Vent));
        mount.Children.Add(Shape(Figure(new(17, 2), new(23, 2), new(21, 4), new(15, 4)), Vent));
        return mount;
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
            structure.Children.Add(Plate(width, height, 0.8, cut, front, Edge, 1));
            var shoulder = Math.Min(48, width * 0.38);
            structure.Children.Add(Shape(Figure(new(1, 1), new(shoulder + 7, 1),
                new(shoulder, 8), new(11, 8), new(5, 14), new(1, 14)), Ceramic));
            for (var x = 8; x <= 18 && x + 5 < shoulder; x += 5)
            {
                structure.Children.Add(Shape(Figure(new(x, 3), new(x + 2.6, 3),
                    new(x + 0.6, 6), new(x - 2, 6)), Vent));
            }
            structure.Children.Add(Shape(Figure(new(width - 1, height - cut - 10), new(width - 1, height - cut),
                new(width - cut, height - 1), new(width - cut - 18, height - 1),
                new(width - cut - 14, height - 5), new(width - cut - 2, height - 5)), Heel));
            _outline = Plate(width, height, 1.4, cut, null, _outlineBrush, 1);
            structure.Children.Add(_outline);
            Children.Add(structure);
            Children.Add(new Border { Padding = padding, Margin = new Thickness(4, 7, 4, 4), Child = content });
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
        return Figure(new(inset, inset), new(right - 4, inset), new(right, inset + 4),
            new(right, bottom - cut), new(right - cut, bottom), new(inset, bottom));
    }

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

    private static double CornerCut(double width, double height) => Math.Min(18, Math.Min(width, height) * 0.17);

    private static SolidColorBrush Paint(uint argb) => new(ColorOf(argb));

    private static Color ColorOf(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}
