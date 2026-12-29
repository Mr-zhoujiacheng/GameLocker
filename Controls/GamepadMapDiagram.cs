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

    private static LinearGradientBrush MakeVerticalGradient(Color top, Color bottom) =>
        new()
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0.0, Color = top },
                new GradientStop { Offset = 1.0, Color = bottom }
            }
        };

    private static RadialGradientBrush MakeStickCapGradient(Color center, Color rim) =>
        new()
        {
            Center = new Point(0.42, 0.36),
            GradientOrigin = new Point(0.42, 0.36),
            RadiusX = 0.68,
            RadiusY = 0.68,
            GradientStops =
            {
                new GradientStop { Offset = 0.0, Color = center },
                new GradientStop { Offset = 0.72, Color = rim },
                new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0x0C, 0x10, 0x18) }
            }
        };

    /// <summary>手柄图上的一个可点击热区（对应一个手柄键或背键，既可点击也可用手柄 A 键确认）</summary>
    internal sealed class MapZoneUi
    {
        public GamepadButtons Button;
        public bool IsBackButton;
        public Button Hit = null!;
        public Border Visual = null!;
        public Border? InnerDetail;
        public Ellipse? HighlightSheen;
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

    private static readonly SolidColorBrush TransparentBrush = new(Microsoft.UI.Colors.Transparent);
    private static readonly SolidColorBrush DarkStageCalloutInk = MakeBrush(0xF2, 0xF6, 0xFC);

    private static readonly SolidColorBrush MapGreenBrush = MakeBrush(0x4A, 0xDE, 0x80);
    private static readonly SolidColorBrush MapRedBrush = MakeBrush(0xFB, 0x71, 0x85);
    private static readonly SolidColorBrush MapBlueBrush = MakeBrush(0x60, 0xA5, 0xFA);
    private static readonly SolidColorBrush MapYellowBrush = MakeBrush(0xFB, 0xBF, 0x24);
    private static readonly SolidColorBrush BackLabelBrush = MakeBrush(0xC8, 0xE6, 0xFF);

    /// <summary>热区外的额外命中留白（顶部扳机/肩键与十字键用更小的值以免互相压盖）</summary>
    private const double ZoneHitPadding = 8;
    private const double ShoulderHitPadding = 3;

    // 实体感立体按键配色（深灰哑光键帽 / 金属拨片 / 霓虹映射态 / 琥珀选中光环）
    private static readonly LinearGradientBrush ZoneCapBrush = MakeVerticalGradient(
        Color.FromArgb(0xF6, 0x30, 0x3A, 0x4C), Color.FromArgb(0xFA, 0x17, 0x1D, 0x28));
    private static readonly LinearGradientBrush ShoulderCapBrush = MakeVerticalGradient(
        Color.FromArgb(0xF6, 0x3A, 0x45, 0x58), Color.FromArgb(0xFA, 0x1B, 0x22, 0x2F));
    private static readonly LinearGradientBrush BackPaddleBrush = MakeVerticalGradient(
        Color.FromArgb(0xF6, 0x1E, 0x33, 0x52), Color.FromArgb(0xFA, 0x11, 0x1E, 0x33));
    private static readonly LinearGradientBrush MappedCapBrush = MakeVerticalGradient(
        Color.FromArgb(0xF5, 0x3B, 0x82, 0xF6), Color.FromArgb(0xFA, 0x1D, 0x4E, 0xD8));
    private static readonly RadialGradientBrush StickCapBrush = MakeStickCapGradient(
        Color.FromArgb(0xFF, 0x2F, 0x38, 0x48), Color.FromArgb(0xFF, 0x19, 0x1F, 0x2B));
    private static readonly RadialGradientBrush StickMappedBrush = MakeStickCapGradient(
        Color.FromArgb(0xFF, 0x3B, 0x82, 0xF6), Color.FromArgb(0xFF, 0x1E, 0x40, 0xAF));

    private static readonly LinearGradientBrush FaceCapBrushA = MakeFaceCapBrush(Color.FromArgb(0xFF, 0x4A, 0xDE, 0x80));
    private static readonly LinearGradientBrush FaceCapBrushB = MakeFaceCapBrush(Color.FromArgb(0xFF, 0xFB, 0x71, 0x85));
    private static readonly LinearGradientBrush FaceCapBrushX = MakeFaceCapBrush(Color.FromArgb(0xFF, 0x60, 0xA5, 0xFA));
    private static readonly LinearGradientBrush FaceCapBrushY = MakeFaceCapBrush(Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24));

    private static readonly SolidColorBrush FaceBorderBrushA = MakeBrush(0xC8, 0x4A, 0xDE, 0x80);
    private static readonly SolidColorBrush FaceBorderBrushB = MakeBrush(0xC8, 0xFB, 0x71, 0x85);
    private static readonly SolidColorBrush FaceBorderBrushX = MakeBrush(0xC8, 0x60, 0xA5, 0xFA);
    private static readonly SolidColorBrush FaceBorderBrushY = MakeBrush(0xC8, 0xFB, 0xBF, 0x24);

    private static readonly SolidColorBrush StickInnerBorderBrush = MakeBrush(0x52, 0xC8, 0xDE, 0xFA);
    private static readonly LinearGradientBrush StickInnerBgBrush = MakeVerticalGradient(
        Color.FromArgb(0xCC, 0x10, 0x15, 0x1F), Color.FromArgb(0xCC, 0x22, 0x2A, 0x38));
    private static readonly LinearGradientBrush FaceSheenBrush = MakeVerticalGradient(
        Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush BackDetailDefaultBrush = MakeBrush(0x96, 0x60, 0xB8, 0xFA);
    private static readonly SolidColorBrush BackDetailMappedBrush = MakeBrush(0xE0, 0xBF, 0xDB, 0xFE);

    private static readonly LinearGradientBrush DpadHubBgBrush = MakeVerticalGradient(
        Color.FromArgb(0xF5, 0x20, 0x27, 0x35), Color.FromArgb(0xFA, 0x13, 0x18, 0x22));
    private static readonly SolidColorBrush DpadHubBorderBrush = MakeBrush(0x5A, 0x8E, 0xA8, 0xCA);
    private static readonly SolidColorBrush DpadHubDotBrush = MakeBrush(0xCC, 0x0B, 0x0F, 0x16);

    private static readonly SolidColorBrush ZoneStrokeBrush = MakeBrush(0x98, 0x8E, 0xA8, 0xCA);
    private static readonly SolidColorBrush BackZoneStrokeBrush = MakeBrush(0xCC, 0x60, 0xB8, 0xFA);
    private static readonly SolidColorBrush MappedStrokeBrush = MakeBrush(0xE8, 0xBF, 0xDB, 0xFE);
    private static readonly SolidColorBrush SelectedStrokeBrush = MakeBrush(0xFF, 0xD1, 0x66);
    private static readonly SolidColorBrush LabelBrush = MakeBrush(0xEA, 0xF2, 0xFC);
    private static readonly SolidColorBrush LabelMappedBrush = MakeBrush(0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush CalloutPillBg = MakeBrush(0xDD, 0x10, 0x17, 0x24);
    private static readonly SolidColorBrush CalloutPillBorder = MakeBrush(0x55, 0x7A, 0xA8, 0xE6);

    private static readonly SolidColorBrush BackWingStrokeBrush = MakeBrush(0x92, 0x82, 0xB8, 0xE8);
    private static readonly SolidColorBrush BackCaptionBrush = MakeBrush(0xA8, 0xA8, 0xC4, 0xE4);

    private static readonly Dictionary<GamepadDiagramBrand, BitmapImage> BrandBitmapCache = [];

    private static LinearGradientBrush MakeFaceCapBrush(Color tint) => MakeVerticalGradient(
        Color.FromArgb(0xF6, (byte)(0x22 + tint.R / 10), (byte)(0x26 + tint.G / 10), (byte)(0x32 + tint.B / 10)),
        Color.FromArgb(0xFC, 0x13, 0x17, 0x21));

    private static BitmapImage GetBrandBitmap(GamepadBrandProfiles.BrandInfo info)
    {
        if (BrandBitmapCache.TryGetValue(info.Brand, out var cached))
            return cached;
        var bmp = new BitmapImage
        {
            DecodePixelWidth = 560,
            UriSource = new Uri(info.AssetUri)
        };
        BrandBitmapCache[info.Brand] = bmp;
        return bmp;
    }

    internal IReadOnlyList<MapZoneUi> Zones => _mapZones;
    internal GamepadDiagramBrand Brand => _profile.Brand;
    internal string BrandDisplayName => _profile.DisplayName;
    internal event Action<GamepadButtons>? SourceSelected;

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
            var isStick = spec.Button is GamepadButtons.LeftThumb or GamepadButtons.RightThumb;
            var isFace = spec.Button is GamepadButtons.A or GamepadButtons.B or GamepadButtons.X or GamepadButtons.Y;
            var isDpad = spec.Button is GamepadButtons.DPadUp or GamepadButtons.DPadDown or GamepadButtons.DPadLeft or GamepadButtons.DPadRight;

            var innerGrid = new Grid();
            Border? innerDetail = null;
            Ellipse? sheen = null;

            if (isStick)
            {
                // 3D 凹面橡胶摇杆帽内圈
                innerDetail = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    BorderBrush = StickInnerBorderBrush,
                    BorderThickness = new Thickness(1.2),
                    Background = StickInnerBgBrush,
                    IsHitTestVisible = false
                };
                innerGrid.Children.Add(innerDetail);
            }
            else if (isFace)
            {
                // 动作键顶部微弧高光反射
                sheen = new Ellipse
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    Fill = FaceSheenBrush,
                    IsHitTestVisible = false
                };
                innerGrid.Children.Add(sheen);
            }
            else if (spec.IsBackButton)
            {
                // 背面拨片顶部金属装饰细条
                innerDetail = new Border
                {
                    Height = 2.2,
                    CornerRadius = new CornerRadius(1.1),
                    Margin = new Thickness(10, 3, 10, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = BackDetailDefaultBrush,
                    IsHitTestVisible = false
                };
                innerGrid.Children.Add(innerDetail);
            }

            var labelText = spec.Label switch
            {
                "Select" => "⧉",
                "Start" => "☰",
                _ => spec.Label
            };
            var label = new TextBlock
            {
                Text = labelText,
                FontWeight = isFace || spec.IsBackButton ? FontWeights.Bold : FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            innerGrid.Children.Add(label);

            var visual = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = innerGrid
            };

            var content = new Grid();
            content.Children.Add(visual);

            var hit = new Button
            {
                Content = content,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = TransparentBrush,
                UseSystemFocusVisuals = false
            };
            var zone = new MapZoneUi
            {
                Button = spec.Button,
                IsBackButton = spec.IsBackButton,
                Hit = hit,
                Visual = visual,
                InnerDetail = innerDetail,
                HighlightSheen = sheen,
                Label = label
            };
            if (spec.IsBackButton)
            {
                var backLabel = GamepadService.Describe(spec.Button, _profile.Brand);
                ToolTipService.SetToolTip(hit, $"{backLabel}（背面自定义键）");
            }
            else if (isDpad)
            {
                ToolTipService.SetToolTip(hit, GamepadService.Describe(spec.Button, _profile.Brand));
            }
            hit.Click += (_, _) => SourceSelected?.Invoke(zone.Button);
            _canvas.Children.Add(hit);
            _mapZones.Add(zone);
        }
    }

    private static Brush FaceCapBrush(GamepadButtons button) => button switch
    {
        GamepadButtons.A => FaceCapBrushA,
        GamepadButtons.B => FaceCapBrushB,
        GamepadButtons.X => FaceCapBrushX,
        GamepadButtons.Y => FaceCapBrushY,
        _ => ZoneCapBrush
    };

    private static SolidColorBrush FaceBorderBrush(GamepadButtons button) => button switch
    {
        GamepadButtons.A => FaceBorderBrushA,
        GamepadButtons.B => FaceBorderBrushB,
        GamepadButtons.X => FaceBorderBrushX,
        GamepadButtons.Y => FaceBorderBrushY,
        _ => ZoneStrokeBrush
    };

    /// <summary>同步按键的选中样式和映射标签。</summary>
    internal void Update(Func<GamepadButtons, GamepadMapping?> findMapping, GamepadButtons selectedSource)
    {
        foreach (var zone in _mapZones)
        {
            var mapping = findMapping(zone.Button);
            var mapped = HasTarget(mapping);
            var selected = zone.Button == selectedSource;
            var isStick = zone.Button is GamepadButtons.LeftThumb or GamepadButtons.RightThumb;
            var isFace = zone.Button is GamepadButtons.A or GamepadButtons.B or GamepadButtons.X or GamepadButtons.Y;
            var isShoulder = zone.Button is GamepadButtons.LeftTrigger or GamepadButtons.RightTrigger
                or GamepadButtons.LeftShoulder or GamepadButtons.RightShoulder;

            if (isStick)
            {
                zone.Visual.Background = mapped ? StickMappedBrush : StickCapBrush;
            }
            else if (mapped)
            {
                zone.Visual.Background = MappedCapBrush;
            }
            else if (zone.IsBackButton)
            {
                zone.Visual.Background = BackPaddleBrush;
            }
            else if (isShoulder)
            {
                zone.Visual.Background = ShoulderCapBrush;
            }
            else if (isFace)
            {
                zone.Visual.Background = FaceCapBrush(zone.Button);
            }
            else
            {
                zone.Visual.Background = ZoneCapBrush;
            }

            if (selected)
            {
                zone.Visual.BorderBrush = SelectedStrokeBrush;
                zone.Visual.BorderThickness = new Thickness(2.4);
            }
            else if (mapped)
            {
                zone.Visual.BorderBrush = MappedStrokeBrush;
                zone.Visual.BorderThickness = new Thickness(1.6, 1.6, 1.6, 2.2);
            }
            else if (isFace)
            {
                zone.Visual.BorderBrush = FaceBorderBrush(zone.Button);
                zone.Visual.BorderThickness = new Thickness(1.5, 1.5, 1.5, 2.0);
            }
            else if (zone.IsBackButton)
            {
                zone.Visual.BorderBrush = BackZoneStrokeBrush;
                zone.Visual.BorderThickness = new Thickness(1.4, 1.4, 1.4, 2.2);
            }
            else
            {
                zone.Visual.BorderBrush = ZoneStrokeBrush;
                zone.Visual.BorderThickness = new Thickness(1.2, 1.2, 1.2, 1.8);
            }

            if (zone.IsBackButton && zone.InnerDetail is not null)
            {
                zone.InnerDetail.Background = selected
                    ? SelectedStrokeBrush
                    : mapped ? BackDetailMappedBrush : BackDetailDefaultBrush;
            }

            zone.Label.Foreground = mapped ? LabelMappedBrush : zone.Button switch
            {
                GamepadButtons.A => MapGreenBrush,
                GamepadButtons.B => MapRedBrush,
                GamepadButtons.X => MapBlueBrush,
                GamepadButtons.Y => MapYellowBrush,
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

        var padX = _forceDarkStageInk ? 14.0 : 0.0;
        var padY = _forceDarkStageInk ? 6.0 : 0.0;

        MapCallout[] MakeCallouts(MapCalloutEdge edge)
        {
            var group = groups[edge];
            var horizontal = edge is MapCalloutEdge.Top or MapCalloutEdge.Bottom;
            var outerWidth = horizontal ? Math.Min(152, width / Math.Max(1, group.Count()) - 12) : labelWidth;
            var innerWidth = Math.Max(36, outerWidth - padX);
            var alignment = horizontal ? TextAlignment.Center
                : edge == MapCalloutEdge.Left ? TextAlignment.Right : TextAlignment.Left;
            return group.Select(item =>
            {
                var label = ControlHelp.CreateCalloutLabel(null, TargetTextOf(item.Mapping!), innerWidth, alignment);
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
                label.Measure(new Size(innerWidth, double.PositiveInfinity));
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

        var topHeight = HorizontalCalloutHeight(top, padY);
        var bodyHeight = Math.Max(padHeight + 10, Math.Max(VerticalCalloutHeight(left, padY), VerticalCalloutHeight(right, padY)));
        var padTop = topHeight + (bodyHeight - padHeight) / 2;
        var bodyBottom = topHeight + bodyHeight;

        _canvas.Width = width;
        _canvas.Height = bodyBottom + HorizontalCalloutHeight(bottom, padY);
        _artScale.ScaleX = padScale;
        _artScale.ScaleY = padScale;
        Canvas.SetLeft(_artLayer, padLeft);
        Canvas.SetTop(_artLayer, padTop);
        PositionMapZones(padLeft, padTop, padScale);

        PlaceSideCallouts(left, leftSide: true, width, labelWidth, topHeight, bodyBottom, padY);
        PlaceSideCallouts(right, leftSide: false, width, labelWidth, topHeight, bodyBottom, padY);
        PlaceHorizontalCallouts(top, above: true, width, topHeight, padX, padY);
        PlaceHorizontalCallouts(bottom, above: false, width, bodyBottom, padX, padY);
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

    private static double VerticalCalloutHeight(MapCallout[] entries, double padY) =>
        entries.Sum(entry => entry.Label.DesiredSize.Height + padY) + Math.Max(0, entries.Length - 1) * MapCalloutGap;

    private static double HorizontalCalloutHeight(MapCallout[] entries, double padY) =>
        entries.Length == 0 ? 0 : entries.Max(entry => entry.Label.DesiredSize.Height + padY) + 16;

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
                or GamepadButtons.LeftShoulder or GamepadButtons.RightShoulder
                or GamepadButtons.DPadUp or GamepadButtons.DPadDown
                or GamepadButtons.DPadLeft or GamepadButtons.DPadRight ? ShoulderHitPadding : ZoneHitPadding;
            var padding = Math.Clamp(clearance * scale - 1, 0, hitPad);

            var vw = spec.Width * scale;
            var vh = spec.Height * scale;
            zone.Visual.Width = vw;
            zone.Visual.Height = vh;
            zone.Visual.CornerRadius = spec.Button switch
            {
                GamepadButtons.DPadUp => new CornerRadius(Math.Max(4, vw * 0.28), Math.Max(4, vw * 0.28), 2, 2),
                GamepadButtons.DPadDown => new CornerRadius(2, 2, Math.Max(4, vw * 0.28), Math.Max(4, vw * 0.28)),
                GamepadButtons.DPadLeft => new CornerRadius(Math.Max(4, vh * 0.28), 2, 2, Math.Max(4, vh * 0.28)),
                GamepadButtons.DPadRight => new CornerRadius(2, Math.Max(4, vh * 0.28), Math.Max(4, vh * 0.28), 2),
                GamepadButtons.LeftTrigger or GamepadButtons.RightTrigger => new CornerRadius(Math.Max(6, vh * 0.42), Math.Max(6, vh * 0.42), 4, 4),
                GamepadButtons.LeftShoulder or GamepadButtons.RightShoulder => new CornerRadius(Math.Max(5, vh * 0.34), Math.Max(5, vh * 0.34), 4, 4),
                _ when spec.Round => new CornerRadius(Math.Min(vw, vh) / 2),
                _ when spec.IsBackButton => new CornerRadius(Math.Max(7, vh * 0.34)),
                _ => new CornerRadius(6)
            };

            if (zone.Button is GamepadButtons.LeftThumb or GamepadButtons.RightThumb && zone.InnerDetail is not null)
            {
                var cap = Math.Min(vw, vh) * 0.68;
                zone.InnerDetail.Width = cap;
                zone.InnerDetail.Height = cap;
                zone.InnerDetail.CornerRadius = new CornerRadius(cap / 2);
            }
            else if (zone.HighlightSheen is not null)
            {
                zone.HighlightSheen.Width = vw * 0.64;
                zone.HighlightSheen.Height = vh * 0.34;
                zone.HighlightSheen.Margin = new Thickness(0, Math.Max(1.5, vh * 0.08), 0, 0);
            }

            var fontScale = spec.Button switch
            {
                GamepadButtons.DPadUp or GamepadButtons.DPadDown or GamepadButtons.DPadLeft or GamepadButtons.DPadRight => 0.44,
                GamepadButtons.LeftThumb or GamepadButtons.RightThumb => 0.28,
                _ when spec.IsBackButton => 0.46,
                _ => 0.50
            };
            zone.Label.FontSize = Math.Clamp(Math.Min(vw, vh) * fontScale, 8.5, 15.5);
            var content = (Grid)zone.Hit.Content;
            content.Width = zone.Hit.Width = vw + padding * 2;
            content.Height = zone.Hit.Height = vh + padding * 2;
            zone.Hit.CornerRadius = new CornerRadius(spec.Round ? zone.Hit.Width / 2 : spec.IsBackButton ? 9 : 6);
            Canvas.SetLeft(zone.Hit, zone.Center.X - zone.Hit.Width / 2);
            Canvas.SetTop(zone.Hit, zone.Center.Y - zone.Hit.Height / 2);
        }
    }

    private void PlaceSideCallouts(MapCallout[] entries, bool leftSide, double width, double labelWidth,
        double top, double bottom, double padY)
    {
        var remaining = VerticalCalloutHeight(entries, padY);
        var labelX = leftSide ? 0 : width - labelWidth;
        var lineX = leftSide ? labelWidth + 4 : labelX - 4;
        var elbowX = leftSide ? lineX + 8 : lineX - 8;
        foreach (var entry in entries.OrderBy(entry => entry.Zone.Center.Y))
        {
            var outerHeight = entry.Label.DesiredSize.Height + padY;
            var y = Math.Clamp(entry.Zone.Center.Y - outerHeight / 2, top, Math.Max(top, bottom - remaining));
            var lineY = y + outerHeight / 2;
            AddMapCallout(entry, labelX, y, new(lineX, lineY), new(elbowX, lineY), entry.Zone.Center);
            top = y + outerHeight + MapCalloutGap;
            remaining -= outerHeight + MapCalloutGap;
        }
    }

    private void PlaceHorizontalCallouts(MapCallout[] entries, bool above, double width, double edge, double padX, double padY)
    {
        var ordered = entries.OrderBy(entry => entry.Zone.Center.X).ToArray();
        for (var i = 0; i < ordered.Length; i++)
        {
            var entry = ordered[i];
            var outerWidth = entry.Label.Width + padX;
            var outerHeight = entry.Label.DesiredSize.Height + padY;
            var x = ordered.Length == 1
                ? Math.Clamp(entry.Zone.Center.X, outerWidth / 2, width - outerWidth / 2)
                : (i + 0.5) * width / ordered.Length;
            var y = above ? edge - 16 - outerHeight : edge + 13;
            var lineY = above ? edge - 13 : edge + 9;
            AddMapCallout(entry, x - outerWidth / 2, y, new(x, lineY),
                new(x, above ? edge + 2 : edge - 3), entry.Zone.Center);
        }
    }

    private void AddMapCallout(MapCallout entry, double x, double y, params Point[] points)
    {
        var line = ControlHelp.CreateCalloutLine(points);
        UIElement badge = _forceDarkStageInk
            ? new Border
            {
                Background = CalloutPillBg,
                BorderBrush = CalloutPillBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2, 6, 2),
                Child = entry.Label
            }
            : entry.Label;
        Canvas.SetLeft(badge, double.IsFinite(x) ? x : 0);
        Canvas.SetTop(badge, double.IsFinite(y) ? y : 0);
        _canvas.Children.Insert(Math.Min(1, _canvas.Children.Count), line);
        _canvas.Children.Add(badge);
        _mapCallouts.Add(line);
        _mapCallouts.Add(badge);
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
            Source = GetBrandBitmap(info),
            Width = info.BaseImageWidth,
            Height = info.BaseImageHeight,
            Opacity = _forceDarkStageInk ? 0.98 : 0.92,
            Stretch = Stretch.Fill
        };
        layer.Children.Add(img);

        // 十字键中心轴枢：连接四个非重叠方向键臂，消除难看的十字重叠网格
        var up = info.Zones.FirstOrDefault(z => z.Button == GamepadButtons.DPadUp);
        var down = info.Zones.FirstOrDefault(z => z.Button == GamepadButtons.DPadDown);
        if (up.Width > 0 && down.Width > 0)
        {
            var hubCx = up.X + up.Width / 2;
            var hubCy = (up.Y + up.Height + down.Y) / 2;
            var hubSize = Math.Max(14, up.Width * 0.96);
            var hub = new Border
            {
                Width = hubSize,
                Height = hubSize,
                CornerRadius = new CornerRadius(4),
                Background = DpadHubBgBrush,
                BorderBrush = DpadHubBorderBrush,
                BorderThickness = new Thickness(1),
                Child = new Ellipse
                {
                    Width = Math.Max(5, hubSize * 0.34),
                    Height = Math.Max(5, hubSize * 0.34),
                    Fill = DpadHubDotBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Canvas.SetLeft(hub, hubCx - hubSize / 2);
            Canvas.SetTop(hub, hubCy - hubSize / 2);
            layer.Children.Add(hub);
        }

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
