using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

/// <summary>
/// 荧光终端（Retro CRT Phosphor Terminal）专属视觉引擎：
/// 纯黑荧光管屏 + 真实水平扫描线 + 荧光绿单色线框 + 准星四角 `[ ]` + 等宽终端字体。
/// </summary>
internal static class RetroCrtVisuals
{
    internal static readonly Color ScreenBlack = Color.FromArgb(255, 4, 11, 6);
    internal static readonly Color ScreenTop = Color.FromArgb(255, 8, 25, 14);
    internal static readonly Color ScreenBottom = Color.FromArgb(255, 4, 13, 7);
    internal static readonly Color Phosphor = Color.FromArgb(255, 57, 255, 122);
    internal static readonly Color Ink = Color.FromArgb(255, 116, 255, 160);
    internal static readonly Color MutedInk = Color.FromArgb(255, 54, 181, 98);
    internal static readonly Color Wire = Color.FromArgb(255, 30, 142, 74);
    internal static readonly Color AlertAmber = Color.FromArgb(255, 255, 230, 77);

    private static readonly SolidColorBrush PhosphorBrush = new(Phosphor);
    private static readonly SolidColorBrush WireBrush = new(Wire);
    private static readonly SolidColorBrush DimWireBrush = new(Color.FromArgb(0x66, 57, 255, 122));
    private static readonly SolidColorBrush TickBrush = new(Color.FromArgb(0x4A, 57, 255, 122));
    private static readonly SolidColorBrush CornerDotBrush = new(Color.FromArgb(0x36, 57, 255, 122));
    internal static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    /// <summary>将标准磁贴包裹成荧光终端方框：细绿线框 + 亮绿四角准星 + 微弱水平扫描线。</summary>
    internal static void MountTile(Border tile)
    {
        if (tile is not { Background: { } faceBrush, Child: { } content }) return;
        var padding = tile.Padding;
        tile.Child = null;
        tile.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        tile.BorderThickness = new Thickness(0);
        tile.Padding = new Thickness(0);
        tile.CornerRadius = new CornerRadius(0);
        StyleContent(content);
        tile.Child = new CrtTileFace(faceBrush, content, padding);
    }

    internal static bool HasFace(Border tile) => tile.Child is CrtTileFace;

    internal static void SetTileOutline(Border tile, Color color, double thickness)
    {
        if (tile.Child is CrtTileFace face)
            face.SetOutline(color, thickness);
    }

    /// <summary>整窗 / 弹窗 CRT 外框：无正文遮挡横线，改用边缘示波刻度 + 四角校准点 + 双层荧光线框。</summary>
    internal static Grid CreateFrame(Thickness margin, bool compact = false)
    {
        var root = new Grid { IsHitTestVisible = false, Margin = margin };

        // 仅在窗口四边最外缘绘制示波器刻度与角落点阵，正文与阅读区 100% 干净无遮挡
        var edgeTicks = new Path
        {
            Fill = TickBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var cornerDots = new Path
        {
            Fill = CornerDotBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var outerWire = new Border
        {
            BorderBrush = WireBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0)
        };
        var corners = new Path
        {
            Stroke = PhosphorBrush,
            StrokeThickness = 1.6,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var ruler = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(compact ? 10 : 14, 2, 0, 0)
        };
        ruler.Children.Add(new Rectangle { Width = 14, Height = 2, Fill = PhosphorBrush });
        ruler.Children.Add(new Rectangle { Width = 6, Height = 2, Fill = DimWireBrush });
        ruler.Children.Add(new Rectangle { Width = 3, Height = 2, Fill = PhosphorBrush });
        ruler.Children.Add(new Rectangle { Width = 3, Height = 2, Fill = DimWireBrush });

        root.Children.Add(edgeTicks);
        root.Children.Add(cornerDots);
        root.Children.Add(outerWire);
        root.Children.Add(corners);
        root.Children.Add(ruler);

        root.SizeChanged += (_, e) =>
        {
            var w = Math.Floor(e.NewSize.Width);
            var h = Math.Floor(e.NewSize.Height);
            if (w < 24 || h < 24) return;
            edgeTicks.Data = BuildPerimeterTicks(w, h, compact);
            cornerDots.Data = BuildCornerMatrix(w, h, compact);
            corners.Data = BuildCornerBrackets(w, h, compact ? 8 : 11, inset: 0.8);
        };
        return root;
    }

    /// <summary>终端卡片角标：绿色亮块 + 细线。</summary>
    internal static StackPanel CreateCardMarker()
    {
        var marker = new StackPanel
        {
            Name = "RetroCrtCardMarker",
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -5, 0, 0),
            IsHitTestVisible = false
        };
        marker.Children.Add(new Rectangle { Width = 8, Height = 2, Fill = DimWireBrush });
        marker.Children.Add(new Rectangle { Width = 4, Height = 2, Fill = PhosphorBrush });
        return marker;
    }

    /// <summary>终端专属选框：四角落双线 `[ ]` 准星 + 左侧高亮终端游标条。</summary>
    internal static Canvas CreateFocusOverlay()
    {
        var host = new Canvas { IsHitTestVisible = false };
        var brackets = new Path
        {
            Stroke = PhosphorBrush,
            StrokeThickness = 2.0,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var leftCaret = new Rectangle
        {
            Width = 3,
            Fill = PhosphorBrush
        };
        host.Children.Add(brackets);
        host.Children.Add(leftCaret);
        return host;
    }

    internal static void PositionFocusOverlay(Canvas host, double width, double height)
    {
        if (host.Children.Count < 2) return;
        var brackets = (Path)host.Children[0];
        var leftCaret = (Rectangle)host.Children[1];

        var arm = Math.Clamp(Math.Min(width, height) * 0.24, 7, 16);
        brackets.Data = BuildCornerBrackets(width + 4, height + 4, arm, inset: 0);
        Canvas.SetLeft(brackets, -2);
        Canvas.SetTop(brackets, -2);

        leftCaret.Height = Math.Max(8, Math.Min(height - 10, 22));
        Canvas.SetLeft(leftCaret, 2);
        Canvas.SetTop(leftCaret, (height - leftCaret.Height) / 2);
    }

    internal static void StyleContent(UIElement element)
    {
        if (element is FontIcon icon && icon.Foreground is SolidColorBrush { Color: { R: >= 200, G: >= 200, B: >= 200 } } glyph)
            icon.Foreground = new SolidColorBrush(Color.FromArgb(glyph.Color.A, Phosphor.R, Phosphor.G, Phosphor.B));
        else if (element is TextBlock text)
        {
            text.FontFamily = MonoFont;
            if (text.Foreground is SolidColorBrush { Color: { R: >= 200, G: >= 200, B: >= 200 } } ink)
                text.Foreground = new SolidColorBrush(Color.FromArgb(ink.Color.A, Ink.R, Ink.G, Ink.B));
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

    private static GeometryGroup BuildPerimeterTicks(double width, double height, bool compact)
    {
        var group = new GeometryGroup();
        var step = compact ? 18.0 : 22.0;
        var margin = compact ? 18.0 : 24.0;
        // 左右最外缘细微示波刻度（紧贴 1px 外框内侧，绝不侵入正文阅读区）
        for (var y = margin; y < height - margin; y += step)
        {
            var len = ((int)(y / step) % 4 == 0) ? 4.5 : 2.5;
            group.Children.Add(new RectangleGeometry { Rect = new Rect(1, y, len, 1) });
            group.Children.Add(new RectangleGeometry { Rect = new Rect(width - 1 - len, y, len, 1) });
        }
        // 底部外缘中心细微状态标尺
        var barW = Math.Min(96.0, width * 0.24);
        var startX = Math.Floor((width - barW) / 2);
        for (var x = startX; x < startX + barW; x += 8)
            group.Children.Add(new RectangleGeometry { Rect = new Rect(x, height - 3, 4, 1.5) });
        return group;
    }

    private static GeometryGroup BuildCornerMatrix(double width, double height, bool compact)
    {
        var group = new GeometryGroup();
        var cols = compact ? 3 : 4;
        var rows = 2;
        const double gap = 5;
        // 右上角与左下角极轻微点阵标记（严格贴边）
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                group.Children.Add(new RectangleGeometry { Rect = new Rect(width - 10 - c * gap, 5 + r * gap, 1.8, 1.8) });
                group.Children.Add(new RectangleGeometry { Rect = new Rect(6 + c * gap, height - 7 - r * gap, 1.8, 1.8) });
            }
        }
        return group;
    }

    private static PathGeometry BuildCornerBrackets(double width, double height, double arm, double inset)
    {
        var l = inset;
        var t = inset;
        var r = width - inset;
        var b = height - inset;
        arm = Math.Min(arm, Math.Min(r - l, b - t) * 0.42);
        return new PathGeometry
        {
            Figures =
            {
                Trace(new(l, t + arm), new(l, t), new(l + arm, t)),
                Trace(new(r - arm, t), new(r, t), new(r, t + arm)),
                Trace(new(r, b - arm), new(r, b), new(r - arm, b)),
                Trace(new(l + arm, b), new(l, b), new(l, b - arm))
            }
        };
    }

    private static PathFigure Trace(Point first, params Point[] rest)
    {
        var f = new PathFigure { StartPoint = first, IsClosed = false, IsFilled = false };
        foreach (var p in rest) f.Segments.Add(new LineSegment { Point = p });
        return f;
    }

    private sealed class CrtTileFace : Grid
    {
        private readonly Border _frame;
        private readonly Path _corners;
        private readonly SolidColorBrush _cornerBrush = new(Phosphor);

        internal CrtTileFace(Brush background, UIElement content, Thickness padding)
        {
            _corners = new Path { Stroke = _cornerBrush, StrokeThickness = 1.5, IsHitTestVisible = false };
            var statusPip = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 5, 0),
                IsHitTestVisible = false,
                Children =
                {
                    new Rectangle { Width = 5, Height = 1.5, Fill = DimWireBrush },
                    new Rectangle { Width = 2.5, Height = 1.5, Fill = PhosphorBrush }
                }
            };

            var inner = new Grid();
            inner.Children.Add(new Border { Padding = padding, Child = content });
            inner.Children.Add(statusPip);
            inner.Children.Add(_corners);

            _frame = new Border
            {
                Background = background,
                BorderBrush = WireBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(0),
                Child = inner
            };
            Children.Add(_frame);

            SizeChanged += (_, e) =>
            {
                var w = Math.Floor(e.NewSize.Width);
                var h = Math.Floor(e.NewSize.Height);
                if (w < 16 || h < 16) return;
                _corners.Data = BuildCornerBrackets(w - 2, h - 2, Math.Clamp(Math.Min(w, h) * 0.22, 5, 10), inset: 1);
            };
        }

        internal void SetOutline(Color color, double thickness)
        {
            var focused = thickness > 1.4;
            _frame.BorderBrush = focused ? new SolidColorBrush(color) : WireBrush;
            _frame.BorderThickness = new Thickness(focused ? 2 : 1);
            _cornerBrush.Color = focused ? AlertAmber : Phosphor;
            _corners.StrokeThickness = focused ? 2.0 : 1.5;
        }
    }
}
