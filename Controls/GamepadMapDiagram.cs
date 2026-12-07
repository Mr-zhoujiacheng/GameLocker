using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLocker.Controls;

internal sealed class GamepadMapDiagram
{
    private static SolidColorBrush MakeBrush(byte r, byte g, byte b) => MakeBrush(255, r, g, b);
    private static SolidColorBrush MakeBrush(byte a, byte r, byte g, byte b) =>
        new(Windows.UI.Color.FromArgb(a, r, g, b));

    /// <summary>手柄图上的一个可点击热区（对应一个手柄键，既可点击也可用手柄 A 键确认）</summary>
    internal sealed class MapZoneUi
    {
        public GamepadButtons Button;
        public Button Hit = null!;
        public Microsoft.UI.Xaml.Shapes.Shape Visual = null!;
        public TextBlock Label = null!;
        public Windows.Foundation.Point Center;
    }

    private readonly List<MapZoneUi> _mapZones = [];
    private readonly List<UIElement> _mapCallouts = [];
    private readonly Canvas _canvas;
    private readonly Image _mapBaseImage;
    private readonly bool _forceDarkStageInk;
    private readonly SolidColorBrush DarkStageCalloutInk = MakeBrush(0xF2, 0xF6, 0xFC);

    internal IReadOnlyList<MapZoneUi> Zones => _mapZones;
    internal event Action<GamepadButtons>? SourceSelected;
    private readonly SolidColorBrush MapGreenBrush = MakeBrush(0xA0, 0xE5, 0x9E);
    private readonly SolidColorBrush MapRedBrush = MakeBrush(0xFF, 0x97, 0x97);

    /// <summary>手柄图底图在画布中的尺寸（Assets/gamepad-base.png 为 460×311.6，1:1 铺满画布）</summary>
    private const double PadCanvasWidth = 460;

    private const double PadCanvasHeight = 311.6;

    /// <summary>手柄热区布局：键 / 相对画布的左边距 / 上边距 / 宽 / 高 / 标注文字 / 是否圆形。
    /// 坐标是把参考实现（YeManCC）GamepadVisualizer 的手柄按键位置，经底图裁剪映射换算到 460×311.6 画布后得到，
    /// 因此热区与底图上的按键轮廓一一对应。</summary>
    private static readonly (GamepadButtons Btn, double X, double Y, double W, double H, string Text, bool Round)[] ZoneLayout =
    [
        // 顶部扳机（机身肩部凸起的上半）与肩键（其下方的弧带）
        (GamepadButtons.LeftTrigger,   71.75, 3.60, 65.8, 30.0, "LT", false),
        (GamepadButtons.RightTrigger,  324.35, 3.60, 65.8, 30.0, "RT", false),
        (GamepadButtons.LeftShoulder,  58.31, 37.61, 86.8, 36.0, "LB", false),
        (GamepadButtons.RightShoulder, 316.79, 37.61, 86.8, 36.0, "RB", false),
        // 西瓜键：热区正好套住底图中心的 Xbox 标志，故不写字（标志本身即说明） / 视图 / 菜单
        (GamepadButtons.Guide,         209.90, 60.10, 40.0, 40.0, "", true),
        (GamepadButtons.View,          180.61, 123.75, 23.7, 23.4, "Select", true),
        (GamepadButtons.Menu,          251.47, 123.75, 23.7, 23.4, "Start", true),
        // 左摇杆按下 / 右摇杆按下
        (GamepadButtons.LeftThumb,     74.13, 105.28, 61.1, 60.3, "L3", true),
        (GamepadButtons.RightThumb,    257.42, 175.28, 67.2, 66.4, "R3", true),
        // 十字键：四块按同一中心（168.57, 209.25）严丝合缝拼成一个十字，中间不留空洞
        (GamepadButtons.DPadUp,        154.71, 170.44, 27.7, 38.81, "↑", false),
        (GamepadButtons.DPadDown,      154.71, 209.25, 27.7, 38.76, "↓", false),
        (GamepadButtons.DPadLeft,      125.03, 194.10, 43.54, 30.3, "←", false),
        (GamepadButtons.DPadRight,     168.57, 194.10, 43.54, 30.3, "→", false),
        // 右侧 ABXY（菱形排布，与真实手柄按键间距一致）
        (GamepadButtons.Y,             342.20, 93.18, 33.2, 32.8, "Y", true),
        (GamepadButtons.B,             373.00, 120.57, 33.2, 32.8, "B", true),
        (GamepadButtons.A,             342.20, 151.01, 33.2, 32.8, "A", true),
        (GamepadButtons.X,             311.39, 120.57, 33.2, 32.8, "X", true),
    ];

    /// <summary>热区外的额外命中留白（触及目标更大；顶部扳机/肩键用更小的值以免互相压盖）</summary>
    private const double ZoneHitPadding = 10;

    private const double ShoulderHitPadding = 4;

    // 手柄图配色（底图浅灰线稿 + 按键半透明填充：未映射=淡蓝灰、映射=强调蓝、当前选中=琥珀描边）。
    // 实例字段：保证画刷在 UI 线程构造时创建
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush ZoneFillBrush = MakeBrush(0xF5, 0x1E, 0x27, 0x33);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush ZoneStrokeBrush = MakeBrush(0x8F, 0xA3, 0xBF);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush MappedFillBrush = MakeBrush(0xE0, 0x2E, 0x6B, 0xE6);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush MappedStrokeBrush = MakeBrush(0xBB, 0xD8, 0xFF);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush SelectedStrokeBrush = MakeBrush(0xFF, 0xD1, 0x66);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush LabelBrush = MakeBrush(0xE6, 0xEE, 0xF9);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush LabelMappedBrush = MakeBrush(0xFF, 0xFF, 0xFF);

    private enum MapCalloutEdge { Left, Right, Top, Bottom }

    private sealed record MapCallout(MapZoneUi Zone, StackPanel Label);

    private const double MapCalloutGap = 8;

    /// <summary>创建一次按键热区，调整图示布局时保留鼠标和手柄的焦点。</summary>
    internal GamepadMapDiagram(Canvas canvas, bool forceDarkStageInk = false)
    {
        _canvas = canvas;
        _forceDarkStageInk = forceDarkStageInk;
        _mapBaseImage = new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///Assets/gamepad-base.png")),
            Opacity = forceDarkStageInk ? 0.84 : 0.72,
            IsHitTestVisible = false,
            Stretch = Stretch.Fill
        };
        _canvas.Children.Add(_mapBaseImage);

        foreach (var (btn, _, _, _, _, text, round) in ZoneLayout)
        {
            Microsoft.UI.Xaml.Shapes.Shape visual = round
                ? new Microsoft.UI.Xaml.Shapes.Ellipse()
                : new Microsoft.UI.Xaml.Shapes.Rectangle { RadiusX = 7, RadiusY = 7 };
            var label = new TextBlock
            {
                Text = text is "Select" ? "↔" : text is "Start" ? "☰" : text,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var content = new Grid();
            content.Children.Add(visual);
            content.Children.Add(label);

            var hit = new Button
            {
                Content = content,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                UseSystemFocusVisuals = false
            };
            var zone = new MapZoneUi { Button = btn, Hit = hit, Visual = visual, Label = label };
            hit.Click += (_, _) => SourceSelected?.Invoke(zone.Button);
            _canvas.Children.Add(hit);
            _mapZones.Add(zone);
        }
    }

    /// <summary>同步按键的选中样式和映射标签。</summary>
    internal void Update(Func<GamepadButtons, GamepadMapping?> findMapping, GamepadButtons selectedSource)
    {
        foreach (var zone in _mapZones)
        {
            var mapping = findMapping(zone.Button);
            var mapped = HasTarget(mapping);
            var selected = zone.Button == selectedSource;
            zone.Visual.Fill = mapped ? MappedFillBrush : ZoneFillBrush;
            zone.Visual.Stroke = selected ? SelectedStrokeBrush : mapped ? MappedStrokeBrush : ZoneStrokeBrush;
            zone.Visual.StrokeThickness = selected ? 2.6 : 1.5;
            zone.Label.Foreground = mapped ? LabelMappedBrush : zone.Button switch
            {
                GamepadButtons.A => MapGreenBrush,
                GamepadButtons.B => MapRedBrush,
                GamepadButtons.X => MappedStrokeBrush,
                GamepadButtons.Y => SelectedStrokeBrush,
                _ => LabelBrush
            };
            var source = GamepadService.Describe(zone.Button);
            var name = mapped ? $"{source} → {TargetTextOf(mapping!)}" : source;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(zone.Hit, name);
        }
    }

    internal void Arrange(double available, Func<GamepadButtons, GamepadMapping?> findMapping)
    {
        foreach (var element in _mapCallouts) _canvas.Children.Remove(element);
        _mapCallouts.Clear();

        var width = Math.Clamp(available > 0 ? available : 560, 360, 680);
        var labelWidth = Math.Clamp(width * 0.205, 86, 128);
        var padLeft = labelWidth + 16;
        var padScale = (width - 2 * padLeft) / PadCanvasWidth;
        var padHeight = PadCanvasHeight * padScale;

        var groups = _mapZones.Select(zone => (Zone: zone, Mapping: findMapping(zone.Button)))
            .Where(item => HasTarget(item.Mapping))
            .ToLookup(item => MapCalloutSide(item.Zone.Button));

        MapCallout[] MakeCallouts(MapCalloutEdge edge)
        {
            var group = groups[edge];
            var horizontal = edge is MapCalloutEdge.Top or MapCalloutEdge.Bottom;
            var maxWidth = horizontal ? Math.Min(152, width / Math.Max(1, group.Count()) - 12) : labelWidth;
            var alignment = horizontal ? TextAlignment.Center
                : edge == MapCalloutEdge.Left ? TextAlignment.Right : TextAlignment.Left;
            return group.Select(item =>
            {
                var label = ControlHelp.CreateCalloutLabel(null, TargetTextOf(item.Mapping!), maxWidth, alignment);
                if (_forceDarkStageInk)
                {
                    foreach (var tb in label.Children.OfType<TextBlock>())
                    {
                        tb.Foreground = DarkStageCalloutInk;
                        tb.FontSize = 12.5;
                        tb.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    }
                }
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(label,
                    Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                label.Measure(new Windows.Foundation.Size(maxWidth, double.PositiveInfinity));
                return new MapCallout(item.Zone, label);
            }).ToArray();
        }

        var left = MakeCallouts(MapCalloutEdge.Left);
        var right = MakeCallouts(MapCalloutEdge.Right);
        var top = MakeCallouts(MapCalloutEdge.Top);
        var bottom = MakeCallouts(MapCalloutEdge.Bottom);

        var topHeight = HorizontalCalloutHeight(top);
        var bodyHeight = Math.Max(padHeight + 16, Math.Max(VerticalCalloutHeight(left), VerticalCalloutHeight(right)));
        var padTop = topHeight + (bodyHeight - padHeight) / 2;
        var bodyBottom = topHeight + bodyHeight;

        _canvas.Width = width;
        _canvas.Height = bodyBottom + HorizontalCalloutHeight(bottom);
        _mapBaseImage.Width = PadCanvasWidth * padScale;
        _mapBaseImage.Height = padHeight;
        Canvas.SetLeft(_mapBaseImage, padLeft);
        Canvas.SetTop(_mapBaseImage, padTop);
        PositionMapZones(padLeft, padTop, padScale);

        PlaceSideCallouts(left, leftSide: true, width, labelWidth, topHeight, bodyBottom);
        PlaceSideCallouts(right, leftSide: false, width, labelWidth, topHeight, bodyBottom);
        PlaceHorizontalCallouts(top, above: true, width, topHeight);
        PlaceHorizontalCallouts(bottom, above: false, width, bodyBottom);
    }

    private static MapCalloutEdge MapCalloutSide(GamepadButtons button) => button switch
    {
        GamepadButtons.Guide or GamepadButtons.View or GamepadButtons.Menu => MapCalloutEdge.Top,
        GamepadButtons.DPadRight or GamepadButtons.RightThumb => MapCalloutEdge.Bottom,
        GamepadButtons.LeftTrigger or GamepadButtons.LeftShoulder or GamepadButtons.LeftThumb
            or GamepadButtons.DPadUp or GamepadButtons.DPadLeft or GamepadButtons.DPadDown => MapCalloutEdge.Left,
        _ => MapCalloutEdge.Right
    };

    private static double VerticalCalloutHeight(MapCallout[] entries) =>
        entries.Sum(entry => entry.Label.DesiredSize.Height) + Math.Max(0, entries.Length - 1) * MapCalloutGap;

    private static double HorizontalCalloutHeight(MapCallout[] entries) =>
        entries.Length == 0 ? 0 : entries.Max(entry => entry.Label.DesiredSize.Height) + 16;

    private void PositionMapZones(double offsetX, double offsetY, double scale)
    {
        for (var i = 0; i < _mapZones.Count; i++)
        {
            var zone = _mapZones[i];
            var (btn, x, y, w, h, _, round) = ZoneLayout[i];
            var cx = x + w / 2;
            var cy = y + h / 2;
            zone.Center = new Windows.Foundation.Point(offsetX + cx * scale, offsetY + cy * scale);

            // 窄图上的热区可以外扩，但不能盖住相邻键的中心。
            var clearance = ZoneLayout.Where(other => other.Btn != btn).Min(other =>
                Math.Max(Math.Abs(cx - other.X - other.W / 2) - w / 2,
                         Math.Abs(cy - other.Y - other.H / 2) - h / 2));
            var hitPad = btn is GamepadButtons.LeftTrigger or GamepadButtons.RightTrigger
                or GamepadButtons.LeftShoulder or GamepadButtons.RightShoulder ? ShoulderHitPadding : ZoneHitPadding;
            var padding = Math.Clamp(clearance * scale - 1, 0, hitPad);

            zone.Visual.Width = w * scale;
            zone.Visual.Height = h * scale;
            zone.Label.FontSize = Math.Clamp(h * scale * 0.54, 8, 15);
            var content = (Grid)zone.Hit.Content;
            content.Width = zone.Hit.Width = zone.Visual.Width + padding * 2;
            content.Height = zone.Hit.Height = zone.Visual.Height + padding * 2;
            zone.Hit.CornerRadius = new CornerRadius(round ? zone.Hit.Width / 2 : 5);
            Canvas.SetLeft(zone.Hit, zone.Center.X - zone.Hit.Width / 2);
            Canvas.SetTop(zone.Hit, zone.Center.Y - zone.Hit.Height / 2);
        }
    }

    private void PlaceSideCallouts(MapCallout[] entries, bool leftSide, double width, double labelWidth,
        double top, double bottom)
    {
        var remaining = VerticalCalloutHeight(entries);
        var labelX = leftSide ? 0 : width - labelWidth;
        var lineX = leftSide ? labelWidth + 4 : labelX - 4;
        var elbowX = leftSide ? lineX + 10 : lineX - 10;
        foreach (var entry in entries.OrderBy(entry => entry.Zone.Center.Y))
        {
            var y = Math.Clamp(entry.Zone.Center.Y - 10, top, Math.Max(top, bottom - remaining));
            var lineY = y + 10;
            AddMapCallout(entry, labelX, y, new(lineX, lineY), new(elbowX, lineY), entry.Zone.Center);
            top = y + entry.Label.DesiredSize.Height + MapCalloutGap;
            remaining -= entry.Label.DesiredSize.Height + MapCalloutGap;
        }
    }

    private void PlaceHorizontalCallouts(MapCallout[] entries, bool above, double width, double edge)
    {
        var ordered = entries.OrderBy(entry => entry.Zone.Center.X).ToArray();
        for (var i = 0; i < ordered.Length; i++)
        {
            var entry = ordered[i];
            var labelWidth = entry.Label.Width;
            var x = ordered.Length == 1
                ? Math.Clamp(entry.Zone.Center.X, labelWidth / 2, width - labelWidth / 2)
                : (i + 0.5) * width / ordered.Length;
            var y = above ? edge - 16 - entry.Label.DesiredSize.Height : edge + 13;
            var lineY = above ? edge - 13 : edge + 9;
            AddMapCallout(entry, x - labelWidth / 2, y, new(x, lineY),
                new(x, above ? edge + 2 : edge - 3), entry.Zone.Center);
        }
    }

    private void AddMapCallout(MapCallout entry, double x, double y, params Windows.Foundation.Point[] points)
    {
        var line = ControlHelp.CreateCalloutLine(points);
        Canvas.SetLeft(entry.Label, x);
        Canvas.SetTop(entry.Label, y);
        _canvas.Children.Insert(1, line);
        _canvas.Children.Add(entry.Label);
        _mapCallouts.Add(line);
        _mapCallouts.Add(entry.Label);
    }

    /// <summary>该映射是否已设好输出（未设好的只在编辑期存在：不保存、图上也不算"已映射"）</summary>
    internal static bool HasTarget(GamepadMapping? m)
    {
        if (m is null) return false;
        return m.TargetKind switch
        {
            MappingTargetKind.Mouse => m.TargetMouse != 0,
            MappingTargetKind.Pad => m.TargetPad != GamepadButtons.None,
            _ => m.TargetKey is > 0 and not 0xE7
        };
    }

    /// <summary>目标文案：键盘键 / 鼠标键 / 手柄键（未设置显示对应提示）</summary>
    internal static string TargetTextOf(GamepadMapping m) => m.TargetKind switch
    {
        MappingTargetKind.Mouse => KeySendService.MouseLabel(m.TargetMouse),
        MappingTargetKind.Pad => m.TargetPad == GamepadButtons.None ? "未设置手柄键" : GamepadService.Describe(m.TargetPad),
        _ => m.TargetKey == 0 ? "未设置键盘键" : KeySendService.Describe(m.TargetKey, m.TargetMods)
    };
}
