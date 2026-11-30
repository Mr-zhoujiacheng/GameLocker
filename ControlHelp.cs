using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

internal static class ControlHelp
{
    private sealed record Callout(string Button, string Action, string Touch, int Left, int Top, Point[] Line);

    // 引线端点对应 400 × 271 底图上的按键中心，坐标相对于整张画布。
    private static readonly Callout[] Callouts =
    [
        new("LT", "上一副页", "右划", 0, 30, [new(136, 51), new(184, 51), new(231, 74)]),
        new("LB", "翻页 / 切歌 / 切图", "下划 / 点上一曲", 0, 100, [new(136, 121), new(184, 121), new(228, 106)]),
        new("左摇杆 / L3", "移动 / 按下进编辑", "点按 / 长按设置", 0, 170, [new(136, 191), new(190, 191), new(231, 175)]),
        new("方向键", "移动光标", "点按目标", 0, 240, [new(136, 261), new(225, 261), new(287, 240)]),
        new("RT", "下一副页", "左划", 552, 30, [new(544, 51), new(496, 51), new(451, 74)]),
        new("RB", "翻页 / 切歌 / 切图", "上划 / 点下一曲", 552, 94, [new(544, 115), new(495, 115), new(453, 106)]),
        new("Y", "最小化 / 关闭", "长按磁贴", 552, 158, [new(544, 179), new(491, 179), new(452, 153)]),
        new("B", "返回 / 收起", "下划 / 划向边缘", 552, 222, [new(544, 243), new(509, 243), new(479, 177)]),
        new("A", "确认 / 启动", "点按条目", 552, 286, [new(544, 307), new(488, 307), new(452, 204)]),
        new("X", "添加新条目", "拖入文件", 552, 350, [new(544, 371), new(425, 371), new(425, 177)]),
        new("View", "打开设置", "点设置磁贴", 215, 350, [new(305, 347), new(307, 175)]),
        new("R3", "编辑当前条目", "双击磁贴", 365, 350, [new(394, 347), new(393, 239)]),
    ];

    private sealed record PadButton(string Text, Point Center, int Width, int Height, int Radius, string Color);

    private static readonly PadButton[] Buttons =
    [
        new("LT", new(231, 74), 42, 20, 7, "#B7E6B0"),
        new("RT", new(451, 74), 42, 20, 7, "#B7E6B0"),
        new("LB", new(228, 106), 55, 23, 8, "#B7E6B0"),
        new("RB", new(453, 106), 55, 23, 8, "#B7E6B0"),
        new("L3", new(231, 175), 49, 49, 25, "#D9E3EF"),
        new("R3", new(393, 239), 49, 49, 25, "#D9E3EF"),
        new("↔", new(307, 175), 26, 26, 13, "#D9E3EF"),
        new("☰", new(369, 175), 26, 26, 13, "#D9E3EF"),
        new("Y", new(452, 153), 28, 28, 14, "#FFD47A"),
        new("B", new(479, 177), 28, 28, 14, "#FF9797"),
        new("A", new(452, 204), 28, 28, 14, "#A0E59E"),
        new("X", new(425, 177), 28, 28, 14, "#A2CDFF"),
    ];

    internal static void DrawController(Canvas canvas)
    {
        foreach (var callout in Callouts)
        {
            canvas.Children.Add(CreateCalloutLine(callout.Line));
            var label = CreateCalloutLabel(callout.Button, callout.Action, touch: callout.Touch);
            Canvas.SetLeft(label, callout.Left);
            Canvas.SetTop(label, callout.Top);
            canvas.Children.Add(label);
        }

        DrawDPad(canvas);
        foreach (var button in Buttons)
        {
            var tint = new SolidColorBrush(Color.FromArgb(
                255,
                Convert.ToByte(button.Color.Substring(1, 2), 16),
                Convert.ToByte(button.Color.Substring(3, 2), 16),
                Convert.ToByte(button.Color.Substring(5, 2), 16)));
            var cap = new Border
            {
                Width = button.Width,
                Height = button.Height,
                Background = new SolidColorBrush(Color.FromArgb(255, 30, 39, 51)),
                BorderBrush = tint,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(button.Radius),
                Child = new TextBlock
                {
                    Text = button.Text,
                    Foreground = tint,
                    FontSize = 15,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Canvas.SetLeft(cap, button.Center.X - button.Width / 2.0);
            Canvas.SetTop(cap, button.Center.Y - button.Height / 2.0);
            canvas.Children.Add(cap);
        }
    }

    internal static Polyline CreateCalloutLine(params Point[] points)
    {
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(Color.FromArgb(255, 183, 230, 176)),
            StrokeThickness = 1.5,
            IsHitTestVisible = false,
        };
        foreach (var point in points) line.Points.Add(point);
        return line;
    }

    internal static StackPanel CreateCalloutLabel(string? button, string action, double width = double.NaN,
        TextAlignment alignment = TextAlignment.Left, string? touch = null)
    {
        var accent = new SolidColorBrush(Color.FromArgb(255, 183, 230, 176));
        var label = new StackPanel { Spacing = 1, Width = width, IsHitTestVisible = false };
        if (button is not null)
        {
            label.Children.Add(new TextBlock
            {
                Text = button, Foreground = accent, FontSize = 15, TextAlignment = alignment,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
        }
        label.Children.Add(new TextBlock
        {
            Text = action, Foreground = accent, FontSize = 14, TextAlignment = alignment,
            TextWrapping = double.IsNaN(width) ? TextWrapping.NoWrap : TextWrapping.Wrap,
        });
        if (touch is not null)
        {
            label.Children.Add(new TextBlock
            {
                Text = touch, FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 160, 210, 255)),
            });
        }
        return label;
    }

    private static void DrawDPad(Canvas canvas)
    {
        var cross = new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(255, 30, 39, 51)),
            Stroke = new SolidColorBrush(Color.FromArgb(255, 217, 227, 239)),
            StrokeThickness = 1.5,
            Points =
            {
                new(278, 211), new(296, 211), new(296, 231), new(316, 231),
                new(316, 249), new(296, 249), new(296, 269), new(278, 269),
                new(278, 249), new(258, 249), new(258, 231), new(278, 231),
            },
        };
        canvas.Children.Add(cross);
    }
}
