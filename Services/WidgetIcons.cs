using GameLocker.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace GameLocker.Services;

/// <summary>
/// 全套小组件专属 24×24 精细矢量图标库：
/// 统一圆头线性几何语言（与小黄鸭 / 小猫咪同源），所有 22 款小组件一一对应、绝不重复，
/// 自动继承当前磁贴与主题的前景色，在 18px~58px 任意尺寸下锐利无锯齿。
/// </summary>
internal static class WidgetIcons
{
    internal static UIElement Create(WidgetKind kind, double size, Brush brush)
    {
        if (kind == WidgetKind.ScreenTranslate)
            return BuildScreenTranslate(size, brush);

        var canvas = new Canvas { Width = 24, Height = 24 };
        switch (kind)
        {
            case WidgetKind.Music:
                DrawMusic(canvas, brush);
                break;
            case WidgetKind.Weather:
                DrawWeather(canvas, brush);
                break;
            case WidgetKind.System:
                DrawSystem(canvas, brush);
                break;
            case WidgetKind.Performance:
                DrawPerformance(canvas, brush);
                break;
            case WidgetKind.Monitor:
                DrawMonitor(canvas, brush);
                break;
            case WidgetKind.DownloadMode:
                DrawDownloadMode(canvas, brush);
                break;
            case WidgetKind.Trainer:
                DrawTrainer(canvas, brush);
                break;
            case WidgetKind.Backup:
                DrawBackup(canvas, brush);
                break;
            case WidgetKind.OptiScaler:
                DrawOptiScaler(canvas, brush);
                break;
            case WidgetKind.LosslessScaling:
                DrawLosslessDuck(canvas, brush);
                break;
            case WidgetKind.Photos:
                DrawPhotos(canvas, brush);
                break;
            case WidgetKind.Wallpaper:
                DrawWallpaper(canvas, brush);
                break;
            case WidgetKind.Mapping:
                DrawMapping(canvas, brush);
                break;
            case WidgetKind.GamepadMap:
                DrawGamepadMap(canvas, brush);
                break;
            case WidgetKind.Foreground:
                DrawForeground(canvas, brush);
                break;
            case WidgetKind.Clash:
                DrawClashCat(canvas, brush);
                break;
            case WidgetKind.FileTransfer:
                DrawFileTransfer(canvas, brush);
                break;
            case WidgetKind.Keyboard:
                DrawKeyboard(canvas, brush);
                break;
            case WidgetKind.RecycleBin:
                DrawRecycleBin(canvas, brush);
                break;
            case WidgetKind.SystemOptimizer:
                DrawSystemOptimizer(canvas, brush);
                break;
            case WidgetKind.Power:
                DrawPower(canvas, brush);
                break;
            case WidgetKind.Settings:
            default:
                DrawSettings(canvas, brush);
                break;
        }

        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = canvas
        };
    }

    private static Microsoft.UI.Xaml.Shapes.Path Stroke(string data, Brush brush, double thickness = 1.75) => new()
    {
        Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data),
        Stroke = brush,
        StrokeThickness = thickness,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        IsHitTestVisible = false
    };

    private static Microsoft.UI.Xaml.Shapes.Path Fill(string data, Brush brush) => new()
    {
        Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data),
        Fill = brush,
        IsHitTestVisible = false
    };

    private static void AddDot(Canvas canvas, double cx, double cy, double r, Brush brush)
    {
        var dot = new Ellipse { Width = r * 2, Height = r * 2, Fill = brush, IsHitTestVisible = false };
        Canvas.SetLeft(dot, cx - r);
        Canvas.SetTop(dot, cy - r);
        canvas.Children.Add(dot);
    }

    private static void AddRing(Canvas canvas, double cx, double cy, double r, Brush brush, double thickness = 1.75)
    {
        var ring = new Ellipse
        {
            Width = r * 2,
            Height = r * 2,
            Stroke = brush,
            StrokeThickness = thickness,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(ring, cx - r);
        Canvas.SetTop(ring, cy - r);
        canvas.Children.Add(ring);
    }

    // 1. 音乐控制器：黑胶唱片弧纹 + 双连八分音符
    private static void DrawMusic(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M10.8,20.2 A8.4,8.4 0 1,1 19.6,8.4", b));
        c.Children.Add(Stroke("M7.4,12.0 A4.6,4.6 0 0,1 12.0,7.4", b, 1.45));
        c.Children.Add(Stroke("M14.2,17.8 V10.2 L20.2,8.8 V16.2", b));
        AddDot(c, 12.6, 18.2, 2.0, b);
        AddDot(c, 18.6, 16.6, 2.0, b);
    }

    // 2. 天气：云朵 + 右上跃出暖阳与短芒
    private static void DrawWeather(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M13.6,8.4 A3.2,3.2 0 1,1 19.1,11.2", b, 1.65));
        c.Children.Add(Stroke("M16.4,3.2 V4.5 M20.6,5.1 L19.6,6.1 M21.6,9.2 H20.3 M12.4,5.1 L13.4,6.1", b, 1.5));
        c.Children.Add(Stroke("M6.6,19.4 H16.4 C18.5,19.4 20.1,17.9 20.1,16.0 C20.1,14.2 18.7,12.8 16.9,12.7 C16.4,10.2 14.2,8.4 11.5,8.4 C8.7,8.4 6.4,10.5 6.3,13.2 C4.4,13.5 3.1,15.0 3.1,16.8 C3.1,18.3 4.6,19.4 6.6,19.4 Z", b));
    }

    // 3. 系统：三排精控滑杆（与设置齿轮彻底区分）
    private static void DrawSystem(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M3.4,6.2 H7.6 M12.0,6.2 H20.6", b));
        AddRing(c, 9.8, 6.2, 2.1, b);
        c.Children.Add(Stroke("M3.4,12.0 H13.6 M18.0,12.0 H20.6", b));
        AddRing(c, 15.8, 12.0, 2.1, b);
        c.Children.Add(Stroke("M3.4,17.8 H6.2 M10.6,17.8 H20.6", b));
        AddRing(c, 8.4, 17.8, 2.1, b);
    }

    // 4. 性能控制：涡轮转速仪表盘 + 高能闪电
    private static void DrawPerformance(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M4.4,17.0 A9.0,9.0 0 1,1 19.6,17.0", b));
        c.Children.Add(Stroke("M6.6,9.8 L7.9,10.5 M12.0,5.6 V7.1 M17.4,9.8 L16.1,10.5", b, 1.5));
        c.Children.Add(Stroke("M12.0,13.2 L16.5,8.8", b, 1.8));
        AddDot(c, 12.0, 13.2, 1.4, b);
        c.Children.Add(Fill("M12.7,15.8 L10.2,19.3 H12.1 L11.3,22.2 L14.2,18.4 H12.2 Z", b));
    }

    // 5. 性能监控：宽屏 HUD 框 + 实时帧率心电脉搏折线
    private static void DrawMonitor(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M4.0,4.8 H20.0 A1.8,1.8 0 0,1 21.8,6.6 V15.8 A1.8,1.8 0 0,1 20.0,17.6 H4.0 A1.8,1.8 0 0,1 2.2,15.8 V6.6 A1.8,1.8 0 0,1 4.0,4.8 Z", b));
        c.Children.Add(Stroke("M4.6,11.8 H7.8 L9.6,8.0 L12.0,14.8 L14.2,9.8 L15.8,11.8 H19.4", b, 1.7));
        c.Children.Add(Stroke("M8.8,20.4 H15.2", b));
    }

    // 6. 下载模式：熄屏弯月 + 向下下载箭头入槽
    private static void DrawDownloadMode(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M18.0,3.4 A3.8,3.8 0 1,0 21.0,8.8 A2.9,2.9 0 0,1 18.0,3.4 Z", b, 1.55));
        c.Children.Add(Stroke("M10.4,5.4 V15.0 M7.0,11.8 L10.4,15.3 L13.8,11.8", b));
        c.Children.Add(Stroke("M4.0,16.4 V18.6 A1.6,1.6 0 0,0 5.6,20.2 H15.6 A1.6,1.6 0 0,0 17.2,18.6 V16.4", b));
    }

    // 7. 修改器：经典斜向开口扳手 + 左上魔力星芒 ✦（直观表达游戏修改与数值调校）
    private static void DrawTrainer(Canvas c, Brush b)
    {
        // 斜向开口扳手（右上开口钳口 + 圆头手柄）
        c.Children.Add(Stroke(
            "M17.6,3.4 L14.8,6.2 L17.8,9.2 L20.6,6.4 A4.9,4.9 0 0,1 13.7,12.4 L6.8,19.3 A1.65,1.65 0 0,1 4.5,17.0 L11.4,10.1 A4.9,4.9 0 0,1 17.6,3.4 Z",
            b, 1.65));
        // 左上四芒魔力星（代表修改/强化）
        c.Children.Add(Fill("M6.4,3.4 L7.1,5.5 L9.2,6.2 L7.1,6.9 L6.4,9.0 L5.7,6.9 L3.6,6.2 L5.7,5.5 Z", b));
        // 右下辅助微星点缀平衡构图
        c.Children.Add(Fill("M18.2,15.6 L18.7,17.0 L20.1,17.5 L18.7,18.0 L18.2,19.4 L17.7,18.0 L16.3,17.5 L17.7,17.0 Z", b));
    }

    // 8. 游戏存档：经典存档磁盘 + 向上云端备份箭头
    private static void DrawBackup(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M5.6,3.5 H16.2 L19.8,7.1 V18.8 A1.7,1.7 0 0,1 18.1,20.5 H5.9 A1.7,1.7 0 0,1 4.2,18.8 V5.2 A1.7,1.7 0 0,1 5.9,3.5 Z", b));
        c.Children.Add(Stroke("M8.0,3.5 V8.2 H15.0 V3.5", b, 1.55));
        c.Children.Add(Stroke("M7.4,20.5 V13.2 H16.6 V20.5", b, 1.55));
        c.Children.Add(Stroke("M12.0,18.5 V15.2 M10.2,16.9 L12.0,15.1 L13.8,16.9", b, 1.55));
    }

    // 9. OptiScaler：双层错位画幅 + 对角超分放大箭头
    private static void DrawOptiScaler(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M4.6,11.6 H11.2 A1.2,1.2 0 0,1 12.4,12.8 V19.4 A1.2,1.2 0 0,1 11.2,20.6 H4.6 A1.2,1.2 0 0,1 3.4,19.4 V12.8 A1.2,1.2 0 0,1 4.6,11.6 Z", b, 1.55));
        c.Children.Add(Stroke("M9.4,3.6 H19.2 A1.5,1.5 0 0,1 20.7,5.1 V14.9 A1.5,1.5 0 0,1 19.2,16.4 H15.0", b));
        c.Children.Add(Stroke("M7.9,8.8 V5.1 A1.5,1.5 0 0,1 9.4,3.6", b));
        c.Children.Add(Stroke("M11.8,12.2 L17.4,6.6 M13.8,6.6 H17.4 V10.2", b, 1.75));
    }

    // 10. 小黄鸭（Lossless Scaling）：标志性极简线条橡皮鸭
    private static void DrawLosslessDuck(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M5.4,9.9 C3.2,11.0 2.4,13.2 2.6,15.2 C2.9,18.4 5.8,20.6 9.8,20.6 C13.4,20.6 16.6,19.3 18.9,16.9 C20.3,15.5 21.6,13.8 21.7,12.0 C21.8,10.6 20.7,9.8 19.6,10.2 C17.8,10.8 15.2,10.6 12.8,10.5 C10.4,10.4 7.6,10.0 5.4,9.9 Z", b, 1.7));
        c.Children.Add(Stroke("M7.8,12.8 C10.0,12.4 12.6,13.0 14.4,14.4 C15.7,15.5 16.3,16.6 15.9,17.4 C15.5,18.1 14.3,18.0 13.3,17.5 C11.3,16.5 9.2,14.7 7.8,12.8 Z", b, 1.7));
        c.Children.Add(Stroke("M5.7,9.8 A3.4,3.4 0 1,1 10.7,9.8", b, 1.7));
        c.Children.Add(Stroke("M5.2,6.2 L2.4,6.8 L5.2,7.4", b, 1.7));
        AddDot(c, 7.0, 6.4, 0.85, b);
    }

    // 11. 图片组：双层错落相片叠帧 + 山峰与太阳
    private static void DrawPhotos(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M7.4,6.8 L8.4,3.8 L20.8,6.6 L19.4,13.6", b, 1.55));
        c.Children.Add(Stroke("M4.2,7.2 H16.6 A1.5,1.5 0 0,1 18.1,8.7 V18.7 A1.5,1.5 0 0,1 16.6,20.2 H4.2 A1.5,1.5 0 0,1 2.7,18.7 V8.7 A1.5,1.5 0 0,1 4.2,7.2 Z", b));
        c.Children.Add(Stroke("M3.2,17.4 L7.4,13.2 L10.8,16.2 L13.4,13.8 L17.6,17.6", b, 1.55));
        AddDot(c, 14.0, 10.7, 1.25, b);
    }

    // 12. 壁纸：宽屏显示器画框 + 极光流动波浪 + 星芒（与堆叠相册图片组完全区分）
    private static void DrawWallpaper(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M4.0,4.4 H20.0 A1.6,1.6 0 0,1 21.6,6.0 V15.8 A1.6,1.6 0 0,1 20.0,17.4 H4.0 A1.6,1.6 0 0,1 2.4,15.8 V6.0 A1.6,1.6 0 0,1 4.0,4.4 Z", b));
        c.Children.Add(Stroke("M3.0,14.2 C6.8,10.2 11.0,15.2 15.0,11.6 C17.2,9.6 19.6,10.8 21.0,12.2", b, 1.55));
        c.Children.Add(Fill("M8.2,6.8 L8.8,8.5 L10.5,9.1 L8.8,9.7 L8.2,11.4 L7.6,9.7 L5.9,9.1 L7.6,8.5 Z", b));
        c.Children.Add(Stroke("M12.0,17.4 V20.2 M8.4,20.2 H15.6", b));
    }

    // 13. 磁贴映射：立体单颗机械键帽 + 中央快捷映射折返箭头
    private static void DrawMapping(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M5.4,3.8 H18.6 A1.8,1.8 0 0,1 20.4,5.6 V18.4 A1.8,1.8 0 0,1 18.6,20.2 H5.4 A1.8,1.8 0 0,1 3.6,18.4 V5.6 A1.8,1.8 0 0,1 5.4,3.8 Z", b));
        c.Children.Add(Stroke("M6.4,17.4 H17.6", b, 1.35));
        c.Children.Add(Stroke("M8.4,13.6 V10.8 A2.0,2.0 0 0,1 10.4,8.8 H15.6 M13.4,6.7 L15.7,8.8 L13.4,10.9", b, 1.65));
    }

    // 14. 手柄映射：双握把人体工学游戏手柄 + 十字键与功能键
    private static void DrawGamepadMap(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M6.8,7.0 H17.2 C19.5,7.0 21.0,8.8 21.3,11.5 L21.7,15.5 C21.9,17.5 20.4,19.0 18.7,18.5 C17.4,18.2 16.5,17.0 15.5,15.6 H8.5 C7.5,17.0 6.6,18.2 5.3,18.5 C3.6,19.0 2.1,17.5 2.3,15.5 L2.7,11.5 C3.0,8.8 4.5,7.0 6.8,7.0 Z", b));
        c.Children.Add(Stroke("M7.6,9.7 V13.5 M5.7,11.6 H9.5", b, 1.65));
        AddDot(c, 15.4, 10.6, 1.05, b);
        AddDot(c, 17.6, 12.4, 1.05, b);
    }

    // 15. 前台应用：前景应用窗口框 + 中央挂起暂停双竖条 ||（直观表达监测与一键冻结挂起）
    private static void DrawForeground(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M4.2,4.2 H19.8 A1.6,1.6 0 0,1 21.4,5.8 V18.2 A1.6,1.6 0 0,1 19.8,19.8 H4.2 A1.6,1.6 0 0,1 2.6,18.2 V5.8 A1.6,1.6 0 0,1 4.2,4.2 Z", b));
        c.Children.Add(Stroke("M2.8,8.4 H21.2", b, 1.5));
        AddDot(c, 5.4, 6.3, 0.85, b);
        AddDot(c, 8.0, 6.3, 0.85, b);
        c.Children.Add(Stroke("M9.8,11.5 V16.7 M14.2,11.5 V16.7", b, 2.0));
    }

    // 16. 屏幕翻译：中/英「文 → A」双语卡叠加图标
    private static UIElement BuildScreenTranslate(double size, Brush brush)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(Stroke("M4.2,3.4 H12.6 A1.4,1.4 0 0,1 14.0,4.8 V13.2 A1.4,1.4 0 0,1 12.6,14.6 H4.2 A1.4,1.4 0 0,1 2.8,13.2 V4.8 A1.4,1.4 0 0,1 4.2,3.4 Z", brush, 1.6));
        canvas.Children.Add(Stroke("M11.6,10.2 H19.8 A1.4,1.4 0 0,1 21.2,11.6 V19.2 A1.4,1.4 0 0,1 19.8,20.6 H11.6 A1.4,1.4 0 0,1 10.2,19.2 V11.6 A1.4,1.4 0 0,1 11.6,10.2 Z", brush, 1.6));
        // 左上「文」极简笔画
        canvas.Children.Add(Stroke("M8.4,5.6 V6.6 M5.6,7.4 H11.2 M9.8,7.4 C9.3,9.6 7.8,11.2 5.8,12.2 M7.0,8.2 C7.8,9.8 9.2,11.2 11.0,12.1", brush, 1.45));
        // 右下「A」极简笔画
        canvas.Children.Add(Stroke("M13.2,18.4 L15.7,12.4 L18.2,18.4 M14.1,16.5 H17.3", brush, 1.5));

        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = canvas
        };
    }

    // 17. Clash（小猫咪）：标志性坐姿猫轮廓剪影
    private static void DrawClashCat(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M9.4,3.1 C7.6,4.8 5.8,6.8 5.4,8.8 C4.8,11.2 4.7,14.6 5.0,17.2 C5.2,19.2 5.5,20.5 5.9,21.2 L10.8,21.2 C13.8,21.2 16.4,21.0 17.6,19.5 C18.9,17.9 19.4,15.6 19.0,13.6 C18.4,11.3 17.0,9.7 15.4,8.9 C15.0,7.0 14.5,5.2 13.9,3.2 L12.1,5.9 C11.5,5.6 10.9,5.6 10.4,6.0 Z", b, 1.7));
        c.Children.Add(Stroke("M18.9,17.8 C21.0,18.2 22.4,19.4 22.2,20.5 C22.0,21.5 20.6,21.9 19.2,21.3", b, 1.7));
        c.Children.Add(Stroke("M6.9,14.4 C6.7,17.0 6.7,19.2 6.9,20.9", b, 1.7));
    }

    // 18. 文件传输：双向高速局域网互传流向箭头 + 数据节点
    private static void DrawFileTransfer(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M7.6,8.2 H19.6 M16.0,4.6 L19.8,8.2 L16.0,11.8", b));
        AddDot(c, 4.4, 8.2, 1.2, b);
        c.Children.Add(Stroke("M16.4,15.8 H4.4 M8.0,12.2 L4.2,15.8 L8.0,19.4", b));
        AddDot(c, 19.6, 15.8, 1.2, b);
    }

    // 19. 屏幕键盘：多键位横排软键盘 + 空格条（与单键帽磁贴映射完全区分）
    private static void DrawKeyboard(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M4.0,5.6 H20.0 A1.6,1.6 0 0,1 21.6,7.2 V16.8 A1.6,1.6 0 0,1 20.0,18.4 H4.0 A1.6,1.6 0 0,1 2.4,16.8 V7.2 A1.6,1.6 0 0,1 4.0,5.6 Z", b));
        c.Children.Add(Stroke("M5.6,9.2 H7.0 M9.4,9.2 H10.8 M13.2,9.2 H14.6 M17.0,9.2 H18.4", b, 1.75));
        c.Children.Add(Stroke("M5.6,12.4 H7.0 M9.4,12.4 H10.8 M13.2,12.4 H14.6 M17.0,12.4 H18.4", b, 1.75));
        c.Children.Add(Stroke("M7.6,15.6 H16.4", b, 1.75));
    }

    // 20. 回收站：带提手盖板与双筋条的精简回收桶
    private static void DrawRecycleBin(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M4.4,6.4 H19.6 M9.2,6.4 V4.8 A1.1,1.1 0 0,1 10.3,3.7 H13.7 A1.1,1.1 0 0,1 14.8,4.8 V6.4", b));
        c.Children.Add(Stroke("M6.2,6.4 L7.2,19.0 A1.5,1.5 0 0,0 8.7,20.4 H15.3 A1.5,1.5 0 0,0 16.8,19.0 L17.8,6.4", b));
        c.Children.Add(Stroke("M10.2,10.2 V16.6 M13.8,10.2 V16.6", b, 1.6));
    }

    // 21. 电源：经典上开口电源环 + 顶针
    private static void DrawPower(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M7.6,6.4 A7.4,7.4 0 1,0 16.4,6.4", b, 1.9));
        c.Children.Add(Stroke("M12.0,3.2 V11.4", b, 1.9));
    }

    // 22. 设置：精密六齿工业齿轮（与系统滑杆区分）
    private static void DrawSettings(Canvas c, Brush b)
    {
        AddRing(c, 12.0, 12.0, 2.8, b, 1.7);
        c.Children.Add(Stroke("M10.4,3.4 H13.6 L14.2,5.6 C14.9,5.8 15.6,6.2 16.2,6.7 L18.3,6.0 L19.9,8.8 L18.2,10.3 C18.3,11.1 18.3,12.9 18.2,13.7 L19.9,15.2 L18.3,18.0 L16.2,17.3 C15.6,17.8 14.9,18.2 14.2,18.4 L13.6,20.6 H10.4 L9.8,18.4 C9.1,18.2 8.4,17.8 7.8,17.3 L5.7,18.0 L4.1,15.2 L5.8,13.7 C5.7,12.9 5.7,11.1 5.8,10.3 L4.1,8.8 L5.7,6.0 L7.8,6.7 C8.4,6.2 9.1,5.8 9.8,5.6 Z", b, 1.6));
    }

    // 23. 系统优化：护盾轮廓 + 内部脉冲提速折线（兼顾系统清理与性能加速语义，与其它 22 款图标零重叠）
    private static void DrawSystemOptimizer(Canvas c, Brush b)
    {
        c.Children.Add(Stroke("M12.0,3.0 L19.2,5.8 V11.4 C19.2,16.1 16.2,19.4 12.0,21.1 C7.8,19.4 4.8,16.1 4.8,11.4 V5.8 Z", b, 1.75));
        c.Children.Add(Stroke("M12.8,7.4 L9.2,12.4 H12.2 L11.2,16.6 L14.8,11.6 H11.8 Z", b, 1.55));
    }
}
