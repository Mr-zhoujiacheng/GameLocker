using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker.Controls;

internal sealed class GamepadMapDiagram
{
    private static SolidColorBrush MakeBrush(byte r, byte g, byte b) => MakeBrush(255, r, g, b);
    private static SolidColorBrush MakeBrush(byte a, byte r, byte g, byte b) =>
        new(Color.FromArgb(a, r, g, b));

    /// <summary>手柄图上的一个可点击热区（对应一个手柄键或背键，既可点击也可用手柄 A 键确认）</summary>
    internal sealed class MapZoneUi
    {
        public GamepadButtons Button;
        public bool IsBackButton;
        public Button Hit = null!;
        public Shape Visual = null!;
        public TextBlock Label = null!;
        public Point Center;
    }

    private readonly List<MapZoneUi> _mapZones = [];
    private readonly List<UIElement> _mapCallouts = [];
    private readonly Canvas _canvas;
    private readonly bool _forceDarkStageInk;
    private Canvas _artLayer = null!;
    private ScaleTransform _artScale = null!;
    private GamepadBrandProfiles.BrandInfo _profile;

    private readonly SolidColorBrush DarkStageCalloutInk = MakeBrush(0xF2, 0xF6, 0xFC);

    internal IReadOnlyList<MapZoneUi> Zones => _mapZones;
    internal GamepadDiagramBrand Brand => _profile.Brand;
    internal string BrandDisplayName => _profile.DisplayName;
    internal event Action<GamepadButtons>? SourceSelected;

    private readonly SolidColorBrush MapGreenBrush = MakeBrush(0xA0, 0xE5, 0x9E);
    private readonly SolidColorBrush MapRedBrush = MakeBrush(0xFF, 0x97, 0x97);
    private readonly SolidColorBrush BackLabelBrush = MakeBrush(0xB8, 0xDB, 0xFF);

    /// <summary>热区外的额外命中留白（顶部扳机/肩键用更小的值以免互相压盖）</summary>
    private const double ZoneHitPadding = 10;
    private const double ShoulderHitPadding = 4;

    // 手柄图配色（底图冰蓝线稿 + 按键半透明填充：未映射=淡蓝灰、背键=靛青翼片、映射=强调蓝、当前选中=琥珀描边）。
    private readonly SolidColorBrush ZoneFillBrush = MakeBrush(0xF0, 0x1B, 0x24, 0x31);
    private readonly SolidColorBrush ZoneStrokeBrush = MakeBrush(0x93, 0xAA, 0xC6);
    private readonly SolidColorBrush BackZoneFillBrush = MakeBrush(0xF0, 0x19, 0x28, 0x3E);
    private readonly SolidColorBrush BackZoneStrokeBrush = MakeBrush(0x74, 0xB5, 0xEC);
    private readonly SolidColorBrush MappedFillBrush = MakeBrush(0xE4, 0x2E, 0x6B, 0xE6);
    private readonly SolidColorBrush MappedStrokeBrush = MakeBrush(0xBB, 0xD8, 0xFF);
    private readonly SolidColorBrush SelectedStrokeBrush = MakeBrush(0xFF, 0xD1, 0x66);
    private readonly SolidColorBrush LabelBrush = MakeBrush(0xEA, 0xF2, 0xFC);
    private readonly SolidColorBrush LabelMappedBrush = MakeBrush(0xFF, 0xFF, 0xFF);

    private readonly SolidColorBrush BackWingStrokeBrush = MakeBrush(0x92, 0x82, 0xB8, 0xE8);
    private readonly SolidColorBrush BackCaptionBrush = MakeBrush(0xA8, 0xA8, 0xC4, 0xE4);

    private enum MapCalloutEdge { Left, Right, Top, Bottom }

    private sealed record MapCallout(MapZoneUi Zone, StackPanel Label);

    private const double MapCalloutGap = 8;

    /// <summary>创建手柄图示（默认自动按本机掌机品牌加载对应高精线稿底图与背键热区）。</summary>
    internal GamepadMapDiagram(Canvas canvas, bool forceDarkStageInk = false, GamepadDiagramBrand? brand = null)
    {
        _canvas = canvas;
        _forceDarkStageInk = forceDarkStageInk;
        _profile = GamepadBrandProfiles.Get(brand ?? GamepadBrandProfiles.ResolveActive());
        BuildScene();
    }

    internal bool SetBrand(GamepadDiagramBrand brand)
    {
        if (_profile.Brand == brand) return false;
        _profile = GamepadBrandProfiles.Get(brand);
        BuildScene();
        return true;
    }

    private void BuildScene()
    {
        _canvas.Children.Clear();
        _mapZones.Clear();
        _mapCallouts.Clear();

        _artScale = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
        _artLayer = BuildBrandArtLayer(_profile);
        _artLayer.IsHitTestVisible = false;
        _artLayer.RenderTransform = _artScale;
        _canvas.Children.Add(_artLayer);

        foreach (var spec in _profile.Zones)
        {
            Shape visual = spec.Round
                ? new Ellipse()
                : new Rectangle
                {
                    RadiusX = spec.IsBackButton ? 9 : 7,
                    RadiusY = spec.IsBackButton ? 9 : 7
                };
            var label = new TextBlock
            {
                Text = spec.Label is "Select" ? "↔" : spec.Label is "Start" ? "☰" : spec.Label,
                FontWeight = FontWeights.SemiBold,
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
            var zone = new MapZoneUi
            {
                Button = spec.Button,
                IsBackButton = spec.IsBackButton,
                Hit = hit,
                Visual = visual,
                Label = label
            };
            if (spec.IsBackButton)
            {
                var backLabel = GamepadService.Describe(spec.Button, _profile.Brand);
                ToolTipService.SetToolTip(hit, $"{backLabel}（背面自定义键）");
            }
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
            zone.Visual.Fill = mapped
                ? MappedFillBrush
                : zone.IsBackButton ? BackZoneFillBrush : ZoneFillBrush;
            zone.Visual.Stroke = selected
                ? SelectedStrokeBrush
                : mapped ? MappedStrokeBrush
                : zone.IsBackButton ? BackZoneStrokeBrush : ZoneStrokeBrush;
            zone.Visual.StrokeThickness = selected ? 2.6 : zone.IsBackButton ? 1.8 : 1.5;
            zone.Label.Foreground = mapped ? LabelMappedBrush : zone.Button switch
            {
                GamepadButtons.A => MapGreenBrush,
                GamepadButtons.B => MapRedBrush,
                GamepadButtons.X => MappedStrokeBrush,
                GamepadButtons.Y => SelectedStrokeBrush,
                _ when zone.IsBackButton => BackLabelBrush,
                _ => LabelBrush
            };
            var source = GamepadService.Describe(zone.Button, _profile.Brand);
            var name = mapped ? $"{source} → {TargetTextOf(mapping!)}" : source;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(zone.Hit, name);
        }
    }

    internal void Arrange(double available, Func<GamepadButtons, GamepadMapping?> findMapping)
    {
        foreach (var element in _mapCallouts) _canvas.Children.Remove(element);
        _mapCallouts.Clear();

        var safeAvailable = double.IsFinite(available) && available > 0 ? available : 560;
        var width = Math.Clamp(safeAvailable, 320, 720);
        var labelWidth = Math.Clamp(width * 0.175, 70, 114);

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
                        tb.FontWeight = FontWeights.SemiBold;
                    }
                }
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(label,
                    Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                label.Measure(new Size(maxWidth, double.PositiveInfinity));
                return new MapCallout(item.Zone, label);
            }).ToArray();
        }

        var left = MakeCallouts(MapCalloutEdge.Left);
        var right = MakeCallouts(MapCalloutEdge.Right);
        var top = MakeCallouts(MapCalloutEdge.Top);
        var bottom = MakeCallouts(MapCalloutEdge.Bottom);

        // 仅在左右实际存在引线标注时预留外侧标签栏，空侧不浪费空间，让手柄机身大幅铺满舞台。
        var leftReserve = left.Length > 0 ? labelWidth + 12 : 6;
        var rightReserve = right.Length > 0 ? labelWidth + 12 : 6;
        var padMaxWidth = Math.Max(220, width - leftReserve - rightReserve);
        var padScale = Math.Min(1.35, padMaxWidth / _profile.CanvasWidth);
        var padWidth = _profile.CanvasWidth * padScale;
        var padHeight = _profile.CanvasHeight * padScale;
        var padLeft = leftReserve + (padMaxWidth - padWidth) / 2;

        var topHeight = HorizontalCalloutHeight(top);
        var bodyHeight = Math.Max(padHeight + 10, Math.Max(VerticalCalloutHeight(left), VerticalCalloutHeight(right)));
        var padTop = topHeight + (bodyHeight - padHeight) / 2;
        var bodyBottom = topHeight + bodyHeight;

        _canvas.Width = width;
        _canvas.Height = bodyBottom + HorizontalCalloutHeight(bottom);
        _artScale.ScaleX = padScale;
        _artScale.ScaleY = padScale;
        Canvas.SetLeft(_artLayer, padLeft);
        Canvas.SetTop(_artLayer, padTop);
        PositionMapZones(padLeft, padTop, padScale);

        PlaceSideCallouts(left, leftSide: true, width, labelWidth, topHeight, bodyBottom);
        PlaceSideCallouts(right, leftSide: false, width, labelWidth, topHeight, bodyBottom);
        PlaceHorizontalCallouts(top, above: true, width, topHeight);
        PlaceHorizontalCallouts(bottom, above: false, width, bodyBottom);
    }

    private MapCalloutEdge MapCalloutSide(GamepadButtons button)
    {
        if (button is GamepadButtons.BackLeft or GamepadButtons.BackLeft2) return MapCalloutEdge.Left;
        if (button is GamepadButtons.BackRight or GamepadButtons.BackRight2) return MapCalloutEdge.Right;
        if (_profile.Brand == GamepadDiagramBrand.GenericPc)
        {
            return button switch
            {
                GamepadButtons.Guide or GamepadButtons.View or GamepadButtons.Menu => MapCalloutEdge.Top,
                GamepadButtons.DPadRight or GamepadButtons.RightThumb => MapCalloutEdge.Bottom,
                GamepadButtons.LeftTrigger or GamepadButtons.LeftShoulder or GamepadButtons.LeftThumb
                    or GamepadButtons.DPadUp or GamepadButtons.DPadLeft or GamepadButtons.DPadDown => MapCalloutEdge.Left,
                _ => MapCalloutEdge.Right
            };
        }
        return button switch
        {
            GamepadButtons.View or GamepadButtons.Menu => MapCalloutEdge.Top,
            GamepadButtons.Guide or GamepadButtons.DPadRight or GamepadButtons.RightThumb => MapCalloutEdge.Bottom,
            GamepadButtons.LeftTrigger or GamepadButtons.LeftShoulder or GamepadButtons.LeftThumb
                or GamepadButtons.DPadUp or GamepadButtons.DPadLeft or GamepadButtons.DPadDown => MapCalloutEdge.Left,
            _ => MapCalloutEdge.Right
        };
    }

    private static double VerticalCalloutHeight(MapCallout[] entries) =>
        entries.Sum(entry => entry.Label.DesiredSize.Height) + Math.Max(0, entries.Length - 1) * MapCalloutGap;

    private static double HorizontalCalloutHeight(MapCallout[] entries) =>
        entries.Length == 0 ? 0 : entries.Max(entry => entry.Label.DesiredSize.Height) + 16;

    private void PositionMapZones(double offsetX, double offsetY, double scale)
    {
        var specs = _profile.Zones;
        for (var i = 0; i < _mapZones.Count; i++)
        {
            var zone = _mapZones[i];
            var spec = specs[i];
            var cx = spec.X + spec.Width / 2;
            var cy = spec.Y + spec.Height / 2;
            zone.Center = new Point(offsetX + cx * scale, offsetY + cy * scale);

            // 窄图上的热区可以外扩，但不能盖住相邻键的中心。
            var clearance = specs.Where(other => other.Button != spec.Button).Min(other =>
                Math.Max(Math.Abs(cx - other.X - other.Width / 2) - spec.Width / 2,
                         Math.Abs(cy - other.Y - other.Height / 2) - spec.Height / 2));
            var hitPad = spec.Button is GamepadButtons.LeftTrigger or GamepadButtons.RightTrigger
                or GamepadButtons.LeftShoulder or GamepadButtons.RightShoulder ? ShoulderHitPadding : ZoneHitPadding;
            var padding = Math.Clamp(clearance * scale - 1, 0, hitPad);

            zone.Visual.Width = spec.Width * scale;
            zone.Visual.Height = spec.Height * scale;
            zone.Label.FontSize = Math.Clamp(spec.Height * scale * (spec.IsBackButton ? 0.48 : 0.52), 9, 16);
            var content = (Grid)zone.Hit.Content;
            content.Width = zone.Hit.Width = zone.Visual.Width + padding * 2;
            content.Height = zone.Hit.Height = zone.Visual.Height + padding * 2;
            zone.Hit.CornerRadius = new CornerRadius(spec.Round ? zone.Hit.Width / 2 : spec.IsBackButton ? 8 : 5);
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
        var elbowX = leftSide ? lineX + 8 : lineX - 8;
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

    private void AddMapCallout(MapCallout entry, double x, double y, params Point[] points)
    {
        var line = ControlHelp.CreateCalloutLine(points);
        Canvas.SetLeft(entry.Label, double.IsFinite(x) ? x : 0);
        Canvas.SetTop(entry.Label, double.IsFinite(y) ? y : 0);
        _canvas.Children.Insert(Math.Min(1, _canvas.Children.Count), line);
        _canvas.Children.Add(entry.Label);
        _mapCallouts.Add(line);
        _mapCallouts.Add(entry.Label);
    }

    private Canvas BuildBrandArtLayer(GamepadBrandProfiles.BrandInfo info)
    {
        var layer = new Canvas
        {
            Width = info.CanvasWidth,
            Height = info.CanvasHeight
        };

        var img = new Image
        {
            Source = new BitmapImage(new Uri(info.AssetUri)),
            Width = info.BaseImageWidth,
            Height = info.BaseImageHeight,
            Opacity = _forceDarkStageInk ? 0.94 : 0.86,
            Stretch = Stretch.Fill
        };
        layer.Children.Add(img);

        if (info.Brand == GamepadDiagramBrand.GenericPc)
        {
            // PC 通用手柄底部左右背键翼区虚线连线（兼容带背键的精英手柄/第三方手柄）
            AddDashedConnector(layer, new(118, 286), new(129, 315));
            AddDashedConnector(layer, new(342, 286), new(331, 315));
            var caption = new TextBlock
            {
                Text = "背面扩展键",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = BackCaptionBrush,
                TextAlignment = TextAlignment.Center,
                Width = 110
            };
            Canvas.SetLeft(caption, 175);
            Canvas.SetTop(caption, 323);
            layer.Children.Add(caption);
        }

        return layer;
    }

    private void AddDashedConnector(Canvas layer, Point from, Point to)
    {
        var line = new Line
        {
            X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y,
            Stroke = BackWingStrokeBrush,
            StrokeThickness = 1.4,
            StrokeDashArray = [3, 2]
        };
        layer.Children.Add(line);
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
