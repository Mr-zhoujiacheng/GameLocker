using GameLocker.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker.Services;

internal static class LauncherPageTheme
{
    internal static SolidColorBrush Ink => Brush<SolidColorBrush>("LauncherPageInk");
    internal static SolidColorBrush MutedInk => Brush<SolidColorBrush>("LauncherPageMutedInk");
    internal static SolidColorBrush Accent => Brush<SolidColorBrush>("LauncherPageAccent");
    internal static SolidColorBrush AccentTint => Brush<SolidColorBrush>("LauncherPageAccentTint");
    internal static SolidColorBrush AccentBorder => Brush<SolidColorBrush>("LauncherPageAccentBorder");
    internal static SolidColorBrush CyberRail => Brush<SolidColorBrush>("LauncherCyberRail");
    internal static SolidColorBrush Keycap => Brush<SolidColorBrush>("LauncherPageKeycap");
    internal static SolidColorBrush Surface => Brush<SolidColorBrush>("LauncherPageSurface");
    internal static SolidColorBrush Border => Brush<SolidColorBrush>("LauncherPageBorder");
    internal static SolidColorBrush Warning => Brush<SolidColorBrush>("LauncherPageWarning");
    internal static SolidColorBrush Danger => Brush<SolidColorBrush>("LauncherPageDanger");
    internal static SolidColorBrush Success => Brush<SolidColorBrush>("LauncherPageSuccess");
    internal static SolidColorBrush OnAccent => Brush<SolidColorBrush>("LauncherPageOnAccent");
    internal static LinearGradientBrush Popup => Brush<LinearGradientBrush>("LauncherPopupBackground");
    internal static AcrylicBrush InAppPopup => Brush<AcrylicBrush>("ComboBoxDropDownBackground");
    internal static LinearGradientBrush Card => Brush<LinearGradientBrush>("LauncherPageCard");
    internal static LinearGradientBrush WorkSurface => Brush<LinearGradientBrush>("LauncherPageWorkSurface");
    internal static SolidColorBrush Header => Brush<SolidColorBrush>("LauncherGalleryHeader");
    internal static bool UsesWindowSurface(AppSettings settings) => settings.GlassEffect || settings.TileTheme == TileTheme.NeonCyber;

    internal static Brush? MaterialCardEdge => SettingsService.Current.TileTheme switch
    {
        TileTheme.NeonCyber or TileTheme.NightVoyage or TileTheme.PixelArcade => Border,
        _ => null
    };

    internal static void Apply(Frame frame, AppSettings settings, bool glass)
    {
        UpdateBrushes(settings, glass);
        frame.RequestedTheme = PageElementTheme(settings);
        GameThemeVisuals.ApplyFrame(frame, settings);
        if (frame.Content is MainPage home) home.ApplyWindowTheme();
    }

    private static ElementTheme PageElementTheme(AppSettings settings) =>
        LauncherAppearance.UsesLightPages(settings.TileTheme) ? ElementTheme.Light : ElementTheme.Dark;

    private static void UpdateBrushes(AppSettings settings, bool glass)
    {
        var palette = LauncherAppearance.HomeHints(settings);
        var cyber = settings.TileTheme == TileTheme.Cyberpunk;
        var glassSkin = settings.TileTheme == TileTheme.NeonCyber;
        var voyage = settings.TileTheme == TileTheme.NightVoyage;
        var arcade = settings.TileTheme == TileTheme.PixelArcade;
        var light = LauncherAppearance.UsesLightPages(settings.TileTheme);
        var backdrop = LauncherAppearance.BackgroundColor(settings);
        // Lift dark window colors enough for the short rail to read against the tile.
        CyberRail.Color = LauncherAppearance.CompositeLayer(WithAlpha(Microsoft.UI.Colors.White, 0x40), backdrop);
        var shade = light ? palette.Ink : Microsoft.UI.Colors.Black;
        var pageTop = LauncherAppearance.CompositeLayer(WithAlpha(palette.Top, 0x42), palette.Bottom);
        var pageBottom = LauncherAppearance.CompositeLayer(WithAlpha(shade, 0x28), palette.Bottom);
        var mecha = settings.TileTheme == TileTheme.MechaWorkshop;
        if (glassSkin)
        {
            pageTop = palette.Top;
            pageBottom = palette.Bottom;
        }
        else if (voyage)
        {
            pageTop = LauncherAppearance.CompositeLayer(WithAlpha(palette.Top, 0x8C), palette.Bottom);
            pageBottom = palette.Bottom;
        }
        else if (arcade)
        {
            pageTop = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 29, 21, 54), backdrop, settings.TileTheme);
            pageBottom = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 13, 10, 29), backdrop, settings.TileTheme);
        }
        else if (mecha)
        {
            pageTop = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 51, 33, 35), backdrop, settings.TileTheme);
            pageBottom = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 19, 15, 17), backdrop, settings.TileTheme);
        }
        else if (cyber)
        {
            pageTop = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 10, 22, 32), backdrop, settings.TileTheme);
            pageBottom = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 4, 9, 16), backdrop, settings.TileTheme);
        }
        var pageAlpha = glass ? LauncherAppearance.GlassSurfaceAlpha : (byte)0xFF;
        var top = WithAlpha(pageTop, pageAlpha);
        var bottom = WithAlpha(pageBottom, pageAlpha);
        WorkSurface.EndPoint = glassSkin ? new Point(0.65, 1) : new Point(0, 1);
        SetGradient("LauncherPageWorkSurface", top, bottom);
        var gold = settings.TileTheme == TileTheme.BlackGold;
        // Paint the shared surface once behind navigation so transitions cannot stack two tints.
        var sharedSurface = UsesWindowSurface(settings) || mecha;
        SetGradient("LauncherPageBackground", sharedSurface ? Microsoft.UI.Colors.Transparent : top,
            sharedSurface ? Microsoft.UI.Colors.Transparent : bottom);
        Header.Color = UsesWindowSurface(settings) ? Microsoft.UI.Colors.Transparent : settings.TileTheme switch
        {
            TileTheme.MechaWorkshop or TileTheme.NightVoyage => pageTop,
            TileTheme.BlackGold or TileTheme.Cyberpunk or TileTheme.PixelArcade => WithAlpha(palette.Bottom, 255),
            _ => Microsoft.UI.Colors.Transparent
        };
        ApplyCardFill(settings, palette);

        Ink.Color = palette.Ink;
        Brush<SolidColorBrush>("LauncherCategoryIcon").Color = cyber ? CyberInventorySlot.Glyph
            : arcade ? PixelArcadeVisuals.Mint : gold ? palette.Accent : palette.Ink;
        MutedInk.Color = cyber ? CyberInventorySlot.MutedInk : WithAlpha(palette.Ink, 0xD9);
        Accent.Color = palette.Accent;
        AccentTint.Color = WithAlpha(palette.Accent, 0x2B);
        AccentBorder.Color = WithAlpha(palette.Accent, 0x77);
        Keycap.Color = WithAlpha(palette.Keycap, 0xE8);
        Surface.Color = cyber || gold ? WithAlpha(palette.Accent, 0x14) : WithAlpha(palette.Ink, 0x18);
        Brush<SolidColorBrush>("LauncherGalleryStatus").Color = mecha ? palette.Bottom : Surface.Color;
        Border.Color = arcade ? WithAlpha(palette.Edge, 0x9A) : palette.Edge;
        OnAccent.Color =
            LauncherAppearance.PreferDarkInk(palette.Accent, backdrop, Microsoft.UI.Colors.Black, 1)
                ? Color.FromArgb(255, 22, 22, 22) : Microsoft.UI.Colors.White;
        Warning.Color = palette.Warning;
        Danger.Color = light ? Color.FromArgb(255, 155, 32, 49) : Color.FromArgb(255, 255, 134, 138);
        Success.Color = light ? Color.FromArgb(255, 18, 100, 53) : Color.FromArgb(255, 139, 231, 172);
        var modalBottom = light ? LauncherAppearance.CompositeLayer(WithAlpha(palette.Top, 0x82), palette.Bottom) : palette.Bottom;
        Popup.EndPoint = WorkSurface.EndPoint;
        SetGradient("LauncherPopupBackground", settings.GlassEffect ? top : WithAlpha(palette.Top, 255),
            settings.GlassEffect ? bottom : WithAlpha(modalBottom, 255));
        var modalTint = LauncherAppearance.CompositeLayer(WithAlpha(palette.Top, 0x65), WithAlpha(modalBottom, 255));
        InAppPopup.TintColor = settings.GlassEffect ? LauncherAppearance.GlassTint(settings) : modalTint;
        InAppPopup.FallbackColor = modalTint;
        InAppPopup.TintOpacity = LauncherAppearance.GlassTintOpacity;
        InAppPopup.TintLuminosityOpacity = LauncherAppearance.GlassLuminosityOpacity;
        InAppPopup.AlwaysUseFallback = !settings.GlassEffect;
        Brush<SolidColorBrush>("ComboBoxDropDownBorderBrush").Color = palette.Edge;
        var mask = glassSkin ? Color.FromArgb(255, 8, 8, 8) : Color.FromArgb(255, 8, 9, 13);
        Brush<SolidColorBrush>("LauncherPopupMask").Color = WithAlpha(mask, settings.GlassEffect ? (byte)0x58 : (byte)0x98);
    }

    internal static SolidColorBrush ReadableStatus(SolidColorBrush brush)
    {
        if (!LauncherAppearance.UsesLightPages(SettingsService.Current.TileTheme)) return brush;
        var color = brush.Color;
        var dark = Color.FromArgb(0x9A, Ink.Color.R, Ink.Color.G, Ink.Color.B);
        return new SolidColorBrush(LauncherAppearance.CompositeLayer(dark, color));
    }

    internal static void ApplyPopup(Grid overlay, bool card = true)
    {
        var settings = SettingsService.Current;
        overlay.RequestedTheme = PageElementTheme(settings);
        if (!card || overlay.Children.OfType<Microsoft.UI.Xaml.Controls.Border>().LastOrDefault() is not { } panel)
        {
            GameThemeVisuals.ApplyTypography(overlay, settings.TileTheme);
            return;
        }
        panel.CornerRadius = new CornerRadius(PopupRadius(settings.TileTheme));
        GameThemeVisuals.ApplyPopupFrame(panel, settings.TileTheme);
    }

    internal static void ApplyContentDialogChrome(ContentDialog dialog, AppSettings settings)
    {
        var theme = settings.TileTheme;
        var background = CreateOpaquePopupBrush(settings);
        var border = theme is TileTheme.Cyberpunk or TileTheme.BlackGold ? AccentBorder : Border;
        var radius = new CornerRadius(PopupRadius(theme));
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        dialog.RequestedTheme = PageElementTheme(settings);
        dialog.Background = background;
        dialog.Foreground = Ink;
        dialog.BorderBrush = border;
        dialog.BorderThickness = new Thickness(1);
        dialog.CornerRadius = radius;
        dialog.Resources["ContentDialogBackground"] = background;
        dialog.Resources["ContentDialogTopOverlay"] = clear;
        dialog.Resources["ContentDialogBorderBrush"] = border;
        dialog.Resources["ContentDialogSeparatorBorderBrush"] = clear;
        dialog.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
        dialog.Resources["ContentDialogForeground"] = Ink;
        dialog.Resources["OverlayCornerRadius"] = radius;
        dialog.Resources["ControlCornerRadius"] = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        dialog.Resources["ContentDialogSmokeFill"] = new SolidColorBrush(Color.FromArgb(0xB8, 6, 8, 12));
    }

    internal static LinearGradientBrush CreateOpaquePopupBrush(AppSettings settings)
    {
        var palette = LauncherAppearance.HomeHints(settings);
        var backdrop = settings.GlassEffect || settings.TileTheme == TileTheme.NeonCyber
            ? LauncherAppearance.GlassTint(settings)
            : LauncherAppearance.BackgroundColor(settings);
        var top = LauncherAppearance.CompositeLayer(palette.Top, backdrop);
        var bottom = LauncherAppearance.CompositeLayer(palette.Bottom, backdrop);
        if (LauncherAppearance.UsesLightPages(settings.TileTheme))
            bottom = LauncherAppearance.CompositeLayer(WithAlpha(top, 0x82), bottom);

        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = settings.TileTheme == TileTheme.NeonCyber ? new Point(0.65, 1) : new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = WithAlpha(top, 255) },
                new GradientStop { Offset = 1, Color = WithAlpha(bottom, 255) }
            }
        };
    }

    internal static void ApplyPopupWindow(Window window, Grid root, Microsoft.UI.Xaml.Controls.Border? panel,
        ref AlwaysActiveAcrylicBackdrop? acrylic)
    {
        var settings = SettingsService.Current;
        var glass = ApplyWindowGlass(window, settings, ref acrylic);
        UpdateBrushes(settings, glass);
        root.RequestedTheme = PageElementTheme(settings);
        if (panel is not null)
        {
            panel.CornerRadius = new CornerRadius(PopupRadius(settings.TileTheme));
            GameThemeVisuals.ApplyPopupFrame(panel, settings.TileTheme);
        }
    }

    internal static bool ApplyWindowGlass(Window window, AppSettings settings, ref AlwaysActiveAcrylicBackdrop? acrylic)
    {
        var glass = settings.GlassEffect && Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported();
        if (glass)
        {
            acrylic ??= new AlwaysActiveAcrylicBackdrop();
            acrylic.SetLauncherTint(LauncherAppearance.GlassTint(settings), LauncherAppearance.UsesLightPages(settings.TileTheme));
        }
        window.SystemBackdrop = glass ? acrylic : null;
        return glass;
    }

    internal static void SetPopupSelection(Microsoft.UI.Xaml.Controls.Border row, bool selected)
    {
        row.BorderBrush = selected ? Accent : Border;
        row.Background = selected ? AccentTint : Surface;
        row.BorderThickness = new Thickness(selected ? 2 : 1);
    }

    internal static double PopupRadius(TileTheme theme) => theme switch
    {
        TileTheme.Cyberpunk or TileTheme.PixelArcade => 0,
        TileTheme.MechaWorkshop => 2,
        TileTheme.NightVoyage => 3,
        TileTheme.NeonCyber => 10,
        TileTheme.WarmPaper or TileTheme.SilverMist or TileTheme.BlackGold => 11,
        _ => 16
    };

    // 同一个画刷供所有页面引用，切换主题时更新颜色，缓存页和已创建的控件也会同步。
    private static T Brush<T>(string key) where T : Brush => (T)Application.Current.Resources[key];

    private static void SetGradient(string key, Color top, Color bottom)
    {
        var brush = Brush<LinearGradientBrush>(key);
        brush.GradientStops[0].Color = top;
        brush.GradientStops[1].Color = bottom;
    }

    private static void ApplyCardFill(AppSettings settings, LauncherAppearance.HintPalette palette)
    {
        var theme = settings.TileTheme;
        var card = Card;
        card.MappingMode = theme is TileTheme.MechaWorkshop or TileTheme.Cyberpunk or TileTheme.BlackGold or TileTheme.PixelArcade
            ? BrushMappingMode.Absolute : BrushMappingMode.RelativeToBoundingBox;
        card.EndPoint = theme switch
        {
            TileTheme.Cyberpunk => new Point(34, 34),
            TileTheme.MechaWorkshop => new Point(0, 78),
            TileTheme.BlackGold => new Point(0, 76),
            TileTheme.NeonCyber => new Point(1, 1),
            TileTheme.PixelArcade => new Point(0, 76),
            _ => new Point(0, 1)
        };
        var stops = card.GradientStops;
        switch (theme)
        {
            case TileTheme.NeonCyber:
                var tile = (LinearGradientBrush)TileStyle.FillFor(theme, LauncherAppearance.GlassPanelAccent(settings), settings);
                for (var i = 0; i < stops.Count; i++)
                {
                    var stop = tile.GradientStops[Math.Min(i, tile.GradientStops.Count - 1)];
                    SetStop(i, stop.Color, stop.Offset);
                }
                break;
            case TileTheme.PixelArcade:
                SetStop(0, WithAlpha(PixelArcadeVisuals.Edge, palette.Top.A), 0);
                SetStop(1, palette.Top, 0.027);
                SetStop(2, palette.Top, 0.18);
                SetStop(3, palette.Bottom, 0.88);
                SetStop(4, palette.Bottom, 0.95);
                SetStop(5, palette.Bottom, 1);
                break;
            case TileTheme.Cyberpunk:
                SetStop(0, WithAlpha(palette.Top, 0), 0);
                SetStop(1, WithAlpha(palette.Top, 0), 0.093);
                SetStop(2, WithAlpha(CyberInventorySlot.Seam, palette.Top.A), 0.106);
                SetStop(3, palette.Top, 0.121);
                SetStop(4, palette.Top, 0.30);
                SetStop(5, palette.Bottom, 1);
                break;
            case TileTheme.MechaWorkshop:
                var plateEdge = WithAlpha(palette.Edge, palette.Top.A);
                SetStop(0, plateEdge, 0);
                SetStop(1, palette.Top, 0.035);
                SetStop(2, palette.Top, 0.13);
                SetStop(3, palette.Bottom, 0.75);
                SetStop(4, palette.Bottom, 0.96);
                SetStop(5, palette.Bottom, 1);
                break;
            case TileTheme.BlackGold:
                var rim = WithAlpha(LauncherAppearance.CompositeLayer(WithAlpha(palette.Accent, 0x58), palette.Top), palette.Top.A);
                SetStop(0, rim, 0);
                SetStop(1, rim, 0.016);
                SetStop(2, palette.Top, 0.021);
                SetStop(3, palette.Top, 0.14);
                SetStop(4, palette.Bottom, 0.90);
                SetStop(5, palette.Bottom, 1);
                break;
            default:
                SetStop(0, palette.Top, 0);
                SetStop(1, palette.Top, 0);
                SetStop(2, palette.Top, 0);
                SetStop(3, palette.Top, 0);
                SetStop(4, palette.Bottom, 1);
                SetStop(5, palette.Bottom, 1);
                break;
        }

        void SetStop(int index, Color color, double offset)
        {
            stops[index].Color = settings.GlassEffect
                ? WithAlpha(color, Math.Min(color.A, LauncherAppearance.GlassCardAlpha)) : color;
            stops[index].Offset = offset;
        }
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
}
