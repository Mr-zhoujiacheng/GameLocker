using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

/// <summary>
/// 漫绘波普（Neo-Brutalist Comic Pop）专属视觉引擎：
/// 粗黑墨线描边 + 实体硬偏移投影（+3.5px）+ 波普三原色角标 + 网点装饰。
/// </summary>
internal static class PopComicVisuals
{
    internal static readonly Color Ink = Color.FromArgb(255, 20, 20, 24);
    internal static readonly Color MutedInk = Color.FromArgb(255, 74, 70, 62);
    internal static readonly Color Paper = Color.FromArgb(255, 250, 243, 223);
    internal static readonly Color CardWhite = Color.FromArgb(255, 255, 253, 247);
    internal static readonly Color PopRed = Color.FromArgb(255, 255, 59, 48);
    internal static readonly Color PopYellow = Color.FromArgb(255, 255, 212, 38);
    internal static readonly Color PopBlue = Color.FromArgb(255, 29, 107, 255);

    private static readonly SolidColorBrush InkBrush = new(Ink);
    private static readonly SolidColorBrush RedBrush = new(PopRed);
    private static readonly SolidColorBrush YellowBrush = new(PopYellow);
    private static readonly SolidColorBrush BlueBrush = new(PopBlue);
    private static readonly SolidColorBrush HalftoneBrush = new(Color.FromArgb(0x2E, 20, 20, 24));
    internal static readonly FontFamily TitleFont = new("Bahnschrift, Microsoft YaHei UI, Segoe UI");

    /// <summary>将标准磁贴改造成带硬偏移黑影 + 粗黑墨线 + 角落网点的漫画波普贴纸。</summary>
    internal static void MountTile(Border tile)
    {
        if (tile is not { Background: { } faceBrush, Child: { } content }) return;
        var padding = tile.Padding;
        tile.Child = null;
        tile.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        tile.BorderThickness = new Thickness(0);
        tile.Padding = new Thickness(0);
        tile.CornerRadius = new CornerRadius(0);
        tile.Child = new ComicTileFace(faceBrush, content, padding);
    }

    internal static bool HasFace(Border tile) => tile.Child is ComicTileFace;

    internal static void SetTileOutline(Border tile, Color color, double thickness)
    {
        if (tile.Child is ComicTileFace face)
            face.SetOutline(color, thickness);
    }

    /// <summary>整窗 / 弹窗外框：粗黑漫画画格边贴齐窗口边缘（零外部留白）+ 左上波普三色色块 + 右下网点装饰。</summary>
    internal static Grid CreateFrame(Thickness margin, bool compact = false, double cornerRadius = 0)
    {
        var root = new Grid { IsHitTestVisible = false, Margin = margin };

        // 主粗黑漫画边框（直接作为窗口最外缘）
        root.Children.Add(new Border
        {
            BorderBrush = InkBrush,
            BorderThickness = new Thickness(compact ? 2 : 2.5),
            CornerRadius = new CornerRadius(cornerRadius)
        });

        // 顶部波普三原色色带（红 / 黄 / 蓝）
        var stripLeft = cornerRadius > 0 ? Math.Max(12, cornerRadius + 4) : (compact ? 8 : 10);
        var strip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(stripLeft, compact ? 2 : 2.5, 0, 0)
        };
        strip.Children.Add(new Border { Width = compact ? 24 : 34, Height = 5, Background = PopRedBrush(), BorderBrush = InkBrush, BorderThickness = new Thickness(1) });
        strip.Children.Add(new Border { Width = compact ? 16 : 22, Height = 5, Background = YellowBrush, BorderBrush = InkBrush, BorderThickness = new Thickness(1) });
        strip.Children.Add(new Border { Width = compact ? 10 : 14, Height = 5, Background = BlueBrush, BorderBrush = InkBrush, BorderThickness = new Thickness(1) });
        root.Children.Add(strip);

        // 右下角漫画网点阵列
        var dotInset = cornerRadius > 0 ? Math.Max(8, cornerRadius + 2) : 6;
        var dots = new Path
        {
            Fill = HalftoneBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, dotInset, 6),
            Data = BuildHalftoneDots(compact ? 3 : 4, compact ? 2 : 3, 5.5, 1.4)
        };
        root.Children.Add(dots);

        return root;

        static SolidColorBrush PopRedBrush() => RedBrush;
    }

    /// <summary>漫画卡片角标：卡片右上角一小块黄黑斜切漫画标签。</summary>
    internal static Border CreateCardTag() => new()
    {
        Name = "PopComicCardTag",
        Width = 14,
        Height = 5,
        Background = YellowBrush,
        BorderBrush = InkBrush,
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, -5, 2, 0),
        IsHitTestVisible = false
    };

    /// <summary>自定义波普粗黑+亮红+明黄硬核选框。</summary>
    internal static Canvas CreateFocusOverlay()
    {
        var host = new Canvas { IsHitTestVisible = false };
        var shadow = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = InkBrush,
            BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(4)
        };
        var main = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = RedBrush,
            BorderThickness = new Thickness(2.5),
            CornerRadius = new CornerRadius(4)
        };
        var badge = new Border
        {
            Width = 10,
            Height = 10,
            Background = YellowBrush,
            BorderBrush = InkBrush,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(1)
        };
        host.Children.Add(shadow);
        host.Children.Add(main);
        host.Children.Add(badge);
        return host;
    }

    internal static void PositionFocusOverlay(Canvas host, double width, double height)
    {
        if (host.Children.Count < 3) return;
        var shadow = (Border)host.Children[0];
        var main = (Border)host.Children[1];
        var badge = (Border)host.Children[2];

        shadow.Width = width + 4;
        shadow.Height = height + 4;
        Canvas.SetLeft(shadow, 1);
        Canvas.SetTop(shadow, 1);

        main.Width = width + 4;
        main.Height = height + 4;
        Canvas.SetLeft(main, -2);
        Canvas.SetTop(main, -2);

        Canvas.SetLeft(badge, width - 6);
        Canvas.SetTop(badge, -6);
    }

    private static GeometryGroup BuildHalftoneDots(int cols, int rows, double step, double radius)
    {
        var group = new GeometryGroup();
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                if (r == 0 && c == 0) continue; // 三角渐变网点更像漫画印刷
                group.Children.Add(new EllipseGeometry
                {
                    Center = new Point(c * step + radius, r * step + radius),
                    RadiusX = radius,
                    RadiusY = radius
                });
            }
        }
        return group;
    }

    private sealed class ComicTileFace : Grid
    {
        private readonly Border _face;
        private readonly Border _shadow;

        internal ComicTileFace(Brush background, UIElement content, Thickness padding)
        {
            // 硬偏移实体黑影（收在磁贴自身尺寸内，不裁切、不压到相邻磁贴）
            _shadow = new Border
            {
                Background = InkBrush,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(4, 4, 0, 0),
                IsHitTestVisible = false
            };

            var faceGrid = new Grid();
            faceGrid.Children.Add(new Path
            {
                Fill = HalftoneBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 5, 5, 0),
                IsHitTestVisible = false,
                Data = BuildHalftoneDots(3, 2, 4.5, 1.1)
            });
            faceGrid.Children.Add(new Border
            {
                Padding = padding,
                Child = content
            });

            _face = new Border
            {
                Background = background,
                BorderBrush = InkBrush,
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 4, 4),
                Child = faceGrid
            };

            Children.Add(_shadow);
            Children.Add(_face);
        }

        internal void SetOutline(Color color, double thickness)
        {
            var focused = thickness > 1.4;
            _face.BorderBrush = focused ? new SolidColorBrush(color) : InkBrush;
            _face.BorderThickness = new Thickness(focused ? 2.8 : 2);
            _shadow.Background = focused ? YellowBrush : InkBrush;
        }
    }
}
