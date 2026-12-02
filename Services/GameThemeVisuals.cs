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
    private static readonly FontFamily ReadingFont = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily CyberTitleFont = new("Cascadia Mono, Microsoft JhengHei UI, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily MechaTitleFont = new("Bahnschrift, SimHei, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily GoldTitleFont = new("Georgia, SimSun, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily GlassTitleFont = new("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily VoyageTitleFont = new("Bahnschrift SemiCondensed, DengXian, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily PaperTitleFont = new("Georgia, KaiTi, Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily MistTitleFont = new("Segoe UI Semilight, Microsoft YaHei UI, Segoe UI");
    private static readonly ConditionalWeakTable<Frame, FrameSkin> Frames = new();
    private static readonly ConditionalWeakTable<DependencyObject, OriginalCorner> Corners = new();

    private sealed record OriginalCorner(object Value);

    private sealed class FrameSkin
    {
        internal TileTheme Theme;
        internal Brush? DefaultBackground;
    }

    internal static FontFamily HintFont(TileTheme theme) => theme == TileTheme.PixelArcade
        ? PixelArcadeVisuals.Type : ReadingFont;

    private static FontFamily HeadingFont(TileTheme theme) => theme switch
    {
        TileTheme.PixelArcade => PixelArcadeVisuals.Type,
        TileTheme.Cyberpunk => CyberTitleFont,
        TileTheme.MechaWorkshop => MechaTitleFont,
        TileTheme.BlackGold => GoldTitleFont,
        TileTheme.NeonCyber => GlassTitleFont,
        TileTheme.NightVoyage => VoyageTitleFont,
        TileTheme.WarmPaper => PaperTitleFont,
        TileTheme.SilverMist => MistTitleFont,
        _ => ReadingFont
    };

    internal static void ApplyFrame(Frame frame, AppSettings settings)
    {
        var state = Frames.GetValue(frame, owner =>
        {
            var skin = new FrameSkin { DefaultBackground = owner.Background };
            owner.Navigated += (_, args) => ApplyPage(args.Content as Page, skin.Theme);
            return skin;
        });
        state.Theme = settings.TileTheme;
        frame.Background = !settings.GlassEffect && state.Theme == TileTheme.MechaWorkshop
            ? LauncherPageTheme.WorkSurface : state.DefaultBackground;
        ApplyPage(frame.Content as Page, state.Theme);
    }

    private static void ApplyPage(Page? page, TileTheme theme)
    {
        if (page?.Content is not Panel root) return;
        foreach (var layer in root.Children.OfType<Canvas>())
            if (layer.Tag is WeakReference<SelectionGlow> reference && reference.TryGetTarget(out var glow))
                glow.SetPageStyle(theme);
        var hasDetails = HasPanelDetails(theme);
        var hasChrome = hasDetails || theme == TileTheme.BlackGold;
        if (theme == TileTheme.NeonCyber && page is MainPage) hasChrome = false;
        var current = root.Children.OfType<Grid>().FirstOrDefault(grid => grid.Name == ChromeName);
        var hadPanelDetails = current?.Tag is int oldTheme && HasPanelDetails((TileTheme)oldTheme);
        if (current is not null)
        {
            if (current.Tag is int value && value == (int)theme) return;
            root.Children.Remove(current);
        }
        if (page is not MainPage && (hadPanelDetails || hasDetails))
            ApplyPanelDetails(root, theme);

        var font = HeadingFont(theme);
        foreach (var header in root.Children.OfType<SettingsHeader>()) header.ApplyTitleFont(font);
        foreach (var name in new[] { "CategoryTitle", "PageTitle", "WidgetTitle", "AboutProductName", "SloganText" })
            if (page.FindName(name) is TextBlock title) title.FontFamily = font;
        if (!hasChrome) return;

        var chrome = theme switch
        {
            TileTheme.PixelArcade => PixelArcadeVisuals.CreateFrame(new Thickness(4), cabinet: true),
            TileTheme.MechaWorkshop => MechaWindow(page is MainPage),
            TileTheme.BlackGold => GoldWindow(),
            TileTheme.NeonCyber => GlassFrame(9, new Thickness(5)),
            TileTheme.NightVoyage => VoyageFrame(3, new Thickness(5)),
            _ => CyberWindow()
        };
        chrome.Name = ChromeName;
        chrome.Tag = (int)theme;
        Grid.SetRowSpan(chrome, 99);
        Grid.SetColumnSpan(chrome, 99);
        if (page is not MainPage && (theme == TileTheme.PixelArcade || LauncherAppearance.UsesSharedPanelMaterial(theme)))
            Canvas.SetZIndex(chrome, 1);
        var index = page is MainPage && page.FindName("ThemeWash") is UIElement wash
            ? root.Children.IndexOf(wash) + 1 : 0;
        root.Children.Insert(index, chrome);
    }

    private static bool HasPanelDetails(TileTheme theme) =>
        theme is TileTheme.Cyberpunk or TileTheme.MechaWorkshop or TileTheme.PixelArcade ||
        LauncherAppearance.UsesSharedPanelMaterial(theme);

    internal static void ApplyTile(Border tile, TileTheme theme, Color? railColor = null)
    {
        if (theme == TileTheme.MechaWorkshop)
        {
            MechaConsole.MountTile(tile);
            return;
        }
        if (theme is not (TileTheme.PixelArcade or TileTheme.Cyberpunk or TileTheme.BlackGold or TileTheme.NightVoyage)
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
                TileTheme.NightVoyage => new Thickness(0),
                _ => new Thickness(3, 4, 3, 4)
            },
            Child = content
        });
        tile.Child = skin;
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
        return frame;
    }

    private static Grid VoyageFrame(double radius, Thickness inset)
    {
        var frame = Overlay();
        frame.Margin = inset;
        frame.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
            BorderBrush = Paint(0xAA536074)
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
        beacon.Children.Add(new Rectangle { Width = 17, Height = 2, Fill = signal });
        beacon.Children.Add(new Rectangle { Width = 4, Height = 2, Fill = signal, Opacity = 0.45 });
        return beacon;
    }

    private static Grid GoldTile(double radius)
    {
        var chrome = Overlay();
        chrome.Children.Add(new Border
        {
            Margin = new Thickness(3), CornerRadius = new CornerRadius(Math.Max(0, radius - 3)),
            BorderBrush = Paint(0x387E6648), BorderThickness = new Thickness(1)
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
            BorderBrush = Paint(0x606E5537), BorderThickness = new Thickness(1)
        });
        var crest = new Grid
        {
            Width = 108, Height = 12, Margin = new Thickness(0, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center
        };
        crest.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = GoldRule() });
        crest.Children.Add(new Path
        {
            Data = new RectangleGeometry { Rect = new Rect(0, 0, 6, 6) },
            Fill = Paint(0xFFF0D49F), RenderTransformOrigin = new Point(0.5, 0.5),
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
            new GradientStop { Color = ColorOf(0x007E6648), Offset = 0 },
            new GradientStop { Color = ColorOf(0xA0D9B677), Offset = 0.50 },
            new GradientStop { Color = ColorOf(0x007E6648), Offset = 1 }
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
        if (!HasPanelDetails(theme)) return;
        var body = panel.Child;
        if (body is not null) ApplyPanelDetails(body, theme, popup: true);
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

    private static void ApplyPanelDetails(UIElement element, TileTheme theme, bool popup = false, bool cardContent = false)
    {
        var arcade = theme == TileTheme.PixelArcade;
        double? radius = theme switch
        {
            TileTheme.Cyberpunk or TileTheme.PixelArcade => 0,
            TileTheme.MechaWorkshop => 2,
            TileTheme.NeonCyber => TileStyle.Radius,
            TileTheme.NightVoyage => 3,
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
                if (border.Child is { } child) ApplyPanelDetails(child, theme, popup, cardContent);
                break;
            case Panel panel:
                foreach (var childElement in panel.Children) ApplyPanelDetails(childElement, theme, popup, cardContent);
                break;
            case ScrollViewer { Content: UIElement scrollContent }:
                ApplyPanelDetails(scrollContent, theme, popup, cardContent);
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
                    ApplyMechaCardMount(contentGrid, card && theme == TileTheme.MechaWorkshop);
                    ApplyVoyageCardBeacon(contentGrid, card && theme == TileTheme.NightVoyage);
                    ApplyArcadeCardMarker(contentGrid, card && theme == TileTheme.PixelArcade);
                }
                if (control.Content is UIElement controlContent) ApplyPanelDetails(controlContent, theme, popup, card || cardContent);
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
