using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.Runtime.CompilerServices;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

internal static class PixelArcadeVisuals
{
    internal static readonly Color Focus = Color.FromArgb(255, 255, 218, 112);
    internal static readonly Color Mint = Color.FromArgb(255, 108, 230, 197);
    internal static readonly Color Edge = Color.FromArgb(255, 117, 101, 190);
    internal static readonly FontFamily Type = new(
        "ms-appx:///Assets/Fonts/fusion-pixel-10px-proportional-zh_hans.ttf#Fusion Pixel 10px Prop zh-Hans");

    private static readonly SolidColorBrush Shadow = new(Color.FromArgb(230, 10, 8, 24));
    private static readonly SolidColorBrush Rim = new(Edge);
    private static readonly SolidColorBrush PixelMint = new(Mint);
    private static readonly SolidColorBrush PixelGold = new(Focus);
    private static readonly SolidColorBrush PixelPink = new(Color.FromArgb(255, 230, 126, 168));
    private static readonly ConditionalWeakTable<TextBlock, OriginalFont> Fonts = new();

    private sealed record OriginalFont(object Value);

    private static readonly Dictionary<string, string[]> Glyphs = new()
    {
        ["\uE713"] = ["...###...", ".#.###.#.", ".#######.", "###...###", "###...###", "###...###", ".#######.", ".#.###.#.", "...###..."],
        ["\uE7E8"] = ["....#....", ".##.#.##.", "##..#..##", "##..#..##", "##.....##", "##.....##", ".##...##.", "..#####..", "...###..."],
        ["\uE74D"] = ["...###...", "..#####..", "#########", ".##.#.##.", ".##.#.##.", ".##.#.##.", ".##.#.##.", ".#######.", "..#####.."],
        ["\uE710"] = [".........", "...###...", "...###...", ".#######.", ".#######.", ".#######.", "...###...", "...###...", "........."],
        ["\uE896"] = ["...###...", "...###...", "...###...", ".#######.", "..#####..", "...###...", "....#....", "##.....##", "#########"],
        ["\uE74E"] = ["########.", "##...##.#", "##...##.#", "#########", "##.....##", "##.###.##", "##.###.##", "##.....##", "#########"],
        ["\uE7FC"] = [".........", "..#####..", ".#######.", "##.#..###", "#...#.#.#", "##.#..###", "###...###", "##.....##", "........."],
        ["\uE9D9"] = ["#########", "#.......#", "#...##..#", "#...###.#", "#..##.###", "####....#", "#.......#", "#.......#", "#########"],
        ["\uE8B7"] = ["####.....", "#####....", "#########", "#.......#", "#.......#", "#.......#", "#.......#", "#########", "........."],
        ["\uE770"] = ["#########", "#.......#", "#.......#", "#.......#", "#.......#", "#.......#", "#########", "...###...", ".#######."],
        ["\uE790"] = ["..#####..", ".##.#.##.", "##.....##", "#.#....##", "##...###.", "#.#.##...", "##..#....", ".###.....", "........."],
        ["\uE8A4"] = [".........", "##.######", "##.######", ".........", "##.######", "##.######", ".........", "##.######", "##.######"],
        ["\uE946"] = ["..#####..", ".##...##.", "##..#..##", "#.......#", "#..##...#", "#...#...#", "##.###.##", ".##...##.", "..#####.."],
        ["\uE8A9"] = ["####.####", "#..#.#..#", "#..#.#..#", "####.####", ".........", "####.####", "#..#.#..#", "#..#.#..#", "####.####"],
        ["\uE70F"] = ["......##.", ".....####", "....##.##", "...##.##.", "..##.##..", ".##.##...", ".####....", "###......", "##......."],
        ["\uE71D"] = ["###.#####", "#.#.#####", "###......", "###.#####", "#.#.#####", "###......", "###.#####", "#.#.#####", "###......"],
        ["\uE7C4"] = ["..#######", "..#.....#", "..#.....#", "###.....#", "#.#.....#", "#.#######", "#.....#..", "#.....#..", "#######.."],
        ["\uE921"] = [".........", ".........", ".........", ".........", "#########", "#########", ".........", ".........", "........."],
        ["\uE740"] = [".....####", "......###", ".....####", "....##..#", "...##....", "#.##.....", "####.....", "###......", "####....."],
        ["\uE768"] = ["..##.....", "..###....", "..####...", "..#####..", "..######.", "..#####..", "..####...", "..###....", "..##....."]
    };

    internal static Grid CreateFrame(Thickness margin, bool cabinet)
    {
        var frame = new Grid { IsHitTestVisible = false, Margin = margin };
        var drawing = new Canvas { IsHitTestVisible = false };
        var shadow = Lane(Shadow, cabinet ? 4 : 3);
        var edge = Lane(Rim, cabinet ? 2 : 1);
        var sparks = new Path { Fill = PixelMint };
        var marquee = new Path { Fill = PixelGold };
        var trim = new Path { Fill = PixelPink };
        drawing.Children.Add(shadow);
        drawing.Children.Add(edge);
        drawing.Children.Add(sparks);
        if (cabinet)
        {
            drawing.Children.Add(marquee);
            drawing.Children.Add(trim);
        }
        frame.Children.Add(drawing);
        frame.SizeChanged += (_, e) =>
        {
            var width = Math.Floor(e.NewSize.Width);
            var height = Math.Floor(e.NewSize.Height);
            if (width < 30 || height < 25) return;
            var block = cabinet ? 6 : 3;
            shadow.Data = Perimeter(width, height, 2, block);
            edge.Data = Perimeter(width, height, 4, block);
            sparks.Data = cabinet
                ? Blocks(new Rect(13, 3, 24, 3), new Rect(width - 28, height - 6, 4, 3),
                    new Rect(width - 19, height - 6, 4, 3))
                : Blocks(new Rect(8, 3, 9, 2), new Rect(width - 13, height - 5, 5, 2));
            if (cabinet)
            {
                marquee.Data = Blocks(new Rect(41, 3, 22, 3));
                trim.Data = Blocks(new Rect(67, 3, 15, 3));
            }
        };
        return frame;
    }

    internal static Path CreateCursor() => Lane(PixelGold, 2);

    internal static Path CreateCardMarker() => new()
    {
        Name = "ArcadeCardMarker", Fill = PixelMint,
        Data = Blocks(new Rect(0, 0, 4, 3), new Rect(7, 0, 3, 3), new Rect(13, 0, 2, 3)),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, -6, 0, 0), IsHitTestVisible = false
    };

    internal static PathGeometry CursorGeometry(double width, double height)
    {
        var right = Math.Max(9, Math.Floor(width) - 2);
        var bottom = Math.Max(9, Math.Floor(height) - 2);
        var arm = Math.Min(25, Math.Max(8, Math.Floor(Math.Min(width, height) * 0.37)));
        return new PathGeometry
        {
            Figures =
            {
                Trace(false, new(2, arm), new(2, 7), new(7, 7), new(7, 2), new(arm, 2)),
                Trace(false, new(right, bottom - arm + 2), new(right, bottom - 5), new(right - 5, bottom - 5),
                    new(right - 5, bottom), new(right - arm + 2, bottom))
            }
        };
    }

    internal static void StyleTileContent(UIElement element)
    {
        switch (element)
        {
            case TextBlock text:
                ApplyLabel(text, enabled: true);
                break;
            case Panel panel:
                for (var i = 0; i < panel.Children.Count; i++)
                {
                    if (panel.Children[i] is not FontIcon icon || !Glyphs.ContainsKey(icon.Glyph ?? ""))
                    {
                        StyleTileContent(panel.Children[i]);
                        continue;
                    }
                    panel.Children.RemoveAt(i);
                    var holder = new SpriteIcon(icon)
                    {
                        HorizontalAlignment = icon.HorizontalAlignment, VerticalAlignment = icon.VerticalAlignment,
                        Margin = icon.Margin, IsHitTestVisible = icon.IsHitTestVisible
                    };
                    Grid.SetRow(holder, Grid.GetRow(icon));
                    Grid.SetColumn(holder, Grid.GetColumn(icon));
                    Grid.SetRowSpan(holder, Grid.GetRowSpan(icon));
                    Grid.SetColumnSpan(holder, Grid.GetColumnSpan(icon));
                    Canvas.SetZIndex(holder, Canvas.GetZIndex(icon));
                    icon.Margin = new Thickness(0);
                    panel.Children.Insert(i, holder);
                }
                break;
            case Border { Child: { } child }:
                StyleTileContent(child);
                break;
        }
    }

    internal static void ApplyLabel(TextBlock text, bool enabled)
    {
        if (!enabled)
        {
            if (!Fonts.TryGetValue(text, out var previous)) return;
            if (ReferenceEquals(previous.Value, DependencyProperty.UnsetValue)) text.ClearValue(TextBlock.FontFamilyProperty);
            else text.SetValue(TextBlock.FontFamilyProperty, previous.Value);
            Fonts.Remove(text);
        }
        else
        {
            var previous = text.ReadLocalValue(TextBlock.FontFamilyProperty);
            if (previous is FontFamily || ReferenceEquals(previous, DependencyProperty.UnsetValue))
            {
                Fonts.GetValue(text, _ => new OriginalFont(previous));
                text.FontFamily = Type;
            }
        }
    }

    internal static void ApplyIconBadge(Border border, bool enabled)
    {
        if (enabled && border.Child is FontIcon icon && Glyphs.ContainsKey(icon.Glyph ?? ""))
        {
            border.Child = null;
            border.Child = new SpriteIcon(icon);
        }
        else if (!enabled && border.Child is SpriteIcon sprite)
        {
            border.Child = null;
            border.Child = sprite.Detach();
        }
    }

    private sealed class SpriteIcon : Grid
    {
        private readonly FontIcon _icon;
        private readonly Path _art;
        private readonly double _opacity;
        private readonly long _visibility, _glyph, _fontSize, _foreground;

        internal SpriteIcon(FontIcon icon)
        {
            _icon = icon;
            _opacity = icon.Opacity;
            _art = new Path
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false, Stretch = Stretch.Uniform, Opacity = _opacity
            };
            Children.Add(icon);
            Children.Add(_art);
            Visibility = icon.Visibility;
            _visibility = icon.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => Visibility = icon.Visibility);
            _glyph = icon.RegisterPropertyChangedCallback(FontIcon.GlyphProperty, (_, _) => Paint());
            _fontSize = icon.RegisterPropertyChangedCallback(FontIcon.FontSizeProperty, (_, _) => Paint());
            _foreground = icon.RegisterPropertyChangedCallback(FontIcon.ForegroundProperty, (_, _) => Paint());
            Paint();
        }

        private void Paint()
        {
            var block = Math.Max(1, Math.Floor(_icon.FontSize / 9));
            _art.Width = _art.Height = block * 9;
            _art.Fill = _icon.Foreground;
            var pixel = Glyphs.TryGetValue(_icon.Glyph ?? "", out var glyph);
            _icon.Opacity = pixel ? 0 : _opacity;
            _art.Visibility = pixel ? Visibility.Visible : Visibility.Collapsed;
            _art.Data = glyph is null ? null : Sprite(glyph);
        }

        internal FontIcon Detach()
        {
            _icon.UnregisterPropertyChangedCallback(VisibilityProperty, _visibility);
            _icon.UnregisterPropertyChangedCallback(FontIcon.GlyphProperty, _glyph);
            _icon.UnregisterPropertyChangedCallback(FontIcon.FontSizeProperty, _fontSize);
            _icon.UnregisterPropertyChangedCallback(FontIcon.ForegroundProperty, _foreground);
            _icon.Opacity = _opacity;
            Children.Remove(_icon);
            return _icon;
        }
    }

    private static GeometryGroup Sprite(string[] glyph)
    {
        var pixels = new GeometryGroup();
        for (var y = 0; y < glyph.Length; y++)
        {
            var row = glyph[y];
            for (var x = 0; x < row.Length; x++)
                if (row[x] == '#') pixels.Children.Add(new RectangleGeometry { Rect = new Rect(x, y, 1, 1) });
        }
        return pixels;
    }

    private static Path Lane(Brush brush, double weight) => new()
    {
        Stroke = brush, StrokeThickness = weight, IsHitTestVisible = false
    };

    private static PathGeometry Perimeter(double width, double height, double inset, double block)
    {
        var right = width - inset;
        var bottom = height - inset;
        return new PathGeometry { Figures = { Trace(true,
            new(inset + block, inset), new(right - block, inset), new(right - block, inset + block),
            new(right, inset + block), new(right, bottom - block), new(right - block, bottom - block),
            new(right - block, bottom), new(inset + block, bottom), new(inset + block, bottom - block),
            new(inset, bottom - block), new(inset, inset + block), new(inset + block, inset + block)) } };
    }

    private static GeometryGroup Blocks(params Rect[] rects)
    {
        var group = new GeometryGroup();
        foreach (var rect in rects) group.Children.Add(new RectangleGeometry { Rect = rect });
        return group;
    }

    private static PathFigure Trace(bool closed, Point first, params Point[] points)
    {
        var figure = new PathFigure { StartPoint = first, IsClosed = closed, IsFilled = false };
        foreach (var point in points) figure.Segments.Add(new LineSegment { Point = point });
        return figure;
    }
}
