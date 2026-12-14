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
        _ => ReadingFont
    };

    internal static double PanelCornerRadius(TileTheme theme, double defaultRadius = 10) => theme switch
    {
        TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt => 0,
        TileTheme.MechaWorkshop => 2,
        TileTheme.NightVoyage => 3,
        TileTheme.PopComic => 4,
        TileTheme.NeonCyber => Math.Min(defaultRadius, TileStyle.Radius),
        _ => defaultRadius
    };

    internal static void ApplyPanelDetailsTo(UIElement element, TileTheme theme, bool popup = false, bool useMechaCardMount = true) =>
        ApplyPanelDetails(element, theme, popup: popup, useMechaCardMount: useMechaCardMount);

    internal static Grid? CreateDialogFrame(TileTheme theme) => theme switch
    {
        TileTheme.PixelArcade => PixelArcadeVisuals.CreateFrame(new Thickness(0), cabinet: true),
        TileTheme.MechaWorkshop => MechaConsole.CreateChassis(compact: true),
        TileTheme.Cyberpunk => CyberFrame(),
        TileTheme.BlackGold => GoldDialogFrame(),
        TileTheme.NightVoyage => VoyageFrame(4, new Thickness(0)),
        TileTheme.NeonCyber => GlassFrame(10, new Thickness(0)),
        TileTheme.WarmPaper => PaperFrame(11, new Thickness(0)),
        TileTheme.SilverMist => MistFrame(11, new Thickness(0)),
        TileTheme.PopComic => PopComicVisuals.CreateFrame(new Thickness(0), compact: true),
        TileTheme.RetroCrt => RetroCrtVisuals.CreateFrame(new Thickness(0), compact: true),
        _ => null
    };

    private static Grid GoldDialogFrame()
    {
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(0), CornerRadius = new CornerRadius(11),
            BorderBrush = Paint(0x78B28E4C), BorderThickness = new Thickness(1)
        });
        var crest = new Grid
        {
            Width = 96, Height = 10, Margin = new Thickness(0, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center
        };
        crest.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = GoldRule() });
        crest.Children.Add(new Path
        {
            Data = new RectangleGeometry { Rect = new Rect(0, 0, 5, 5) },
            Fill = Paint(0xFFF5D38A), RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform { Angle = 45 },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        chrome.Children.Add(crest);
        return chrome;
    }

    private static Grid CreateLibraryWindowChrome(TileTheme theme) => theme switch
    {
        TileTheme.PixelArcade => PixelArcadeVisuals.CreateFrame(new Thickness(0), cabinet: true),
        TileTheme.MechaWorkshop => MechaConsole.CreateChassis(compact: true),
        TileTheme.BlackGold => GoldFlushWindow(),
        TileTheme.NeonCyber => GlassFrame(0, new Thickness(0)),
        TileTheme.NightVoyage => VoyageFrame(0, new Thickness(0)),
        TileTheme.WarmPaper => PaperFrame(0, new Thickness(0)),
        TileTheme.SilverMist => MistFrame(0, new Thickness(0)),
        TileTheme.PopComic => PopComicVisuals.CreateFrame(new Thickness(0), compact: true),
        TileTheme.RetroCrt => RetroCrtVisuals.CreateFrame(new Thickness(0), compact: true),
        _ => CyberFrame()
    };

    private static Grid GoldFlushWindow()
    {
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(0), CornerRadius = new CornerRadius(0),
            BorderBrush = Paint(0x80B28E4C), BorderThickness = new Thickness(1)
        });
        var crest = new Grid
        {
            Width = 116, Height = 12, Margin = new Thickness(0, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center
        };
        crest.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = GoldRule() });
        crest.Children.Add(new Path
        {
            Data = new RectangleGeometry { Rect = new Rect(0, 0, 6, 6) },
            Fill = Paint(0xFFF5D38A), RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform { Angle = 45 },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        chrome.Children.Add(crest);
        return chrome;
    }

    internal static void ApplyFrame(Frame frame, AppSettings settings)
    {
        var state = Frames.GetValue(frame, owner =>
        {
            var skin = new FrameSkin { DefaultBackground = owner.Background };
            owner.Navigated += (_, args) =>
            {
                if (args.Content is not Page page) return;
                if (page.NavigationCacheMode != Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Disabled &&
                    !skin.CachedPages.Any(reference => reference.TryGetTarget(out var cached) && ReferenceEquals(cached, page)))
                    skin.CachedPages.Add(new WeakReference<Page>(page));
                ApplyPage(page, skin.Theme);
            };
            return skin;
        });
        if (state.Theme != settings.TileTheme)
        {
            state.CachedPages.RemoveAll(reference => !reference.TryGetTarget(out _));
            foreach (var reference in state.CachedPages)
                if (reference.TryGetTarget(out var cached) && !ReferenceEquals(cached, frame.Content))
                    ApplyPage(cached, settings.TileTheme);
        }
        state.Theme = settings.TileTheme;
        frame.Background = !settings.GlassEffect && state.Theme == TileTheme.MechaWorkshop
            ? LauncherPageTheme.WorkSurface : state.DefaultBackground;
        ApplyPage(frame.Content as Page, state.Theme);
    }

    private static void ApplyPage(Page? page, TileTheme theme)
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
        foreach (var layer in root.Children.OfType<Canvas>())
            if (layer.Tag is WeakReference<SelectionGlow> reference && reference.TryGetTarget(out var glow))
                glow.SetPageStyle(theme);
        var hasDetails = HasPanelDetails(theme);
        var isLibrary = page is GameLibraryPage;
        var hasChrome = hasDetails || theme == TileTheme.BlackGold
            || (isLibrary && theme is TileTheme.WarmPaper or TileTheme.SilverMist);
        if (theme == TileTheme.NeonCyber && page is MainPage) hasChrome = false;
        var current = root.Children.OfType<Grid>().FirstOrDefault(grid => grid.Name == ChromeName);
        var hadPanelDetails = current?.Tag is int oldTheme && HasPanelDetails((TileTheme)oldTheme);
        var chromeUnchanged = current is not null && current.Tag is int value && value == (int)theme;
        if (current is not null && !chromeUnchanged)
            root.Children.Remove(current);

        if (page is not MainPage && (hadPanelDetails || hasDetails || (isLibrary && previousTheme != theme)))
            ApplyPanelDetails(root, theme, useMechaCardMount: page is not SettingsPage);

        if (page is GameLibraryPage libraryPage)
            libraryPage.ApplyThemeVisuals(theme);

        if (!hasChrome || chromeUnchanged) return;

        var chrome = isLibrary
            ? CreateLibraryWindowChrome(theme)
            : theme switch
            {
                TileTheme.PixelArcade => PixelArcadeVisuals.CreateFrame(new Thickness(4), cabinet: true),
                TileTheme.MechaWorkshop => MechaWindow(page is MainPage),
                TileTheme.BlackGold => GoldWindow(),
                TileTheme.PopComic => PopComicVisuals.CreateFrame(new Thickness(4), compact: false),
                TileTheme.RetroCrt => RetroCrtVisuals.CreateFrame(new Thickness(4), compact: false),
                TileTheme.NeonCyber => GlassFrame(9, new Thickness(5)),
                TileTheme.NightVoyage => VoyageFrame(3, new Thickness(5)),
                _ => CyberWindow()
            };
        chrome.Name = ChromeName;
        chrome.Tag = (int)theme;
        Grid.SetRowSpan(chrome, 99);
        Grid.SetColumnSpan(chrome, 99);
        if (isLibrary)
            Canvas.SetZIndex(chrome, 200);
        else if (page is not MainPage && (theme is TileTheme.PixelArcade or TileTheme.PopComic or TileTheme.RetroCrt || LauncherAppearance.UsesSharedPanelMaterial(theme)))
            Canvas.SetZIndex(chrome, 1);
        var index = page is MainPage && page.FindName("ThemeWash") is UIElement wash
            ? root.Children.IndexOf(wash) + 1 : (isLibrary ? root.Children.Count : 0);
        root.Children.Insert(index, chrome);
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
            case TextBlock { Name: "CategoryTitle" or "PageTitle" or "WidgetTitle" or "AboutProductName" or "SloganText" } title:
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
            case ContentControl { Content: UIElement content }:
                ApplyTypography(content, theme, tileContent);
                break;
        }
    }

    private static bool HasPanelDetails(TileTheme theme) =>
        theme is TileTheme.Cyberpunk or TileTheme.MechaWorkshop or TileTheme.PixelArcade
            or TileTheme.PopComic or TileTheme.RetroCrt ||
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
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
            BorderBrush = LauncherPageTheme.Border
        });
        frame.Children.Add(new Border
        {
            Margin = new Thickness(Math.Max(10, radius + 4), 1, Math.Max(10, radius + 4), 0),
            Height = 1, VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x00E4F3FF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0x88E8F5FF), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0x00E4F3FF), Offset = 1 }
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
            BorderBrush = Paint(0x90C8B69E)
        });
        frame.Children.Add(new Border
        {
            Width = 44, Height = 2, Margin = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(1),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center,
            Background = Paint(0xB8B8532A)
        });
        return frame;
    }

    private static Grid MistFrame(double radius, Thickness inset)
    {
        var frame = Overlay();
        frame.Margin = inset;
        frame.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
            BorderBrush = Paint(0xA695B1CE)
        });
        frame.Children.Add(new Border
        {
            Margin = new Thickness(Math.Max(12, radius + 4), 1, Math.Max(12, radius + 4), 0),
            Height = 1, VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = ColorOf(0x00FFFFFF), Offset = 0 },
                    new GradientStop { Color = ColorOf(0xD8FFFFFF), Offset = 0.50 },
                    new GradientStop { Color = ColorOf(0x00FFFFFF), Offset = 1 }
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
            BorderBrush = Paint(0xCC416188)
        });
        frame.Children.Add(VoyageBeacon(new Thickness(6, 0, 0, 0)));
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

    private static Grid GoldWindow()
    {
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(5), CornerRadius = new CornerRadius(13),
            BorderBrush = Paint(0x78B28E4C), BorderThickness = new Thickness(1)
        });
        var crest = new Grid
        {
            Width = 116, Height = 12, Margin = new Thickness(0, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center
        };
        crest.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = GoldRule() });
        crest.Children.Add(new Path
        {
            Data = new RectangleGeometry { Rect = new Rect(0, 0, 6, 6) },
            Fill = Paint(0xFFF5D38A), RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform { Angle = 45 },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        chrome.Children.Add(crest);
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

    private static Grid CyberWindow()
    {
        var chrome = CyberFrame();
        chrome.Margin = new Thickness(5);
        return chrome;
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
            Grid.SetColumnSpan(frame, grid.ColumnDefinitions.Count);
            grid.Children.Insert(0, frame);
        }
        frame.Children[1].Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
    }

    internal static void ApplyPopupFrame(Border panel, TileTheme theme)
    {
        if (panel.Child is ThemedPopupHost host)
        {
            if (host.Theme == theme) return;
            if (host.Content is { } content)
            {
                ApplyPanelDetails(content, default, popup: true);
                host.Children.Remove(content);
            }
            panel.Child = host.Content;
        }
        var body = panel.Child;
        if (body is not null) ApplyPanelDetails(body, theme, popup: true);
        if (!HasPanelDetails(theme)) return;
        panel.Child = null;
        panel.Child = new ThemedPopupHost(body, panel.Padding, theme);
    }

    private sealed class ThemedPopupHost : Grid
    {
        internal UIElement? Content { get; }
        internal TileTheme Theme { get; }

        internal ThemedPopupHost(UIElement? content, Thickness padding, TileTheme theme)
        {
            Content = content;
            Theme = theme;
            var mecha = theme == TileTheme.MechaWorkshop;
            var underContent = mecha || theme == TileTheme.PixelArcade || LauncherAppearance.UsesSharedPanelMaterial(theme);
            var frame = theme switch
            {
                TileTheme.MechaWorkshop => MechaConsole.CreateChassis(compact: true),
                TileTheme.NeonCyber => GlassFrame(9, new Thickness(0)),
                TileTheme.NightVoyage => VoyageFrame(2, new Thickness(0)),
                TileTheme.PixelArcade => PixelArcadeVisuals.CreateFrame(new Thickness(0), cabinet: true),
                TileTheme.PopComic => PopComicVisuals.CreateFrame(new Thickness(0), compact: true),
                TileTheme.RetroCrt => RetroCrtVisuals.CreateFrame(new Thickness(0), compact: true),
                _ => CyberFrame()
            };
            var inset = mecha ? 1 : 3;
            frame.Margin = new Thickness(inset - padding.Left, inset - padding.Top,
                inset - padding.Right, inset - padding.Bottom);
            if (theme == TileTheme.PixelArcade && padding.Bottom < 10)
            {
                RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                RowDefinitions.Add(new RowDefinition { Height = new GridLength(10 - padding.Bottom) });
                SetRowSpan(frame, 2);
            }
            if (underContent) Children.Add(frame);
            if (content is not null) Children.Add(content);
            if (!underContent) Children.Add(frame);
        }
    }

    private static void ApplyPanelDetails(UIElement element, TileTheme theme, bool popup = false, bool cardContent = false,
        bool useMechaCardMount = true)
    {
        var arcade = theme == TileTheme.PixelArcade;
        double? radius = theme switch
        {
            TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt => 0,
            TileTheme.MechaWorkshop => 2,
            TileTheme.NightVoyage => 3,
            TileTheme.PopComic => 4,
            TileTheme.NeonCyber => TileStyle.Radius,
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
                if (arcade && (cardContent || popup) && (ReferenceEquals(border.Background, LauncherPageTheme.Surface) ||
                    ReferenceEquals(border.Background, LauncherPageTheme.AccentTint)))
                    ApplyCorner(border, Border.CornerRadiusProperty, 0);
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
            // 选项的强调色会随选中态变化，不能用背景色判断是否应用主题圆角。
            case Control { Tag: PanelOptionTag } option:
                option.CornerRadius = new CornerRadius(PanelCornerRadius(theme, 8));
                break;
            case ContentControl control:
                var card = ReferenceEquals(control.Background, LauncherPageTheme.Card);
                var panelControl = (theme is TileTheme.MechaWorkshop or TileTheme.PixelArcade || LauncherAppearance.UsesSharedPanelMaterial(theme)) &&
                    (ReferenceEquals(control.BorderBrush, LauncherPageTheme.Border) ||
                     ReferenceEquals(control.BorderBrush, LauncherPageTheme.AccentBorder));
                if (control.Name == "PageBackButton")
                    ApplyCorner(control, Control.CornerRadiusProperty, arcade ? 0 : null);
                else if (radius is null || card || panelControl || ReferenceEquals(control.Background, LauncherPageTheme.Surface))
                    ApplyCorner(control, Control.CornerRadiusProperty, radius);
                if (control.Content is Grid contentGrid)
                {
                    ApplyMechaCardMount(contentGrid, useMechaCardMount && card && theme == TileTheme.MechaWorkshop);
                    ApplyVoyageCardBeacon(contentGrid, card && theme == TileTheme.NightVoyage);
                    ApplyArcadeCardMarker(contentGrid, card && theme == TileTheme.PixelArcade);
                    ApplyPopComicCardTag(contentGrid, card && theme == TileTheme.PopComic);
                    ApplyRetroCrtCardMarker(contentGrid, card && theme == TileTheme.RetroCrt);
                }
                if (control.Content is UIElement controlContent) ApplyPanelDetails(controlContent, theme, popup, card || cardContent, useMechaCardMount);
                break;
            case Control input when input is TextBox or ComboBox:
                ApplyCorner(input, Control.CornerRadiusProperty,
                    theme is TileTheme.MechaWorkshop or TileTheme.PixelArcade || LauncherAppearance.UsesSharedPanelMaterial(theme) ? radius : null);
                break;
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

    private static Grid MechaWindow(bool home)
    {
        var chrome = MechaConsole.CreateChassis(compact: !home);
        chrome.Margin = new Thickness(5);
        if (!home) Canvas.SetZIndex(chrome, 1);
        return chrome;
    }

    private static Grid Overlay() => new() { IsHitTestVisible = false };

    private static SolidColorBrush Paint(uint argb) => new(ColorOf(argb));

    private static Color ColorOf(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}
