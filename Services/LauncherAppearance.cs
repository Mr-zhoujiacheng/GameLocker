using System.Text.Json;
using GameLocker.Models;
using Windows.UI;

namespace GameLocker.Services;

internal static class LauncherAppearance
{
    internal const string MechaBackground = "#221719";
    internal const string WarmPaperBackground = "#E7D9C4";
    internal const string SilverMistBackground = "#CBD9E9";
    internal const string ParchmentColor = "#D8BF93";
    internal const string BlackGoldBackground = "#16120F";
    internal const byte GlassSurfaceAlpha = 0x70;
    internal const byte GlassCardAlpha = 0x9C;
    internal const float GlassTintOpacity = 0.20f;
    internal const float GlassLuminosityOpacity = 0.70f;

    internal static string ThemeBackground(TileTheme theme) => theme switch
    {
        TileTheme.MechaWorkshop => MechaBackground,
        TileTheme.WarmPaper => WarmPaperBackground,
        TileTheme.NightVoyage => "#0E1B2A",
        TileTheme.SilverMist => SilverMistBackground,
        TileTheme.BlackGold => BlackGoldBackground,
        TileTheme.PixelArcade => "#2D1B4E",
        TileTheme.Cyberpunk => "#000000",
        _ => "#202020"
    };

    internal static bool MigrateWindowColor(AppSettings settings, JsonElement saved)
    {
        var savedTheme = saved.TryGetProperty(nameof(AppSettings.TileTheme), out var theme) ? theme.ToString().Trim() : null;
        var legacyCyber = settings.TileTheme == TileTheme.Cyberpunk && savedTheme is "AdventureJournal" or "TacticalTerminal" or "11";
        var legacyCocoa = settings.TileTheme == TileTheme.BlackGold && savedTheme is "CocoaCeramic" or "SunsetEnamel" or "9";
        var legacyColor = settings.TileTheme switch
        {
            TileTheme.NeonCyber when !saved.TryGetProperty(nameof(AppSettings.LiquidGlassGrayMigrated), out _) => "#16323A",
            TileTheme.WarmPaper => "#3A3226",
            TileTheme.Cyberpunk when legacyCyber => string.Equals(settings.BackgroundColor, ParchmentColor,
                StringComparison.OrdinalIgnoreCase) ? ParchmentColor : "#3A3226",
            TileTheme.SilverMist => "#262332",
            TileTheme.BlackGold when legacyCocoa => "#3E2723",
            TileTheme.MechaWorkshop when string.Equals(settings.BackgroundColor, "#ACBEC9", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(settings.BackgroundColor, "#202932", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(settings.BackgroundColor, "#211633", StringComparison.OrdinalIgnoreCase) => settings.BackgroundColor,
            TileTheme.MechaWorkshop when savedTheme is null or "GraphiteMatte" or "4" => "#202020",
            _ => null
        };
        var missingColor = !saved.TryGetProperty(nameof(AppSettings.BackgroundColor), out _);
        if (!missingColor && (legacyColor is null ||
            !string.Equals(settings.BackgroundColor, legacyColor, StringComparison.OrdinalIgnoreCase))) return legacyCyber || legacyCocoa;

        settings.BackgroundColor = ThemeBackground(settings.TileTheme);
        return true;
    }

    internal static Color BackgroundColor(AppSettings settings) =>
        TileStyle.ParseTileColor(settings.BackgroundColor) ??
        TileStyle.ParseTileColor(ThemeBackground(settings.TileTheme))!.Value;

    internal static bool IsGameTheme(TileTheme theme) =>
        theme is TileTheme.PixelArcade or TileTheme.Cyberpunk or TileTheme.MechaWorkshop;

    internal static bool UsesLightPages(TileTheme theme) =>
        theme is TileTheme.WarmPaper or TileTheme.SilverMist;

    internal static Color TintGameSurface(Color surface, Color backdrop, TileTheme theme)
    {
        if (theme == TileTheme.Cyberpunk)
        {
            var tinted = Blend(backdrop, surface, 0.12);
            return Color.FromArgb(surface.A, tinted.R, tinted.G, tinted.B);
        }

        if (theme == TileTheme.MechaWorkshop)
        {
            var armor = Blend(backdrop, surface, 0.17);
            return Color.FromArgb(surface.A, armor.R, armor.G, armor.B);
        }

        var peak = Math.Max(backdrop.R, Math.Max(backdrop.G, backdrop.B));
        var tint = Blend(backdrop, Microsoft.UI.Colors.Black, peak > 112 ? 112.0 / peak : 1);
        var blended = Blend(tint, surface, 0.22);
        return Color.FromArgb(surface.A, blended.R, blended.G, blended.B);
    }

    internal readonly record struct HintPalette(
        Color Top, Color Bottom, Color Edge, Color Ink, Color Keycap, Color Accent, Color Warning, double Radius);

    internal static bool UsesSharedPanelMaterial(TileTheme theme) =>
        theme is TileTheme.NeonCyber or TileTheme.NightVoyage;

    internal static readonly Color GlassHighlight = FromArgb(0xFFF1F2F3);
    internal static readonly Color VoyageSignal = FromArgb(0xFFF1BA72);

    internal static Color GlassPanelAccent(AppSettings settings) =>
        Blend(BackgroundColor(settings), FromArgb(0xFF8A8C90), 0.20);

    internal static HintPalette PanelMaterial(TileTheme theme, AppSettings? settings)
    {
        var backdrop = settings is null ? TileStyle.ParseTileColor(ThemeBackground(theme))!.Value : BackgroundColor(settings);
        var glass = theme == TileTheme.NeonCyber;
        return glass
            ? new(Tint(0xBE45474A), Tint(0xCF242527), TileStyle.TileBorderColorFor(theme,
                    settings is null ? backdrop : GlassPanelAccent(settings)),
                FromArgb(0xFFF5F5F5), FromArgb(0xFF444649), GlassHighlight, FromArgb(0xFFFFD58B), 8)
            : new(Tint(0xF0131A25), Tint(0xF2080D15), FromArgb(0xC0455061), FromArgb(0xFFF4F3EE),
                FromArgb(0xFF29303B), VoyageSignal, FromArgb(0xFFFFCB85), 3);

        Color Tint(uint argb)
        {
            var color = FromArgb(argb);
            var tinted = Blend(backdrop, color, glass ? 0.18 : 0.13);
            return Color.FromArgb(settings?.GlassEffect == false ? (byte)255 : color.A, tinted.R, tinted.G, tinted.B);
        }
    }

    internal static HintPalette HomeHints(AppSettings settings)
    {
        if (UsesSharedPanelMaterial(settings.TileTheme)) return PanelMaterial(settings.TileTheme, settings);
        var backdrop = BackgroundColor(settings);
        var gameTheme = IsGameTheme(settings.TileTheme);
        return settings.TileTheme switch
        {
            TileTheme.MechaWorkshop => Palette(0xF04E2B2D, 0xF021191B, 0xCAAB534A, 0xFFFFF4ED, 0xFF4B3032, 0xFFFFDEAA, 0xFFFFA452, 2),
            TileTheme.WarmPaper => Palette(0xF7FFFBF3, 0xF1F3E5D1, 0xABAC8B69, 0xFF35251B, 0xFF755D45, 0xFF795135, 0xFF8F410C, 8),
            TileTheme.SilverMist => Palette(0xF0EDF3FA, 0xEAC8D6E4, 0xB1829CB6, 0xFF223348, 0xFF556A82, 0xFF315F89, 0xFF87460F, 7),
            TileTheme.BlackGold => Palette(0xF0372D23, 0xF01B1714, 0xB7957952, 0xFFFBF1DF, 0xFF5E4D36, 0xFFF0D49F, 0xFFFFD18C, 9),
            TileTheme.PixelArcade => new(TintSurface(0xE1382B63), TintSurface(0xEC171332), PixelArcadeVisuals.Edge,
                FromArgb(0xFFFFF4DD), FromArgb(0xFF50437E), PixelArcadeVisuals.Focus, FromArgb(0xFFFFBA92), 0),
            TileTheme.Cyberpunk => new(
                TintSurface(0xED173640), TintSurface(0xF30B1822), CyberInventorySlot.Seam,
                CyberInventorySlot.Ink, FromArgb(0xFF264753), CyberInventorySlot.FocusColor, CyberInventorySlot.ActiveRail, 2),
            _ => Palette(0xEE36393D, 0xEF232528, 0x806D7075, 0xFFF5F3EE, 0xFF42454A, 0xFFDAD6CA, 0xFFFFD484, 6)
        };

        HintPalette Palette(uint top, uint bottom, uint edge, uint ink, uint keycap, uint accent, uint warning, double radius) =>
            new(TintSurface(top), TintSurface(bottom), FromArgb(edge), FromArgb(ink), FromArgb(keycap),
                FromArgb(accent), FromArgb(warning), radius);

        Color TintSurface(uint value)
        {
            var surface = FromArgb(value);
            var alpha = settings.GlassEffect ? (byte)Math.Max(0xAF, surface.A - 0x17) : (byte)255;
            if (gameTheme)
            {
                return TintGameSurface(Color.FromArgb(alpha, surface.R, surface.G, surface.B), backdrop, settings.TileTheme);
            }
            var blended = Blend(backdrop, surface, 0.10);
            return Color.FromArgb(alpha, blended.R, blended.G, blended.B);
        }
    }

    private static Color FromArgb(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    internal static Color GlassTint(AppSettings settings)
    {
        if (settings.TileTheme == TileTheme.NeonCyber)
            return Blend(BackgroundColor(settings), FromArgb(0xFF292A2C), 0.32);

        var neutral = UsesLightPages(settings.TileTheme) ? FromArgb(0xFFF8F5F1) : FromArgb(0xFF151820);
        return Blend(BackgroundColor(settings), neutral, 0.38);
    }

    internal static Color CompositeLayer(Color layer, Color backdrop) => Blend(layer, backdrop, layer.A / 255.0);

    internal static Color EnsureTextContrast(Color surface, Color ink)
    {
        const double minimumContrast = 4.5;
        if (TextContrast(surface) >= minimumContrast) return surface;

        var black = Microsoft.UI.Colors.Black;
        var white = Microsoft.UI.Colors.White;
        var target = TextContrast(black) >= TextContrast(white) ? black : white;
        var low = 0.0;
        var high = 1.0;
        for (var step = 0; step < 8; step++)
        {
            var middle = (low + high) / 2;
            if (TextContrast(Blend(target, surface, middle)) >= minimumContrast) high = middle;
            else low = middle;
        }
        return Blend(target, surface, high);

        double TextContrast(Color background) => Contrast(Luminance(background), Luminance(CompositeLayer(ink, background)));
    }

    internal static bool PreferDarkInk(Color surface, Color backdrop, Color darkInk, double opacity)
    {
        var visibleSurface = Luminance(Blend(surface, backdrop, opacity * surface.A / 255.0));
        var visibleDark = Luminance(Blend(darkInk, backdrop, opacity));
        var visibleLight = Luminance(Blend(Color.FromArgb(255, 255, 255, 255), backdrop, opacity));
        return Contrast(visibleSurface, visibleDark) > Contrast(visibleSurface, visibleLight);
    }

    private static Color Blend(Color foreground, Color backdrop, double opacity)
    {
        byte Channel(byte fg, byte bg) => (byte)Math.Round(bg + (fg - bg) * opacity);
        return Color.FromArgb(255, Channel(foreground.R, backdrop.R),
            Channel(foreground.G, backdrop.G), Channel(foreground.B, backdrop.B));
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    private static double Contrast(double a, double b) => (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
}
