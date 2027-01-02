using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

/// <summary>
/// 极光秘境（Nordic Aurora &amp; Crystal Prism Observatory）专属视觉引擎：
/// 三色极光光谱描边（碧翠 → 冰青 → 极夜紫）+ 右上极光光幕晕染 +
/// 晶面折射几何折线 + 四芒星芒（✦）+ 贝塞尔极光曲线顶饰 + 星芒棱镜选框。
/// </summary>
internal static class AuroraPrismVisuals
{
    internal static readonly Color DeepFjord = Color.FromArgb(255, 6, 17, 20);
    internal static readonly Color FjordTop = Color.FromArgb(255, 16, 40, 48);
    internal static readonly Color FjordBottom = Color.FromArgb(255, 7, 20, 26);
    internal static readonly Color AuroraJade = Color.FromArgb(255, 46, 232, 165);
    internal static readonly Color AuroraCyan = Color.FromArgb(255, 56, 217, 245);
    internal static readonly Color AuroraViolet = Color.FromArgb(255, 140, 120, 255);
    internal static readonly Color Starlight = Color.FromArgb(255, 232, 255, 250);
    internal static readonly Color PrismEdge = Color.FromArgb(255, 44, 126, 118);

    private static readonly SolidColorBrush StarlightBrush = new(Starlight);
    private static readonly SolidColorBrush JadeBrush = new(AuroraJade);
    private static readonly SolidColorBrush CyanBrush = new(AuroraCyan);
    private static readonly SolidColorBrush FacetFillBrush = new(Color.FromArgb(0x16, 56, 217, 245));
    private static readonly SolidColorBrush FacetLineBrush = new(Color.FromArgb(0x2E, 140, 245, 230));

    internal static LinearGradientBrush CreateAuroraSpectrumBrush(byte alpha = 0xE6) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 1),
        GradientStops =
        {
            new GradientStop { Color = Color.FromArgb(alpha, AuroraJade.R, AuroraJade.G, AuroraJade.B), Offset = 0 },
            new GradientStop { Color = Color.FromArgb(alpha, AuroraCyan.R, AuroraCyan.G, AuroraCyan.B), Offset = 0.52 },
            new GradientStop { Color = Color.FromArgb(alpha, AuroraViolet.R, AuroraViolet.G, AuroraViolet.B), Offset = 1 }
        }
    };

    /// <summary>将标准磁贴包裹为带极光光幕、晶面折线与四芒星徽的棱镜磁贴。</summary>
    internal static void MountTile(Border tile)
    {
        if (tile is not { Background: { } faceBrush, Child: { } content }) return;
        var padding = tile.Padding;
        var radius = tile.CornerRadius.TopLeft > 0 ? tile.CornerRadius.TopLeft : 9.0;
        tile.Child = null;
        tile.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        tile.BorderThickness = new Thickness(0);
        tile.Padding = new Thickness(0);
        tile.Child = new AuroraTileFace(faceBrush, content, padding, radius);
    }

    internal static bool HasFace(Border tile) => tile.Child is AuroraTileFace;

    internal static void SetTileOutline(Border tile, Color color, double thickness)
    {
        if (tile.Child is AuroraTileFace face)
            face.SetOutline(color, thickness);
    }

    /// <summary>
    /// 整窗 / 弹窗 / 抽屉极光外框：
    /// 三色极光光谱渐变外缘 + 顶部中央四芒星（✦）与双侧柔曲极光光带 +
    /// 四角半透明晶面三角折面 + 底部极光地平线微光。
    /// </summary>
    internal static Grid CreateFrame(Thickness margin, bool compact = false, double cornerRadius = 10)
    {
        var root = new Grid { IsHitTestVisible = false, Margin = margin };

        // 1. 全光谱极光外边框（碧翠 → 冰青 → 极夜紫）
        root.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(cornerRadius),
            BorderThickness = new Thickness(1.2),
            BorderBrush = CreateAuroraSpectrumBrush(0xCC)
        });

        // 2. 顶部极光帘幕弯弧光带 + 中央四芒星 + 伴星点阵
        var ribbons = new Path
        {
            StrokeThickness = compact ? 1.4 : 1.7,
            Stroke = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x00, 46, 232, 165), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xDC, 46, 232, 165), Offset = 0.30 },
                    new GradientStop { Color = Color.FromArgb(0xF0, 56, 217, 245), Offset = 0.50 },
                    new GradientStop { Color = Color.FromArgb(0xCC, 140, 120, 255), Offset = 0.72 },
                    new GradientStop { Color = Color.FromArgb(0x00, 140, 120, 255), Offset = 1 }
                }
            }
        };
        var facets = new Path { Fill = FacetFillBrush, Stroke = FacetLineBrush, StrokeThickness = 0.8 };
        var stars = new Path { Fill = StarlightBrush };

        root.Children.Add(facets);
        root.Children.Add(ribbons);
        root.Children.Add(stars);

        // 3. 底部柔和极光地平线流辉
        var edgeInset = Math.Max(14, cornerRadius + 6);
        root.Children.Add(new Border
        {
            Margin = new Thickness(edgeInset, 0, edgeInset, 1.5),
            Height = 1.4,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x00, 140, 120, 255), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x78, 140, 120, 255), Offset = 0.25 },
                    new GradientStop { Color = Color.FromArgb(0x9C, 56, 217, 245), Offset = 0.55 },
                    new GradientStop { Color = Color.FromArgb(0x88, 46, 232, 165), Offset = 0.80 },
                    new GradientStop { Color = Color.FromArgb(0x00, 46, 232, 165), Offset = 1 }
                }
            }
        });

        root.SizeChanged += (_, e) =>
        {
            var w = Math.Floor(e.NewSize.Width);
            var h = Math.Floor(e.NewSize.Height);
            if (w < 48 || h < 36) return;

            var cx = Math.Floor(w * 0.5);
            var span = Math.Min(w * 0.34, compact ? 92.0 : 148.0);

            // 双侧贝塞尔曲线极光飘带
            var ribbonGeo = new PathGeometry();
            var wave = new PathFigure { StartPoint = new Point(cx - span, 2.5), IsClosed = false, IsFilled = false };
            wave.Segments.Add(new BezierSegment
            {
                Point1 = new Point(cx - span * 0.52, 7.5),
                Point2 = new Point(cx - span * 0.22, 0.5),
                Point3 = new Point(cx, 3.5)
            });
            wave.Segments.Add(new BezierSegment
            {
                Point1 = new Point(cx + span * 0.22, 6.5),
                Point2 = new Point(cx + span * 0.52, 0.5),
                Point3 = new Point(cx + span, 2.5)
            });
            ribbonGeo.Figures.Add(wave);
            ribbons.Data = ribbonGeo;

            // 左上与右下晶体棱面折角（极淡半透，完全不遮挡内容）
            var fSize = compact ? 14.0 : 20.0;
            facets.Data = new PathGeometry
            {
                Figures =
                {
                    Closed(new(2, 2), new(fSize, 2), new(2, fSize * 0.82)),
                    Closed(new(w - 2, h - 2), new(w - fSize, h - 2), new(w - 2, h - fSize * 0.82))
                }
            };

            // 顶部居中四芒星 + 两侧伴星点
            var starGroup = new GeometryGroup();
            starGroup.Children.Add(BuildFourPointStar(cx, 5.5, compact ? 4.2 : 5.2, compact ? 1.2 : 1.4));
            starGroup.Children.Add(new EllipseGeometry { Center = new Point(cx - span * 0.45, 5.0), RadiusX = 1.2, RadiusY = 1.2 });
            starGroup.Children.Add(new EllipseGeometry { Center = new Point(cx + span * 0.45, 4.5), RadiusX = 1.2, RadiusY = 1.2 });
            stars.Data = starGroup;
        };

        return root;
    }

    /// <summary>设置卡片右上角四芒星 + 极光微弧角标。</summary>
    internal static Canvas CreateCardTag()
    {
        var canvas = new Canvas
        {
            Name = "AuroraCardRibbon",
            Width = 30,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -6, 3, 0),
            IsHitTestVisible = false
        };
        var arc = new Path
        {
            StrokeThickness = 1.6,
            Stroke = CreateAuroraSpectrumBrush(0xE8),
            Data = new PathGeometry
            {
                Figures =
                {
                    new PathFigure
                    {
                        StartPoint = new Point(0, 6),
                        IsClosed = false,
                        IsFilled = false,
                        Segments =
                        {
                            new BezierSegment
                            {
                                Point1 = new Point(7, 2),
                                Point2 = new Point(14, 7),
                                Point3 = new Point(21, 4)
                            }
                        }
                    }
                }
            }
        };
        var star = new Path
        {
            Fill = StarlightBrush,
            Data = BuildFourPointStar(25, 4.5, 3.8, 1.0)
        };
        canvas.Children.Add(arc);
        canvas.Children.Add(star);
        return canvas;
    }

    /// <summary>专属极光星芒选框：三色光谱棱镜框 + 外层柔光 + 右上发光四芒星（✦）+ 左下星轨微弧。</summary>
    internal static Canvas CreateFocusOverlay()
    {
        var host = new Canvas { IsHitTestVisible = false };
        var outerGlow = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = CreateAuroraSpectrumBrush(0x4A),
            BorderThickness = new Thickness(4)
        };
        var prismBorder = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = CreateAuroraSpectrumBrush(0xF5),
            BorderThickness = new Thickness(2)
        };
        var star = new Path
        {
            Fill = StarlightBrush,
            Stroke = CyanBrush,
            StrokeThickness = 0.6,
            Data = BuildFourPointStar(7, 7, 6.5, 1.8)
        };
        var microStar = new Path
        {
            Fill = JadeBrush,
            Data = BuildFourPointStar(4, 4, 3.4, 0.9)
        };
        host.Children.Add(outerGlow);
        host.Children.Add(prismBorder);
        host.Children.Add(star);
        host.Children.Add(microStar);
        return host;
    }

    internal static void PositionFocusOverlay(Canvas host, double width, double height, double radius = 9)
    {
        if (host.Children.Count < 4 || width < 8 || height < 8) return;
        var outerGlow = (Border)host.Children[0];
        var prismBorder = (Border)host.Children[1];
        var star = (Path)host.Children[2];
        var microStar = (Path)host.Children[3];

        var r = Math.Clamp(radius, 4, 12);
        outerGlow.Width = width + 7;
        outerGlow.Height = height + 7;
        outerGlow.CornerRadius = new CornerRadius(r + 3.5);
        Canvas.SetLeft(outerGlow, -3.5);
        Canvas.SetTop(outerGlow, -3.5);

        prismBorder.Width = width;
        prismBorder.Height = height;
        prismBorder.CornerRadius = new CornerRadius(r);
        Canvas.SetLeft(prismBorder, 0);
        Canvas.SetTop(prismBorder, 0);

        // 右上角主星芒 + 左下角伴星芒收贴角沿，避免顶/底边缘被滚动视口裁切
        Canvas.SetLeft(star, Math.Max(0, width - 13));
        Canvas.SetTop(star, -1);

        Canvas.SetLeft(microStar, 1);
        Canvas.SetTop(microStar, Math.Max(0, height - 9));
    }

    internal static PathGeometry BuildFourPointStar(double cx, double cy, double outerR, double innerR)
    {
        var fig = new PathFigure { StartPoint = new Point(cx, cy - outerR), IsClosed = true, IsFilled = true };
        fig.Segments.Add(new LineSegment { Point = new Point(cx + innerR, cy - innerR) });
        fig.Segments.Add(new LineSegment { Point = new Point(cx + outerR, cy) });
        fig.Segments.Add(new LineSegment { Point = new Point(cx + innerR, cy + innerR) });
        fig.Segments.Add(new LineSegment { Point = new Point(cx, cy + outerR) });
        fig.Segments.Add(new LineSegment { Point = new Point(cx - innerR, cy + innerR) });
        fig.Segments.Add(new LineSegment { Point = new Point(cx - outerR, cy) });
        fig.Segments.Add(new LineSegment { Point = new Point(cx - innerR, cy - innerR) });
        return new PathGeometry { Figures = { fig } };
    }

    private sealed class AuroraTileFace : Grid
    {
        private readonly Border _outer;
        private readonly Border _auroraVeil;
        private readonly Path _facets;
        private readonly Path _star;
        private readonly double _radius;

        internal AuroraTileFace(Brush background, UIElement content, Thickness padding, double radius)
        {
            _radius = radius;

            // 右上极光光幕晕染
            _auroraVeil = new Border
            {
                CornerRadius = new CornerRadius(radius),
                Opacity = 0.56,
                IsHitTestVisible = false,
                Background = new RadialGradientBrush
                {
                    Center = new Point(0.88, 0.12),
                    GradientOrigin = new Point(0.92, 0.08),
                    RadiusX = 0.85,
                    RadiusY = 0.78,
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0x64, 46, 232, 165), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(0x36, 56, 217, 245), Offset = 0.45 },
                        new GradientStop { Color = Color.FromArgb(0x16, 140, 120, 255), Offset = 0.78 },
                        new GradientStop { Color = Color.FromArgb(0x00, 140, 120, 255), Offset = 1 }
                    }
                }
            };

            // 精致晶面折线
            _facets = new Path
            {
                Stroke = FacetLineBrush,
                StrokeThickness = 0.9,
                IsHitTestVisible = false
            };

            // 右上四芒星标
            _star = new Path
            {
                Fill = StarlightBrush,
                Opacity = 0.82,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 5, 0),
                IsHitTestVisible = false,
                Data = BuildFourPointStar(4, 4, 3.8, 1.0)
            };

            var innerFrame = new Border
            {
                Margin = new Thickness(2.5),
                CornerRadius = new CornerRadius(Math.Max(0, radius - 2.5)),
                BorderThickness = new Thickness(0.8),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 180, 252, 240)),
                IsHitTestVisible = false
            };

            var faceGrid = new Grid();
            faceGrid.Children.Add(_auroraVeil);
            faceGrid.Children.Add(_facets);
            faceGrid.Children.Add(innerFrame);
            faceGrid.Children.Add(_star);
            faceGrid.Children.Add(new Border { Padding = padding, Child = content });

            _outer = new Border
            {
                Background = background,
                CornerRadius = new CornerRadius(radius),
                BorderThickness = new Thickness(1.2),
                BorderBrush = CreateAuroraSpectrumBrush(0xA8),
                Child = faceGrid
            };

            Children.Add(_outer);

            SizeChanged += (_, e) =>
            {
                var w = Math.Floor(e.NewSize.Width);
                var h = Math.Floor(e.NewSize.Height);
                if (w < 36 || h < 36) return;
                // 右上微细棱镜折面线 + 左下反向折射细线
                var f = Math.Min(w, h) * 0.28;
                _facets.Data = new PathGeometry
                {
                    Figures =
                    {
                        Trace(new Point(w - f * 1.45, 2), new Point(w - f * 0.55, f * 0.62), new Point(w - 2, f * 1.15)),
                        Trace(new Point(2, h - f * 0.72), new Point(f * 0.78, h - 2))
                    }
                };
            };
        }

        internal void SetOutline(Color color, double thickness)
        {
            var focused = thickness > 1.4;
            _outer.BorderBrush = focused ? CreateAuroraSpectrumBrush(0xFF) : CreateAuroraSpectrumBrush(0xA8);
            _outer.BorderThickness = new Thickness(focused ? 2.1 : 1.2);
            _auroraVeil.Opacity = focused ? 0.92 : 0.56;
            _star.Opacity = focused ? 1.0 : 0.82;
        }
    }

    private static PathFigure Closed(Point first, params Point[] rest)
    {
        var f = new PathFigure { StartPoint = first, IsClosed = true, IsFilled = true };
        foreach (var p in rest) f.Segments.Add(new LineSegment { Point = p });
        return f;
    }

    private static PathFigure Trace(Point first, params Point[] rest)
    {
        var f = new PathFigure { StartPoint = first, IsClosed = false, IsFilled = false };
        foreach (var p in rest) f.Segments.Add(new LineSegment { Point = p });
        return f;
    }
}
