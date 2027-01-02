using System.Text.Json;
using GameLocker.Models;
using Windows.UI;

namespace GameLocker.Services;

internal static class LauncherAppearance
{
    internal const string LiquidGlassBackground = "#141923";
    internal const string MechaBackground = "#141821";
    internal const string WarmPaperBackground = "#F4EFE6";
    internal const string NightVoyageBackground = "#091322";
    internal const string SilverMistBackground = "#E5EEF8";
    internal const string ParchmentColor = "#D8BF93";
    internal const string BlackGoldBackground = "#0C0C0F";
    internal const string PixelArcadeBackground = "#191036";
    internal const string CyberpunkBackground = "#080C18";
    internal const string PopComicBackground = "#FAF3DF";
    internal const string RetroCrtBackground = "#040B06";
    internal const string CrimsonObsidianBackground = "#0B0B10";
    internal const string AuroraEmeraldBackground = "#061114";
    internal const string BigScreenPlayStationBackground = "#070D1A";
    internal const string BigScreenXboxBackground = "#0C1013";
    internal const string BigScreenSwitchLightBackground = "#EEF1F5";
    internal const string BigScreenSwitchDarkBackground = "#1A1D24";
    internal const byte GlassSurfaceAlpha = 0x72;
    internal const byte GlassCardAlpha = 0xA6;
    internal const float GlassTintOpacity = 0.22f;
    internal const float GlassLuminosityOpacity = 0.72f;

    internal static string BigScreenThemeDisplayName(BigScreenTheme theme) => theme switch
    {
        BigScreenTheme.Xbox => "Xbox Series X|S",
        BigScreenTheme.Switch => "Nintendo Switch 2",
        _ => "PlayStation 5"
    };

    internal static string ThemeDisplayName(TileTheme theme) => theme switch
    {
        TileTheme.NeonCyber => "液态玻璃",
        TileTheme.MechaWorkshop => "机甲装备",
        TileTheme.WarmPaper => "暖白纸面",
        TileTheme.NightVoyage => "深黑夜航",
        TileTheme.SilverMist => "雾银柔光",
        TileTheme.BlackGold => "黑金臻选",
        TileTheme.PixelArcade => "像素街机",
        TileTheme.Cyberpunk => "赛博朋克",
        TileTheme.PopComic => "漫绘波普",
        TileTheme.RetroCrt => "荧光终端",
        TileTheme.CrimsonObsidian => "绯红暗刃",
        TileTheme.AuroraEmerald => "极光秘境",
        TileTheme.BigScreenPlayStation => BigScreenThemeDisplayName(BigScreenTheme.PlayStation),
        TileTheme.BigScreenXbox => BigScreenThemeDisplayName(BigScreenTheme.Xbox),
        TileTheme.BigScreenSwitch => BigScreenThemeDisplayName(BigScreenTheme.Switch),
        _ => "默认主题"
    };

    internal static string ThemeBackground(TileTheme theme) => theme switch
    {
        TileTheme.MechaWorkshop => MechaBackground,
        TileTheme.WarmPaper => WarmPaperBackground,
        TileTheme.NightVoyage => NightVoyageBackground,
        TileTheme.SilverMist => SilverMistBackground,
        TileTheme.BlackGold => BlackGoldBackground,
        TileTheme.PixelArcade => PixelArcadeBackground,
        TileTheme.Cyberpunk => CyberpunkBackground,
        TileTheme.PopComic => PopComicBackground,
        TileTheme.RetroCrt => RetroCrtBackground,
        TileTheme.CrimsonObsidian => CrimsonObsidianBackground,
        TileTheme.AuroraEmerald => AuroraEmeraldBackground,
        TileTheme.BigScreenPlayStation => BigScreenPlayStationBackground,
        TileTheme.BigScreenXbox => BigScreenXboxBackground,
        TileTheme.BigScreenSwitch => SwitchThemeClock.IsDaytimeNow()
            ? BigScreenSwitchLightBackground
            : BigScreenSwitchDarkBackground,
        _ => LiquidGlassBackground
    };

    internal static bool MigrateWindowColor(AppSettings settings, JsonElement saved)
    {
        var savedTheme = saved.TryGetProperty(nameof(AppSettings.TileTheme), out var theme) ? theme.ToString().Trim() : null;
        var legacyCyber = settings.TileTheme == TileTheme.Cyberpunk && savedTheme is "AdventureJournal" or "TacticalTerminal" or "11";
        var legacyCocoa = settings.TileTheme == TileTheme.BlackGold && savedTheme is "CocoaCeramic" or "SunsetEnamel" or "9";
        var currentColor = settings.BackgroundColor;
        static bool IsHex(string? value, params string[] candidates)
        {
            foreach (var c in candidates)
                if (string.Equals(value, c, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        var shouldMigrate = settings.TileTheme switch
        {
            TileTheme.NeonCyber => IsHex(currentColor, "#202020")
                || (!saved.TryGetProperty(nameof(AppSettings.LiquidGlassGrayMigrated), out _) && IsHex(currentColor, "#16323A")),
            TileTheme.WarmPaper => IsHex(currentColor, "#3A3226", "#E7D9C4"),
            TileTheme.NightVoyage => IsHex(currentColor, "#0E1B2A"),
            TileTheme.SilverMist => IsHex(currentColor, "#262332", "#CBD9E9"),
            TileTheme.BlackGold => IsHex(currentColor, "#16120F") || (legacyCocoa && IsHex(currentColor, "#3E2723")),
            TileTheme.PixelArcade => IsHex(currentColor, "#2D1B4E"),
            TileTheme.Cyberpunk => IsHex(currentColor, "#000000") || (legacyCyber && IsHex(currentColor, ParchmentColor, "#3A3226")),
            TileTheme.MechaWorkshop => IsHex(currentColor, "#221719", "#ACBEC9", "#202932", "#211633")
                || (savedTheme is null or "GraphiteMatte" or "4" && IsHex(currentColor, "#202020")),
            TileTheme.PopComic => IsHex(currentColor, "#0A1A14"),
            TileTheme.RetroCrt => IsHex(currentColor, "#FBEFF3"),
            _ => false
        };
        var missingColor = !saved.TryGetProperty(nameof(AppSettings.BackgroundColor), out _);
        if (!missingColor && !shouldMigrate) return legacyCyber || legacyCocoa;

        settings.BackgroundColor = ThemeBackground(settings.TileTheme);
        return true;
    }

    internal static Color BackgroundColor(AppSettings settings) =>
        settings.IsBigScreenThemeOverrideActive
            ? TileStyle.ParseTileColor(ThemeBackground(settings.EffectiveTileTheme))!.Value
            : TileStyle.ParseTileColor(settings.BackgroundColor) ??
              TileStyle.ParseTileColor(ThemeBackground(settings.EffectiveTileTheme))!.Value;

    internal static bool IsGameTheme(TileTheme theme) =>
        theme is TileTheme.PixelArcade or TileTheme.Cyberpunk or TileTheme.MechaWorkshop
            or TileTheme.PopComic or TileTheme.RetroCrt;

    internal static bool UsesLightPages(TileTheme theme) =>
        theme is TileTheme.WarmPaper or TileTheme.SilverMist or TileTheme.PopComic
        || (theme == TileTheme.BigScreenSwitch && SwitchThemeClock.IsDaytimeNow());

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

        if (theme == TileTheme.PopComic)
        {
            // 漫画波普保留干净明亮的漫画纸底，不做暗色压暗
            return surface;
        }
        if (theme == TileTheme.RetroCrt)
        {
            var crt = Blend(backdrop, surface, 0.14);
            return Color.FromArgb(surface.A, crt.R, crt.G, crt.B);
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

    internal static readonly Color GlassHighlight = FromArgb(0xFF9BE2FF);
    internal static readonly Color VoyageSignal = FromArgb(0xFFFFB946);
    internal static readonly Color CrimsonBlade = FromArgb(0xFFFF3B5C);
    internal static readonly Color CrimsonEmber = FromArgb(0xFFFF8A5B);
    internal static readonly Color AuroraJade = FromArgb(0xFF2EE8A5);
    internal static readonly Color AuroraCyan = FromArgb(0xFF38D9F5);

    internal static Color GlassPanelAccent(AppSettings settings) =>
        Blend(BackgroundColor(settings), FromArgb(0xFF7CA7D1), 0.24);

    internal static HintPalette PanelMaterial(TileTheme theme, AppSettings? settings)
    {
        var backdrop = settings is null ? TileStyle.ParseTileColor(ThemeBackground(theme))!.Value : BackgroundColor(settings);
        var glass = theme == TileTheme.NeonCyber;
        return glass
            ? new(Tint(0xC62C394E), Tint(0xD6151C2A), TileStyle.TileBorderColorFor(theme,
                    settings is null ? backdrop : GlassPanelAccent(settings)),
                FromArgb(0xFFF6FAFF), FromArgb(0xFF334358), GlassHighlight, FromArgb(0xFFFFD17A), 10)
            : new(Tint(0xF2122238), Tint(0xF5091221), FromArgb(0xCC416188), FromArgb(0xFFF2F6FC),
                FromArgb(0xFF1D314B), VoyageSignal, FromArgb(0xFFFFAE5A), 4);

        Color Tint(uint argb)
        {
            var color = FromArgb(argb);
            var tinted = Blend(backdrop, color, glass ? 0.20 : 0.14);
            return Color.FromArgb(settings?.GlassEffect == false ? (byte)255 : color.A, tinted.R, tinted.G, tinted.B);
        }
    }

    internal static HintPalette HomeHints(AppSettings settings)
    {
        var theme = settings.EffectiveTileTheme;
        if (UsesSharedPanelMaterial(theme)) return PanelMaterial(theme, settings);
        var backdrop = BackgroundColor(settings);
        var gameTheme = IsGameTheme(theme);
        var bigScreenTheme = AppSettings.IsBigScreenTileTheme(theme);
        return theme switch
        {
            TileTheme.MechaWorkshop => Palette(0xF2252C3B, 0xF5131720, 0xD4D95248, 0xFFF5F7FA, 0xFF333D50, 0xFFFFBE55, 0xFFFF7A45, 3),
            TileTheme.WarmPaper => Palette(0xFAFFFDF8, 0xF5F4ECE0, 0xC4C8B69E, 0xFF2B211A, 0xFF6B5340, 0xFFB8532A, 0xFFC25412, 9),
            TileTheme.SilverMist => Palette(0xF7F8FBFF, 0xF0E6EFF9, 0xC695B1CE, 0xFF162436, 0xFF47607B, 0xFF2563EB, 0xFFC25A14, 9),
            TileTheme.BlackGold => Palette(0xF21B1B21, 0xF60E0E13, 0xCCA88547, 0xFFFAF3E6, 0xFF3A3429, 0xFFF5D38A, 0xFFFFC168, 10),
            TileTheme.PixelArcade => new(TintSurface(0xEA2E2063), TintSurface(0xF3140D33), PixelArcadeVisuals.Edge,
                FromArgb(0xFFFFF7E6), FromArgb(0xFF4A388C), PixelArcadeVisuals.Focus, FromArgb(0xFFFF78B4), 0),
            TileTheme.Cyberpunk => new(
                TintSurface(0xF0112A3E), TintSurface(0xF6081423), CyberInventorySlot.Seam,
                CyberInventorySlot.Ink, FromArgb(0xFF1A3D54), CyberInventorySlot.FocusColor, CyberInventorySlot.ActiveRail, 2),
            TileTheme.PopComic => new(
                TintSurface(0xFFFFFDF7), TintSurface(0xFFFFF8E4), PopComicVisuals.Ink,
                PopComicVisuals.Ink, PopComicVisuals.PopYellow, PopComicVisuals.PopRed, PopComicVisuals.PopBlue, 4),
            TileTheme.RetroCrt => new(
                TintSurface(0xF208190E), TintSurface(0xF6040D07), RetroCrtVisuals.Wire,
                RetroCrtVisuals.Ink, FromArgb(0xFF0E2B18), RetroCrtVisuals.Phosphor, RetroCrtVisuals.AlertAmber, 0),
            TileTheme.CrimsonObsidian => Palette(0xF41C1823, 0xF70D0C12, 0xCCA83B4E, 0xFFFAF6F8, 0xFF2A212E, 0xFFFF3B5C, 0xFFFF9457, 4),
            TileTheme.AuroraEmerald => Palette(0xF2112830, 0xF607141A, 0xCC2C7E76, 0xFFF0FBF8, 0xFF16363E, 0xFF2EE8A5, 0xFFFFD066, 10),
            TileTheme.BigScreenPlayStation => Palette(0xF2142442, 0xF6091122, 0x8C58B6F0, 0xFFF5F9FF, 0xFF1C2F4F, 0xFF60C8FF, 0xFFFFD066, 12),
            TileTheme.BigScreenXbox => Palette(0xF41A2228, 0xF8101418, 0x8A3A6A49, 0xFFF6FAF7, 0xFF1E2922, 0xFF2ED852, 0xFFFFB946, 8),
            TileTheme.BigScreenSwitch => SwitchThemeClock.IsDaytimeNow()
                ? Palette(0xFCFFFFFF, 0xF6EFF3F8, 0xB8C2D2E2, 0xFF1E222A, 0xFF2A303C, 0xFF009AE0, 0xFFFF5247, 12)
                : Palette(0xF42A2F3C, 0xF81E222C, 0x864C5970, 0xFFF5F8FC, 0xFF333A48, 0xFF32D6F5, 0xFFFF5A52, 12),
            _ => Palette(0xEE2B3340, 0xEF181D26, 0x8A76879E, 0xFFF6FAFF, 0xFF394454, 0xFF9BE2FF, 0xFFFFD17A, 8)
        };

        HintPalette Palette(uint top, uint bottom, uint edge, uint ink, uint keycap, uint accent, uint warning, double radius) =>
            new(TintSurface(top), TintSurface(bottom), FromArgb(edge), FromArgb(ink), FromArgb(keycap),
                FromArgb(accent), FromArgb(warning), radius);

        Color TintSurface(uint value)
        {
            var surface = FromArgb(value);
            var alpha = settings.GlassEffect ? (byte)Math.Max(0xB4, surface.A - 0x15) : (byte)255;
            if (bigScreenTheme)
            {
                return Color.FromArgb(alpha, surface.R, surface.G, surface.B);
            }
            if (gameTheme)
            {
                return TintGameSurface(Color.FromArgb(alpha, surface.R, surface.G, surface.B), backdrop, theme);
            }
            var blended = Blend(backdrop, surface, 0.10);
            return Color.FromArgb(alpha, blended.R, blended.G, blended.B);
        }
    }

    private static Color FromArgb(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    internal static Color GlassTint(AppSettings settings)
    {
        var theme = settings.EffectiveTileTheme;
        if (theme == TileTheme.BigScreenPlayStation)
            return FromArgb(0xFF0A1428);
        if (theme == TileTheme.BigScreenXbox)
            return FromArgb(0xFF101519);
        if (theme == TileTheme.BigScreenSwitch)
            return SwitchThemeClock.IsDaytimeNow() ? FromArgb(0xFFF2F5F9) : FromArgb(0xFF1D212A);
        if (theme == TileTheme.NeonCyber)
            return Blend(BackgroundColor(settings), FromArgb(0xFF1E293B), 0.34);

        var neutral = UsesLightPages(theme) ? FromArgb(0xFFFAF8F5) : FromArgb(0xFF111622);
        return Blend(BackgroundColor(settings), neutral, 0.36);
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
