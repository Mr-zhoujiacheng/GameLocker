using System.Runtime.InteropServices;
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
    internal static bool UsesWindowSurface(AppSettings settings) =>
        settings.GlassEffect || settings.EffectiveTileTheme == TileTheme.NeonCyber;

    private static readonly SolidColorBrush IdleCardEdgeBrush = new(Microsoft.UI.Colors.Transparent);

    internal static Brush? MaterialCardEdge => SettingsService.Current.EffectiveTileTheme switch
    {
        TileTheme.NeonCyber or TileTheme.NightVoyage or TileTheme.PixelArcade
            or TileTheme.MechaWorkshop or TileTheme.Cyberpunk
            or TileTheme.BlackGold or TileTheme.WarmPaper or TileTheme.SilverMist
            or TileTheme.PopComic or TileTheme.RetroCrt
            or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald
            or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox
            or TileTheme.BigScreenSwitch => IdleCardEdgeBrush,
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
        LauncherAppearance.UsesLightPages(settings.EffectiveTileTheme) ? ElementTheme.Light : ElementTheme.Dark;

    private static void UpdateBrushes(AppSettings settings, bool glass)
    {
        var theme = settings.EffectiveTileTheme;
        var palette = LauncherAppearance.HomeHints(settings);
        var cyber = theme == TileTheme.Cyberpunk;
        var glassSkin = theme == TileTheme.NeonCyber;
        var voyage = theme == TileTheme.NightVoyage;
        var arcade = theme == TileTheme.PixelArcade;
        var light = LauncherAppearance.UsesLightPages(theme);
        var backdrop = LauncherAppearance.BackgroundColor(settings);
        // Lift dark window colors enough for the short rail to read against the tile.
        CyberRail.Color = LauncherAppearance.CompositeLayer(WithAlpha(Microsoft.UI.Colors.White, 0x40), backdrop);
        var shade = light ? palette.Ink : Microsoft.UI.Colors.Black;
        var pageTop = LauncherAppearance.CompositeLayer(WithAlpha(palette.Top, 0x42), palette.Bottom);
        var pageBottom = LauncherAppearance.CompositeLayer(WithAlpha(shade, 0x28), palette.Bottom);
        var mecha = theme == TileTheme.MechaWorkshop;
        var gold = theme == TileTheme.BlackGold;
        if (glassSkin)
        {
            pageTop = palette.Top;
            pageBottom = palette.Bottom;
        }
        else if (voyage)
        {
            pageTop = LauncherAppearance.CompositeLayer(WithAlpha(palette.Top, 0x96), palette.Bottom);
            pageBottom = palette.Bottom;
        }
        else if (arcade)
        {
            pageTop = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 34, 22, 77), backdrop, theme);
            pageBottom = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 16, 10, 41), backdrop, theme);
        }
        else if (mecha)
        {
            pageTop = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 32, 39, 54), backdrop, theme);
            pageBottom = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 16, 20, 28), backdrop, theme);
        }
        else if (cyber)
        {
            pageTop = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 12, 29, 48), backdrop, theme);
            pageBottom = LauncherAppearance.TintGameSurface(Color.FromArgb(255, 6, 11, 22), backdrop, theme);
        }
        else if (gold)
        {
            pageTop = Color.FromArgb(255, 23, 21, 27);
            pageBottom = Color.FromArgb(255, 10, 10, 14);
        }
        else if (theme == TileTheme.WarmPaper)
        {
            pageTop = Color.FromArgb(255, 248, 242, 232);
            pageBottom = Color.FromArgb(255, 235, 225, 209);
        }
        else if (theme == TileTheme.SilverMist)
        {
            pageTop = Color.FromArgb(255, 236, 243, 252);
            pageBottom = Color.FromArgb(255, 219, 231, 246);
        }
        else if (theme == TileTheme.PopComic)
        {
            pageTop = PopComicVisuals.Paper;
            pageBottom = Color.FromArgb(255, 244, 234, 206);
        }
        else if (theme == TileTheme.RetroCrt)
        {
            pageTop = RetroCrtVisuals.ScreenTop;
            pageBottom = RetroCrtVisuals.ScreenBlack;
        }
        else if (theme == TileTheme.CrimsonObsidian)
        {
            pageTop = Color.FromArgb(255, 22, 17, 27);
            pageBottom = Color.FromArgb(255, 10, 10, 15);
        }
        else if (theme == TileTheme.AuroraEmerald)
        {
            pageTop = Color.FromArgb(255, 13, 33, 39);
            pageBottom = Color.FromArgb(255, 6, 17, 20);
        }
        else if (theme == TileTheme.BigScreenPlayStation)
        {
            pageTop = Color.FromArgb(255, 16, 30, 56);
            pageBottom = Color.FromArgb(255, 6, 10, 20);
        }
        else if (theme == TileTheme.BigScreenXbox)
        {
            pageTop = Color.FromArgb(255, 22, 28, 33);
            pageBottom = Color.FromArgb(255, 11, 14, 17);
        }
        else if (theme == TileTheme.BigScreenSwitch)
        {
            pageTop = light ? Color.FromArgb(255, 244, 247, 250) : Color.FromArgb(255, 34, 39, 50);
            pageBottom = light ? Color.FromArgb(255, 230, 236, 243) : Color.FromArgb(255, 22, 25, 33);
        }
        var pageAlpha = glass ? LauncherAppearance.GlassSurfaceAlpha : (byte)0xFF;
        var top = WithAlpha(pageTop, pageAlpha);
        var bottom = WithAlpha(pageBottom, pageAlpha);
        WorkSurface.EndPoint = glassSkin ? new Point(0.65, 1) : new Point(0, 1);
        SetGradient("LauncherPageWorkSurface", top, bottom);
        // Paint the shared surface once behind navigation so transitions cannot stack two tints.
        var sharedSurface = UsesWindowSurface(settings) || mecha;
        SetGradient("LauncherPageBackground", sharedSurface ? Microsoft.UI.Colors.Transparent : top,
            sharedSurface ? Microsoft.UI.Colors.Transparent : bottom);
        Header.Color = UsesWindowSurface(settings) ? Microsoft.UI.Colors.Transparent : theme switch
        {
            TileTheme.MechaWorkshop or TileTheme.NightVoyage or TileTheme.PopComic
                or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch => pageTop,
            TileTheme.BlackGold or TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt
                or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald => WithAlpha(palette.Bottom, 255),
            _ => Microsoft.UI.Colors.Transparent
        };
        ApplyCardFill(settings, palette);

        var comic = theme == TileTheme.PopComic;
        var crt = theme == TileTheme.RetroCrt;
        var crimson = theme == TileTheme.CrimsonObsidian;
        var aurora = theme == TileTheme.AuroraEmerald;
        var bigScreen = AppSettings.IsBigScreenTileTheme(theme);
        Ink.Color = palette.Ink;
        Brush<SolidColorBrush>("LauncherCategoryIcon").Color = cyber ? CyberInventorySlot.Glyph
            : arcade ? PixelArcadeVisuals.Mint
            : crt ? RetroCrtVisuals.Phosphor
            : comic ? PopComicVisuals.Ink
            : bigScreen || crimson || aurora || gold || light ? palette.Accent : palette.Ink;
        MutedInk.Color = cyber ? CyberInventorySlot.MutedInk
            : crt ? RetroCrtVisuals.MutedInk
            : comic ? PopComicVisuals.MutedInk
            : crimson ? Color.FromArgb(255, 184, 171, 180)
            : aurora ? Color.FromArgb(255, 158, 200, 192)
            : theme == TileTheme.BigScreenPlayStation ? Color.FromArgb(255, 174, 202, 232)
            : theme == TileTheme.BigScreenXbox ? Color.FromArgb(255, 174, 194, 182)
            : theme == TileTheme.BigScreenSwitch ? (light ? Color.FromArgb(255, 92, 102, 118) : Color.FromArgb(255, 166, 176, 194))
            : WithAlpha(palette.Ink, light ? (byte)0xB8 : (byte)0xC8);
        Accent.Color = palette.Accent;
        AccentTint.Color = comic ? WithAlpha(PopComicVisuals.PopYellow, 0xD8)
            : crt ? WithAlpha(RetroCrtVisuals.Phosphor, 0x22)
            : WithAlpha(palette.Accent, light ? (byte)0x1E : (byte)0x28);
        AccentBorder.Color = comic ? PopComicVisuals.Ink
            : crt ? RetroCrtVisuals.Phosphor
            : WithAlpha(palette.Accent, light ? (byte)0x6E : (byte)0x86);
        Keycap.Color = WithAlpha(palette.Keycap, 0xF2);
        Surface.Color = cyber || gold || crt || crimson || aurora ? WithAlpha(palette.Accent, 0x16)
            : comic ? Color.FromArgb(0xFF, 255, 246, 214)
            : theme == TileTheme.BigScreenPlayStation ? Color.FromArgb(0x28, 0x60, 0xC8, 0xFF)
            : theme == TileTheme.BigScreenXbox ? Color.FromArgb(0x22, 0x2E, 0xD8, 0x52)
            : light ? WithAlpha(palette.Ink, 0x0E)
            : WithAlpha(palette.Ink, 0x16);
        Brush<SolidColorBrush>("LauncherGalleryStatus").Color = mecha ? palette.Bottom : Surface.Color;
        Border.Color = arcade ? WithAlpha(palette.Edge, 0xAA) : palette.Edge;
        IdleCardEdgeBrush.Color = theme switch
        {
            TileTheme.PopComic => PopComicVisuals.Ink,
            TileTheme.RetroCrt => RetroCrtVisuals.Wire,
            TileTheme.MechaWorkshop => WithAlpha(palette.Edge, 0x8C),
            TileTheme.Cyberpunk => WithAlpha(palette.Edge, 0x8E),
            TileTheme.BlackGold => WithAlpha(palette.Edge, 0x82),
            TileTheme.CrimsonObsidian => WithAlpha(palette.Edge, 0x88),
            TileTheme.AuroraEmerald => WithAlpha(palette.Edge, 0x8C),
            TileTheme.WarmPaper => WithAlpha(palette.Edge, 0x9E),
            TileTheme.SilverMist => WithAlpha(palette.Edge, 0x9C),
            TileTheme.NeonCyber => WithAlpha(palette.Edge, 0x8E),
            TileTheme.NightVoyage => WithAlpha(palette.Edge, 0x94),
            TileTheme.PixelArcade => WithAlpha(palette.Edge, 0x9E),
            TileTheme.BigScreenPlayStation => Color.FromArgb(0x66, 0x72, 0xC8, 0xFF),
            TileTheme.BigScreenXbox => Color.FromArgb(0x68, 0x3A, 0x8A, 0x52),
            TileTheme.BigScreenSwitch => light ? Color.FromArgb(0x30, 0x1E, 0x26, 0x36) : Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF),
            _ => WithAlpha(palette.Edge, 0x76)
        };
        OnAccent.Color =
            LauncherAppearance.PreferDarkInk(palette.Accent, backdrop, Microsoft.UI.Colors.Black, 1)
                ? Color.FromArgb(255, 18, 22, 28) : Microsoft.UI.Colors.White;
        Warning.Color = palette.Warning;
        Danger.Color = light ? Color.FromArgb(255, 180, 35, 48) : Color.FromArgb(255, 255, 122, 132);
        Success.Color = light ? Color.FromArgb(255, 20, 118, 66) : Color.FromArgb(255, 108, 232, 168);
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

    internal static Color ReadableColor(Color color)
    {
        if (!LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme)) return color;
        var dark = Color.FromArgb(0x9A, Ink.Color.R, Ink.Color.G, Ink.Color.B);
        return LauncherAppearance.CompositeLayer(dark, color);
    }

    internal static SolidColorBrush ReadableStatus(SolidColorBrush brush)
    {
        if (!LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme)) return brush;
        return new SolidColorBrush(ReadableColor(brush.Color));
    }

    internal static void ApplyPopup(Grid overlay, bool card = true)
    {
        var settings = SettingsService.Current;
        var theme = settings.EffectiveTileTheme;
        overlay.RequestedTheme = PageElementTheme(settings);
        if (!card || overlay.Children.OfType<Microsoft.UI.Xaml.Controls.Border>().LastOrDefault() is not { } panel)
        {
            GameThemeVisuals.ApplyTypography(overlay, theme);
            return;
        }
        panel.CornerRadius = new CornerRadius(PopupRadius(theme));
        GameThemeVisuals.ApplyPopupFrame(panel, theme);
    }

    internal static void ApplyContentDialogChrome(ContentDialog dialog, AppSettings settings)
    {
        var theme = settings.EffectiveTileTheme;
        var background = CreateOpaquePopupBrush(settings);
        var border = theme is TileTheme.Cyberpunk or TileTheme.BlackGold or TileTheme.CrimsonObsidian
            or TileTheme.AuroraEmerald or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox
            ? AccentBorder : Border;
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
        var theme = settings.EffectiveTileTheme;
        var palette = LauncherAppearance.HomeHints(settings);
        var backdrop = settings.GlassEffect || theme == TileTheme.NeonCyber
            ? LauncherAppearance.GlassTint(settings)
            : LauncherAppearance.BackgroundColor(settings);
        var top = LauncherAppearance.CompositeLayer(palette.Top, backdrop);
        var bottom = LauncherAppearance.CompositeLayer(palette.Bottom, backdrop);
        if (LauncherAppearance.UsesLightPages(theme))
            bottom = LauncherAppearance.CompositeLayer(WithAlpha(top, 0x82), bottom);

        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = theme == TileTheme.NeonCyber ? new Point(0.65, 1) : new Point(0, 1),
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
        var theme = settings.EffectiveTileTheme;
        var square = GameThemeVisuals.UsesSquareWindowCorners(theme);
        ApplyWindowFrameEdges(window, round: !square);
        var glass = ApplyWindowGlass(window, settings, ref acrylic);
        UpdateBrushes(settings, glass);
        root.RequestedTheme = PageElementTheme(settings);
        if (panel is not null)
        {
            var radius = square ? 0.0 : 8.0;
            panel.CornerRadius = new CornerRadius(radius);
            GameThemeVisuals.ApplyPopupFrame(panel, theme, cornerRadiusOverride: radius);
        }
    }

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    private static void ApplyWindowFrameEdges(Window window, bool round)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero) return;
        var pref = round ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        var none = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref none, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    internal static bool ApplyWindowGlass(Window window, AppSettings settings, ref AlwaysActiveAcrylicBackdrop? acrylic)
    {
        var glass = settings.GlassEffect && Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported();
        if (glass)
        {
            acrylic ??= new AlwaysActiveAcrylicBackdrop();
            acrylic.SetLauncherTint(LauncherAppearance.GlassTint(settings), LauncherAppearance.UsesLightPages(settings.EffectiveTileTheme));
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
        TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt => 0,
        TileTheme.MechaWorkshop => 2,
        TileTheme.NightVoyage => 3,
        TileTheme.PopComic or TileTheme.CrimsonObsidian => 4,
        TileTheme.NeonCyber or TileTheme.AuroraEmerald or TileTheme.BigScreenXbox => 10,
        TileTheme.WarmPaper or TileTheme.SilverMist or TileTheme.BlackGold => 11,
        TileTheme.BigScreenPlayStation or TileTheme.BigScreenSwitch => 16,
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
        var theme = settings.EffectiveTileTheme;
        var card = Card;
        card.MappingMode = theme is TileTheme.MechaWorkshop or TileTheme.Cyberpunk or TileTheme.BlackGold
            or TileTheme.PixelArcade or TileTheme.RetroCrt or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald
            or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox
            ? BrushMappingMode.Absolute : BrushMappingMode.RelativeToBoundingBox;
        card.EndPoint = theme switch
        {
            TileTheme.Cyberpunk => new Point(34, 34),
            TileTheme.MechaWorkshop => new Point(0, 78),
            TileTheme.BlackGold => new Point(0, 76),
            TileTheme.NeonCyber => new Point(1, 1),
            TileTheme.PixelArcade => new Point(0, 76),
            TileTheme.RetroCrt => new Point(0, 76),
            TileTheme.CrimsonObsidian => new Point(0, 76),
            TileTheme.AuroraEmerald => new Point(0, 82),
            TileTheme.BigScreenPlayStation => new Point(0, 82),
            TileTheme.BigScreenXbox => new Point(0, 78),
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
                var rim = WithAlpha(LauncherAppearance.CompositeLayer(WithAlpha(palette.Accent, 0x8C), palette.Top), palette.Top.A);
                var velvetTop = Color.FromArgb(palette.Top.A, 30, 28, 35);
                var velvetBottom = Color.FromArgb(palette.Bottom.A, 15, 14, 19);
                SetStop(0, rim, 0);
                SetStop(1, rim, 0.022);
                SetStop(2, velvetTop, 0.032);
                SetStop(3, velvetTop, 0.22);
                SetStop(4, velvetBottom, 0.90);
                SetStop(5, velvetBottom, 1);
                break;
            case TileTheme.WarmPaper:
            case TileTheme.SilverMist:
                var lightSheen = WithAlpha(Microsoft.UI.Colors.White, palette.Top.A);
                SetStop(0, lightSheen, 0);
                SetStop(1, palette.Top, 0.06);
                SetStop(2, palette.Top, 0.34);
                SetStop(3, palette.Bottom, 0.90);
                SetStop(4, palette.Bottom, 0.97);
                SetStop(5, palette.Bottom, 1);
                break;
            case TileTheme.PopComic:
                // 漫绘波普：纯净暖白漫纸底 + 底部淡淡暖黄印刷层，避免高卡片按比例拉出过厚黑块遮挡内容
                var comicWarmBottom = Color.FromArgb(255, 255, 246, 218);
                SetStop(0, PopComicVisuals.CardWhite, 0);
                SetStop(1, PopComicVisuals.CardWhite, 0.72);
                SetStop(2, PopComicVisuals.CardWhite, 0.84);
                SetStop(3, comicWarmBottom, 0.92);
                SetStop(4, comicWarmBottom, 0.98);
                SetStop(5, comicWarmBottom, 1);
                break;
            case TileTheme.RetroCrt:
                // 荧光终端：绝对像素顶部细荧光绿扫描光带（恒定 ~2px，不随高卡片拉粗）+ 纯黑 CRT 面板
                SetStop(0, RetroCrtVisuals.Phosphor, 0);
                SetStop(1, RetroCrtVisuals.Phosphor, 0.024);
                SetStop(2, RetroCrtVisuals.ScreenTop, 0.036);
                SetStop(3, RetroCrtVisuals.ScreenTop, 0.26);
                SetStop(4, RetroCrtVisuals.ScreenBottom, 0.86);
                SetStop(5, RetroCrtVisuals.ScreenBlack, 1);
                break;
            case TileTheme.NightVoyage:
                var voyageRim = WithAlpha(LauncherAppearance.CompositeLayer(WithAlpha(palette.Edge, 0x48), palette.Top), palette.Top.A);
                SetStop(0, voyageRim, 0);
                SetStop(1, palette.Top, 0.04);
                SetStop(2, palette.Top, 0.22);
                SetStop(3, palette.Bottom, 0.86);
                SetStop(4, palette.Bottom, 0.96);
                SetStop(5, palette.Bottom, 1);
                break;
            case TileTheme.CrimsonObsidian:
                // 绯红暗刃：顶部极细绯红电镀锋线 + 炭黑哑光装甲渐变
                var bladeRim = WithAlpha(LauncherAppearance.CompositeLayer(WithAlpha(palette.Accent, 0xB8), palette.Top), palette.Top.A);
                var carbonTop = Color.FromArgb(palette.Top.A, 31, 26, 38);
                var carbonBottom = Color.FromArgb(palette.Bottom.A, 14, 13, 20);
                SetStop(0, bladeRim, 0);
                SetStop(1, bladeRim, 0.022);
                SetStop(2, carbonTop, 0.036);
                SetStop(3, carbonTop, 0.24);
                SetStop(4, carbonBottom, 0.88);
                SetStop(5, carbonBottom, 1);
                break;
            case TileTheme.AuroraEmerald:
                // 极光秘境：顶部柔和碧翠极光反光沿 + 深海墨绿丝绒渐层
                var auroraRim = WithAlpha(LauncherAppearance.CompositeLayer(WithAlpha(palette.Accent, 0x7A), palette.Top), palette.Top.A);
                var fjordTop = Color.FromArgb(palette.Top.A, 19, 44, 52);
                var fjordBottom = Color.FromArgb(palette.Bottom.A, 8, 21, 27);
                SetStop(0, auroraRim, 0);
                SetStop(1, auroraRim, 0.020);
                SetStop(2, fjordTop, 0.036);
                SetStop(3, fjordTop, 0.28);
                SetStop(4, fjordBottom, 0.88);
                SetStop(5, fjordBottom, 1);
                break;
            case TileTheme.BigScreenPlayStation:
                // PlayStation 5：顶部柔和冰蓝高光沿 + 午夜蓝宝石玻璃面板
                var psRim = WithAlpha(LauncherAppearance.CompositeLayer(WithAlpha(palette.Accent, 0x72), palette.Top), palette.Top.A);
                var psTop = Color.FromArgb(palette.Top.A, 20, 37, 68);
                var psBottom = Color.FromArgb(palette.Bottom.A, 11, 20, 38);
                SetStop(0, psRim, 0);
                SetStop(1, psRim, 0.018);
                SetStop(2, psTop, 0.034);
                SetStop(3, psTop, 0.30);
                SetStop(4, psBottom, 0.88);
                SetStop(5, psBottom, 1);
                break;
            case TileTheme.BigScreenXbox:
                // Xbox Series X|S：顶部利落翡翠绿微边 + Fluent 哑光炭黑面板
                var xboxRim = WithAlpha(LauncherAppearance.CompositeLayer(WithAlpha(palette.Accent, 0x82), palette.Top), palette.Top.A);
                var xboxTop = Color.FromArgb(palette.Top.A, 27, 35, 41);
                var xboxBottom = Color.FromArgb(palette.Bottom.A, 17, 22, 26);
                SetStop(0, xboxRim, 0);
                SetStop(1, xboxRim, 0.020);
                SetStop(2, xboxTop, 0.034);
                SetStop(3, xboxTop, 0.26);
                SetStop(4, xboxBottom, 0.88);
                SetStop(5, xboxBottom, 1);
                break;
            case TileTheme.BigScreenSwitch:
                // Nintendo Switch 2：日间纯净瓷白卡片 / 夜间高级深岩灰卡片
                var switchDay = SwitchThemeClock.IsDaytimeNow();
                var swTop = switchDay ? Color.FromArgb(palette.Top.A, 255, 255, 255) : Color.FromArgb(palette.Top.A, 44, 50, 64);
                var swBottom = switchDay ? Color.FromArgb(palette.Bottom.A, 246, 249, 252) : Color.FromArgb(palette.Bottom.A, 32, 36, 47);
                SetStop(0, swTop, 0);
                SetStop(1, swTop, 0.12);
                SetStop(2, swTop, 0.38);
                SetStop(3, swBottom, 0.88);
                SetStop(4, swBottom, 0.96);
                SetStop(5, swBottom, 1);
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
