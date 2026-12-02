using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

internal sealed class CyberInventorySlot : Canvas
{
    internal static readonly Color FocusColor = Color.FromArgb(255, 126, 248, 251);
    internal static readonly Color Glyph = Color.FromArgb(255, 165, 228, 238);
    internal static readonly Color Ink = Color.FromArgb(255, 238, 249, 250);
    internal static readonly Color MutedInk = Color.FromArgb(255, 173, 201, 213);
    internal static readonly Color Seam = Color.FromArgb(255, 52, 82, 93);
    internal static readonly Color ActiveRail = Color.FromArgb(255, 253, 223, 120);
    internal static readonly Color IdleTop = Color.FromArgb(255, 15, 31, 40);
    internal static readonly Color IdleBottom = Color.FromArgb(255, 8, 14, 23);
    internal static readonly Color SelectedTop = Color.FromArgb(255, 23, 66, 73);
    internal static readonly Color SelectedBottom = Color.FromArgb(255, 11, 31, 44);
    private readonly Path _face;
    private readonly LinearGradientBrush _idle;
    private readonly LinearGradientBrush _selected;
    private readonly SolidColorBrush _edge = new(Seam);

    internal CyberInventorySlot(double width, double height, int columns, int rows, Color accent, byte alpha, Brush railBrush)
    {
        IsHitTestVisible = false;
        Width = width;
        Height = height;
        var right = width - 1;
        var bottom = height - 1;
        var tint = LauncherAppearance.BackgroundColor(SettingsService.Current);
        _idle = Gradient(Surface(IdleTop), Surface(IdleBottom));
        _selected = Gradient(Surface(SelectedTop), Surface(SelectedBottom));
        _face = new Path
        {
            Fill = _idle, Stroke = _edge, StrokeThickness = 1,
            Data = CreateOutline(width, height)
        };
        Children.Add(_face);

        Children.Add(new Path
        {
            Fill = railBrush, Data = CreateRail(width)
        });

        if (columns > 1 || rows > 1)
        {
            var marks = new PathGeometry();
            for (var i = 0; i < 5; i++)
            {
                var x = right - 12 - i * 5;
                marks.Figures.Add(Trace(false, new(x, bottom - 5), new Point(x, bottom - (i % 2 == 0 ? 9 : 7))));
            }
            marks.Figures.Add(Trace(false, new(right - 36, bottom - 5), new(right - 43, bottom - 5),
                new(right - 46, bottom - 8), new(right - 57, bottom - 8)));
            var ink = LauncherAppearance.CompositeLayer(Color.FromArgb(171, 79, 135, 149), accent);
            Children.Add(new Path { Stroke = new SolidColorBrush(ink), Opacity = 0.58, StrokeThickness = 0.75, Data = marks });
        }

        Color Surface(Color color) => LauncherAppearance.TintGameSurface(
            Color.FromArgb(alpha, color.R, color.G, color.B), tint, Models.TileTheme.Cyberpunk);
    }

    private static double CutSize(double width, double height) => Math.Min(7, Math.Min(width, height) * 0.14);

    internal static PathGeometry CreateOutline(double width, double height)
    {
        var right = width - 1;
        var bottom = height - 1;
        var cut = CutSize(width, height);
        return Shape(new(1, cut + 1), new(cut + 1, 1), new(right, 1), new(right, bottom - cut),
            new(right - cut, bottom), new(1, bottom));
    }

    internal static PathGeometry CreateFocusMarks(double width, double height)
    {
        var cut = CutSize(width, height);
        return new PathGeometry
        {
            Figures =
            {
                Trace(false, new(1, Math.Min(height * 0.44, 25)), new(1, cut + 1), new(cut + 1, 1),
                    new(Math.Min(width * 0.46, 43), 1)),
                Trace(false, new(width - 1, height - Math.Min(height * 0.40, 27)),
                    new(width - 1, height - cut - 1), new(width - cut - 1, height - 1),
                    new(width - Math.Min(width * 0.42, 41), height - 1))
            }
        };
    }

    internal static PathGeometry CreateRail(double width)
    {
        var right = width - 1;
        var rail = Math.Min(width * 0.26, 32);
        return Shape(new(right - rail - 4, 1), new(right - 2, 1), new(right - 2, 5), new(right - rail, 5));
    }

    internal void SetOutline(Color color, double thickness)
    {
        var selected = thickness == 2 && color == TileStyle.HomeFocusColor;
        _face.Fill = selected ? _selected : _idle;
        _edge.Color = selected ? Color.FromArgb(255, 76, 167, 176) : thickness > 1.4 ? color : Seam;
        _face.StrokeThickness = thickness > 2 ? 2.5 : 1;
    }

    internal static void StyleContent(UIElement element)
    {
        // Preserve application artwork and explicit status colors.
        if (element is FontIcon icon && icon.Foreground is SolidColorBrush { Color: { R: 255, G: 255, B: 255 } } glyph)
            icon.Foreground = new SolidColorBrush(Color.FromArgb(glyph.Color.A, Glyph.R, Glyph.G, Glyph.B));
        else if (element is TextBlock text && text.Foreground is SolidColorBrush { Color: { R: 255, G: 255, B: 255 } } ink)
        {
            var color = text.FontSize <= 12.5 ? MutedInk : Ink;
            text.Foreground = new SolidColorBrush(Color.FromArgb(ink.Color.A, color.R, color.G, color.B));
        }
        switch (element)
        {
            case Panel panel:
                foreach (var child in panel.Children) StyleContent(child);
                break;
            case Border { Child: { } child }:
                StyleContent(child);
                break;
            case Viewbox { Child: { } child }:
                StyleContent(child);
                break;
        }
    }

    private static LinearGradientBrush Gradient(Color top, Color bottom) => new()
    {
        StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
        GradientStops =
        {
            new GradientStop { Color = top, Offset = 0 },
            new GradientStop { Color = bottom, Offset = 1 }
        }
    };

    private static PathGeometry Shape(Point first, params Point[] points) => new()
    {
        Figures = { Trace(true, first, points) }
    };

    private static PathFigure Trace(bool closed, Point first, params Point[] points)
    {
        var figure = new PathFigure { StartPoint = first, IsClosed = closed, IsFilled = closed };
        foreach (var point in points) figure.Segments.Add(new LineSegment { Point = point });
        return figure;
    }
}
