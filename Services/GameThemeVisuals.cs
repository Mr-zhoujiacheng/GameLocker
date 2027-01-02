using System.Runtime.CompilerServices;
using GameLocker.Controls;
using GameLocker.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLocker.Services;

internal static class GameThemeVisuals
{
    private const string ChromeName = "LauncherGameThemeChrome";
    internal const string PanelOptionTag = "PanelOption";
    private static readonly FontFamily ReadingFont = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily CyberTitleFont = new("Cascadia Mono, Microsoft JhengHei UI, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily MechaTitleFont = new("Bahnschrift, SimHei, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily GoldTitleFont = new("Georgia, SimSun, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily GlassTitleFont = new("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily VoyageTitleFont = new("Bahnschrift SemiCondensed, DengXian, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily PaperTitleFont = new("Georgia, KaiTi, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily MistTitleFont = new("Segoe UI Semilight, Microsoft YaHei UI, Segoe UI");
    private static readonly ConditionalWeakTable<Frame, FrameSkin> Frames = new();
    private static readonly ConditionalWeakTable<Page, PageTypography> Typography = new();
    private static readonly ConditionalWeakTable<DependencyObject, OriginalCorner> Corners = new();

    private sealed record OriginalCorner(object Value);

    private sealed class FrameSkin
    {
        internal TileTheme Theme;
        internal double WindowCornerRadius;
        internal Brush? DefaultBackground;
        internal List<WeakReference<Page>> CachedPages { get; } = [];
    }

    private sealed class PageTypography
    {
        internal TileTheme? Theme;
    }

    internal static FontFamily HintFont(TileTheme theme) => theme switch
    {
        TileTheme.PixelArcade => PixelArcadeVisuals.Type,
        TileTheme.RetroCrt => RetroCrtVisuals.MonoFont,
        _ => ReadingFont
    };

    internal static FontFamily HeadingFont(TileTheme theme) => theme switch
    {
        TileTheme.PixelArcade => PixelArcadeVisuals.Type,
        TileTheme.Cyberpunk => CyberTitleFont,
        TileTheme.MechaWorkshop => MechaTitleFont,
        TileTheme.BlackGold => GoldTitleFont,
        TileTheme.NeonCyber => GlassTitleFont,
        TileTheme.NightVoyage => VoyageTitleFont,
        TileTheme.WarmPaper => PaperTitleFont,
        TileTheme.SilverMist => MistTitleFont,
        TileTheme.PopComic => PopComicVisuals.TitleFont,
        TileTheme.RetroCrt => RetroCrtVisuals.MonoFont,
        TileTheme.CrimsonObsidian => MechaTitleFont,
        TileTheme.AuroraEmerald => GlassTitleFont,
        TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch => GlassTitleFont,
        _ => ReadingFont
    };

    internal static double PanelCornerRadius(TileTheme theme, double defaultRadius = 10) => theme switch
    {
        TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt => 0,
        TileTheme.MechaWorkshop => 2,
        TileTheme.NightVoyage => 3,
        TileTheme.PopComic or TileTheme.CrimsonObsidian => 4,
        TileTheme.BigScreenXbox => Math.Min(defaultRadius, 7),
        TileTheme.NeonCyber => Math.Min(defaultRadius, TileStyle.Radius),
        TileTheme.AuroraEmerald => Math.Min(defaultRadius, 10),
        _ => defaultRadius
    };

    internal static void ApplyPanelDetailsTo(UIElement element, TileTheme theme, bool popup = false, bool useMechaCardMount = true) =>
        ApplyPanelDetails(element, theme, popup: popup, useMechaCardMount: useMechaCardMount);

    /// <summary>方角几何美学主题（赛博/像素/机甲/荧光终端/绯红暗刃）：浮动居中时也保持方角，确保外缘线框与窗口边界严丝合缝。</summary>
    internal static bool UsesSquareWindowCorners(TileTheme theme) =>
        theme is TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.MechaWorkshop
            or TileTheme.RetroCrt or TileTheme.CrimsonObsidian;

    internal static Grid? CreateDialogFrame(TileTheme theme) =>
        CreateWindowChrome(theme, compact: true, cornerRadius: LauncherPageTheme.PopupRadius(theme));

    /// <summary>抽屉卡片（手牌与居中大卡）复用的各主题专属装饰框，完全穿透命中测试。</summary>
    internal static Grid CreateDrawerChrome(TileTheme theme, double cornerRadius)
    {
        var chrome = CreateWindowChrome(theme, compact: true, cornerRadius: cornerRadius);
        chrome.IsHitTestVisible = false;
        return chrome;
    }

    /// <summary>
    /// 统一整窗 / 弹窗 / 卡包外缘线框：零外部 Margin，直接贴齐窗口四边成为软件窗口边缘，同步覆盖全部 10 套主题。
    /// </summary>
    private static Grid CreateWindowChrome(TileTheme theme, bool compact, double cornerRadius)
    {
        var radius = UsesSquareWindowCorners(theme) ? 0 : cornerRadius;
        return theme switch
        {
            TileTheme.PixelArcade => PixelArcadeVisuals.CreateFrame(new Thickness(0), cabinet: true),
            TileTheme.MechaWorkshop => MechaConsole.CreateChassis(compact: compact),
            TileTheme.BlackGold => GoldWindowFrame(radius, compact),
            TileTheme.NeonCyber => GlassFrame(radius, new Thickness(0)),
            TileTheme.NightVoyage => VoyageFrame(radius, new Thickness(0)),
            TileTheme.WarmPaper => PaperFrame(radius, new Thickness(0)),
            TileTheme.SilverMist => MistFrame(radius, new Thickness(0)),
            TileTheme.PopComic => PopComicVisuals.CreateFrame(new Thickness(0), compact: compact, cornerRadius: radius),
            TileTheme.RetroCrt => RetroCrtVisuals.CreateFrame(new Thickness(0), compact: compact),
            TileTheme.CrimsonObsidian => CrimsonBladeVisuals.CreateFrame(new Thickness(0), compact: compact),
            TileTheme.AuroraEmerald => AuroraPrismVisuals.CreateFrame(new Thickness(0), compact: compact, cornerRadius: radius),
            TileTheme.BigScreenPlayStation => PlayStationWindowFrame(radius, compact),
            TileTheme.BigScreenXbox => XboxWindowFrame(radius, compact),
            TileTheme.BigScreenSwitch => SwitchWindowFrame(radius, compact),
            _ => CyberWindowFrame()
        };
    }

    private static Grid PlayStationWindowFrame(double radius, bool compact)
    {
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(0),
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x8880D4FF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x3E467CB4), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0x6E60C8FF), Offset = 1 }
                }
            }
        });
        // PS5 标志性顶部蓝光呼吸灯条
        chrome.Children.Add(new Border
        {
            Width = compact ? 132 : 188,
            Height = 2,
            Margin = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x0060C8FF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0xC860C8FF), Offset = 0.30 },
                    new GradientStop { Color = ColorOf(0xFFE0F6FF), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0xC860C8FF), Offset = 0.70 },
                    new GradientStop { Color = ColorOf(0x0060C8FF), Offset = 1 }
                }
            }
        });
        return chrome;
    }

    private static Grid XboxWindowFrame(double radius, bool compact)
    {
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(0),
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x842ED852), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x463B4C42), Offset = 0.32 },
                    new GradientStop { Color = ColorOf(0x3828322C), Offset = 1 }
                }
            }
        });
        // Xbox Guide 顶部翡翠绿徽章灯条
        chrome.Children.Add(new Border
        {
            Width = compact ? 76 : 112,
            Height = 2.5,
            Margin = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(1.25),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x002ED852), Offset = 0 },
                    new GradientStop { Color = ColorOf(0xE02ED852), Offset = 0.20 },
                    new GradientStop { Color = ColorOf(0xFF5CF27E), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0xE02ED852), Offset = 0.80 },
                    new GradientStop { Color = ColorOf(0x002ED852), Offset = 1 }
                }
            }
        });
        return chrome;
    }

    private static Grid SwitchWindowFrame(double radius, bool compact)
    {
        var day = SwitchThemeClock.IsDaytimeNow();
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(0),
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            BorderBrush = Paint(day ? 0x3A1E2838u : 0x48FFFFFFu)
        });
        // Nintendo Switch 2 双侧 Joy-Con 霓虹青 / 霓虹红极简顶条
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top
        };
        var segWidth = compact ? 34.0 : 46.0;
        bar.Children.Add(new Border
        {
            Width = segWidth,
            Height = 2.5,
            CornerRadius = new CornerRadius(1.25),
            Background = Paint(day ? 0xE600A8E8u : 0xF032D6F5u)
        });
        bar.Children.Add(new Border
        {
            Width = segWidth,
            Height = 2.5,
            CornerRadius = new CornerRadius(1.25),
            Background = Paint(day ? 0xE6FF4B4Bu : 0xF0FF5A52u)
        });
        chrome.Children.Add(bar);
        return chrome;
    }

    private static Grid GoldWindowFrame(double radius, bool compact)
    {
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(0),
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0xCCF5D38A), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x78A88547), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0xB8E0BA6E), Offset = 1 }
                }
            }
        });
        var crest = new Grid
        {
            Width = compact ? 104 : 132, Height = compact ? 10 : 12, Margin = new Thickness(0, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center
        };
        crest.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = GoldRule() });
        var gem = compact ? 5 : 6;
        crest.Children.Add(new Path
        {
            Data = new RectangleGeometry { Rect = new Rect(0, 0, gem, gem) },
            Fill = Paint(0xFFF5D38A), RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform { Angle = 45 },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        chrome.Children.Add(crest);

        var corners = new Path
        {
            Stroke = Paint(0xC8F5D38A),
            StrokeThickness = 1.2,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        chrome.Children.Add(corners);
        chrome.SizeChanged += (_, e) =>
        {
            var width = Math.Floor(e.NewSize.Width);
            var height = Math.Floor(e.NewSize.Height);
            if (width < 48 || height < 48) return;
            var inset = radius > 0 ? Math.Max(4, radius * 0.45) : 3.5;
            var arm = compact ? 9.0 : 13.0;
            corners.Data = new PathGeometry
            {
                Figures =
                {
                    TraceFigure(false, new(inset, inset + arm), new(inset, inset), new(inset + arm, inset)),
                    TraceFigure(false, new(width - inset - arm, inset), new(width - inset, inset), new(width - inset, inset + arm)),
                    TraceFigure(false, new(width - inset, height - inset - arm), new(width - inset, height - inset), new(width - inset - arm, height - inset)),
                    TraceFigure(false, new(inset + arm, height - inset), new(inset, height - inset), new(inset, height - inset - arm))
                }
            };
        };
        return chrome;
    }

    private static FrameSkin GetOrCreateFrameSkin(Frame frame) => Frames.GetValue(frame, owner =>
    {
        var skin = new FrameSkin
        {
            Theme = SettingsService.Current.EffectiveTileTheme,
            DefaultBackground = owner.Background
        };
        owner.Navigated += (_, args) =>
        {
            if (args.Content is not Page page) return;
            TrackCachedPage(skin, page);
            ApplyPage(page, skin.Theme, skin.WindowCornerRadius);
        };
        return skin;
    });

    private static void TrackCachedPage(FrameSkin skin, Page page)
    {
        if (page.NavigationCacheMode != Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Disabled &&
            !skin.CachedPages.Any(reference => reference.TryGetTarget(out var cached) && ReferenceEquals(cached, page)))
            skin.CachedPages.Add(new WeakReference<Page>(page));
    }

    internal static void SetWindowCornerRadius(Frame frame, double radius)
    {
        var state = GetOrCreateFrameSkin(frame);
        if (Math.Abs(state.WindowCornerRadius - radius) < 0.01) return;
        state.WindowCornerRadius = radius;
        state.CachedPages.RemoveAll(reference => !reference.TryGetTarget(out _));
        foreach (var reference in state.CachedPages)
            if (reference.TryGetTarget(out var cached) && !ReferenceEquals(cached, frame.Content))
                ApplyPage(cached, state.Theme, state.WindowCornerRadius);
        if (frame.Content is Page current)
        {
            TrackCachedPage(state, current);
            ApplyPage(current, state.Theme, state.WindowCornerRadius);
        }
    }

    internal static void ApplyFrame(Frame frame, AppSettings settings)
    {
        var theme = settings.EffectiveTileTheme;
        var state = GetOrCreateFrameSkin(frame);
        if (state.Theme != theme)
        {
            state.CachedPages.RemoveAll(reference => !reference.TryGetTarget(out _));
            foreach (var reference in state.CachedPages)
                if (reference.TryGetTarget(out var cached) && !ReferenceEquals(cached, frame.Content))
                    ApplyPage(cached, theme, state.WindowCornerRadius);
        }
        state.Theme = theme;
        frame.Background = !settings.GlassEffect && state.Theme == TileTheme.MechaWorkshop
            ? LauncherPageTheme.WorkSurface : state.DefaultBackground;
        if (frame.Content is Page current)
        {
            TrackCachedPage(state, current);
            ApplyPage(current, state.Theme, state.WindowCornerRadius);
        }
    }

    private static void ApplyPage(Page? page, TileTheme theme, double windowCornerRadius)
    {
        if (page?.Content is not UIElement content) return;
        var typography = Typography.GetValue(page, static _ => new PageTypography());
        var previousTheme = typography.Theme;
        if (previousTheme != theme)
        {
            ApplyTypography(content, theme);
            if (page is SettingsPage settingsPage) settingsPage.ApplyCategoryTheme(theme);
            typography.Theme = theme;
        }
        if (content is not Panel root) return;
        // 首次引导页采用无边框通透玻璃样式，不叠加主题外框描边，也不覆盖其圆角布局。
        if (page is OnboardingPage) return;
        var hasDetails = HasPanelDetails(theme);
        var isLibrary = page is GameLibraryPage;
        var chromeRadius = isLibrary || UsesSquareWindowCorners(theme) ? 0 : windowCornerRadius;
        var lightBit = LauncherAppearance.UsesLightPages(theme) ? 1 : 0;
        var chromeKey = ((int)theme << 9) | (lightBit << 8) | (int)Math.Round(chromeRadius);
        var current = root.Children.OfType<Grid>().FirstOrDefault(grid => grid.Name == ChromeName);
        var hadPanelDetails = current?.Tag is int oldKey && HasPanelDetails((TileTheme)(oldKey >> 9));
        var chromeUnchanged = current is not null && current.Tag is int value && value == chromeKey;
        if (current is not null && !chromeUnchanged)
            root.Children.Remove(current);

        if (page is not MainPage && (hadPanelDetails || hasDetails || (isLibrary && previousTheme != theme)))
            ApplyPanelDetails(root, theme, useMechaCardMount: true);

        foreach (var layer in root.Children.OfType<Canvas>())
            if (layer.Tag is WeakReference<SelectionGlow> reference && reference.TryGetTarget(out var glow))
                glow.SetPageStyle(theme);

        if (page is GameLibraryPage libraryPage)
            libraryPage.ApplyThemeVisuals(theme);
        else if (page is AboutPage aboutPage)
            aboutPage.ApplyThemeVisuals(theme);
        else if (page is WidgetPage widgetPage)
            widgetPage.ApplyThemeVisuals(theme);

        if (chromeUnchanged) return;

        var chrome = CreateWindowChrome(theme, compact: isLibrary || page is not MainPage, cornerRadius: chromeRadius);
        chrome.Name = ChromeName;
        chrome.Tag = chromeKey;
        Grid.SetRowSpan(chrome, 99);
        Grid.SetColumnSpan(chrome, 99);
        Canvas.SetZIndex(chrome, 200);
        root.Children.Add(chrome);
    }

    internal static void ApplyTypography(UIElement element, TileTheme theme, bool tileContent = false)
    {
        switch (element)
        {
            case SettingsHeader header:
                header.ApplyTypography(theme, HeadingFont(theme));
                break;
            case GamepadHintBar hint:
                hint.ApplyTypography(theme);
                break;
            case TextBlock { Name: "CategoryTitle" or "PageTitle" or "WidgetTitle" or "AboutProductName" } title:
                title.FontFamily = HeadingFont(theme);
                break;
            case TextBlock { Name: "EditModeLabel" } label:
                label.FontFamily = HintFont(theme);
                break;
            case TextBlock text when tileContent || theme != TileTheme.PixelArcade:
                PixelArcadeVisuals.ApplyLabel(text, theme == TileTheme.PixelArcade);
                break;
            case Panel panel:
                var inTiles = tileContent || panel.Name == "TileHost";
                foreach (var child in panel.Children) ApplyTypography(child, theme, inTiles);
                break;
            case Border { Child: { } child }:
                ApplyTypography(child, theme, tileContent);
                break;
            case ScrollViewer { Content: UIElement scrollContent }:
                ApplyTypography(scrollContent, theme, tileContent);
                break;
            case UserControl { Content: UIElement userControlContent }:
                ApplyTypography(userControlContent, theme, tileContent);
                break;
            case ContentControl { Content: UIElement content }:
                ApplyTypography(content, theme, tileContent);
                break;
        }
    }

    private static bool HasPanelDetails(TileTheme theme) =>
        theme is TileTheme.Cyberpunk or TileTheme.MechaWorkshop or TileTheme.PixelArcade
            or TileTheme.PopComic or TileTheme.RetroCrt
            or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald
            or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch ||
        LauncherAppearance.UsesSharedPanelMaterial(theme);

    internal static void ApplyTile(Border tile, TileTheme theme, Color? railColor = null)
    {
        if (theme == TileTheme.MechaWorkshop)
        {
            MechaConsole.MountTile(tile);
            return;
        }
        if (theme == TileTheme.PopComic)
        {
            PopComicVisuals.MountTile(tile);
            return;
        }
        if (theme == TileTheme.RetroCrt)
        {
            RetroCrtVisuals.MountTile(tile);
            return;
        }
        if (theme == TileTheme.CrimsonObsidian)
        {
            CrimsonBladeVisuals.MountTile(tile);
            return;
        }
        if (theme == TileTheme.AuroraEmerald)
        {
            AuroraPrismVisuals.MountTile(tile);
            return;
        }
        if (theme is not (TileTheme.PixelArcade or TileTheme.Cyberpunk or TileTheme.BlackGold
                or TileTheme.NightVoyage or TileTheme.NeonCyber)
            || tile.Background is not LinearGradientBrush
            || tile.Child is not { } content) return;

        var arcade = theme == TileTheme.PixelArcade;
        var skin = theme == TileTheme.Cyberpunk ? new CyberTileSkin(railColor) : new Grid();
        if (arcade)
        {
            skin.Children.Add(PixelArcadeVisuals.CreateFrame(new Thickness(0), cabinet: false));
            PixelArcadeVisuals.StyleTileContent(content);
        }
        if (theme == TileTheme.BlackGold) skin.Children.Add(GoldTile(tile.CornerRadius.TopLeft));
        if (theme == TileTheme.NightVoyage) skin.Children.Add(VoyageFrame(tile.CornerRadius.TopLeft, new Thickness(1)));
        if (theme == TileTheme.NeonCyber) skin.Children.Add(GlassTileSheen());
        var padding = tile.Padding;
        tile.Child = null;
        tile.Padding = new Thickness(0);
        skin.Children.Add(new Border
        {
            Padding = padding,
            Margin = theme switch
            {
                TileTheme.PixelArcade => new Thickness(4, 4, 4, 6),
                TileTheme.BlackGold => new Thickness(4),
                TileTheme.NightVoyage or TileTheme.NeonCyber => new Thickness(0),
                _ => new Thickness(3, 4, 3, 4)
            },
            Child = content
        });
        tile.Child = skin;
    }

    private static Grid GlassTileSheen()
    {
        var sheen = Overlay();
        sheen.Children.Add(new Border
        {
            Margin = new Thickness(6, 1, 6, 0), Height = 1,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x00DCEEFF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x9AEAF6FF), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0x00DCEEFF), Offset = 1 }
                }
            }
        });
        return sheen;
    }

    private static Grid GlassFrame(double radius, Thickness inset)
    {
        var frame = Overlay();
        frame.Margin = inset;
        frame.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x9CE8F6FF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x4C86B8DC), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0x6EBAE6FF), Offset = 1 }
                }
            }
        });
        var edgeInset = Math.Max(10, radius + 4);
        frame.Children.Add(new Border
        {
            Margin = new Thickness(edgeInset, 1, edgeInset, 0),
            Height = 1.2, VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x00E4F3FF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0xB4F2FAFF), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0x00E4F3FF), Offset = 1 }
                }
            }
        });
        frame.Children.Add(new Border
        {
            Margin = new Thickness(edgeInset + 8, 0, edgeInset + 8, 1),
            Height = 1, VerticalAlignment = VerticalAlignment.Bottom,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x009BE2FF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x4CAEE8FF), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0x009BE2FF), Offset = 1 }
                }
            }
        });
        return frame;
    }

    private static Grid PaperFrame(double radius, Thickness inset)
    {
        var frame = Overlay();
        frame.Margin = inset;
        frame.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
            BorderBrush = Paint(0xA8C8B69E)
        });
        var headerMark = new Grid
        {
            Width = 104, Height = 6, Margin = new Thickness(0, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center
        };
        headerMark.Children.Add(new Border
        {
            Height = 1, VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x00B8532A), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x64B8532A), Offset = 0.30 },
                    new GradientStop { Color = ColorOf(0x64B8532A), Offset = 0.70 },
                    new GradientStop { Color = ColorOf(0x00B8532A), Offset = 1 }
                }
            }
        });
        headerMark.Children.Add(new Border
        {
            Width = 36, Height = 2.5, CornerRadius = new CornerRadius(1.25),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Background = Paint(0xD2B8532A)
        });
        frame.Children.Add(headerMark);
        return frame;
    }

    private static Grid MistFrame(double radius, Thickness inset)
    {
        var frame = Overlay();
        frame.Margin = inset;
        frame.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0xCCFFFFFF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0xAA95B1CE), Offset = 0.55 },
                    new GradientStop { Color = ColorOf(0xB87E9EC4), Offset = 1 }
                }
            }
        });
        var edgeInset = Math.Max(12, radius + 4);
        frame.Children.Add(new Border
        {
            Margin = new Thickness(edgeInset, 1, edgeInset, 0),
            Height = 1.2, VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x00FFFFFF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0xE8FFFFFF), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0x00FFFFFF), Offset = 1 }
                }
            }
        });
        frame.Children.Add(new Border
        {
            Margin = new Thickness(edgeInset + 10, 0, edgeInset + 10, 1),
            Height = 1, VerticalAlignment = VerticalAlignment.Bottom,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x002563EB), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x442563EB), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0x002563EB), Offset = 1 }
                }
            }
        });
        return frame;
    }

    private static Grid VoyageFrame(double radius, Thickness inset)
    {
        var frame = Overlay();
        frame.Margin = inset;
        frame.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0xDC557CAE), Offset = 0 },
                    new GradientStop { Color = ColorOf(0xB83A587E), Offset = 0.55 },
                    new GradientStop { Color = ColorOf(0xCC4B709C), Offset = 1 }
                }
            }
        });
        frame.Children.Add(VoyageBeacon(new Thickness(radius > 0 ? Math.Max(10, radius + 4) : 6, 1, 0, 0)));
        frame.Children.Add(new Border
        {
            Width = 34, Height = 1.5, Margin = new Thickness(0, 0, radius > 0 ? Math.Max(10, radius + 4) : 8, 1.5),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x00FFB946), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x88FFB946), Offset = 1 }
                }
            }
        });
        return frame;
    }

    private static StackPanel VoyageBeacon(Thickness margin)
    {
        var beacon = new StackPanel
        {
            Name = "VoyageBeacon", IsHitTestVisible = false,
            Orientation = Orientation.Horizontal, Spacing = 3, Margin = margin,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        var signal = new SolidColorBrush(LauncherAppearance.VoyageSignal);
        beacon.Children.Add(new Rectangle { Width = 18, Height = 2, Fill = signal });
        beacon.Children.Add(new Rectangle { Width = 4, Height = 2, Fill = signal, Opacity = 0.55 });
        return beacon;
    }

    private static Grid GoldTile(double radius)
    {
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(3), CornerRadius = new CornerRadius(Math.Max(0, radius - 3)),
            BorderBrush = Paint(0x4CB28E4C), BorderThickness = new Thickness(1)
        });
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(12, 2, 12, 0), Height = 1,
            VerticalAlignment = VerticalAlignment.Top,
            Background = GoldRule()
        });
        return chrome;
    }

    private static LinearGradientBrush GoldRule() => new()
    {
        StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
        GradientStops =
        {
            new GradientStop { Color = ColorOf(0x00B28E4C), Offset = 0 },
            new GradientStop { Color = ColorOf(0xC8E0BA6E), Offset = 0.30 },
            new GradientStop { Color = ColorOf(0xF8FFF2C9), Offset = 0.50 },
            new GradientStop { Color = ColorOf(0xC8E0BA6E), Offset = 0.70 },
            new GradientStop { Color = ColorOf(0x00B28E4C), Offset = 1 }
        }
    };

    private sealed class CyberTileSkin : Grid
    {
        internal readonly Grid Surface = Overlay();
        internal Brush RailBrush { get; }
        internal CyberInventorySlot? Slot;

        internal CyberTileSkin(Color? railColor)
        {
            RailBrush = railColor is { } color ? new SolidColorBrush(color) : LauncherPageTheme.CyberRail;
            Children.Add(Surface);
            Loaded += OnFirstLoaded;
        }

        private void OnFirstLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnFirstLoaded;
            if (Slot is null) Surface.Children.Add(CyberFrame(RailBrush));
        }
    }

    internal static CyberInventorySlot? HomeSlot(Border tile) => (tile.Child as CyberTileSkin)?.Slot;

    internal static void StyleCyberHomeTile(Border tile, Color accent, int columns, int rows)
    {
        if (tile.Child is not CyberTileSkin skin || tile.Background is not LinearGradientBrush paint) return;
        tile.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        tile.CornerRadius = new CornerRadius(0);
        tile.BorderThickness = new Thickness(0);
        var slot = new CyberInventorySlot(tile.Width, tile.Height, columns, rows, accent,
            paint.GradientStops[0].Color.A, skin.RailBrush);
        skin.Slot = slot;
        skin.Surface.Children.Add(slot);
        if (skin.Children[1] is Border { Child: { } content }) CyberInventorySlot.StyleContent(content);
    }

    private static Grid CyberWindowFrame()
    {
        // 赛博霓虹整窗外框：青色边框直接贴齐窗口四边（0 留白），对角高亮 HUD L 框 + 顶部右侧霓虹黄导轨
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            BorderBrush = new SolidColorBrush(CyberInventorySlot.Seam),
            BorderThickness = new Thickness(1)
        });
        var accent = new Path
        {
            Stroke = new SolidColorBrush(CyberInventorySlot.FocusColor),
            StrokeThickness = 1.6,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var rail = new Path
        {
            Fill = LauncherPageTheme.CyberRail,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        chrome.Children.Add(accent);
        chrome.Children.Add(rail);
        chrome.SizeChanged += (_, e) =>
        {
            var width = Math.Floor(e.NewSize.Width);
            var height = Math.Floor(e.NewSize.Height);
            if (width < 24 || height < 24) return;
            var arm = Math.Min(18, Math.Min(width, height) * 0.14);
            var corners = new PathGeometry();
            corners.Figures.Add(TraceFigure(false, new(0.8, arm), new(0.8, 0.8), new(arm, 0.8)));
            corners.Figures.Add(TraceFigure(false, new(width - 0.8, height - arm), new(width - 0.8, height - 0.8),
                new(width - arm, height - 0.8)));
            accent.Data = corners;
            var railWidth = Math.Min(width * 0.24, 48);
            rail.Data = new PathGeometry
            {
                Figures =
                {
                    TraceFigure(true, new(width - railWidth - 5, 1), new(width - 1, 1),
                        new(width - 1, 4.5), new(width - railWidth, 4.5))
                }
            };
        };
        return chrome;
    }

    private static PathFigure TraceFigure(bool closed, Point first, params Point[] points)
    {
        var figure = new PathFigure { StartPoint = first, IsClosed = closed, IsFilled = closed };
        foreach (var p in points) figure.Segments.Add(new LineSegment { Point = p });
        return figure;
    }

    private static Grid CyberFrame(Brush? railBrush = null)
    {
        var chrome = Overlay();
        var outline = new Path
        {
            Stroke = new SolidColorBrush(CyberInventorySlot.Seam), StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        var rail = new Path
        {
            Fill = railBrush ?? LauncherPageTheme.CyberRail,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        chrome.Children.Add(outline);
        chrome.Children.Add(rail);
        chrome.SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            var height = e.NewSize.Height;
            if (width < 12 || height < 12) return;
            outline.Data = CyberInventorySlot.CreateOutline(width, height);
            rail.Data = CyberInventorySlot.CreateRail(width);
        };
        return chrome;
    }

    internal static void ApplyCyberCategoryFrame(Button card, bool enabled, bool selected)
    {
        if (card.Content is not Grid grid) return;
        var frame = grid.Children.OfType<Grid>().FirstOrDefault(child => child.Name == ChromeName);
        if (!enabled)
        {
            if (frame is not null)
            {
                grid.Children.Remove(frame);
                card.ClearValue(Control.VerticalContentAlignmentProperty);
            }
            return;
        }
        if (frame is null)
        {
            card.VerticalContentAlignment = VerticalAlignment.Stretch;
            frame = CyberFrame();
            frame.Name = ChromeName;
            var padding = card.Padding;
            var border = card.BorderThickness;
            frame.Margin = new Thickness(-padding.Left - border.Left, -padding.Top - border.Top,
                -padding.Right - border.Right, -padding.Bottom - border.Bottom);
            Grid.SetColumnSpan(frame, Math.Max(1, grid.ColumnDefinitions.Count));
            Grid.SetRowSpan(frame, Math.Max(1, grid.RowDefinitions.Count));
            grid.Children.Insert(0, frame);
        }
        frame.Children[1].Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
    }

    internal static void ApplyPopupFrame(Border panel, TileTheme theme, double? cornerRadiusOverride = null)
    {
        var radius = cornerRadiusOverride ?? LauncherPageTheme.PopupRadius(theme);
        var isLight = LauncherAppearance.UsesLightPages(theme);
        if (panel.Child is ThemedPopupHost host)
        {
            if (host.Theme == theme && host.IsLight == isLight && Math.Abs(host.CornerRadiusValue - radius) < 0.01) return;
            if (host.Content is { } content)
            {
                ApplyPanelDetails(content, default, popup: true);
                host.Children.Remove(content);
            }
            panel.Child = host.Content;
        }
        var body = panel.Child;
        if (body is not null) ApplyPanelDetails(body, theme, popup: true);
        panel.BorderThickness = new Thickness(0);
        panel.Child = null;
        panel.Child = new ThemedPopupHost(body, panel.Padding, theme, radius, isLight);
    }

    private sealed class ThemedPopupHost : Grid
    {
        internal UIElement? Content { get; }
        internal TileTheme Theme { get; }
        internal double CornerRadiusValue { get; }
        internal bool IsLight { get; }

        internal ThemedPopupHost(UIElement? content, Thickness padding, TileTheme theme, double radius, bool isLight)
        {
            Content = content;
            Theme = theme;
            CornerRadiusValue = radius;
            IsLight = isLight;
            var frame = CreateWindowChrome(theme, compact: true, cornerRadius: radius);
            frame.Margin = new Thickness(-padding.Left, -padding.Top, -padding.Right, -padding.Bottom);
            if (theme == TileTheme.PixelArcade && padding.Bottom < 10)
            {
                RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                RowDefinitions.Add(new RowDefinition { Height = new GridLength(10 - padding.Bottom) });
                SetRowSpan(frame, 2);
            }
            if (content is not null) Children.Add(content);
            Canvas.SetZIndex(frame, 50);
            Children.Add(frame);
        }
    }

    private static void ApplyPanelDetails(UIElement element, TileTheme theme, bool popup = false, bool cardContent = false,
        bool useMechaCardMount = true)
    {
        var arcade = theme == TileTheme.PixelArcade;
        var sharp = theme is TileTheme.PixelArcade or TileTheme.RetroCrt or TileTheme.Cyberpunk;
        double? radius = theme switch
        {
            TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt => 0,
            TileTheme.MechaWorkshop => 2,
            TileTheme.NightVoyage => 3,
            TileTheme.PopComic or TileTheme.CrimsonObsidian => 4,
            TileTheme.BigScreenXbox => 7,
            TileTheme.NeonCyber => TileStyle.Radius,
            TileTheme.AuroraEmerald => 10,
            TileTheme.BigScreenPlayStation or TileTheme.BigScreenSwitch => 12,
            _ => null
        };
        switch (element)
        {
            case SettingsHeader header:
                header.ApplyPanelStyle(theme);
                break;
            case GamepadHintBar hint:
                hint.ApplyPanelStyle(theme, popup);
                break;
            case TextBlock text when text.FontSize >= 15:
                PixelArcadeVisuals.ApplyLabel(text, arcade && (popup || cardContent));
                break;
            case Border border:
                var isSurfaceOrTint = ReferenceEquals(border.Background, LauncherPageTheme.Surface) ||
                    ReferenceEquals(border.Background, LauncherPageTheme.AccentTint);
                if ((cardContent || popup) && isSurfaceOrTint)
                {
                    ApplyCorner(border, Border.CornerRadiusProperty,
                        sharp ? 0 : LauncherAppearance.UsesSharedPanelMaterial(theme) ? radius : null);
                }
                else if (LauncherAppearance.UsesSharedPanelMaterial(theme) && ReferenceEquals(border.Background, LauncherPageTheme.Surface))
                    ApplyCorner(border, Border.CornerRadiusProperty, radius);
                else if (radius is null || ReferenceEquals(border.Background, LauncherPageTheme.Card) ||
                    (popup && (ReferenceEquals(border.BorderBrush, LauncherPageTheme.Border) ||
                               ReferenceEquals(border.BorderBrush, LauncherPageTheme.Accent))))
                    ApplyCorner(border, Border.CornerRadiusProperty, radius);
                PixelArcadeVisuals.ApplyIconBadge(border, arcade && (cardContent || popup));
                if (border.Child is { } child) ApplyPanelDetails(child, theme, popup, cardContent, useMechaCardMount);
                break;
            case Panel panel:
                foreach (var childElement in panel.Children) ApplyPanelDetails(childElement, theme, popup, cardContent, useMechaCardMount);
                break;
            case ScrollViewer { Content: UIElement scrollContent }:
                ApplyPanelDetails(scrollContent, theme, popup, cardContent, useMechaCardMount);
                break;
            case UserControl { Content: UIElement userControlContent }:
                ApplyPanelDetails(userControlContent, theme, popup, cardContent, useMechaCardMount);
                break;
            // 选项的强调色会随选中态变化，不能用背景色判断是否应用主题圆角。
            case Control { Tag: PanelOptionTag } option:
                option.CornerRadius = new CornerRadius(PanelCornerRadius(theme, 8));
                break;
            case ContentControl control:
                var card = ReferenceEquals(control.Background, LauncherPageTheme.Card);
                var panelControl = radius is not null &&
                    (ReferenceEquals(control.BorderBrush, LauncherPageTheme.Border) ||
                     ReferenceEquals(control.BorderBrush, LauncherPageTheme.AccentBorder));
                if (control.Name == "PageBackButton")
                    ApplyCorner(control, Control.CornerRadiusProperty, PanelCornerRadius(theme, 11));
                else if (radius is null || card || panelControl || ReferenceEquals(control.Background, LauncherPageTheme.Surface))
                    ApplyCorner(control, Control.CornerRadiusProperty, radius);
                if (control.Content is Grid contentGrid)
                {
                    ApplyMechaCardMount(contentGrid, useMechaCardMount && card && theme == TileTheme.MechaWorkshop);
                    ApplyCyberCardMarker(contentGrid, card && theme == TileTheme.Cyberpunk);
                    ApplyVoyageCardBeacon(contentGrid, card && theme == TileTheme.NightVoyage);
                    ApplyArcadeCardMarker(contentGrid, card && theme == TileTheme.PixelArcade);
                    ApplyPopComicCardTag(contentGrid, card && theme == TileTheme.PopComic);
                    ApplyRetroCrtCardMarker(contentGrid, card && theme == TileTheme.RetroCrt);
                    ApplyCrimsonCardSlash(contentGrid, card && theme == TileTheme.CrimsonObsidian);
                    ApplyAuroraCardRibbon(contentGrid, card && theme == TileTheme.AuroraEmerald);
                }
                if (control.Content is UIElement controlContent) ApplyPanelDetails(controlContent, theme, popup, card || cardContent, useMechaCardMount);
                break;
            case Control input when input is TextBox or ComboBox:
                ApplyCorner(input, Control.CornerRadiusProperty, radius);
                break;
        }
    }

    private static void ApplyCyberCardMarker(Grid content, bool enabled)
    {
        const string markerName = "CyberCardRailMarker";
        var marker = content.Children.OfType<StackPanel>().FirstOrDefault(child => child.Name == markerName);
        if (enabled && marker is null)
        {
            marker = new StackPanel
            {
                Name = markerName,
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -6, 0, 0),
                IsHitTestVisible = false,
                Children =
                {
                    new Rectangle { Width = 14, Height = 2.5, Fill = new SolidColorBrush(CyberInventorySlot.ActiveRail) },
                    new Rectangle { Width = 5, Height = 2.5, Fill = new SolidColorBrush(CyberInventorySlot.FocusColor) }
                }
            };
            Grid.SetColumnSpan(marker, Math.Max(1, content.ColumnDefinitions.Count));
            Grid.SetRowSpan(marker, Math.Max(1, content.RowDefinitions.Count));
            content.Children.Insert(0, marker);
        }
        else if (!enabled && marker is not null)
        {
            content.Children.Remove(marker);
        }
    }

    private static void ApplyVoyageCardBeacon(Grid content, bool enabled)
    {
        var beacon = content.Children.OfType<StackPanel>().FirstOrDefault(child => child.Name == "VoyageBeacon");
        if (enabled && beacon is null)
        {
            beacon = VoyageBeacon(new Thickness(-3, -7, 0, 0));
            Grid.SetColumnSpan(beacon, Math.Max(1, content.ColumnDefinitions.Count));
            content.Children.Insert(0, beacon);
        }
        else if (!enabled && beacon is not null)
        {
            content.Children.Remove(beacon);
        }
    }

    private static void ApplyMechaCardMount(Grid content, bool enabled)
    {
        const string mountName = "MechaCardMount";
        var mount = content.Children.OfType<Grid>().FirstOrDefault(child => child.Name == mountName);
        if (enabled && mount is null)
        {
            mount = MechaConsole.CreateCardMount();
            mount.Name = mountName;
            Grid.SetColumnSpan(mount, Math.Max(1, content.ColumnDefinitions.Count));
            Grid.SetRowSpan(mount, Math.Max(1, content.RowDefinitions.Count));
            content.Children.Insert(0, mount);
        }
        else if (!enabled && mount is not null)
        {
            content.Children.Remove(mount);
        }
    }

    private static void ApplyArcadeCardMarker(Grid content, bool enabled)
    {
        var marker = content.Children.OfType<Path>().FirstOrDefault(child => child.Name == "ArcadeCardMarker");
        if (enabled && marker is null)
        {
            marker = PixelArcadeVisuals.CreateCardMarker();
            Grid.SetColumnSpan(marker, Math.Max(1, content.ColumnDefinitions.Count));
            content.Children.Insert(0, marker);
        }
        else if (!enabled && marker is not null)
        {
            content.Children.Remove(marker);
        }
    }

    private static void ApplyPopComicCardTag(Grid content, bool enabled)
    {
        var tag = content.Children.OfType<Border>().FirstOrDefault(child => child.Name == "PopComicCardTag");
        if (enabled && tag is null)
        {
            tag = PopComicVisuals.CreateCardTag();
            Grid.SetColumnSpan(tag, Math.Max(1, content.ColumnDefinitions.Count));
            content.Children.Insert(0, tag);
        }
        else if (!enabled && tag is not null)
        {
            content.Children.Remove(tag);
        }
    }

    private static void ApplyRetroCrtCardMarker(Grid content, bool enabled)
    {
        var marker = content.Children.OfType<StackPanel>().FirstOrDefault(child => child.Name == "RetroCrtCardMarker");
        if (enabled && marker is null)
        {
            marker = RetroCrtVisuals.CreateCardMarker();
            Grid.SetColumnSpan(marker, Math.Max(1, content.ColumnDefinitions.Count));
            content.Children.Insert(0, marker);
        }
        else if (!enabled && marker is not null)
        {
            content.Children.Remove(marker);
        }
    }

    private static void ApplyCrimsonCardSlash(Grid content, bool enabled)
    {
        const string markerName = "CrimsonCardSlash";
        var marker = content.Children.OfType<Canvas>().FirstOrDefault(child => child.Name == markerName);
        if (enabled && marker is null)
        {
            marker = CrimsonBladeVisuals.CreateCardTag();
            Grid.SetColumnSpan(marker, Math.Max(1, content.ColumnDefinitions.Count));
            content.Children.Insert(0, marker);
        }
        else if (!enabled && marker is not null)
        {
            content.Children.Remove(marker);
        }
    }

    private static void ApplyAuroraCardRibbon(Grid content, bool enabled)
    {
        const string markerName = "AuroraCardRibbon";
        var marker = content.Children.OfType<Canvas>().FirstOrDefault(child => child.Name == markerName);
        if (enabled && marker is null)
        {
            marker = AuroraPrismVisuals.CreateCardTag();
            Grid.SetColumnSpan(marker, Math.Max(1, content.ColumnDefinitions.Count));
            content.Children.Insert(0, marker);
        }
        else if (!enabled && marker is not null)
        {
            content.Children.Remove(marker);
        }
    }

    private static void ApplyCorner(DependencyObject element, DependencyProperty property, double? radius)
    {
        if (radius is { } valueInDips)
        {
            var value = element.ReadLocalValue(property);
            if (value is CornerRadius || ReferenceEquals(value, DependencyProperty.UnsetValue))
            {
                Corners.GetValue(element, _ => new OriginalCorner(value));
                element.SetValue(property, new CornerRadius(valueInDips));
            }
        }
        else if (Corners.TryGetValue(element, out var original))
        {
            if (ReferenceEquals(original.Value, DependencyProperty.UnsetValue)) element.ClearValue(property);
            else element.SetValue(property, original.Value);
            Corners.Remove(element);
        }
    }

    private static Grid Overlay() => new() { IsHitTestVisible = false };

    private static SolidColorBrush Paint(uint argb) => new(ColorOf(argb));

    private static Color ColorOf(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}
