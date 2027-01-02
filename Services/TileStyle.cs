using GameLocker.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace GameLocker.Services;

/// <summary>
/// 磁贴视觉样式统一出口：尺寸单位、间距、配色、立体渐变/边缘、音乐小组件磁贴构建。
/// 主页磁贴与小组件页预览共用同一套常量与方法，保证外观完全一致。
/// </summary>
public static class TileStyle
{
    /// <summary>磁贴基本单位（1×1 格边长，像素）</summary>
    public const double Unit = 84;

    /// <summary>按用户设置使用直角或圆角。</summary>
    public static double Radius => IsSquareRadius ? 0 : SettingsService.Current.EffectiveTileTheme switch
    {
        TileTheme.MechaWorkshop => 5,
        TileTheme.WarmPaper => 8,
        TileTheme.NightVoyage => 3,
        TileTheme.SilverMist => 7,
        TileTheme.BlackGold => 10,
        TileTheme.PixelArcade => 2,
        TileTheme.Cyberpunk => 2,
        TileTheme.PopComic => 4,
        TileTheme.RetroCrt => 0,
        TileTheme.CrimsonObsidian => 6,
        TileTheme.AuroraEmerald => 9,
        TileTheme.BigScreenPlayStation => 15,
        TileTheme.BigScreenXbox => 6,
        TileTheme.BigScreenSwitch => 14,
        _ => 6
    };

    /// <summary>是否为液态玻璃主题。</summary>
    public static bool IsLiquidGlassTheme => SettingsService.Current.EffectiveTileTheme == TileTheme.NeonCyber;

    private static bool IsPaperTheme => SettingsService.Current.EffectiveTileTheme == TileTheme.WarmPaper;

    private static readonly Color NeutralDarkInk = Color.FromArgb(255, 22, 32, 46);
    internal static readonly Color BlackGoldGlyph = Color.FromArgb(255, 245, 211, 138);
    internal static readonly Color CrimsonGlyph = Color.FromArgb(255, 255, 92, 120);
    internal static readonly Color AuroraGlyph = Color.FromArgb(255, 62, 242, 188);

    private static Color DarkInkColor => IsPaperTheme
        ? Color.FromArgb(255, 43, 33, 26)
        : NeutralDarkInk;

    public static Brush PreviewBackdrop => new SolidColorBrush(ThemedBackdropColor());

    public static bool IsSquareRadius => SettingsService.Current.TileCornerShape == TileCorner.Square;

    /// <summary>所有磁贴主题均支持自定义颜色。</summary>
    public static bool HidesTileColor => false;

    /// <summary>磁贴间距（像素，可在外观设置调节）</summary>
    public static double Gap => Math.Clamp(SettingsService.Current.TileSpacing, 0, 30);

    /// <summary>磁贴默认透明度（0.3~1.0）</summary>
    public static double Opacity => Math.Clamp(SettingsService.Current.TileOpacity, 0.3, 1.0);

    /// <summary>磁贴强调色（高质感饱和配色，与深浅背景皆能清晰区分）</summary>
    public static readonly Windows.UI.Color[] Accents =
    [
        Windows.UI.Color.FromArgb(0xFF, 0x25, 0x7A, 0xF2), // 钴蓝
        Windows.UI.Color.FromArgb(0xFF, 0xE5, 0x45, 0x45), // 绯红
        Windows.UI.Color.FromArgb(0xFF, 0x16, 0x9C, 0x62), // 翠绿
        Windows.UI.Color.FromArgb(0xFF, 0x82, 0x56, 0xD0), // 紫罗兰
        Windows.UI.Color.FromArgb(0xFF, 0xDF, 0x64, 0x28), // 琥珀橙
        Windows.UI.Color.FromArgb(0xFF, 0x0E, 0xB4, 0xA4), // 碧青
        Windows.UI.Color.FromArgb(0xFF, 0xC8, 0x3A, 0x98), // 玫红
        Windows.UI.Color.FromArgb(0xFF, 0x38, 0x98, 0xEC), // 天蓝
    ];

    /// <summary>常驻磁贴（设置 / 电源）：固定小尺寸、固定配色，不参与随机配色/"无颜色"，不可编辑与删除</summary>
    public static bool IsFixedTile(LaunchItem item) =>
        item.Kind == LaunchKind.Widget && item.WidgetKind is WidgetKind.Settings or WidgetKind.Power;

    /// <summary>设置磁贴独有灰色（固定，不随随机配色/无颜色设置变化）</summary>
    public static readonly Windows.UI.Color SettingsAccent = Windows.UI.Color.FromArgb(0xFF, 0x4E, 0x55, 0x60);

    /// <summary>电源磁贴独有红色（固定，不随随机配色/无颜色设置变化）</summary>
    public static readonly Windows.UI.Color PowerAccent = Windows.UI.Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C);

    /// <summary>无颜色磁贴：显式选"none"，或未指定颜色且随机配色开关关闭。常驻磁贴始终有色。</summary>
    public static bool IsNoColor(LaunchItem item) =>
        !IsFixedTile(item)
        && (string.Equals(item.TileColor, "none", StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrEmpty(item.TileColor) && !SettingsService.Current.RandomTileColor));

    /// <summary>解析 #RRGGBB 磁贴颜色，空/非法返回 null（回退哈希自动配色）</summary>
    public static Windows.UI.Color? ParseTileColor(string? hex)
    {
        if (hex is { Length: 7 } && hex[0] == '#')
        {
            try
            {
                byte r = Convert.ToByte(hex.Substring(1, 2), 16);
                byte g = Convert.ToByte(hex.Substring(3, 2), 16);
                byte b = Convert.ToByte(hex.Substring(5, 2), 16);
                return Windows.UI.Color.FromArgb(0xFF, r, g, b);
            }
            catch { }
        }
        return null;
    }

    /// <summary>未指定颜色磁贴的随机配色缓存（同一磁贴本次运行内保持稳定，避免重排时闪色）</summary>
    private static readonly Dictionary<string, Windows.UI.Color> _randomAccents = [];

    /// <summary>磁贴强调色：常驻磁贴固定色 → 指定色 → 随机色缓存（按 Target+Name 稳定）</summary>
    public static Windows.UI.Color AccentFor(LaunchItem item)
    {
        if (item.Kind == LaunchKind.Widget)
        {
            if (item.WidgetKind == WidgetKind.Settings) return SettingsAccent;
            if (item.WidgetKind == WidgetKind.Power) return PowerAccent;
        }
        var parsed = ParseTileColor(item.TileColor);
        if (parsed != null) return parsed.Value;
        var key = item.Target + "|" + item.Name;
        if (!_randomAccents.TryGetValue(key, out var c))
        {
            c = Accents[Random.Shared.Next(Accents.Length)];
            _randomAccents[key] = c;
        }
        return c;
    }

    /// <summary>按当前主题和磁贴强调色生成填充。</summary>
    public static Brush TileFill(Color accent)
    {
        var settings = SettingsService.Current;
        return FillFor(settings.EffectiveTileTheme, accent, settings);
    }

    /// <summary>未提供窗口设置时，用该主题的推荐窗口颜色生成预览。</summary>
    public static Brush FillFor(TileTheme theme, Color accent, AppSettings? settings = null)
    {
        var fill = ThemeTileFill(theme, accent, settings);
        var glass = settings?.GlassEffect != false;
        if (!glass && (LauncherAppearance.IsGameTheme(theme) || theme == TileTheme.NightVoyage)) return fill;
        Color? backing = !glass && theme == TileTheme.NeonCyber
            ? LauncherAppearance.PanelMaterial(theme, settings).Bottom : null;
        foreach (var stop in fill.GradientStops)
        {
            var color = stop.Color;
            var alpha = glass ? Math.Min(color.A, LauncherAppearance.GlassCardAlpha) : (byte)255;
            if (backing is { } solid)
                color = LauncherAppearance.CompositeLayer(color, solid);
            stop.Color = Color.FromArgb(alpha, color.R, color.G, color.B);
        }
        return fill;
    }

    private static LinearGradientBrush ThemeTileFill(TileTheme theme, Color accent, AppSettings? settings)
    {
        if (theme == TileTheme.NeonCyber)
            return AngledFill(Mix(Color.FromArgb(0x74, 212, 232, 255), accent, 0.22),
                Mix(Color.FromArgb(0x52, 92, 118, 152), accent, 0.14),
                Color.FromArgb(0x40, 38, 52, 74));
        if (theme == TileTheme.WarmPaper)
            return AngledFill(Mix(Color.FromArgb(0xF8, 255, 253, 248), accent, 0.14),
                Mix(Color.FromArgb(0xF2, 248, 242, 231), accent, 0.055),
                Color.FromArgb(0xEC, 238, 229, 214));
        if (theme == TileTheme.NightVoyage)
        {
            var panel = LauncherAppearance.PanelMaterial(theme, settings);
            return TwoToneFill(Mix(panel.Top, accent, 0.10), panel.Bottom);
        }
        if (theme == TileTheme.SilverMist)
            return AngledFill(Mix(Color.FromArgb(0xEC, 246, 250, 255), accent, 0.12),
                Mix(Color.FromArgb(0xDF, 230, 239, 250), accent, 0.08),
                Color.FromArgb(0xD8, 214, 227, 243));
        if (theme == TileTheme.BlackGold)
        {
            var backdrop = ParseTileColor(settings?.BackgroundColor) ?? ParseTileColor(LauncherAppearance.BlackGoldBackground)!.Value;
            return AngledFill(Mix(Mix(Color.FromArgb(0xE0, 38, 36, 44), backdrop, 0.14), accent, 0.10),
                Mix(Color.FromArgb(0xE6, 22, 21, 27), backdrop, 0.14),
                Mix(Color.FromArgb(0xEE, 13, 13, 17), backdrop, 0.14));
        }
        if (theme == TileTheme.CrimsonObsidian)
        {
            var backdrop = ParseTileColor(settings?.BackgroundColor) ?? ParseTileColor(LauncherAppearance.CrimsonObsidianBackground)!.Value;
            return AngledFill(Mix(Mix(Color.FromArgb(0xEC, 28, 23, 33), backdrop, 0.14), accent, 0.12),
                Mix(Color.FromArgb(0xF0, 16, 14, 21), backdrop, 0.14),
                Mix(Color.FromArgb(0xF5, 9, 9, 14), backdrop, 0.14));
        }
        if (theme == TileTheme.AuroraEmerald)
        {
            var backdrop = ParseTileColor(settings?.BackgroundColor) ?? ParseTileColor(LauncherAppearance.AuroraEmeraldBackground)!.Value;
            return AngledFill(Mix(Mix(Color.FromArgb(0xE0, 24, 62, 70), backdrop, 0.14), accent, 0.16),
                Mix(Color.FromArgb(0xE8, 14, 38, 46), backdrop, 0.14),
                Mix(Color.FromArgb(0xF0, 7, 20, 26), backdrop, 0.14));
        }
        if (theme == TileTheme.BigScreenPlayStation)
            return AngledFill(Mix(Color.FromArgb(0xE6, 26, 48, 86), accent, 0.18),
                Mix(Color.FromArgb(0xEC, 16, 30, 56), accent, 0.12),
                Color.FromArgb(0xF2, 9, 17, 34));
        if (theme == TileTheme.BigScreenXbox)
            return AngledFill(Mix(Color.FromArgb(0xEC, 30, 40, 46), accent, 0.14),
                Mix(Color.FromArgb(0xF0, 20, 27, 31), accent, 0.10),
                Color.FromArgb(0xF5, 13, 18, 21));
        if (theme == TileTheme.BigScreenSwitch)
        {
            return SwitchThemeClock.IsDaytimeNow()
                ? AngledFill(Mix(Color.FromArgb(0xFA, 255, 255, 255), accent, 0.12),
                    Mix(Color.FromArgb(0xF4, 244, 248, 252), accent, 0.08),
                    Color.FromArgb(0xEE, 232, 238, 246))
                : AngledFill(Mix(Color.FromArgb(0xEC, 48, 55, 70), accent, 0.16),
                    Mix(Color.FromArgb(0xF0, 36, 41, 53), accent, 0.10),
                    Color.FromArgb(0xF5, 26, 30, 40));
        }
        if (LauncherAppearance.IsGameTheme(theme))
            return GameTileFill(theme, accent, settings);

        var highlight = Mix(Color.FromArgb(0x58, 255, 255, 255), accent, 0.45);
        var glass = Mix(Color.FromArgb(0x24, 255, 255, 255), accent, 0.18);
        return AngledFill(highlight, glass, Color.FromArgb(0x19, 230, 241, 255));
    }

    private static LinearGradientBrush GameTileFill(TileTheme theme, Color accent, AppSettings? settings)
    {
        var backdrop = settings is null
            ? ParseTileColor(LauncherAppearance.ThemeBackground(theme)) ?? Microsoft.UI.Colors.Black
            : LauncherAppearance.BackgroundColor(settings);
        var glass = settings?.GlassEffect != false;
        if (theme == TileTheme.MechaWorkshop)
        {
            var armorAlpha = glass ? (byte)0xDC : (byte)0xFC;
            var lightPlate = Tint(Mix(Color.FromArgb(armorAlpha, 217, 56, 50), accent, 0.08));
            var armor = Tint(Mix(Color.FromArgb(armorAlpha, 146, 36, 40), accent, 0.08));
            var bevel = Tint(Color.FromArgb(armorAlpha, 58, 24, 32));
            return AngledFill(lightPlate, armor, bevel);
        }
        if (theme == TileTheme.PixelArcade)
        {
            var panelAlpha = glass ? (byte)0xE2 : (byte)0xFF;
            var arcadeTop = Tint(Mix(Color.FromArgb(panelAlpha, 58, 40, 122), accent, 0.18));
            var arcadeBottom = Tint(Mix(Color.FromArgb(panelAlpha, 23, 15, 58), accent, 0.08));
            return TwoToneFill(arcadeTop, arcadeBottom);
        }
        if (theme == TileTheme.PopComic)
        {
            // 漫绘波普：纯平高饱和漫画色块（明黄/红/蓝等与磁贴强调色混合，拒绝灰暗渐变）
            var comicAlpha = glass ? (byte)0xF0 : (byte)0xFF;
            var flatPop = Mix(PopComicVisuals.PopYellow, accent, 0.62);
            var popColor = Color.FromArgb(comicAlpha, flatPop.R, flatPop.G, flatPop.B);
            return TwoToneFill(popColor, popColor);
        }
        if (theme == TileTheme.RetroCrt)
        {
            var crtAlpha = glass ? (byte)0xE0 : (byte)0xFF;
            var crtTop = Tint(Color.FromArgb(crtAlpha, RetroCrtVisuals.ScreenTop.R, RetroCrtVisuals.ScreenTop.G, RetroCrtVisuals.ScreenTop.B));
            var crtBottom = Tint(Color.FromArgb(crtAlpha, RetroCrtVisuals.ScreenBlack.R, RetroCrtVisuals.ScreenBlack.G, RetroCrtVisuals.ScreenBlack.B));
            return TwoToneFill(crtTop, crtBottom);
        }

        var alpha = glass ? (byte)0xDE : (byte)0xFF;
        var top = CyberInventorySlot.IdleTop;
        var bottom = CyberInventorySlot.IdleBottom;
        return TwoToneFill(Tint(Color.FromArgb(alpha, top.R, top.G, top.B)),
            Tint(Color.FromArgb(alpha, bottom.R, bottom.G, bottom.B)));

        Color Tint(Color surface) => LauncherAppearance.TintGameSurface(surface, backdrop, theme);
    }

    // 保持底色的透明度，让用户选的颜色只影响色调。
    private static Color Mix(Color surface, Color tint, double amount)
    {
        byte Channel(byte from, byte to) => (byte)Math.Round(from + (to - from) * amount);
        return Color.FromArgb(surface.A, Channel(surface.R, tint.R), Channel(surface.G, tint.G),
            Channel(surface.B, tint.B));
    }

    private static LinearGradientBrush TwoToneFill(Color top, Color bottom) => new()
    {
        StartPoint = new Windows.Foundation.Point(0, 0),
        EndPoint = new Windows.Foundation.Point(0, 1),
        GradientStops =
        {
            new GradientStop { Color = top, Offset = 0 },
            new GradientStop { Color = bottom, Offset = 1 }
        }
    };

    private static LinearGradientBrush AngledFill(Color lit, Color middle, Color shaded) => new()
    {
        StartPoint = new Windows.Foundation.Point(0, 0),
        EndPoint = new Windows.Foundation.Point(1, 1),
        GradientStops =
        {
            new GradientStop { Color = lit, Offset = 0 },
            new GradientStop { Color = middle, Offset = 0.52 },
            new GradientStop { Color = shaded, Offset = 1 }
        }
    };

    // 实色模式里的主页保留各主题自己的装饰底色。
    private static (Color Top, Color Bottom) HomeWashColors()
    {
        var settings = SettingsService.Current;
        var theme = settings.EffectiveTileTheme;
        (Color Top, Color Bottom) colors = theme switch
        {
            TileTheme.NightVoyage => (Color.FromArgb(0xC8, 12, 24, 42), Color.FromArgb(0xE6, 5, 10, 20)),
            TileTheme.MechaWorkshop => (Color.FromArgb(0x36, 130, 152, 184), Color.FromArgb(0x3E, 18, 22, 32)),
            TileTheme.WarmPaper => (Color.FromArgb(0x46, 255, 252, 245), Color.FromArgb(0x20, 232, 220, 202)),
            TileTheme.SilverMist => (Color.FromArgb(0x40, 244, 249, 255), Color.FromArgb(0x1E, 198, 218, 242)),
            TileTheme.BlackGold => (Color.FromArgb(0x2C, 168, 134, 72), Color.FromArgb(0x64, 8, 8, 12)),
            TileTheme.PixelArcade => (Color.FromArgb(0xDC, 34, 22, 77), Color.FromArgb(0xEC, 14, 9, 36)),
            TileTheme.Cyberpunk => (Color.FromArgb(0xB8, 10, 26, 44), Color.FromArgb(0xC6, 5, 10, 20)),
            TileTheme.PopComic => (Color.FromArgb(0x36, 255, 212, 38), Color.FromArgb(0x18, 250, 243, 223)),
            TileTheme.RetroCrt => (Color.FromArgb(0xC8, 8, 26, 14), Color.FromArgb(0xE8, 3, 9, 5)),
            TileTheme.CrimsonObsidian => (Color.FromArgb(0x36, 184, 36, 68), Color.FromArgb(0x6E, 10, 10, 15)),
            TileTheme.AuroraEmerald => (Color.FromArgb(0x42, 26, 128, 118), Color.FromArgb(0x76, 6, 17, 20)),
            TileTheme.BigScreenPlayStation => (Color.FromArgb(0x48, 24, 58, 116), Color.FromArgb(0x78, 6, 10, 20)),
            TileTheme.BigScreenXbox => (Color.FromArgb(0x30, 28, 92, 52), Color.FromArgb(0x6E, 10, 14, 17)),
            TileTheme.BigScreenSwitch => SwitchThemeClock.IsDaytimeNow()
                ? (Color.FromArgb(0x32, 255, 255, 255), Color.FromArgb(0x1E, 214, 226, 240))
                : (Color.FromArgb(0x34, 46, 54, 72), Color.FromArgb(0x68, 20, 23, 30)),
            _ => (Microsoft.UI.Colors.Transparent, Microsoft.UI.Colors.Transparent)
        };
        if (theme == TileTheme.NightVoyage)
        {
            var tint = LauncherAppearance.BackgroundColor(settings);
            return (Mix(colors.Top, tint, 0.10), Mix(colors.Bottom, tint, 0.10));
        }
        if (!LauncherAppearance.IsGameTheme(theme)) return colors;

        var backdrop = LauncherAppearance.BackgroundColor(settings);
        return (LauncherAppearance.TintGameSurface(colors.Top, backdrop, theme),
            LauncherAppearance.TintGameSurface(colors.Bottom, backdrop, theme));
    }

    public static Brush? HomeWash()
    {
        var settings = SettingsService.Current;
        if (settings.GlassEffect || settings.EffectiveTileTheme == TileTheme.MechaWorkshop) return null;
        var (top, bottom) = HomeWashColors();
        return top.A == 0 ? null : TwoToneFill(top, bottom);
    }

    private static Color ThemedBackdropColor()
    {
        var settings = SettingsService.Current;
        if (LauncherPageTheme.UsesWindowSurface(settings))
        {
            var stops = LauncherPageTheme.WorkSurface.GradientStops;
            var midpoint = Mix(stops[0].Color, stops[1].Color, 0.5);
            return LauncherAppearance.CompositeLayer(midpoint, LauncherAppearance.GlassTint(settings));
        }
        var (top, bottom) = HomeWashColors();
        var rgb = settings.EffectiveTileTheme == TileTheme.MechaWorkshop ? Mix(top, bottom, 0.5) : top;
        var middle = Color.FromArgb((byte)((top.A + bottom.A) / 2), rgb.R, rgb.G, rgb.B);
        return LauncherAppearance.CompositeLayer(middle, LauncherAppearance.BackgroundColor(settings));
    }

    internal static Color HomeFocusColor => SettingsService.Current.EffectiveTileTheme switch
    {
        TileTheme.MechaWorkshop => MechaConsole.Focus,
        TileTheme.NeonCyber => LauncherAppearance.GlassHighlight,
        TileTheme.WarmPaper => Color.FromArgb(255, 198, 92, 46),
        TileTheme.NightVoyage => LauncherAppearance.VoyageSignal,
        TileTheme.SilverMist => Color.FromArgb(255, 37, 99, 235),
        TileTheme.BlackGold => Color.FromArgb(255, 245, 211, 138),
        TileTheme.PixelArcade => PixelArcadeVisuals.Focus,
        TileTheme.Cyberpunk => CyberInventorySlot.FocusColor,
        TileTheme.PopComic => PopComicVisuals.PopRed,
        TileTheme.RetroCrt => RetroCrtVisuals.Phosphor,
        TileTheme.CrimsonObsidian => LauncherAppearance.CrimsonBlade,
        TileTheme.AuroraEmerald => LauncherAppearance.AuroraJade,
        TileTheme.BigScreenPlayStation => Color.FromArgb(255, 96, 200, 255),
        TileTheme.BigScreenXbox => Color.FromArgb(255, 46, 216, 82),
        TileTheme.BigScreenSwitch => SwitchThemeClock.IsDaytimeNow()
            ? Color.FromArgb(255, 0, 154, 224)
            : Color.FromArgb(255, 50, 214, 245),
        _ => Color.FromArgb(255, 155, 226, 255)
    };

    internal static readonly Color HomeFocusKeyline = Color.FromArgb(255, 20, 24, 34);

    public static Color EditMarkColor(byte alpha = 255) => SettingsService.Current.EffectiveTileTheme switch
    {
        TileTheme.NeonCyber => Color.FromArgb(alpha, 155, 226, 255),
        TileTheme.WarmPaper => Color.FromArgb(alpha, 184, 83, 42),
        TileTheme.SilverMist => Color.FromArgb(alpha, 37, 99, 235),
        TileTheme.BlackGold => Color.FromArgb(alpha, 245, 211, 138),
        TileTheme.PopComic => Color.FromArgb(alpha, 255, 59, 48),
        TileTheme.RetroCrt => Color.FromArgb(alpha, 57, 255, 122),
        TileTheme.CrimsonObsidian => Color.FromArgb(alpha, 255, 59, 92),
        TileTheme.AuroraEmerald => Color.FromArgb(alpha, 46, 232, 165),
        TileTheme.BigScreenPlayStation => Color.FromArgb(alpha, 96, 200, 255),
        TileTheme.BigScreenXbox => Color.FromArgb(alpha, 46, 216, 82),
        TileTheme.BigScreenSwitch => Color.FromArgb(alpha, 50, 214, 245),
        _ => Color.FromArgb(alpha, 76, 194, 255)
    };

    public static Color EditGrabColor => IsPaperTheme
        ? Color.FromArgb(255, 184, 83, 42)
        : Color.FromArgb(255, 255, 214, 78);

    public static Color HomeIdleBorderColor => IsLiquidGlassTheme
        ? Color.FromArgb(0x52, 220, 238, 255)
        : TileBorderColorFor(SettingsAccent);

    /// <summary>抽屉展开大卡内层磁贴的常态描边色：比主页略清晰，保证磁贴边界在卡面凹槽内一目了然。</summary>
    public static Color DrawerIdleBorderColor(bool lightSurface) => SettingsService.Current.EffectiveTileTheme switch
    {
        TileTheme.NeonCyber => lightSurface
            ? Color.FromArgb(0x80, 64, 96, 132)
            : Color.FromArgb(0x8C, 210, 232, 255),
        _ => TileBorderColorFor(SettingsAccent)
    };

    public static Color DrawerAccentFor(Color accent) => SettingsService.Current.EffectiveTileTheme switch
    {
        TileTheme.MechaWorkshop => Mix(Color.FromArgb(255, 178, 52, 48), accent, 0.14),
        TileTheme.NeonCyber => Mix(Color.FromArgb(255, 72, 98, 128), accent, 0.24),
        TileTheme.WarmPaper => Mix(Color.FromArgb(255, 184, 102, 64), accent, 0.18),
        TileTheme.NightVoyage => Mix(Color.FromArgb(255, 36, 58, 88), accent, 0.16),
        TileTheme.SilverMist => Mix(Color.FromArgb(255, 72, 118, 176), accent, 0.20),
        TileTheme.BlackGold => Mix(Color.FromArgb(255, 146, 114, 58), accent, 0.12),
        TileTheme.PixelArcade => Mix(Color.FromArgb(255, 92, 64, 168), accent, 0.18),
        TileTheme.Cyberpunk => Mix(CyberInventorySlot.SelectedTop, accent, 0.14),
        TileTheme.PopComic => Mix(PopComicVisuals.PopBlue, accent, 0.28),
        TileTheme.RetroCrt => Color.FromArgb(255, 14, 52, 28),
        TileTheme.CrimsonObsidian => Mix(Color.FromArgb(255, 154, 34, 58), accent, 0.16),
        TileTheme.AuroraEmerald => Mix(Color.FromArgb(255, 20, 108, 98), accent, 0.18),
        TileTheme.BigScreenPlayStation => Mix(Color.FromArgb(255, 38, 112, 184), accent, 0.18),
        TileTheme.BigScreenXbox => Mix(Color.FromArgb(255, 22, 124, 52), accent, 0.16),
        TileTheme.BigScreenSwitch => Mix(Color.FromArgb(255, 16, 146, 204), accent, 0.20),
        _ => Mix(Color.FromArgb(255, 34, 46, 62), accent, 0.22)
    };

    private static Brush ImageTileFill => IsLiquidGlassTheme
        ? new SolidColorBrush(Color.FromArgb(0x1E, 224, 240, 255))
        : TileFill(SettingsAccent);

    private static Color TileBorderColorFor(Color? accent) => TileBorderColorFor(SettingsService.Current.EffectiveTileTheme, accent);

    public static Color TileBorderColorFor(TileTheme theme, Color? accent) => theme switch
    {
        TileTheme.MechaWorkshop => Color.FromArgb(0xCC, 217, 82, 72),
        TileTheme.NeonCyber => Mix(Color.FromArgb(0x94, 224, 240, 255), accent ?? Microsoft.UI.Colors.White, 0.20),
        TileTheme.WarmPaper => Color.FromArgb(0xE0, 200, 182, 158),
        TileTheme.NightVoyage => Color.FromArgb(0xCC, 65, 97, 136),
        TileTheme.SilverMist => Color.FromArgb(0xCC, 162, 189, 218),
        TileTheme.BlackGold => Color.FromArgb(0xCC, 168, 133, 71),
        TileTheme.PixelArcade => Color.FromArgb(0xC8, 158, 123, 255),
        TileTheme.Cyberpunk => CyberInventorySlot.Seam,
        TileTheme.PopComic => PopComicVisuals.Ink,
        TileTheme.RetroCrt => RetroCrtVisuals.Wire,
        TileTheme.CrimsonObsidian => Color.FromArgb(0xCC, 186, 56, 80),
        TileTheme.AuroraEmerald => Color.FromArgb(0xCC, 46, 146, 134),
        TileTheme.BigScreenPlayStation => Color.FromArgb(0xA4, 96, 200, 255),
        TileTheme.BigScreenXbox => Color.FromArgb(0xA8, 46, 216, 82),
        TileTheme.BigScreenSwitch => SwitchThemeClock.IsDaytimeNow()
            ? Color.FromArgb(0xB8, 176, 194, 214)
            : Color.FromArgb(0xA0, 50, 214, 245),
        _ => Color.FromArgb(0xC0, 56, 70, 90)
    };

    public static double TileBorderThickness => TileBorderThicknessFor(SettingsService.Current.EffectiveTileTheme);

    public static double TileBorderThicknessFor(TileTheme theme) => theme == TileTheme.NeonCyber ? 1.5 : 1;

    internal static SolidColorBrush WindowInk(byte alpha = 255)
    {
        var backdrop = ThemedBackdropColor();
        return TileInk(LauncherAppearance.PreferDarkInk(backdrop, backdrop, DarkInkColor, 1.0), alpha);
    }

    private static SolidColorBrush TileInk(bool darkInk, byte alpha = 255)
    {
        var ink = darkInk ? DarkInkColor : SettingsService.Current.EffectiveTileTheme == TileTheme.BlackGold
            ? Color.FromArgb(255, 250, 241, 224) : Microsoft.UI.Colors.White;
        return new SolidColorBrush(Color.FromArgb(alpha, ink.R, ink.G, ink.B));
    }

    private static SolidColorBrush TileInk(Border tile, byte alpha = 255) =>
        TileInk(tile.RequestedTheme == ElementTheme.Light, alpha);

    internal static SolidColorBrush ThemeGlyphBrush(bool darkInk, Color accent, bool noColor) =>
        TileGlyphInk(darkInk, accent, noColor);

    private static SolidColorBrush TileGlyphInk(bool darkInk, Color accent, bool noColor) =>
        SettingsService.Current.EffectiveTileTheme switch
        {
            TileTheme.SilverMist => new SolidColorBrush(SilverGlyphColor(noColor ? Color.FromArgb(255, 37, 99, 235) : accent, darkInk)),
            TileTheme.BlackGold when !darkInk => new SolidColorBrush(BlackGoldGlyph),
            TileTheme.CrimsonObsidian when !darkInk => new SolidColorBrush(CrimsonGlyph),
            TileTheme.AuroraEmerald when !darkInk => new SolidColorBrush(AuroraGlyph),
            TileTheme.Cyberpunk when !darkInk => new SolidColorBrush(CyberInventorySlot.Glyph),
            TileTheme.PopComic when darkInk => new SolidColorBrush(PopComicVisuals.Ink),
            TileTheme.RetroCrt => new SolidColorBrush(RetroCrtVisuals.Phosphor),
            TileTheme.BigScreenPlayStation when !darkInk => new SolidColorBrush(Color.FromArgb(255, 136, 214, 255)),
            TileTheme.BigScreenXbox when !darkInk => new SolidColorBrush(Color.FromArgb(255, 76, 228, 108)),
            TileTheme.BigScreenSwitch => new SolidColorBrush(darkInk ? Color.FromArgb(255, 0, 146, 216) : Color.FromArgb(255, 84, 222, 248)),
            _ => TileInk(darkInk)
        };

    internal static Color SilverGlyphColor(Color accent, bool darkInk) => darkInk
        ? Mix(NeutralDarkInk, accent, 0.58)
        : Mix(Microsoft.UI.Colors.White, accent, 0.50);

    private static SolidColorBrush SignalInk(Border tile, Color color) =>
        new(tile.RequestedTheme == ElementTheme.Light ? Mix(color, DarkInkColor, 0.64) : color);

    private static (Brush Background, bool DarkInk) TileLook(Color accent, bool noColor) =>
        TileLook(noColor ? new SolidColorBrush(Microsoft.UI.Colors.Transparent) : TileFill(accent));

    private static (Brush Background, bool DarkInk) TileLook(Brush background)
    {
        var backdrop = ThemedBackdropColor();
        return (background, LauncherAppearance.PreferDarkInk(SampleSurface(background), backdrop, DarkInkColor, Opacity));
    }

    /// <summary>
    /// 抽屉展开卡片内的磁贴表面解析：避免磁贴与抽屉卡面同色融为一体（包括深浅主题、玻璃透明与无颜色磁贴）。
    /// </summary>
    private static (Brush Background, bool DarkInk) DrawerTileLook(Color accent, bool noColor, bool drawerLightSurface)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        if (noColor)
        {
            var bg = drawerLightSurface
                ? TwoToneFill(
                    theme == TileTheme.WarmPaper ? Color.FromArgb(0xFC, 255, 253, 249) : Color.FromArgb(0xFC, 255, 255, 255),
                    theme == TileTheme.WarmPaper ? Color.FromArgb(0xF6, 246, 239, 228) : Color.FromArgb(0xF6, 239, 245, 253))
                : TwoToneFill(
                    Mix(Color.FromArgb(0xF4, 52, 62, 80), accent, 0.14),
                    Mix(Color.FromArgb(0xF4, 34, 42, 56), accent, 0.10));
            return (bg, drawerLightSurface);
        }

        var fill = DrawerElevatedTileFill(theme, accent, drawerLightSurface);
        var wellBackdrop = drawerLightSurface
            ? Color.FromArgb(255, 224, 219, 212)
            : Color.FromArgb(255, 9, 11, 16);
        return (fill, LauncherAppearance.PreferDarkInk(SampleSurface(fill), wellBackdrop, DarkInkColor, 1.0));
    }

    private static LinearGradientBrush DrawerElevatedTileFill(TileTheme theme, Color accent, bool drawerLightSurface)
    {
        var settings = SettingsService.Current;
        var fill = ThemeTileFill(theme, accent, settings);

        if (theme == TileTheme.NeonCyber)
        {
            var baseWell = Color.FromArgb(255, 28, 40, 58);
            foreach (var stop in fill.GradientStops)
            {
                var solid = LauncherAppearance.CompositeLayer(stop.Color, baseWell);
                var lifted = Mix(Mix(solid, accent, 0.16), Microsoft.UI.Colors.White, 0.12);
                stop.Color = Color.FromArgb(0xF5, lifted.R, lifted.G, lifted.B);
            }
            return fill;
        }

        if (theme is TileTheme.WarmPaper or TileTheme.SilverMist)
        {
            foreach (var stop in fill.GradientStops)
            {
                var c = stop.Color;
                var lifted = drawerLightSurface ? Mix(c, Microsoft.UI.Colors.White, 0.38) : c;
                stop.Color = Color.FromArgb(0xFF, lifted.R, lifted.G, lifted.B);
            }
            return fill;
        }

        if (theme is TileTheme.MechaWorkshop or TileTheme.PopComic)
        {
            foreach (var stop in fill.GradientStops)
                stop.Color = Color.FromArgb(0xFF, stop.Color.R, stop.Color.G, stop.Color.B);
            return fill;
        }

        if (theme == TileTheme.RetroCrt)
        {
            return TwoToneFill(
                Color.FromArgb(0xFF, 22, 62, 36),
                Color.FromArgb(0xFF, 11, 36, 20));
        }

        // 其余深色主题（黑金/绯红暗刃/极光/星夜/像素/赛博）：去半透并相对深色凹槽提亮、适度带入磁贴强调色，
        // 保持主题辨识度的同时让磁贴在展开卡片内层次分明。
        foreach (var stop in fill.GradientStops)
        {
            var c = Color.FromArgb(0xFF, stop.Color.R, stop.Color.G, stop.Color.B);
            var tinted = Mix(c, accent, 0.16);
            var lifted = Mix(tinted, Microsoft.UI.Colors.White, 0.12);
            stop.Color = Color.FromArgb(0xFF, lifted.R, lifted.G, lifted.B);
        }
        return fill;
    }

    private static Color SampleSurface(Brush? background) => background switch
    {
        SolidColorBrush solid => solid.Color,
        LinearGradientBrush gradient when gradient.GradientStops.Count > 0 =>
            gradient.GradientStops[gradient.GradientStops.Count / 2].Color,
        _ => Microsoft.UI.Colors.Transparent
    };

    private static void ApplyTileAppearance(Border tile, bool darkInk, Color? accent = null, bool inDrawer = false)
    {
        tile.Opacity = inDrawer ? Math.Max(Opacity, 0.96) : Opacity;
        tile.RequestedTheme = darkInk ? ElementTheme.Light : ElementTheme.Dark;
        GameThemeVisuals.ApplyTile(tile, SettingsService.Current.EffectiveTileTheme, accent);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, Border> CoverTitleBars = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, Border> RunningAppDots = new();

    /// <summary>控制封面图磁贴底部的聚焦标题栏显隐（平时纯享无字封面，聚焦时由 GPU OpacityTransition 平滑浮现名称）。</summary>
    public static void SetCoverTitleVisible(Border tile, bool visible)
    {
        if (!CoverTitleBars.TryGetValue(tile, out var bar)) return;
        var target = visible ? 1.0 : 0.0;
        if (Math.Abs(bar.Opacity - target) > 0.001)
            bar.Opacity = target;
    }

    /// <summary>更新应用磁贴右上角的「运行中」极简光点。</summary>
    public static void SetAppRunningIndicator(Border tile, bool running)
    {
        if (!RunningAppDots.TryGetValue(tile, out var dot)) return;
        dot.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Border CreateRunningAppDot(bool small)
    {
        var size = small ? 6.0 : 7.0;
        var dot = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x4C, 0xE8, 0x8D)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0x0A, 0x22, 0x16)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, small ? 5 : 7, small ? 5 : 7, 0),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        return dot;
    }

    private static bool UsesCustomMountedFace(TileTheme theme) => theme is
        TileTheme.MechaWorkshop or TileTheme.PixelArcade or TileTheme.PopComic
        or TileTheme.RetroCrt or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald
        or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch;

    private static Border CreateSubtleTopSheen(double radius, bool darkInk) => new()
    {
        CornerRadius = new CornerRadius(Math.Max(0, radius - 0.5)),
        BorderThickness = new Thickness(0.8),
        IsHitTestVisible = false,
        BorderBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = darkInk ? Color.FromArgb(0x40, 255, 255, 255) : Color.FromArgb(0x28, 255, 255, 255), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(0x00, 255, 255, 255), Offset = 0.42 },
                new GradientStop { Color = Color.FromArgb(0x00, 255, 255, 255), Offset = 1 }
            }
        }
    };

    private static Grid WrapIconWithGlow(UIElement icon, double size, Color accent, bool darkInk, bool noColor,
        VerticalAlignment align, Thickness margin)
    {
        var glowDiameter = size * 1.65;
        var glowColor = noColor
            ? (darkInk ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x18, 255, 255, 255))
            : (darkInk ? Color.FromArgb(0x18, accent.R, accent.G, accent.B) : Color.FromArgb(0x24, 255, 255, 255));
        var halo = new Border
        {
            Width = glowDiameter,
            Height = glowDiameter,
            CornerRadius = new CornerRadius(glowDiameter / 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new Windows.Foundation.Point(0.5, 0.5),
                GradientOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5,
                GradientStops =
                {
                    new GradientStop { Color = glowColor, Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0, glowColor.R, glowColor.G, glowColor.B), Offset = 1 }
                }
            }
        };
        var host = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = align,
            Margin = margin,
            IsHitTestVisible = false
        };
        host.Children.Add(halo);
        host.Children.Add(icon);
        return host;
    }

    private static UIElement BuildGroupMosaic(LaunchItem item, bool small, bool large, bool showName,
        bool darkInk, Color accent, bool noColor)
    {
        var boxSize = small ? (showName ? 46.0 : 56.0) : large ? 96.0 : 54.0;
        var cellGap = small ? 3.0 : large ? 6.0 : 4.0;
        var cellSize = (boxSize - cellGap) / 2.0;
        var cellRadius = small ? 5.0 : large ? 9.0 : 6.0;
        var wellBg = darkInk
            ? new SolidColorBrush(Color.FromArgb(0x18, 0, 0, 0))
            : new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255));
        var wellBorder = darkInk
            ? new SolidColorBrush(Color.FromArgb(0x1A, 0, 0, 0))
            : new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255));

        var mosaic = new Grid
        {
            Width = boxSize,
            Height = boxSize,
            ColumnSpacing = cellGap,
            RowSpacing = cellGap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = small && showName ? VerticalAlignment.Top : VerticalAlignment.Center,
            Margin = small && showName ? new Thickness(0, 8, 0, 0) : (showName ? new Thickness(0, 0, 0, large ? 14 : 10) : new Thickness(0)),
            IsHitTestVisible = false
        };
        mosaic.ColumnDefinitions.Add(new ColumnDefinition());
        mosaic.ColumnDefinitions.Add(new ColumnDefinition());
        mosaic.RowDefinitions.Add(new RowDefinition());
        mosaic.RowDefinitions.Add(new RowDefinition());

        var count = Math.Min(4, item.Members.Count);
        for (var i = 0; i < count; i++)
        {
            var member = item.Members[i];
            var cell = new Border
            {
                CornerRadius = new CornerRadius(cellRadius),
                Background = wellBg,
                BorderBrush = wellBorder,
                BorderThickness = new Thickness(0.6),
                IsHitTestVisible = false
            };

            if (member.HasCover && member.CoverImage is { } cover)
            {
                cell.Background = new ImageBrush
                {
                    ImageSource = cover,
                    Stretch = Stretch.UniformToFill
                };
            }
            else if (member.HasIcon && member.IconImage is { } iconImg)
            {
                var pad = small ? 2.5 : large ? 6.0 : 3.5;
                cell.Child = new Image
                {
                    Source = iconImg,
                    Margin = new Thickness(pad),
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
            }
            else if (member.Kind == LaunchKind.Widget)
            {
                cell.Child = WidgetIcons.Create(member.WidgetKind, cellSize * 0.62, TileGlyphInk(darkInk, accent, noColor));
            }
            else
            {
                cell.Child = new FontIcon
                {
                    Glyph = member.Glyph,
                    FontSize = Math.Max(10, cellSize * 0.52),
                    Foreground = TileGlyphInk(darkInk, accent, noColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
            }

            Grid.SetRow(cell, i / 2);
            Grid.SetColumn(cell, i % 2);
            mosaic.Children.Add(cell);
        }

        return mosaic;
    }

    /// <summary>
    /// 构建标准磁贴（主页 / 小组件页预览共用）：纯净封面图+聚焦标题浮层 或 强调色底+矢量/应用图标+名称，
    /// 磁贴组支持 2×2 成员缩略预览；不含选中/标记描边与事件（由调用方附加）。
    /// </summary>
    public static Border BuildStandardTile(
        LaunchItem item, LaunchItem? group, double width, double height, Windows.UI.Color accent, bool noColor,
        bool forceSmall = false, bool inDrawer = false, bool drawerLightSurface = false)
    {
        // 抽屉"统一磁贴大小"开启时传 forceSmall：忽略磁贴自身大小，一律按小磁贴渲染
        var small = forceSmall || item.Size == TileSize.Small;
        var large = !small && item.Size == TileSize.Large;
        var radius = Radius;

        // 背景图片磁贴：保留原图通透质感（去掉偏色蒙版），聚焦时底部浮现半透暗渐变标题栏
        if (item.HasCover)
        {
            var coverGrid = new Grid();
            if (!UsesCustomMountedFace(SettingsService.Current.EffectiveTileTheme))
                coverGrid.Children.Add(CreateSubtleTopSheen(radius, darkInk: false));

            Border? titleBar = null;
            if (!string.IsNullOrWhiteSpace(item.Name))
            {
                titleBar = new Border
                {
                    VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Padding = small ? new Thickness(6, 12, 6, 5) : new Thickness(10, 18, 10, 7),
                    CornerRadius = new CornerRadius(0, 0, Math.Max(0, radius - 0.5), Math.Max(0, radius - 0.5)),
                    Visibility = Visibility.Visible,
                    Opacity = 0.0,
                    OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) },
                    IsHitTestVisible = false,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0.5, 0),
                        EndPoint = new Windows.Foundation.Point(0.5, 1),
                        GradientStops =
                        {
                            new GradientStop { Color = Color.FromArgb(0x00, 8, 10, 16), Offset = 0 },
                            new GradientStop { Color = Color.FromArgb(0xC6, 8, 10, 16), Offset = 0.62 },
                            new GradientStop { Color = Color.FromArgb(0xE8, 8, 10, 16), Offset = 1 }
                        }
                    },
                    Child = new TextBlock
                    {
                        Text = item.Name,
                        FontSize = small ? 11 : 12.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                        HorizontalAlignment = small ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                        TextAlignment = small ? Microsoft.UI.Xaml.TextAlignment.Center : Microsoft.UI.Xaml.TextAlignment.Left,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = Math.Max(20, width - (small ? 12 : 20)),
                        IsHitTestVisible = false
                    }
                };
                coverGrid.Children.Add(titleBar);
            }

            Border? coverRunDot = null;
            if (item.Kind == LaunchKind.App)
            {
                coverRunDot = CreateRunningAppDot(small);
                coverGrid.Children.Add(coverRunDot);
            }

            var coverTile = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(radius),
                Background = new ImageBrush
                {
                    ImageSource = item.CoverImage,
                    Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill
                },
                BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
                BorderThickness = new Thickness(TileBorderThickness),
                Child = coverGrid,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5)
            };
            if (titleBar is not null) CoverTitleBars.Add(coverTile, titleBar);
            if (coverRunDot is not null) RunningAppDots.Add(coverTile, coverRunDot);
            ApplyTileAppearance(coverTile, false, inDrawer: inDrawer);
            return coverTile;
        }

        var (background, darkInk) = inDrawer
            ? DrawerTileLook(accent, noColor, drawerLightSurface)
            : TileLook(accent, noColor);
        var grid = new Grid();
        if ((!noColor || inDrawer) && !UsesCustomMountedFace(SettingsService.Current.EffectiveTileTheme))
            grid.Children.Add(CreateSubtleTopSheen(radius, darkInk));

        // 名称开关关闭 / 无颜色磁贴时不显示名称；小磁贴从图标下方居中显示标题
        var showName = SettingsService.Current.ShowTileName && !noColor;
        var smallWithName = small && showName;

        // 图标尺寸按小/长/大三档比例自适应，大磁贴不再空旷
        double iconSize = small ? (smallWithName ? 34 : 40) : large ? 58 : 46;
        var iconMargin = smallWithName
            ? new Thickness(0, 10, 0, 0)
            : (showName ? new Thickness(0, 0, 0, large ? 14 : 8) : new Thickness(0));
        var iconAlign = smallWithName ? VerticalAlignment.Top : VerticalAlignment.Center;
        var isGroupMosaic = item.Kind == LaunchKind.Group && group is null && item.Members.Count > 0;
        // 文件传输：图标在左、名称在右的横排布局
        var rowLayout = item.Kind == LaunchKind.Widget
            && item.WidgetKind == WidgetKind.FileTransfer
            && showName;
        if (rowLayout)
        {
            var glyphBrush = TileGlyphInk(darkInk, accent, noColor);
            FrameworkElement rowIcon = item.HasIcon
                ? new Image { Source = item.IconImage, Width = small ? 26 : 32, Height = small ? 26 : 32 }
                : (FrameworkElement)WidgetIcons.Create(WidgetKind.FileTransfer, small ? 26 : 32, glyphBrush);
            rowIcon.VerticalAlignment = VerticalAlignment.Center;
            var rowText = new TextBlock
            {
                Text = item.Name,
                FontSize = small ? 12 : 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = TileInk(darkInk),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(24, width - (small ? 58 : 78))
            };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = small ? 8 : 11,
                Margin = new Thickness(small ? 10 : 14, 0, 10, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            row.Children.Add(rowIcon);
            row.Children.Add(rowText);
            grid.Children.Add(row);
        }
        else if (isGroupMosaic)
        {
            grid.Children.Add(BuildGroupMosaic(item, small, large, showName, darkInk, accent, noColor));
        }
        else
        {
            var glyphBrush = TileGlyphInk(darkInk, accent, noColor);
            UIElement icon;
            var keepRawFontIcon = item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Settings && !item.HasIcon;
            if (item.HasIcon)
            {
                icon = new Image
                {
                    Source = item.IconImage,
                    Width = iconSize,
                    Height = iconSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
            }
            else if (item.Kind == LaunchKind.Widget && !keepRawFontIcon)
            {
                var vecSize = small ? (smallWithName ? 30 : 34) : large ? 48 : 38;
                icon = WidgetIcons.Create(item.WidgetKind, vecSize, glyphBrush);
            }
            else
            {
                icon = new FontIcon
                {
                    Glyph = item.Glyph,
                    FontSize = small ? (smallWithName ? 28 : 32) : large ? 46 : 38,
                    Foreground = glyphBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
            }
            grid.Children.Add(WrapIconWithGlow(icon, iconSize, accent, darkInk, noColor, iconAlign, iconMargin));
        }

        // 组磁贴角标：2×2 缩略图已直观展示前 4 项，仅在成员超过 4 个或空组时显示精巧数量胶囊
        if (item.Kind == LaunchKind.Group && group is null && (!isGroupMosaic || item.Members.Count > 4))
            grid.Children.Add(new Border
            {
                MinWidth = 22,
                Height = 20,
                Padding = new Thickness(5, 0, 5, 0),
                CornerRadius = new CornerRadius(10),
                Background = darkInk ? TileInk(darkInk, 0x22) : new SolidColorBrush(Color.FromArgb(0x78, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 6, 0),
                Child = new TextBlock
                {
                    Text = isGroupMosaic ? $"+{item.Members.Count - 4}" : item.Members.Count.ToString(),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = TileInk(darkInk),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                },
                IsHitTestVisible = false
            });

        // 名称：小磁贴底部居中（字号略小），其余磁贴左下角，SemiBold 更锐利
        if (showName && !rowLayout)
            grid.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = small ? 11 : 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = TileInk(darkInk),
                Margin = small ? new Thickness(6, 0, 6, 6) : new Thickness(10, 0, 8, 8),
                HorizontalAlignment = small ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                TextAlignment = small ? Microsoft.UI.Xaml.TextAlignment.Center : Microsoft.UI.Xaml.TextAlignment.Left,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(20, width - (small ? 12 : 20)),
                IsHitTestVisible = false
            });

        Border? appRunDot = null;
        if (item.Kind == LaunchKind.App)
        {
            appRunDot = CreateRunningAppDot(small);
            grid.Children.Add(appRunDot);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5)
        };
        if (appRunDot is not null) RunningAppDots.Add(tile, appRunDot);
        ApplyTileAppearance(tile, darkInk, IsFixedTile(item) ? null : accent, inDrawer: inDrawer);
        return tile;
    }

    /// <summary>
    /// 构建抽屉「全部应用」卡片内单个 1×1 应用磁贴：复用抽屉高对比卡面与主题装饰框，
    /// 并返回 Image 与占位 FontIcon 引用，便于后台提取图标完成后原地无缝替换。
    /// </summary>
    public static Border BuildDrawerAppTile(
        DrawerAllAppEntry entry, double width, double height, Windows.UI.Color accent, bool drawerLightSurface,
        out Image iconImage, out FontIcon fallbackGlyph)
    {
        var radius = Radius;
        var (background, darkInk) = DrawerTileLook(accent, noColor: false, drawerLightSurface);
        var grid = new Grid();
        if (!UsesCustomMountedFace(SettingsService.Current.EffectiveTileTheme))
            grid.Children.Add(CreateSubtleTopSheen(radius, darkInk));

        var compactTile = width < 78;
        var iconDim = compactTile ? Math.Round(width * 0.40) : 34.0;
        var hasIcon = !string.IsNullOrEmpty(entry.IconPath) && File.Exists(entry.IconPath);
        iconImage = new Image
        {
            Source = hasIcon ? LaunchItem.CachedImage(entry.IconPath!, 96) : null,
            Width = iconDim,
            Height = iconDim,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = hasIcon ? Visibility.Visible : Visibility.Collapsed,
            IsHitTestVisible = false
        };
        fallbackGlyph = new FontIcon
        {
            Glyph = entry.Glyph,
            FontSize = compactTile ? Math.Round(width * 0.31) : 26,
            Foreground = TileGlyphInk(darkInk, accent, noColor: false),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = hasIcon ? Visibility.Collapsed : Visibility.Visible,
            IsHitTestVisible = false
        };
        var iconLayer = new Grid { Width = iconDim, Height = iconDim, IsHitTestVisible = false };
        iconLayer.Children.Add(fallbackGlyph);
        iconLayer.Children.Add(iconImage);
        grid.Children.Add(WrapIconWithGlow(iconLayer, iconDim, accent, darkInk, noColor: false, VerticalAlignment.Top,
            new Thickness(0, compactTile ? Math.Round(width * 0.11) : 10, 0, 0)));

        grid.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontSize = compactTile ? 10.5 : 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = TileInk(darkInk),
            Margin = new Thickness(5, 0, 5, compactTile ? 5 : 6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = Math.Max(20, width - 10),
            IsHitTestVisible = false
        });

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5)
        };
        ApplyTileAppearance(tile, darkInk, accent, inDrawer: true);
        return tile;
    }

    /// <summary>图片组磁贴的可刷新元素引用（轮播换图时只换 Source，不重建磁贴，保留选中框）</summary>
    public sealed class PhotoTileRefs
    {
        public Border Tile = null!;           // 磁贴外壳（淡入动画作用于此，连圆角一起裁切）
        public Image Img = null!;             // 当前图片
        public TextBlock Placeholder = null!; // 无图占位提示
    }

    /// <summary>
    /// 构建图片组小组件磁贴：外壳与普通磁贴一致（圆角/描边/透明度/立体边缘），
    /// 内容区铺满当前轮播图片（居中裁切 UniformToFill）；无图时显示占位提示。
    /// </summary>
    public static (Border Tile, PhotoTileRefs Refs) BuildPhotoTile(
        LaunchItem item, double width, double height, ImageSource? current, string placeholder)
    {
        var (background, darkInk) = TileLook(ImageTileFill);
        var refs = new PhotoTileRefs
        {
            Img = new Image
            {
                Source = current,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
                Visibility = current != null ? Visibility.Visible : Visibility.Collapsed
            },
            Placeholder = new TextBlock
            {
                Text = placeholder,
                FontSize = 13,
                Opacity = 0.85,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = width - 20,
                IsHitTestVisible = false,
                Visibility = current != null ? Visibility.Collapsed : Visibility.Visible
            }
        };
        var grid = new Grid();
        grid.Children.Add(refs.Img);
        grid.Children.Add(refs.Placeholder);

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(null)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>壁纸小组件磁贴的可刷新元素引用（轮播换图时只换 Source，不重建磁贴，保留选中框）</summary>
    public sealed class WallpaperTileRefs
    {
        public Border Tile = null!;           // 磁贴外壳（淡入动画作用于此，连圆角一起裁切）
        public Image Img = null!;             // 当前壁纸
        public TextBlock Placeholder = null!; // 无图占位提示
        public Border InfoBar = null!;        // 选中时显示的信息条（标题 + 壁纸信息）
        public TextBlock InfoTitle = null!;   // 信息条标题（固定「壁纸」）
        public TextBlock InfoText = null!;    // 信息条详情（来源 · 第几张 · 本地缓存数）
    }

    /// <summary>
    /// 构建壁纸小组件磁贴：外壳与普通磁贴一致（圆角/描边/透明度），内容区铺满当前壁纸（居中裁切），
    /// 不显示名称角标；无图时显示占位提示。
    /// </summary>
    public static (Border Tile, WallpaperTileRefs Refs) BuildWallpaperTile(
        double width, double height, ImageSource? current, string placeholder)
    {
        var (background, darkInk) = TileLook(ImageTileFill);
        var refs = new WallpaperTileRefs
        {
            Img = new Image
            {
                Source = current,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
                Visibility = current != null ? Visibility.Visible : Visibility.Collapsed
            },
            Placeholder = new TextBlock
            {
                Text = placeholder,
                FontSize = 13,
                Opacity = 0.85,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = width - 20,
                IsHitTestVisible = false,
                Visibility = current != null ? Visibility.Collapsed : Visibility.Visible
            }
        };

        var grid = new Grid();
        grid.Children.Add(refs.Img);
        grid.Children.Add(refs.Placeholder);

        // 信息条：仅主页选中该磁贴时显示（标题 + 来源/序号/缓存数），选中移开即隐藏
        refs.InfoTitle = new TextBlock
        {
            Text = "壁纸",
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
        };
        refs.InfoText = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Opacity = 0.78,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        refs.InfoBar = new Border
        {
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Padding = new Thickness(10, 8, 10, 8),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0xD9, 0, 0, 0), Offset = 1 }
                }
            },
            Child = new StackPanel
            {
                Spacing = 1,
                Children =
                {
                    refs.InfoTitle,
                    refs.InfoText
                }
            }
        };
        grid.Children.Add(refs.InfoBar);

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(null)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>音乐小组件磁贴的可刷新元素引用（主页按播放状态实时刷新）</summary>
    public sealed class MusicTileRefs
    {
        public Border CoverBox = null!;     // 封面（圆角 Border+ImageBrush，无封面隐藏）
        public FontIcon PlayGlyph = null!;  // 播放按钮图标
        public TextBlock Title = null!;     // 当前曲目名
    }

    /// <summary>控制按钮：透明圆形底 + 白色字形；act 为 null 时禁用（小组件页预览用）</summary>
    private static Button MakeCtrlButton(string glyph, double fontSize, Action? act, bool darkInk, out FontIcon icon)
    {
        icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = fontSize,
            Foreground = TileInk(darkInk)
        };
        var b = new Button
        {
            Content = icon,
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = TileInk(darkInk, 0x22),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            // 只做点击：不接收键盘/系统焦点。否则这块按钮会画出自己的系统焦点框，
            // 和磁贴选中描边同时出现"两个框"（音乐组件上最明显）
            IsTabStop = false,
            AllowFocusOnInteraction = false,
            UseSystemFocusVisuals = false
        };
        if (act != null) b.Click += (_, _) => act();
        else b.IsEnabled = false;
        return b;
    }

    /// <summary>
    /// 磁贴内部的按钮/开关只承载鼠标、触摸点击，选中状态由磁贴自身的描边表示（手柄光标）。
    /// 若这些控件再参与系统焦点，就会在磁贴里画出第二个焦点框（典型：音乐组件的播放按钮上多一圈白框，
    /// 移动光标/滚动时和磁贴选中框一起动）。这里统一关掉 Tab 焦点、焦点框与"点击即聚焦"，
    /// 不影响 Click、触摸命中与拖拽。
    /// </summary>
    public static void DisableInteractiveFocus(FrameworkElement root)
    {
        void Walk(DependencyObject node)
        {
            if (node is FrameworkElement fe)
            {
                fe.AllowFocusOnInteraction = false;
                if (fe is Control c)
                {
                    c.IsTabStop = false;
                    c.UseSystemFocusVisuals = false;
                }
            }
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
    }

    /// <summary>
    /// 构建音乐控制器小组件磁贴：外壳（圆角/描边/填充/透明度/立体边缘）与普通磁贴完全一致。
    /// 纵向三段：顶部曲目名、中间封面、底部 上一首/播放暂停/下一首 按钮（均水平居中，按钮可鼠标点击）。
    /// onPrev/onPlay/onNext 为 null 时按钮禁用（小组件页预览）。
    /// </summary>
    public static (Border Tile, MusicTileRefs Refs) BuildMusicTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor,
        Action? onPrev, Action? onPlay, Action? onNext)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var grid = new Grid();
        var refs = new MusicTileRefs();
        // 三段行：标题(Auto) / 封面(*) / 控件(Auto)
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        double coverSize = Math.Min(height * 0.46, width * 0.6);

        // 顶部：曲目名（水平居中，单行省略）
        refs.Title = new TextBlock
        {
            Text = "",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Opacity = 0.92,
            Margin = new Thickness(12, 10, 12, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = width - 24,
            IsHitTestVisible = false
        };
        Grid.SetRow(refs.Title, 0);
        grid.Children.Add(refs.Title);

        // 中间：封面（水平/垂直居中，圆角方块，无封面时隐藏）
        refs.CoverBox = new Border
        {
            Width = coverSize,
            Height = coverSize,
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        Grid.SetRow(refs.CoverBox, 1);
        grid.Children.Add(refs.CoverBox);

        // 底部：控制按钮行（上一首 / 播放暂停 / 下一首，水平居中）
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(0, 0, 0, 14),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        controls.Children.Add(MakeCtrlButton("\uE892", 16, onPrev, darkInk, out _)); // previous
        controls.Children.Add(MakeCtrlButton("\uE768", 18, onPlay, darkInk, out refs.PlayGlyph)); // play
        controls.Children.Add(MakeCtrlButton("\uE893", 16, onNext, darkInk, out _)); // next
        Grid.SetRow(controls, 2);
        grid.Children.Add(controls);

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        return (tile, refs);
    }

    /// <summary>天气小组件磁贴的可刷新元素引用（刷新时只改文字，不重建磁贴，保留选中框）</summary>
    public sealed class WeatherTileRefs
    {
        public FontIcon Icon = null!;    // 天气图标
        public TextBlock Temp = null!;   // 当前温度（大字）
        public TextBlock City = null!;   // 城市
        public TextBlock Cond = null!;   // 天气描述
        public TextBlock Extra = null!;  // 大磁贴补充行（最高/最低、湿度/风；小/长磁贴不显示）
    }

    /// <summary>
    /// 构建天气小组件磁贴：外壳（圆角/描边/填充/透明度/立体边缘）与普通磁贴完全一致，内容按尺寸分档——
    /// 小(1×1)=图标+温度；长(2×1)=图标+温度/城市/描述；大(2×2)=全部 + 最高最低/湿度风。
    /// 文本先填占位，由 FillWeatherTile 写入数据。
    /// </summary>
    public static (Border Tile, WeatherTileRefs Refs) BuildWeatherTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var refs = new WeatherTileRefs
        {
            Icon = new FontIcon { Glyph = "\uE753", Foreground = TileGlyphInk(darkInk, accent, noColor), IsHitTestVisible = false },
            Temp = new TextBlock
            {
                Text = "--°",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                IsHitTestVisible = false
            },
            City = new TextBlock
            {
                Text = "定位中…",
                FontSize = 12,
                Opacity = 0.8,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            },
            Cond = new TextBlock
            {
                Text = "",
                FontSize = 12,
                Opacity = 0.9,
                Foreground = ink,
                IsHitTestVisible = false
            },
            Extra = new TextBlock
            {
                Text = "",
                FontSize = 11.5,
                Opacity = 0.75,
                Foreground = ink,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            }
        };

        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            // 小：上下排布，只保留图标与温度
            refs.Icon.FontSize = 26;
            refs.Temp.FontSize = 21;
            refs.City.Visibility = Visibility.Collapsed;
            refs.Cond.Visibility = Visibility.Collapsed;

            var stack = new StackPanel
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(refs.Icon);
            stack.Children.Add(refs.Temp);
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            // 长：左图标 + 右文字列（温度/城市/描述）
            refs.Icon.FontSize = 34;
            refs.Temp.FontSize = 25;
            refs.City.MaxWidth = width - 96;

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var col = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(refs.Temp);
            col.Children.Add(refs.City);
            col.Children.Add(refs.Cond);
            row.Children.Add(refs.Icon);
            row.Children.Add(col);
            grid.Children.Add(row);
        }
        else
        {
            // 大：居中竖排，图标+温度一行，下面城市/描述/最高最低湿度风
            refs.Icon.FontSize = 40;
            refs.Temp.FontSize = 33;
            refs.City.MaxWidth = width - 28;
            refs.Cond.MaxWidth = width - 28;

            var head = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            head.Children.Add(refs.Icon);
            refs.Temp.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(refs.Temp);

            var stack = new StackPanel
            {
                Spacing = 5,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            refs.City.HorizontalAlignment = HorizontalAlignment.Center;
            refs.Cond.HorizontalAlignment = HorizontalAlignment.Center;
            refs.Extra.Visibility = Visibility.Visible;
            stack.Children.Add(head);
            stack.Children.Add(refs.City);
            stack.Children.Add(refs.Cond);
            stack.Children.Add(refs.Extra);
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        return (tile, refs);
    }

    /// <summary>把当前天气写入磁贴引用：无数据时显示"定位中…"/"天气获取失败"，有数据时填温度与描述</summary>
    public static void FillWeatherTile(WeatherTileRefs refs)
    {
        var w = WeatherService.Current;
        if (w is null)
        {
            refs.Icon.Glyph = "\uE753";
            refs.Temp.Text = "--°";
            refs.City.Text = WeatherService.Loading ? "定位中…" : "天气获取失败";
            refs.Cond.Text = WeatherService.Loading ? "" : "按 A 重试";
            refs.Extra.Text = "";
            return;
        }

        refs.Icon.Glyph = w.Glyph;
        refs.Temp.Text = (int)Math.Round(w.Temp) + "°";
        refs.City.Text = string.IsNullOrEmpty(w.City) ? "当前位置" : w.City;
        refs.Cond.Text = w.Text;
        refs.Extra.Text = $"最高 {(int)Math.Round(w.TempMax)}° / 最低 {(int)Math.Round(w.TempMin)}°"
                        + $"\n湿度 {w.Humidity}%　风 {(int)Math.Round(w.Wind)} km/h";
    }

    /// <summary>
    /// 构建映射小组件磁贴：外壳（圆角/描边/填充/透明度/立体边缘）与普通磁贴完全一致，
    /// 内容按尺寸分档——小(1×1)=手柄图标+按键名；长(2×1)=图标 + 按键名（居中横排）；
    /// 大(2×2)=图标 + 按键名 + 提示"按 A 触发"。内容仅随编辑变化，无需刷新引用。
    /// </summary>
    public static Border BuildMappingTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        // 标题：自定义标题（显示名称）非空时覆盖显示，留空则显示映射的按键名
        var label = string.IsNullOrWhiteSpace(item.Name) ? item.MappingLabel : item.Name;

        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);
        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            // 小：图标 + 名称（一眼辨认）
            var stack = new StackPanel
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.Mapping, 26, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 12,
                IsHitTestVisible = false
            });
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            // 长：左图标 + 右（按键名 + 轻量微键帽单提示）
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(WidgetIcons.Create(WidgetKind.Mapping, 32, glyphBrush));
            var col = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(68, width - 76),
                IsHitTestVisible = false
            });
            var hint = BuildTileKeyHints(ink, 11, 12.5, ("A", "触发"));
            hint.HorizontalAlignment = HorizontalAlignment.Left;
            col.Children.Add(hint);
            row.Children.Add(col);
            grid.Children.Add(row);
        }
        else
        {
            // 大：居中竖排，图标 + 按键名 + 精巧微键帽提示
            var stack = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.Mapping, 40, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            });
            stack.Children.Add(BuildTileKeyHints(ink, 11.5, 13, ("A", "触发")));
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        return tile;
    }

    /// <summary>
    /// 构建修改器小组件磁贴：外壳（圆角/描边/填充/透明度/立体边缘）与普通磁贴完全一致，
    /// 内容按尺寸分档——小(1×1)=扳手图标+名称；长(2×1)=图标 + 名称（居中横排）；
    /// 大(2×2)=图标 + 名称 + 提示"按 A 打开修改器"。内容仅随编辑变化，无需刷新引用。
    /// </summary>
    public static Border BuildTrainerTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var label = string.IsNullOrWhiteSpace(item.Name) ? "修改器" : item.Name;
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);
        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            // 小：图标 + 名称
            var stack = new StackPanel
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.Trainer, 26, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 12,
                IsHitTestVisible = false
            });
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            // 长：左图标 + 右（名称 + 轻量微键帽单提示）
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(WidgetIcons.Create(WidgetKind.Trainer, 32, glyphBrush));
            var col = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(68, width - 76),
                IsHitTestVisible = false
            });
            var hint = BuildTileKeyHints(ink, 11, 12.5, ("A", "打开修改器"));
            hint.HorizontalAlignment = HorizontalAlignment.Left;
            col.Children.Add(hint);
            row.Children.Add(col);
            grid.Children.Add(row);
        }
        else
        {
            // 大：居中竖排，图标 + 名称 + 精巧微键帽提示
            var stack = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.Trainer, 40, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            });
            stack.Children.Add(BuildTileKeyHints(ink, 11.5, 13, ("A", "打开修改器")));
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        return tile;
    }

    /// <summary>
    /// 构建 OptiScaler 小组件磁贴：外壳（圆角/描边/填充/透明度/立体边缘）与普通磁贴完全一致，
    /// 内容按尺寸分档——小(1×1)=超分图标+名称；长(2×1)=图标 + 名称（居中横排）；
    /// 大(2×2)=图标 + 名称 + 提示"A 呼出菜单 · Y 注入"。内容仅随编辑变化，无需刷新引用。
    /// </summary>
    public static Border BuildOptiScalerTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var label = string.IsNullOrWhiteSpace(item.Name) ? "OptiScaler" : item.Name;
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);

        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            var stack = new StackPanel
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.OptiScaler, 26, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 12,
                IsHitTestVisible = false
            });
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(WidgetIcons.Create(WidgetKind.OptiScaler, 32, glyphBrush));
            var col = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(68, width - 76),
                IsHitTestVisible = false
            });
            var hint = BuildTileKeyHints(ink, 11, 12.5, ("A", "呼出菜单"));
            hint.HorizontalAlignment = HorizontalAlignment.Left;
            col.Children.Add(hint);
            row.Children.Add(col);
            grid.Children.Add(row);
        }
        else
        {
            var stack = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.OptiScaler, 40, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            });
            stack.Children.Add(BuildTileKeyHints(ink, 11.5, 13, ("A", "呼出菜单"), ("Y", "注入")));
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        return tile;
    }

    /// <summary>
    /// 构建游戏存档小组件磁贴：外壳（圆角/描边/填充/透明度/立体边缘）与普通磁贴完全一致，
    /// 内容按尺寸分档——小(1×1)=保存图标+名称；长(2×1)=图标 + 名称（居中横排）；
    /// 大(2×2)=图标 + 名称 + 提示"按 A 备份 · Y 同步"。内容仅随编辑变化，无需刷新引用。
    /// </summary>
    public static Border BuildBackupTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var label = string.IsNullOrWhiteSpace(item.Name) ? "游戏存档" : item.Name;
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);

        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            // 小：图标 + 名称
            var stack = new StackPanel
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.Backup, 26, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 12,
                IsHitTestVisible = false
            });
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            // 长：左图标 + 右（名称 + 轻量微键帽单提示）
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(WidgetIcons.Create(WidgetKind.Backup, 32, glyphBrush));
            var col = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(68, width - 76),
                IsHitTestVisible = false
            });
            var hint = BuildTileKeyHints(ink, 11, 12.5, ("A", "备份存档"));
            hint.HorizontalAlignment = HorizontalAlignment.Left;
            col.Children.Add(hint);
            row.Children.Add(col);
            grid.Children.Add(row);
        }
        else
        {
            // 大：居中竖排，图标 + 名称 + 精巧微键帽提示
            var stack = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.Backup, 40, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            });
            stack.Children.Add(BuildTileKeyHints(ink, 11.5, 13, ("A", "备份"), ("Y", "恢复")));
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        return tile;
    }

    /// <summary>手柄映射磁贴的可刷新元素引用（开关状态变化时只改开关外观，不重建磁贴）</summary>
    public sealed class GamepadMapTileRefs
    {
        public Border Tile = null!;               // 磁贴外壳
        public Border Track = null!;              // 开关轨道
        public Microsoft.UI.Xaml.Shapes.Ellipse Knob = null!; // 开关滑块
    }

    /// <summary>构建"开关"图标：轨道（Border）+ 滑块（Ellipse）。外观由 FillGamepadMapState 写入。</summary>
    private static Grid BuildSwitchIcon(double trackWidth, double trackHeight, double knobSize, bool darkInk,
        out Border track, out Microsoft.UI.Xaml.Shapes.Ellipse knob)
    {
        track = new Border
        {
            Width = trackWidth,
            Height = trackHeight,
            CornerRadius = new CornerRadius(trackHeight / 2),
            Background = TileInk(darkInk, 0x40),
            IsHitTestVisible = false
        };
        knob = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = knobSize,
            Height = knobSize,
            Fill = TileInk(darkInk),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 0, 0),
            IsHitTestVisible = false
        };
        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        host.Children.Add(track);
        host.Children.Add(knob);
        return host;
    }

    /// <summary>
    /// 构建手柄映射小组件磁贴：外壳（圆角/描边/填充/透明度/立体边缘）与普通磁贴完全一致，
    /// 内容按尺寸分档——小(1×1)=手柄图标+开关图标；长(2×1)=图标 + 名称 + 开关图标（居中横排）；
    /// 大(2×2)=图标 + 名称 + 开关图标 + 提示"A:开关映射 · 长按:关闭"。状态由 FillGamepadMapState 写入。
    /// </summary>
    public static (Border Tile, GamepadMapTileRefs Refs) BuildGamepadMapTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var label = string.IsNullOrWhiteSpace(item.Name) ? "手柄映射" : item.Name;
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);

        var refs = new GamepadMapTileRefs();

        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            // 小：图标上下开关
            var stack = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.GamepadMap, 26, glyphBrush));
            stack.Children.Add(BuildSwitchIcon(26, 14, 8, darkInk, out refs.Track, out refs.Knob));
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            // 长：左图标 + 右（名称 + 开关）
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(WidgetIcons.Create(WidgetKind.GamepadMap, 32, glyphBrush));
            var col = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 16,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 96,
                IsHitTestVisible = false
            });
            col.Children.Add(BuildSwitchIcon(30, 16, 9, darkInk, out refs.Track, out refs.Knob));
            row.Children.Add(col);
            grid.Children.Add(row);
        }
        else
        {
            // 大：居中竖排，图标 + 名称 + 开关 + 提示
            var stack = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.GamepadMap, 40, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            });
            stack.Children.Add(BuildSwitchIcon(34, 18, 10, darkInk, out refs.Track, out refs.Knob));
            stack.Children.Add(BuildTileKeyHints(ink, 11.5, 13, ("A", "开关映射"), ("长按", "关闭")));
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>把当前开关状态写入磁贴引用：开=绿色轨道+滑块靠右，关=半透明白轨道+滑块靠左。</summary>
    public static void FillGamepadMapState(GamepadMapTileRefs refs, LaunchItem item)
    {
        var on = GamepadRemapService.IsEnabled(item);
        refs.Track.Background = on
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A))
            : TileInk(refs.Tile, 0x40);
        refs.Knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        refs.Knob.Margin = on ? new Thickness(0, 0, 3, 0) : new Thickness(3, 0, 0, 0);
    }

    /// <summary>性能监控磁贴的可刷新元素引用（开关或读数变化时只改文字，不重建磁贴）</summary>
    public sealed class MonitorTileRefs
    {
        public Border Tile = null!;               // 磁贴外壳
        public Microsoft.UI.Xaml.Shapes.Ellipse Dot = null!; // 状态圆点
        public TextBlock Status = null!;          // 运行状态文字
        public TextBlock Summary = null!;         // 读数摘要（大尺寸才有）
        public UIElement? SummaryKeycap;          // 未监控时的 A 微键帽
    }

    /// <summary>
    /// 构建性能监控小组件磁贴：外壳与普通磁贴一致，内容按尺寸分档——
    /// 小(1×1)=图标+状态点；长(2×1)=图标+名称+状态；大(2×2)=图标+名称+状态+读数摘要。
    /// 状态与摘要由 FillMonitorState 写入。
    /// </summary>
    public static (Border Tile, MonitorTileRefs Refs) BuildMonitorTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var label = string.IsNullOrWhiteSpace(item.Name) ? "性能监控" : item.Name;
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);

        var refs = new MonitorTileRefs();

        Grid StatusRow(MonitorTileRefs refs, double fontSize)
        {
            var host = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
            var stack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            refs.Dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = TileInk(darkInk, 0x66),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            refs.Status = new TextBlock
            {
                Text = "已停止",
                FontSize = fontSize,
                Opacity = 0.85,
                Foreground = ink,
                IsHitTestVisible = false
            };
            stack.Children.Add(refs.Dot);
            stack.Children.Add(refs.Status);
            host.Children.Add(stack);
            return host;
        }

        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
            var stack = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.Monitor, 26, glyphBrush));
            stack.Children.Add(StatusRow(refs, 10));
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(WidgetIcons.Create(WidgetKind.Monitor, 32, glyphBrush));
            var col = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(68, width - 76),
                IsHitTestVisible = false
            });
            var statusRow = StatusRow(refs, 12);
            statusRow.HorizontalAlignment = HorizontalAlignment.Left;
            col.Children.Add(statusRow);
            row.Children.Add(col);
            grid.Children.Add(row);
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
        }
        else
        {
            var stack = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.Monitor, 40, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            });
            stack.Children.Add(StatusRow(refs, 13));
            refs.Summary = new TextBlock
            {
                Text = "开启置顶监控条",
                FontSize = 11.5,
                Opacity = 0.78,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(60, width - 48),
                IsHitTestVisible = false
            };
            refs.SummaryKeycap = BuildTileKeycap("A", 13, ink);
            var hintRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            hintRow.Children.Add(refs.SummaryKeycap);
            hintRow.Children.Add(refs.Summary);
            stack.Children.Add(hintRow);
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>下载模式磁贴引用：状态行与摘要行（小/长/大三种尺寸按需显示）</summary>
    public sealed class DownloadModeTileRefs
    {
        public Border Tile = null!;
        public Microsoft.UI.Xaml.Shapes.Ellipse? Dot;
        public TextBlock Status = null!;
        public TextBlock Summary = null!;
        public UIElement? SummaryKeycap;
    }

    /// <summary>
    /// 构建下载模式小组件磁贴：小=图标+状态；长=图标+名称+状态；大=再补一行"完成后：睡眠/休眠/关机"。
    /// 状态文字由 FillDownloadState 写入（未进入时隐藏，进入后显示剩余时间）。
    /// </summary>
    public static (Border Tile, DownloadModeTileRefs Refs) BuildDownloadTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var label = string.IsNullOrWhiteSpace(item.Name) ? "下载模式" : item.Name;
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);

        var refs = new DownloadModeTileRefs();
        var grid = new Grid();

        TextBlock Status(double fontSize) => new()
        {
            Text = "",
            Visibility = Visibility.Collapsed,
            FontSize = fontSize,
            Opacity = 0.85,
            Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false
        };

        StackPanel StatusDotRow(double fontSize, HorizontalAlignment align)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                HorizontalAlignment = align,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            refs.Dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = TileInk(darkInk, 0x55),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            refs.Status = Status(fontSize);
            refs.Status.Visibility = Visibility.Visible;
            refs.Status.HorizontalAlignment = align;
            row.Children.Add(refs.Dot);
            row.Children.Add(refs.Status);
            return row;
        }

        if (item.Size == TileSize.Small)
        {
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
            var stack = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.DownloadMode, 26, glyphBrush));
            stack.Children.Add(StatusDotRow(10, HorizontalAlignment.Center));
            refs.Status.MaxWidth = Math.Max(36, width - 22);
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(WidgetIcons.Create(WidgetKind.DownloadMode, 32, glyphBrush));
            var col = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(68, width - 76),
                IsHitTestVisible = false
            });
            col.Children.Add(StatusDotRow(12, HorizontalAlignment.Left));
            refs.Status.MaxWidth = Math.Max(56, width - 92);
            row.Children.Add(col);
            grid.Children.Add(row);
        }
        else
        {
            var stack = new StackPanel
            {
                Spacing = 5,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(WidgetIcons.Create(WidgetKind.DownloadMode, 38, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            });
            stack.Children.Add(StatusDotRow(13, HorizontalAlignment.Center));
            refs.Status.MaxWidth = width - 42;
            refs.Summary = new TextBlock
            {
                Text = "设置并进入下载模式",
                FontSize = 11.5,
                Opacity = 0.78,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(60, width - 48),
                IsHitTestVisible = false
            };
            refs.SummaryKeycap = BuildTileKeycap("A", 13, ink);
            var hintRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            hintRow.Children.Add(refs.SummaryKeycap);
            hintRow.Children.Add(refs.Summary);
            stack.Children.Add(hintRow);
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>把下载模式状态写入磁贴：未进入时只显示标题（状态行隐藏），进入后显示剩余 h:mm:ss
    /// 与完成后动作</summary>
    public static void FillDownloadState(DownloadModeTileRefs refs, LaunchItem item)
    {
        if (!DownloadModeService.IsActive)
        {
            if (refs.Dot is not null)
                refs.Dot.Fill = SignalInk(refs.Tile, Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
            refs.Status.Visibility = Visibility.Visible;
            refs.Status.Text = "未开启";
            if (refs.Summary.Visibility != Visibility.Collapsed)
            {
                if (refs.SummaryKeycap is not null) refs.SummaryKeycap.Visibility = Visibility.Visible;
                refs.Summary.Text = "设置并进入下载模式";
            }
            return;
        }

        if (refs.Dot is not null)
            refs.Dot.Fill = SignalInk(refs.Tile, Windows.UI.Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A));
        refs.Status.Visibility = Visibility.Visible;
        var remain = DownloadModeService.Remaining;
        if (remain <= TimeSpan.Zero)
        {
            refs.Status.Text = "已完成";
        }
        else
        {
            refs.Status.Text = remain.TotalHours >= 1
                ? $"剩余 {(int)remain.TotalHours}:{remain.Minutes:D2}:{remain.Seconds:D2}"
                : $"剩余 {remain.Minutes}:{remain.Seconds:D2}";
        }

        if (refs.Summary.Visibility != Visibility.Collapsed)
        {
            if (refs.SummaryKeycap is not null) refs.SummaryKeycap.Visibility = Visibility.Collapsed;
            refs.Summary.Text = "完成后：" + DownloadModeService.AfterAction switch
            {
                PowerAction.Sleep => "睡眠",
                PowerAction.Hibernate => "休眠",
                PowerAction.Shutdown => "关机",
                _ => "无操作"
            };
        }
    }

    /// <summary>系统优化磁贴的动态元素引用（内存占用刷新或清理完成后只改弧线与文字，不重建磁贴）</summary>
    public sealed class SystemOptimizerTileRefs
    {
        public Border Tile { get; set; } = null!;
        public Microsoft.UI.Xaml.Shapes.Path GaugeArc { get; set; } = null!;
        public Microsoft.UI.Xaml.Shapes.Path GaugeBolt { get; set; } = null!;
        public TextBlock GaugePercent { get; set; } = null!;
        public Brush GlyphBrush { get; set; } = null!;
        public UIElement ActionKeycap { get; set; } = null!;
        public TextBlock Status { get; set; } = null!;
        public TextBlock Summary { get; set; } = null!;
    }

    /// <summary>构建磁贴内联精巧半透描边微键帽（跟磁贴文字色协调融合，尺寸克制与正文字号齐平，无冒号）。</summary>
    private static Border BuildTileKeycap(string key, double side, Brush? inkBrush = null)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var flat = theme is TileTheme.PixelArcade or TileTheme.RetroCrt or TileTheme.Cyberpunk;
        var radius = new CornerRadius(flat ? 0 : Math.Max(2.5, side * 0.27));
        var isWide = key.Length > 1;
        var capWidth = isWide ? Math.Max(side * 1.55, key.Length * side * 0.68 + 5) : side;

        var inkColor = inkBrush is SolidColorBrush scb ? scb.Color : Microsoft.UI.Colors.White;
        var isLightInk = inkColor.R + inkColor.G + inkColor.B > 380;
        var bgAlpha = isLightInk ? (byte)0x20 : (byte)0x14;
        var borderAlpha = isLightInk ? (byte)0x5C : (byte)0x48;

        return new Border
        {
            Width = capWidth,
            Height = side,
            CornerRadius = radius,
            Background = new SolidColorBrush(Color.FromArgb(bgAlpha, inkColor.R, inkColor.G, inkColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(borderAlpha, inkColor.R, inkColor.G, inkColor.B)),
            BorderThickness = new Thickness(0.9),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = key,
                FontSize = Math.Max(7.5, isWide ? side * 0.54 : side * 0.66),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(0xEC, inkColor.R, inkColor.G, inkColor.B)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            }
        };
    }

    /// <summary>构建磁贴底部单行或多组精巧微键帽提示条（格式：[键帽] 说明 · [键帽] 说明，全程无冒号）。</summary>
    private static StackPanel BuildTileKeyHints(Brush ink, double fontSize, double keySize, params (string Key, string Label)[] items)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0)
            {
                row.Children.Add(new TextBlock
                {
                    Text = "·",
                    FontSize = fontSize,
                    Opacity = 0.50,
                    Foreground = ink,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(1, 0, 1, 0),
                    IsHitTestVisible = false
                });
            }
            var (key, label) = items[i];
            if (!string.IsNullOrEmpty(key)) row.Children.Add(BuildTileKeycap(key, keySize, ink));
            if (!string.IsNullOrEmpty(label))
            {
                row.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = fontSize,
                    Opacity = 0.78,
                    Foreground = ink,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                });
            }
        }
        return row;
    }

    private static Border BuildOptimizerActionKeycap(double side, Brush ink) => BuildTileKeycap("A", side, ink);

    private static PathGeometry BuildOptimizerGaugeArcGeometry(double sweepDegrees)
    {
        const double cx = 24.0;
        const double cy = 24.0;
        const double r = 18.5;
        const double startDeg = 135.0;
        var clamped = Math.Clamp(sweepDegrees, 2.0, 270.0);
        var startRad = startDeg * Math.PI / 180.0;
        var endRad = (startDeg + clamped) * Math.PI / 180.0;

        var startPt = new Windows.Foundation.Point(cx + r * Math.Cos(startRad), cy + r * Math.Sin(startRad));
        var endPt = new Windows.Foundation.Point(cx + r * Math.Cos(endRad), cy + r * Math.Sin(endRad));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false, IsFilled = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new Windows.Foundation.Size(r, r),
            IsLargeArc = clamped > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });
        return new PathGeometry { Figures = { fig } };
    }

    /// <summary>构建内存环形仪表与清理闪电融合图标（48×48 矢量坐标系，任意磁贴尺寸锐利无锯齿）。</summary>
    private static Viewbox BuildSystemOptimizerGaugeIcon(
        double size, Brush glyphBrush, Brush ink, SystemOptimizerTileRefs refs)
    {
        var canvas = new Canvas { Width = 48, Height = 48, IsHitTestVisible = false };

        // 270° 环形底轨
        var track = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = BuildOptimizerGaugeArcGeometry(270.0),
            Stroke = glyphBrush,
            Opacity = 0.24,
            StrokeThickness = 3.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        canvas.Children.Add(track);

        // 动态内存占用进度弧
        var arc = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = BuildOptimizerGaugeArcGeometry(2.0),
            Stroke = glyphBrush,
            StrokeThickness = 3.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        canvas.Children.Add(arc);
        refs.GaugeArc = arc;

        // 底部开口处融合清理提速闪电徽标
        var bolt = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
                typeof(Geometry), "M25.3,34.4 L20.6,40.5 H23.9 L22.7,45.8 L27.5,39.5 H24.2 Z"),
            Fill = glyphBrush,
            IsHitTestVisible = false
        };
        canvas.Children.Add(bolt);
        refs.GaugeBolt = bolt;

        // 环心实时内存占用百分比
        var percentText = new TextBlock
        {
            Text = "--%",
            FontSize = 13.0,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            IsHitTestVisible = false
        };
        var centerHost = new Grid { Width = 48, Height = 42, IsHitTestVisible = false };
        centerHost.Children.Add(percentText);
        Canvas.SetLeft(centerHost, 0);
        Canvas.SetTop(centerHost, 1);
        canvas.Children.Add(centerHost);
        refs.GaugePercent = percentText;
        refs.GlyphBrush = glyphBrush;

        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = canvas
        };
    }

    /// <summary>构建「系统优化」小组件磁贴（小 1×1 / 长 2×1 / 大 2×2）：将实时内存环与清理闪电融合进图标本体，提示精简为 A:一键清理。</summary>
    public static (Border Tile, SystemOptimizerTileRefs Refs) BuildSystemOptimizerTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var label = string.IsNullOrWhiteSpace(item.Name) ? "系统优化" : item.Name;
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);

        var refs = new SystemOptimizerTileRefs();
        var grid = new Grid();

        TextBlock MakeSub(double fontSize, double opacity = 0.78) => new()
        {
            Text = "",
            FontSize = fontSize,
            Opacity = opacity,
            Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false
        };

        if (item.Size == TileSize.Small)
        {
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
            var stack = new StackPanel
            {
                Spacing = 3,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(BuildSystemOptimizerGaugeIcon(Math.Min(42, Math.Max(34, width * 0.48)), glyphBrush, ink, refs));
            var hintRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            refs.ActionKeycap = BuildOptimizerActionKeycap(11.5, ink);
            hintRow.Children.Add(refs.ActionKeycap);
            refs.Status = MakeSub(10, 0.82);
            refs.Status.VerticalAlignment = VerticalAlignment.Center;
            refs.Status.MaxWidth = Math.Max(36, width - 26);
            hintRow.Children.Add(refs.Status);
            stack.Children.Add(hintRow);
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(BuildSystemOptimizerGaugeIcon(Math.Min(48, Math.Max(38, height * 0.54)), glyphBrush, ink, refs));
            var col = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(70, width - 70),
                IsHitTestVisible = false
            });
            var hintRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            refs.ActionKeycap = BuildOptimizerActionKeycap(12.5, ink);
            hintRow.Children.Add(refs.ActionKeycap);
            refs.Status = MakeSub(11, 0.82);
            refs.Status.HorizontalAlignment = HorizontalAlignment.Left;
            refs.Status.VerticalAlignment = VerticalAlignment.Center;
            refs.Status.MaxWidth = Math.Max(56, width - 88);
            hintRow.Children.Add(refs.Status);
            col.Children.Add(hintRow);
            row.Children.Add(col);
            grid.Children.Add(row);
        }
        else
        {
            var stack = new StackPanel
            {
                Spacing = 5,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(BuildSystemOptimizerGaugeIcon(Math.Min(70, Math.Max(54, height * 0.38)), glyphBrush, ink, refs));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 18.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(80, width - 28),
                IsHitTestVisible = false
            });
            refs.Status = MakeSub(12, 0.78);
            refs.Status.MaxWidth = Math.Max(80, width - 28);
            stack.Children.Add(refs.Status);
            var hintRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            refs.ActionKeycap = BuildOptimizerActionKeycap(13, ink);
            hintRow.Children.Add(refs.ActionKeycap);
            refs.Summary = MakeSub(11.5, 0.80);
            refs.Summary.VerticalAlignment = VerticalAlignment.Center;
            refs.Summary.MaxWidth = Math.Max(60, width - 48);
            hintRow.Children.Add(refs.Summary);
            stack.Children.Add(hintRow);
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>刷新「系统优化」磁贴状态：同步融合图标内的内存环进度与百分比，提示统一精简为 A:一键清理。</summary>
    public static void FillSystemOptimizerState(SystemOptimizerTileRefs refs, LaunchItem item, string? transientBadge = null)
    {
        var mem = SystemOptimizerService.ReadMemory();
        var actionLabel = SystemOptimizerService.ActionShortLabel(item.OptimizerHomeAction);
        var hasTransient = !string.IsNullOrWhiteSpace(transientBadge);

        if (mem.TotalBytes > 0)
        {
            var pct = Math.Clamp(mem.LoadPercent, 0, 100);
            refs.GaugePercent.Text = $"{pct}%";
            refs.GaugeArc.Data = BuildOptimizerGaugeArcGeometry(Math.Max(4.0, pct * 2.7));
            var arcBrush = hasTransient
                ? SignalInk(refs.Tile, Color.FromArgb(0xFF, 0x5C, 0xE6, 0x9A))
                : pct >= 85
                    ? SignalInk(refs.Tile, Color.FromArgb(0xFF, 0xFF, 0x7A, 0x6B))
                    : refs.GlyphBrush;
            refs.GaugeArc.Stroke = arcBrush;
            refs.GaugeBolt.Fill = arcBrush;
        }
        else
        {
            refs.GaugePercent.Text = "--%";
            refs.GaugeArc.Data = BuildOptimizerGaugeArcGeometry(4.0);
            refs.GaugeArc.Stroke = refs.GlyphBrush;
            refs.GaugeBolt.Fill = refs.GlyphBrush;
        }

        if (item.Size == TileSize.Small)
        {
            refs.ActionKeycap.Visibility = hasTransient ? Visibility.Collapsed : Visibility.Visible;
            refs.Status.Text = hasTransient ? transientBadge! : actionLabel;
            return;
        }

        if (item.Size == TileSize.Wide)
        {
            refs.ActionKeycap.Visibility = hasTransient ? Visibility.Collapsed : Visibility.Visible;
            refs.Status.Text = hasTransient ? transientBadge! : actionLabel;
            return;
        }

        refs.ActionKeycap.Visibility = Visibility.Visible;
        refs.Status.Text = hasTransient
            ? transientBadge!
            : mem.TotalBytes > 0
                ? $"可用 {mem.AvailableGb:F1} / {mem.TotalGb:F1} GB"
                : "";
        refs.Status.Visibility = string.IsNullOrEmpty(refs.Status.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (refs.Summary.Visibility != Visibility.Collapsed)
            refs.Summary.Text = actionLabel;
    }

    /// <summary>把监控开关状态与读数摘要写入磁贴引用</summary>
    public static void FillMonitorState(MonitorTileRefs refs, LaunchItem item)
    {
        var running = MonitorService.IsRunning;
        refs.Dot.Fill = SignalInk(refs.Tile, running
            ? Windows.UI.Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A)    // 绿：监控中
            : Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)); // 灰白：已停止
        refs.Status.Text = running ? "监控中" : "已停止";
        if (refs.Summary.Visibility == Visibility.Collapsed) return;

        if (!running)
        {
            if (refs.SummaryKeycap is not null) refs.SummaryKeycap.Visibility = Visibility.Visible;
            refs.Summary.Text = "开启置顶监控条";
            return;
        }
        if (refs.SummaryKeycap is not null) refs.SummaryKeycap.Visibility = Visibility.Collapsed;
        var s = MonitorService.Current;
        var metrics = item.MonitorMetrics;
        var parts = new List<string>();
        if ((metrics & MonitorMetric.Fps) != 0)
            parts.Add(s.Fps > 0 ? $"{s.Fps:0} FPS" : "FPS —");
        if ((metrics & MonitorMetric.CpuUsage) != 0)
            parts.Add(double.IsNaN(s.CpuUsage) ? "CPU —" : $"CPU {s.CpuUsage:0}%");
        if ((metrics & MonitorMetric.GpuUsage) != 0)
            parts.Add(double.IsNaN(s.GpuUsage) ? "GPU —" : $"GPU {s.GpuUsage:0}%");
        if ((metrics & MonitorMetric.Memory) != 0)
            parts.Add(double.IsNaN(s.MemPercent) ? "内存 —" : $"内存 {s.MemPercent:0}%");
        refs.Summary.Text = parts.Count > 0 ? string.Join(" · ", parts) : "监控中";
    }

    /// <summary>小黄鸭磁贴的可刷新元素引用（安装/运行状态变化时只改文字与圆点，不重建磁贴）</summary>
    public sealed class LosslessTileRefs
    {
        public Border Tile = null!;               // 磁贴外壳
        public Microsoft.UI.Xaml.Shapes.Ellipse Dot = null!; // 状态圆点
        public TextBlock Status = null!;          // 安装/运行状态文字
        public TextBlock Summary = null!;         // 操作摘要（长/大尺寸才有）
        public UIElement? SummaryKeycap;          // A 微键帽
        public UIElement? EditKeycap;             // 未安装时的 R3 微键帽
        public ContentControl Icon = null!;       // 引擎图标容器（切引擎时换内容）
        public TextBlock? Title;                  // 标题（长/大尺寸才有）
        public double IconSize;                   // 当前图标尺寸
        public Func<double, FrameworkElement>? DuckFactory; // LSFG 默认图标绘制器
        internal bool ShowsOptiScalerIcon;
        internal bool ShowsFrayxelIcon;
    }

    /// <summary>
    /// 构建小黄鸭联动小组件磁贴：外壳与普通磁贴一致，内容按尺寸分档——
    /// 小(1×1)=图标+状态；长(2×1)=图标+名称+状态；大(2×2)=图标+名称+状态+操作摘要。
    /// 状态与摘要由 FillLosslessState 写入。
    /// </summary>
    public static (Border Tile, LosslessTileRefs Refs) BuildLosslessTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);
        FrameworkElement Duck(double size) => (FrameworkElement)WidgetIcons.Create(WidgetKind.LosslessScaling, size, glyphBrush);

        var refs = new LosslessTileRefs();

        ContentControl IconHost(double size)
        {
            var host = new ContentControl
            {
                Content = Duck(size),
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            refs.Icon = host;
            refs.IconSize = size;
            refs.DuckFactory = Duck;
            return host;
        }

        Grid StatusRow(LosslessTileRefs refs, double fontSize)
        {
            var host = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
            var stack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            refs.Dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = TileInk(darkInk, 0x66),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            refs.Status = new TextBlock
            {
                Text = "未安装",
                FontSize = fontSize,
                Opacity = 0.85,
                Foreground = ink,
                IsHitTestVisible = false
            };
            stack.Children.Add(refs.Dot);
            stack.Children.Add(refs.Status);
            host.Children.Add(stack);
            return host;
        }

        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
            var stack = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(IconHost(34));
            stack.Children.Add(StatusRow(refs, 10));
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(IconHost(42));
            var col = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            refs.Title = new TextBlock
            {
                Text = EngineTitle(item),
                FontSize = 15.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(68, width - 84),
                IsHitTestVisible = false
            };
            col.Children.Add(refs.Title);
            var statusRow = StatusRow(refs, 12);
            statusRow.HorizontalAlignment = HorizontalAlignment.Left;
            col.Children.Add(statusRow);
            row.Children.Add(col);
            grid.Children.Add(row);
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
        }
        else
        {
            var stack = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(IconHost(54));
            refs.Title = new TextBlock
            {
                Text = EngineTitle(item),
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            };
            stack.Children.Add(refs.Title);
            stack.Children.Add(StatusRow(refs, 13));
            refs.Summary = new TextBlock
            {
                Text = "一键补帧",
                FontSize = 11.5,
                Opacity = 0.78,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(60, width - 48),
                IsHitTestVisible = false
            };
            refs.SummaryKeycap = BuildTileKeycap("A", 13, ink);
            refs.EditKeycap = BuildTileKeycap("R3", 13, ink);
            refs.EditKeycap.Visibility = Visibility.Collapsed;
            var hintRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            hintRow.Children.Add(refs.SummaryKeycap);
            hintRow.Children.Add(refs.EditKeycap);
            hintRow.Children.Add(refs.Summary);
            stack.Children.Add(hintRow);
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        refs.Tile = tile;
        return (tile, refs);
    }

    private static string EngineTitle(LaunchItem item)
    {
        var isFrayxel = LosslessScalingService.UsesFrayxel(item);
        if (string.IsNullOrWhiteSpace(item.Name) || string.Equals(item.Name.Trim(), "小黄鸭", StringComparison.Ordinal))
            return isFrayxel ? "Frayxel" : "小黄鸭";
        return item.Name;
    }

    private static FrameworkElement BuildFrayxelTileIcon(double size) => new Image
    {
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        IsHitTestVisible = false,
        Source = new Microsoft.UI.Xaml.Media.Imaging.SvgImageSource(new Uri("ms-appx:///Assets/Frayxel.svg"))
    };

    /// <summary>把安装/运行状态、插帧状态与操作摘要写入磁贴引用</summary>
    public static void FillLosslessState(LosslessTileRefs refs, LaunchItem item)
    {
        var isFrayxel = LosslessScalingService.UsesFrayxel(item);
        var installed = LosslessScalingService.IsInstalled(item);
        var running = installed && (isFrayxel ? LosslessScalingService.IsFrayxelRunning : LosslessScalingService.IsRunning);
        var scaling = running && (isFrayxel ? LosslessScalingService.IsFrayxelScaling : LosslessScalingService.IsLsfgScaling);

        if (refs.Icon is not null)
        {
            if (isFrayxel && !refs.ShowsFrayxelIcon)
            {
                refs.Icon.Content = BuildFrayxelTileIcon(refs.IconSize);
                refs.ShowsFrayxelIcon = true;
                refs.ShowsOptiScalerIcon = false;
            }
            else if (!isFrayxel && (refs.ShowsFrayxelIcon || refs.ShowsOptiScalerIcon) && refs.DuckFactory is not null)
            {
                refs.Icon.Content = refs.DuckFactory(refs.IconSize);
                refs.ShowsFrayxelIcon = false;
                refs.ShowsOptiScalerIcon = false;
            }
        }
        if (refs.Title is not null) refs.Title.Text = EngineTitle(item);

        refs.Dot.Fill = SignalInk(refs.Tile,
            !installed ? Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)   // 灰白：未安装/缺失
            : scaling ? Windows.UI.Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A)     // 绿：插帧中
            : running ? Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF)     // 蓝：运行中/等待游戏
            : isFrayxel ? Windows.UI.Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)   // 天蓝：Frayxel 内置就绪
            : Windows.UI.Color.FromArgb(0xFF, 0xF5, 0xC5, 0x42));             // 黄：小黄鸭已安装未运行
        refs.Status.Text = isFrayxel
            ? (!installed ? "运行时缺失" : scaling ? "Frayxel 插帧中" : running ? "Frayxel 暂停" : "Frayxel 就绪")
            : (!installed ? "未安装" : scaling ? "插帧中" : running ? "运行中" : "未运行");

        if (refs.Summary.Visibility == Visibility.Collapsed) return;
        if (refs.SummaryKeycap is not null) refs.SummaryKeycap.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        if (refs.EditKeycap is not null) refs.EditKeycap.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        refs.Summary.Text = !installed
            ? (isFrayxel ? "内置运行时缺失" : "编辑 · 指定程序")
            : (isFrayxel ? running : scaling) ? "关闭插帧"
            : "开启插帧";
    }

    /// <summary>屏幕翻译磁贴的可刷新元素引用（开关状态变化时只改文字/状态点，不重建磁贴）</summary>
    public sealed class TranslateTileRefs
    {
        public Border Tile = null!;
        public Microsoft.UI.Xaml.Shapes.Ellipse Dot = null!;
        public TextBlock Status = null!;
        public TextBlock Summary = null!;
    }

    /// <summary>屏幕翻译专属双语「文/A」矢量图标（由 WidgetIcons 统一提供）。</summary>
    private static UIElement ScreenTranslateIcon(double size, Brush brush) =>
        WidgetIcons.Create(WidgetKind.ScreenTranslate, size, brush);

    /// <summary>构建屏幕翻译小组件磁贴：小=图标+状态，长=图标+名称+状态，大=再加操作摘要</summary>
    public static (Border Tile, TranslateTileRefs Refs) BuildScreenTranslateTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);
        var label = string.IsNullOrWhiteSpace(item.Name) ? "屏幕翻译" : item.Name;
        var refs = new TranslateTileRefs();

        Grid StatusRow(double fontSize)
        {
            var stack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            refs.Dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = TileInk(darkInk, 0x66),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            refs.Status = new TextBlock
            {
                Text = "已关闭",
                FontSize = fontSize,
                Opacity = 0.85,
                Foreground = ink,
                IsHitTestVisible = false
            };
            stack.Children.Add(refs.Dot);
            stack.Children.Add(refs.Status);
            var host = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
            host.Children.Add(stack);
            return host;
        }

        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            var stack = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(ScreenTranslateIcon(26, glyphBrush));
            stack.Children.Add(StatusRow(10));
            grid.Children.Add(stack);
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
        }
        else if (item.Size == TileSize.Wide)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(ScreenTranslateIcon(32, glyphBrush));
            var col = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(68, width - 76),
                IsHitTestVisible = false
            });
            var statusRow = StatusRow(12);
            statusRow.HorizontalAlignment = HorizontalAlignment.Left;
            col.Children.Add(statusRow);
            row.Children.Add(col);
            grid.Children.Add(row);
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
        }
        else
        {
            var stack = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(ScreenTranslateIcon(40, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            });
            stack.Children.Add(StatusRow(13));
            refs.Summary = new TextBlock
            {
                Text = "开启翻译",
                FontSize = 11.5,
                Opacity = 0.78,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(60, width - 48),
                IsHitTestVisible = false
            };
            var hintRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            hintRow.Children.Add(BuildTileKeycap("A", 13, ink));
            hintRow.Children.Add(refs.Summary);
            stack.Children.Add(hintRow);
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>把"翻译中/已关闭"与目标语言写入屏幕翻译磁贴</summary>
    public static void FillScreenTranslateState(TranslateTileRefs refs, LaunchItem item)
    {
        var on = ScreenTranslateService.IsRunning;
        refs.Dot.Fill = SignalInk(refs.Tile, on
            ? Windows.UI.Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A)   // 绿：翻译中
            : Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)); // 灰白：已关闭
        refs.Status.Text = on ? "翻译中" : "已关闭";

        if (refs.Summary.Visibility == Visibility.Collapsed) return;
        var target = item.TranslateTarget switch { "en" => "英文", "ja" => "日文", _ => "中文" };
        refs.Summary.Text = on ? $"关闭翻译 · 译为{target}" : $"开启翻译 · 译为{target}";
    }

    /// <summary>前台应用监测磁贴的可刷新元素引用（前台应用或冻结状态变化时只改内容，不重建磁贴）</summary>
    public sealed class ForegroundTileRefs
    {
        public Border Tile = null!;         // 磁贴外壳
        public Image Icon = null!;          // 前台应用图标（有缓存图标时显示）
        public UIElement Fallback = null!;  // 无图标时的专属矢量图标
        public TextBlock Name = null!;      // 进程名
        public TextBlock State = null!;     // 状态（运行中/已冻结/未检测到）
        public TextBlock Title = null!;     // 窗口标题（仅大磁贴显示）
    }

    /// <summary>
    /// 构建前台应用监测小组件磁贴：外壳（圆角/描边/填充/透明度/立体边缘）与普通磁贴完全一致，内容按尺寸分档——
    /// 小(1×1)=图标+状态；长(2×1)=图标 + 进程名 + 状态；大(2×2)=图标 + 进程名 + 窗口标题 + 状态 + 按键提示。
    /// 内容由 FillForegroundTile 按当前前台应用写入。
    /// </summary>
    public static (Border Tile, ForegroundTileRefs Refs) BuildForegroundTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var fallbackSize = item.Size == TileSize.Small ? 26.0 : item.Size == TileSize.Wide ? 32.0 : 40.0;
        var refs = new ForegroundTileRefs
        {
            Icon = new Image { IsHitTestVisible = false },
            Fallback = WidgetIcons.Create(WidgetKind.Foreground, fallbackSize, TileGlyphInk(darkInk, accent, noColor)),
            Name = new TextBlock
            {
                FontSize = 16,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            },
            State = new TextBlock
            {
                FontSize = 12,
                Opacity = 0.85,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            },
            Title = new TextBlock
            {
                FontSize = 12,
                Opacity = 0.8,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            }
        };

        // 图标层：图片与占位图标叠放，由 FillForegroundTile 切换可见性
        var iconHost = new Grid();
        iconHost.Children.Add(refs.Icon);
        iconHost.Children.Add(refs.Fallback);

        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            // 小：图标 + 状态（进程名放不下）
            refs.Icon.Width = refs.Icon.Height = 40;
            refs.Name.Visibility = Visibility.Collapsed;
            refs.Title.Visibility = Visibility.Collapsed;
            refs.State.FontSize = 11;
            refs.State.HorizontalAlignment = HorizontalAlignment.Center;

            var stack = new StackPanel
            {
                Spacing = 3,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(iconHost);
            stack.Children.Add(refs.State);
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            // 长：左图标 + 右（进程名 + 状态）
            refs.Icon.Width = refs.Icon.Height = 34;
            refs.Name.MaxWidth = width - 96;
            refs.State.MaxWidth = width - 96;
            refs.Title.Visibility = Visibility.Collapsed;

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var col = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(refs.Name);
            col.Children.Add(refs.State);
            row.Children.Add(iconHost);
            row.Children.Add(col);
            grid.Children.Add(row);
        }
        else
        {
            // 大：居中竖排，图标 + 进程名 + 窗口标题 + 状态 + 提示
            refs.Icon.Width = refs.Icon.Height = 44;
            refs.Name.FontSize = 18;
            refs.State.FontSize = 13;
            refs.Name.HorizontalAlignment = HorizontalAlignment.Center;
            refs.State.HorizontalAlignment = HorizontalAlignment.Center;
            refs.Title.HorizontalAlignment = HorizontalAlignment.Center;
            refs.Name.MaxWidth = width - 28;
            refs.State.MaxWidth = width - 28;
            refs.Title.MaxWidth = width - 28;

            var stack = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(iconHost);
            stack.Children.Add(refs.Name);
            stack.Children.Add(refs.Title);
            stack.Children.Add(refs.State);
            stack.Children.Add(BuildTileKeyHints(ink, 11.5, 13, ("A", "冻结/解冻"), ("Y", "结束")));
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>把当前前台应用写入磁贴引用：进程名 + 窗口标题 + 运行/冻结状态 + 应用图标（无缓存图标时显示占位字形）</summary>
    public static void FillForegroundTile(ForegroundTileRefs refs)
    {
        var app = ForegroundWatcherService.Current;
        if (app is null)
        {
            refs.Name.Text = "未检测到应用";
            refs.Title.Text = "";
            refs.State.Text = "暂无前台应用";
            refs.Icon.Source = null;
            refs.Icon.Visibility = Visibility.Collapsed;
            refs.Fallback.Visibility = Visibility.Visible;
            return;
        }

        refs.Name.Text = app.ProcessName + ".exe";
        refs.Title.Text = app.Title;
        refs.State.Text = ForegroundWatcherService.IsFrozen ? "已冻结" : "运行中";

        var iconPath = app.ExePath is null ? null : IconExtractService.CachedIconPath(app.ExePath);
        if (iconPath is not null)
        {
            try
            {
                refs.Icon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(iconPath));
                refs.Icon.Visibility = Visibility.Visible;
                refs.Fallback.Visibility = Visibility.Collapsed;
                return;
            }
            catch { }
        }
        refs.Icon.Source = null;
        refs.Icon.Visibility = Visibility.Collapsed;
        refs.Fallback.Visibility = Visibility.Visible;
    }

    /// <summary>系统小组件磁贴的可刷新元素引用（右摇杆切换面板项 / 音量亮度射频变化时只改内容，不重建磁贴）</summary>
    public sealed class SystemTileRefs
    {
        public Border Tile = null!;       // 磁贴外壳
        public FontIcon Icon = null!;     // 当前面板项图标
        public TextBlock Name = null!;    // 面板项名称（Win 设置 / 音量 / 亮度 …）
        public TextBlock Reading = null!; // 当前读数（百分比 / 已开启 / 按 A 打开）
        public TextBlock Hint = null!;    // 按键提示（当前尺寸不显示，保留引用）
        public Grid SlideRow = null!;     // 内容整体（切换面板项时左右滑动 + 淡入的动画载体）
    }

    /// <summary>
    /// 构建系统小组件磁贴：固定"长"尺寸（2×1），左图标 + 右（名称 + 读数）。
    /// 内容装在一个可整体平移的容器里，切换面板项时由 MainPage 播左右滑入动画。
    /// 内容由 FillSystemTile 按当前面板项写入。
    /// </summary>
    public static (Border Tile, SystemTileRefs Refs) BuildSystemTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor,
        bool inDrawer = false, bool drawerLightSurface = false)
    {
        var (background, darkInk) = inDrawer
            ? DrawerTileLook(accent, noColor, drawerLightSurface)
            : TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var refs = new SystemTileRefs
        {
            Icon = new FontIcon { Glyph = "\uE713", FontSize = 30, Foreground = TileGlyphInk(darkInk, accent, noColor), IsHitTestVisible = false },
            Name = new TextBlock
            {
                FontSize = 16,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            },
            Reading = new TextBlock
            {
                FontSize = 12,
                Opacity = 0.85,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            },
            Hint = new TextBlock
            {
                Text = "←→:切换 · A:开关 · LB/RB:调整",
                FontSize = 12,
                Opacity = 0.75,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsHitTestVisible = false
            }
        };

        var grid = new Grid();
        // 长：左图标 + 右（名称 + 读数）
        refs.Icon.FontSize = 30;
        refs.Name.MaxWidth = width - 96;
        refs.Reading.MaxWidth = width - 96;
        refs.Hint.Visibility = Visibility.Collapsed;

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var col = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(refs.Name);
        col.Children.Add(refs.Reading);
        row.Children.Add(refs.Icon);
        row.Children.Add(col);

        // 切换动画载体：整体平移 + 淡入（不直接动磁贴本身，免得和按压/拖动反馈的变换打架）
        var slide = new Grid
        {
            RenderTransform = new TranslateTransform(),
            IsHitTestVisible = false
        };
        slide.Children.Add(row);
        refs.SlideRow = slide;
        grid.Children.Add(slide);

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent, inDrawer: inDrawer);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>把系统小组件当前停留的面板项写入磁贴引用：图标 + 名称 + 读数（音量/亮度百分比、射频开关或连接状态）</summary>
    public static void FillSystemTile(SystemTileRefs refs, LaunchItem item)
    {
        // 编辑里可能把当前项去掉了：回落到第一个启用项，避免磁贴停在不可切换的项上
        var panel = SystemPanelService.FromOption(
            SystemPanelService.NormalizeOption(item.SystemOptionMask, item.SystemOption));
        refs.Icon.Glyph = SystemPanelService.Glyph(panel);
        refs.Name.Text = SystemPanelService.Label(panel);
        refs.Reading.Text = SystemPanelService.Reading(panel);
    }

    // ==================== 性能控制 ====================

    /// <summary>性能磁贴上的快捷项（磁贴一次显示一项，右摇杆←→在已开启项间切换）</summary>
    public enum PerformanceQuickItem
    {
        /// <summary>电源模式（LB/RB 选择档位）</summary>
        PowerMode = 0,
        /// <summary>全局锁帧（LB/RB 按 5 帧步进调整）</summary>
        FrameLimit = 1,
        /// <summary>功耗控制（LB/RB 按 1W 调整持续功耗，其余两项自动跟随）</summary>
        PowerLimit = 2,
        /// <summary>CPU 频率（LB/RB 按 100MHz 调整最高频率）</summary>
        CpuFrequency = 3,
        /// <summary>CPU 睿频（LB/RB 切换开关）</summary>
        CpuBoost = 4
    }

    /// <summary>该磁贴已开启的快捷项（固定顺序：电源模式 → 全局锁帧 → 功耗控制 → CPU 频率 → CPU 睿频）；都没开启时为空</summary>
    public static PerformanceQuickItem[] EnabledQuickItems(LaunchItem item)
    {
        var list = new List<PerformanceQuickItem>(5);
        if (item.PerformancePowerMode) list.Add(PerformanceQuickItem.PowerMode);
        if (item.PerformanceFrameLimit) list.Add(PerformanceQuickItem.FrameLimit);
        if (item.PerformancePowerLimit) list.Add(PerformanceQuickItem.PowerLimit);
        if (item.PerformanceCpuFrequency) list.Add(PerformanceQuickItem.CpuFrequency);
        if (item.PerformanceCpuBoost) list.Add(PerformanceQuickItem.CpuBoost);
        return [.. list];
    }

    /// <summary>磁贴当前显示的快捷项：记录项已关闭时回落到第一个启用项；都未开启时按电源模式只读展示</summary>
    public static PerformanceQuickItem CurrentQuickItem(LaunchItem item)
    {
        var enabled = EnabledQuickItems(item);
        if (enabled.Length == 0) return PerformanceQuickItem.PowerMode;
        var option = (PerformanceQuickItem)item.PerformanceOption;
        return enabled.Contains(option) ? option : enabled[0];
    }

    /// <summary>性能控制磁贴的可刷新元素引用（右摇杆切换查看项 / 读数变化时只改内容，不重建磁贴）</summary>
    public sealed class PerformanceTileRefs
    {
        public Border Tile = null!;       // 磁贴外壳
        public FontIcon Icon = null!;     // 当前查看项图标
        public TextBlock Name = null!;    // 查看项名称（电源模式 / 全局锁帧）
        public TextBlock Reading = null!; // 当前读数（档位名 / 锁帧 FPS）
        /// <summary>右上角供电状态胶囊（AC=绿 / DC=橙）</summary>
        public Border PowerBadge = null!;
        /// <summary>右上角供电状态文字（AC 插电 / DC 电池）</summary>
        public TextBlock PowerSource = null!;
        public Grid SlideRow = null!;     // 内容整体（切换查看项时左右滑动 + 淡入的动画载体）
        public TextBlock Hint = null!;    // 底部状态（当前生效 / 待应用）
        public UIElement? HintKeycap;     // 底部 A 键帽（仅按 A 启用/接管时显示）
        public Microsoft.UI.Xaml.Shapes.Path ModeIcon = null!; // 当前快捷项的图形
        /// <summary>限帧后端的品牌标识（NVIDIA / AMD / intel / RTSS），与 ModeIcon 互斥显示</summary>
        public TextBlock Brand = null!;
        /// <summary>电源模式待应用档位（0=最佳能效 1=平衡 2=最佳性能；-1=未选择）</summary>
        public int PendingPower = -1;
        /// <summary>全局锁帧待应用值（FPS；-1=未选择）</summary>
        public int PendingFrame = -1;
        /// <summary>持续功耗待应用值（W；-1=未选择）</summary>
        public int PendingPowerLimit = -1;
        /// <summary>CPU 最高频率待应用值（MHz；-1=未选择，0=不限制）</summary>
        public int PendingCpuMhz = -1;
        /// <summary>CPU 睿频待应用状态（-1=未选择，0=关闭，2=开启）</summary>
        public int PendingBoost = -1;
        /// <summary>睿频开关胶囊（仅睿频快捷项显示，代替数值读数）</summary>
        public Border BoostPill = null!;
        public Border BoostDot = null!;
    }

    /// <summary>三档电源模式的显示文案、强调色与图形（与性能面板卡片一致：叶片/滑杆/闪电）</summary>
    private static readonly (string Label, Windows.UI.Color Color, string Data, bool Stroke)[] PerfPowerModes =
    [
        ("最佳能效", Windows.UI.Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A),
            "M20,4 C10.5,4 4.5,9.5 4.5,16.5 C4.5,17.7 4.7,18.7 5,19.5 C12.2,19.5 20,14 20,4 Z", false),
        ("平衡", Windows.UI.Color.FromArgb(0xFF, 0x7A, 0xB8, 0xFF),
            "M3.5,8.5 H20.5 M3.5,15.5 H20.5 " +
            "M9,6.2 A2.3,2.3 0 1,1 9,10.8 A2.3,2.3 0 1,1 9,6.2 Z " +
            "M15,13.2 A2.3,2.3 0 1,1 15,17.8 A2.3,2.3 0 1,1 15,13.2 Z", true),
        ("最佳性能", Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB3, 0x66),
            "M13.4,2 L5.6,13.4 H11.2 L10.4,21.8 L18.2,10.4 H12.6 Z", false)
    ];

    /// <summary>
    /// 构建性能控制小组件磁贴：固定"大"尺寸（2×2），垂直展示标题、大读数与底部设置提示。
    /// 内容装在一个可整体平移的容器里，切换查看项时由 MainPage 播左右滑入动画。
    /// 内容由 FillPerformanceTile 按当前查看项写入。
    /// </summary>
    public static (Border Tile, PerformanceTileRefs Refs) BuildPerformanceTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor,
        bool inDrawer = false, bool drawerLightSurface = false)
    {
        var (background, darkInk) = inDrawer
            ? DrawerTileLook(accent, noColor, drawerLightSurface)
            : TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var refs = new PerformanceTileRefs
        {
            Icon = new FontIcon
            {
                Glyph = "\uE850",
                FontSize = 20,
                Foreground = ink,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed // 标题只留文字
            },
            Name = new TextBlock
            {
                FontSize = 17,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            },
            Reading = new TextBlock
            {
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -30, 0, 0),
                IsHitTestVisible = false
            }
        };

        var grid = new Grid { Padding = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // 固定宽度 + 居中对齐：文字与数值（不同字号）切换时始终在同一位置水平居中
        refs.Reading.Width = width - 32;

        // 右上角供电状态：AC=插电，DC=电池
        refs.PowerSource = new TextBlock
        {
            FontSize = 9,
            Opacity = 0.8,
            Foreground = ink,
            IsHitTestVisible = false
        };
        var sourceBadge = new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x35, 0xFF, 0xFF, 0xFF)),
            Padding = new Thickness(4, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = refs.PowerSource,
            IsHitTestVisible = false
        };
        refs.PowerBadge = sourceBadge;
        var titleRow = new Grid { Margin = new Thickness(-10, -12, -10, 0), ColumnSpacing = 8 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        refs.Name.HorizontalAlignment = HorizontalAlignment.Left;
        refs.Name.VerticalAlignment = VerticalAlignment.Center;
        titleRow.Children.Add(refs.Name);
        Grid.SetColumn(sourceBadge, 1);
        titleRow.Children.Add(sourceBadge);

        // 标题固定不动；只有下方档位内容在 LB/RB 切换时左右滑动
        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(titleRow);

        var slide = new Grid
        {
            RenderTransform = new TranslateTransform(),
            IsHitTestVisible = false
        };
        refs.ModeIcon = new Microsoft.UI.Xaml.Shapes.Path
        {
            Width = 34,
            Height = 34,
            Margin = new Thickness(0),
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        refs.Brand = new TextBlock
        {
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = ink,
            CharacterSpacing = 20,
            Margin = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        // 图标槽：固定 44 高，ModeIcon 与品牌文字都在这里居中；切换查看项/读数变化时图标不再上下串位
        var iconSlot = new Grid { Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
        iconSlot.Children.Add(refs.ModeIcon);
        iconSlot.Children.Add(refs.Brand);

        refs.BoostDot = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            Background = ink,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(3, 0, 0, 0)
        };
        refs.BoostPill = new Border
        {
            Width = 48,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            Child = refs.BoostDot,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        // 数值槽：固定 44 高；读数与睿频胶囊二选一，同一槽位
        var valueSlot = new Grid { Height = 44 };
        valueSlot.Children.Add(refs.Reading);
        valueSlot.Children.Add(refs.BoostPill);
        // 固定三段：图标在上方剩余空间内居中，数值固定在下方 44 高槽位；
        // 数值变化只改文字，不参与测量，因此图标与数值的位置不会移动。
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(iconSlot);
        Grid.SetRow(valueSlot, 1);
        body.Children.Add(valueSlot);
        slide.Children.Add(body);
        Grid.SetRow(slide, 1);
        content.Children.Add(slide);
        refs.SlideRow = slide;
        grid.Children.Add(content);

        var hint = new TextBlock
        {
            Text = "",
            FontSize = 12,
            Opacity = 0.78,
            Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MaxLines = 1,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = Math.Max(60, width - 52),
            IsHitTestVisible = false
        };
        var hintKeycap = BuildTileKeycap("A", 12.5, ink);
        hintKeycap.Visibility = Visibility.Collapsed;
        refs.Hint = hint;
        refs.HintKeycap = hintKeycap;
        var hintRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Height = 18,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        hintRow.Children.Add(hintKeycap);
        hintRow.Children.Add(hint);
        Grid.SetRow(hintRow, 1);
        grid.Children.Add(hintRow);

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent, inDrawer: inDrawer);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>全局锁帧图形：仪表盘弧 + 指针 + 圆心（描边线条，与电源模式三档图形同风格）</summary>
    private static readonly string PerfFrameIconData =
        "M3.6,17.4 A8.6,8.6 0 1,1 20.4,17.4 M12,16.4 L16.4,9.8 " +
        "M12,14.9 A1.7,1.7 0 1,1 12,18.3 A1.7,1.7 0 1,1 12,14.9 Z";

    /// <summary>CPU 频率图形：芯片外框 + 内核 + 引脚（描边线条）</summary>
    private static readonly string PerfCpuIconData =
        "M7,7 H17 V17 H7 Z M10,10 H14 V14 H10 Z " +
        "M10,3.6 V7 M14,3.6 V7 M10,17 V20.4 M14,17 V20.4 " +
        "M3.6,10 H7 M3.6,14 H7 M17,10 H20.4 M17,14 H20.4";

    /// <summary>CPU 睿频图形：闪电（描边线条）</summary>
    private static readonly string PerfBoostIconData =
        "M13.6,2.4 L5.9,13.4 H11.2 L10.4,21.6 L18.1,10.6 H12.8 Z";

    /// <summary>把当前快捷项写入性能控制磁贴：开启快捷项时显示待应用值，否则只显示当前生效值</summary>
    public static void FillPerformanceTile(PerformanceTileRefs refs, LaunchItem item)
    {
        var quick = CurrentQuickItem(item);
        // 右上角供电状态随插拔即时更新：AC=插电（绿），DC=电池（橙）
        var onAc = PowerProfileService.OnAc;
        var sourceColor = onAc
            ? Windows.UI.Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A)
            : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB3, 0x66);
        refs.PowerSource.Text = onAc ? "AC" : "DC";
        refs.PowerSource.Foreground = SignalInk(refs.Tile, sourceColor);
        refs.PowerBadge.BorderBrush = new SolidColorBrush(
            Windows.UI.Color.FromArgb(0x66, sourceColor.R, sourceColor.G, sourceColor.B));
        refs.PowerBadge.Background = new SolidColorBrush(
            Windows.UI.Color.FromArgb(0x1F, sourceColor.R, sourceColor.G, sourceColor.B));
        refs.Reading.Visibility = Visibility.Visible;
        refs.BoostPill.Visibility = Visibility.Collapsed;
        // 图标与数值都由固定槽位居中排布，不在此处做位移
        refs.ModeIcon.Width = 34;
        refs.ModeIcon.Height = 34;
        if (quick == PerformanceQuickItem.CpuBoost && item.PerformanceCpuBoost)
        {
            FillCpuBoostTile(refs);
            return;
        }
        if (quick == PerformanceQuickItem.CpuFrequency && item.PerformanceCpuFrequency)
        {
            FillCpuFrequencyTile(refs);
            return;
        }
        if (quick == PerformanceQuickItem.PowerLimit && item.PerformancePowerLimit)
        {
            FillPowerLimitTile(refs);
            return;
        }
        if (quick == PerformanceQuickItem.FrameLimit && item.PerformanceFrameLimit)
        {
            FillFrameLimitTile(refs);
            return;
        }

        refs.Icon.Glyph = "\uE850"; // 电池（电源模式）
        refs.Name.Text = "电源模式";

        var power = PerformanceService.Cached;
        var applied = power.Available ? (int)power.Level : -1;
        if (!item.PerformancePowerMode)
        {
            // 未开启快捷项：磁贴只显示当前模式，不带图形
            refs.ModeIcon.Visibility = Visibility.Collapsed;
            refs.Brand.Visibility = Visibility.Collapsed;
            refs.Reading.Text = power.Available ? power.Display : "—";
            if (refs.HintKeycap is not null) refs.HintKeycap.Visibility = Visibility.Collapsed;
            refs.Hint.Text = "";
            return;
        }

        // 已开启：大号图形 + 档位名；待应用档位与当前生效档位在底部标注
        var selected = refs.PendingPower >= 0 ? refs.PendingPower : applied;
        if (selected < 0) selected = 1;
        var (label, color, data, stroke) = PerfPowerModes[selected];
        var brush = SignalInk(refs.Tile, color);
        refs.ModeIcon.Visibility = Visibility.Visible;
        refs.ModeIcon.Opacity = 1;
        refs.Brand.Visibility = Visibility.Collapsed;
        refs.ModeIcon.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), data);
        refs.ModeIcon.Fill = brush;
        refs.ModeIcon.Stroke = stroke ? brush : null;
        refs.ModeIcon.StrokeThickness = stroke ? 1.8 : 0;
        refs.Reading.Text = label;
        SetQuickHint(refs, selected == applied);
    }

    /// <summary>功耗控制的转速表图标：表盘弧线 + 三根刻度 + 指针 + 中心轴（线条圆头）</summary>
    private const string PerfThrottleIconData =
        "M3.4,15 A8.6,8.6 0 0 1 20.6,15 " +
        "M12,6.4 V8.6 M5.9,8.9 L7.8,10.8 M18.1,8.9 L16.2,10.8 " +
        "M12,15 L17,10.5 " +
        "M12,13.4 A1.6,1.6 0 1,1 12,16.6 A1.6,1.6 0 1,1 12,13.4 Z";

    private static void FillPowerLimitTile(PerformanceTileRefs refs)
    {
        refs.Icon.Glyph = "\uE9D9"; // 速度表（功耗控制）
        refs.Name.Text = "功耗控制";
        refs.Brand.Visibility = Visibility.Collapsed;
        refs.ModeIcon.Visibility = Visibility.Visible;
        refs.ModeIcon.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), PerfThrottleIconData);
        var brush = SignalInk(refs.Tile, Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB3, 0x66));
        refs.ModeIcon.Fill = null;
        refs.ModeIcon.Stroke = brush;
        refs.ModeIcon.StrokeThickness = 2.2;
        refs.ModeIcon.StrokeStartLineCap = PenLineCap.Round;
        refs.ModeIcon.StrokeEndLineCap = PenLineCap.Round;
        refs.ModeIcon.StrokeLineJoin = PenLineJoin.Round;

        var state = CpuPowerService.Cached;
        var saved = SettingsService.Current.CpuPowerPl1;
        refs.Reading.Inlines.Clear();
        if (!state.Enabled)
        {
            // 设置里已保存过功耗目标（登录任务会静默写回）时，磁贴显示保存值而不是"未启用"，
            // 否则会让人误以为设置没生效；此时按 A 只是接管实时调节。
            if (saved > 0)
            {
                refs.ModeIcon.Opacity = 0.85;
                refs.Reading.Inlines.Add(new Run
                {
                    Text = saved.ToString(),
                    FontSize = 28,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold
                });
                refs.Reading.Inlines.Add(new Run
                {
                    Text = " W",
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = TileInk(refs.Tile, 0xC0)
                });
                if (refs.HintKeycap is not null) refs.HintKeycap.Visibility = Visibility.Visible;
                refs.Hint.Text = "接管已保存功耗";
                refs.Hint.Foreground = SignalInk(refs.Tile, Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB3, 0x66));
                return;
            }
            // 尚未授权：磁贴提示按 A 启用（A 会拉起管理员授权助手）
            refs.ModeIcon.Opacity = 0.5;
            refs.Reading.Inlines.Add(new Run { Text = "未启用", FontSize = 20 });
            if (refs.HintKeycap is not null) refs.HintKeycap.Visibility = Visibility.Visible;
            refs.Hint.Text = "启用功耗控制";
            refs.Hint.Foreground = SignalInk(refs.Tile, Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB3, 0x66));
            return;
        }
        var writable = state.Supported && state.Limits.Length > 0 && state.Limits[0].Writable;
        if (!writable)
        {
            refs.ModeIcon.Opacity = 0.5;
            refs.Reading.Inlines.Add(new Run { Text = "不可用", FontSize = 20 });
            if (refs.HintKeycap is not null) refs.HintKeycap.Visibility = Visibility.Collapsed;
            refs.Hint.Text = "";
            return;
        }

        refs.ModeIcon.Opacity = 1;
        var applied = (int)Math.Round(state.Limits[0].Watts);
        var selected = refs.PendingPowerLimit >= 0 ? refs.PendingPowerLimit : applied;
        refs.Reading.Inlines.Add(new Run
        {
            Text = selected.ToString(),
            FontSize = 28,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold
        });
        refs.Reading.Inlines.Add(new Run
        {
            Text = " W",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = TileInk(refs.Tile, 0xC0)
        });
        SetQuickHint(refs, selected == applied);
    }

    /// <summary>限帧后端品牌标识（文字、品牌色、磁贴用字号）：NVIDIA / AMD / intel / RTSS；未知返回空文字
    /// （磁贴回退仪表图形，性能面板也不显示标识）</summary>
    public static (string Text, Windows.UI.Color Color, double Size) BackendBrand(string? backend) => backend switch
    {
        "NVIDIA 驱动" => ("NVIDIA", Windows.UI.Color.FromArgb(0xFF, 0x76, 0xB9, 0x00), 22.0),
        "AMD ADLX" => ("AMD", Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 28.0),
        "Intel IGCL" => ("intel", Windows.UI.Color.FromArgb(0xFF, 0x4C, 0x9E, 0xEA), 27.0),
        "RTSS" => ("RTSS", Windows.UI.Color.FromArgb(0xFF, 0xF5, 0xA6, 0x23), 25.0),
        _ => ("", Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 24.0)
    };

    /// <summary>全局锁帧磁贴：限帧后端品牌标识 + 当前/待应用 FPS</summary>
    private static void FillFrameLimitTile(PerformanceTileRefs refs)
    {
        refs.Icon.Glyph = "\uE916"; // 秒表（全局锁帧）
        refs.Name.Text = "全局锁帧";

        var state = FrameLimitService.Cached;
        if (!state.Supported)
        {
            refs.ModeIcon.Visibility = Visibility.Collapsed;
            refs.Brand.Visibility = Visibility.Collapsed;
            refs.Reading.Text = "不可用";
            if (refs.HintKeycap is not null) refs.HintKeycap.Visibility = Visibility.Collapsed;
            refs.Hint.Text = "";
            return;
        }

        // 标识随实际生效的限帧后端切换：NVIDIA / AMD / intel / RTSS（未知后端回退仪表图形）
        var (brand, brandColor, brandSize) = BackendBrand(state.Backend);
        if (brand.Length > 0)
        {
            refs.Brand.Text = brand;
            refs.Brand.Foreground = SignalInk(refs.Tile, brandColor);
            refs.Brand.FontSize = brandSize;
            refs.Brand.Visibility = Visibility.Visible;
            refs.ModeIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            refs.Brand.Visibility = Visibility.Collapsed;
            refs.ModeIcon.Visibility = Visibility.Visible;
            refs.ModeIcon.Opacity = 1;
            refs.ModeIcon.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), PerfFrameIconData);
            refs.ModeIcon.Fill = null;
            refs.ModeIcon.Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x7A, 0xD7, 0xFF));
            refs.ModeIcon.StrokeThickness = 1.8;
            refs.ModeIcon.StrokeStartLineCap = PenLineCap.Round;
            refs.ModeIcon.StrokeEndLineCap = PenLineCap.Round;
            refs.ModeIcon.StrokeLineJoin = PenLineJoin.Round;
        }

        var applied = state.Fps;
        var selected = refs.PendingFrame >= 0 ? refs.PendingFrame : applied;
        refs.Reading.Inlines.Clear();
        if (selected <= 0)
        {
            refs.Reading.Inlines.Add(new Run { Text = "关闭", FontSize = 20 });
        }
        else
        {
            // 数值大字，FPS 作单位小字（同一行基线对齐）
            refs.Reading.Inlines.Add(new Run
            {
                Text = selected.ToString(),
                FontSize = 28,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold
            });
            refs.Reading.Inlines.Add(new Run
            {
                Text = " FPS",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = TileInk(refs.Tile, 0xC0)
            });
        }
        SetQuickHint(refs, selected == applied);
    }

    /// <summary>CPU 频率磁贴：芯片图形 + 最高频率（0=不限制），LB/RB 按 100MHz 调整</summary>
    private static void FillCpuFrequencyTile(PerformanceTileRefs refs)
    {
        refs.Icon.Glyph = "\uE9D9";
        refs.Name.Text = "CPU 频率";
        refs.Brand.Visibility = Visibility.Collapsed;
        refs.ModeIcon.Visibility = Visibility.Visible;
        refs.ModeIcon.Opacity = 1;
        refs.ModeIcon.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), PerfCpuIconData);
        refs.ModeIcon.Fill = null;
        refs.ModeIcon.Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x7A, 0xD7, 0xFF));
        refs.ModeIcon.StrokeThickness = 1.8;
        refs.ModeIcon.StrokeStartLineCap = PenLineCap.Round;
        refs.ModeIcon.StrokeEndLineCap = PenLineCap.Round;
        refs.ModeIcon.StrokeLineJoin = PenLineJoin.Round;

        var cpu = PerformanceService.CachedCpu;
        refs.Reading.Inlines.Clear();
        if (!cpu.FrequencySupported)
        {
            refs.ModeIcon.Opacity = 0.5;
            refs.Reading.Inlines.Add(new Run { Text = "不可用", FontSize = 20 });
            if (refs.HintKeycap is not null) refs.HintKeycap.Visibility = Visibility.Collapsed;
            refs.Hint.Text = "";
            return;
        }

        var applied = cpu.MaxFrequencyMhz;
        var selected = refs.PendingCpuMhz >= 0 ? refs.PendingCpuMhz : applied;
        if (selected <= 0)
        {
            refs.Reading.Inlines.Add(new Run
            {
                Text = "不限制",
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold
            });
        }
        else
        {
            refs.Reading.Inlines.Add(new Run
            {
                Text = selected.ToString(),
                FontSize = 26,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold
            });
            refs.Reading.Inlines.Add(new Run
            {
                Text = " MHz",
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = TileInk(refs.Tile, 0xC0)
            });
        }
        SetQuickHint(refs, selected == applied);
    }

    /// <summary>CPU 睿频磁贴：向上箭头图形 + 开关胶囊（代替数值），LB/RB 切换</summary>
    private static void FillCpuBoostTile(PerformanceTileRefs refs)
    {
        refs.Icon.Glyph = "\uE9D9";
        refs.Name.Text = "CPU 睿频";
        refs.Brand.Visibility = Visibility.Collapsed;
        refs.ModeIcon.Visibility = Visibility.Visible;
        refs.ModeIcon.Width = 40;
        refs.ModeIcon.Height = 40;
        refs.ModeIcon.Opacity = 1;
        refs.ModeIcon.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), PerfBoostIconData);
        refs.ModeIcon.Fill = null;
        refs.ModeIcon.Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x6B, 0x5B));
        refs.ModeIcon.StrokeThickness = 2;
        refs.ModeIcon.StrokeStartLineCap = PenLineCap.Round;
        refs.ModeIcon.StrokeEndLineCap = PenLineCap.Round;
        refs.ModeIcon.StrokeLineJoin = PenLineJoin.Round;

        var cpu = PerformanceService.CachedCpu;
        refs.Reading.Visibility = Visibility.Collapsed;
        refs.BoostPill.Visibility = Visibility.Visible;

        if (!cpu.BoostSupported)
        {
            refs.ModeIcon.Opacity = 0.5;
            refs.BoostPill.Opacity = 0.4;
            refs.BoostPill.Background = TileInk(refs.Tile, 0x1F);
            refs.BoostDot.HorizontalAlignment = HorizontalAlignment.Left;
            refs.BoostDot.Margin = new Thickness(3, 0, 0, 0);
            if (refs.HintKeycap is not null) refs.HintKeycap.Visibility = Visibility.Collapsed;
            refs.Hint.Text = "";
            return;
        }

        refs.BoostPill.Opacity = 1;
        var appliedOn = cpu.BoostMode != 0;
        var selectedOn = refs.PendingBoost >= 0 ? refs.PendingBoost != 0 : appliedOn;
        refs.BoostPill.Background = new SolidColorBrush(selectedOn
            ? Windows.UI.Color.FromArgb(0xFF, 0x3F, 0xC0, 0x5B)
            : Windows.UI.Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        refs.BoostDot.HorizontalAlignment = selectedOn ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        refs.BoostDot.Margin = selectedOn ? new Thickness(0, 0, 3, 0) : new Thickness(3, 0, 0, 0);
        SetQuickHint(refs, selectedOn == appliedOn);
    }

    /// <summary>快捷项底部状态：当前生效 / 待应用</summary>
    private static void SetQuickHint(PerformanceTileRefs refs, bool applied)
    {
        if (refs.HintKeycap is not null) refs.HintKeycap.Visibility = Visibility.Collapsed;
        refs.Hint.Text = applied ? "当前生效" : "待应用";
        refs.Hint.Foreground = applied ? TileInk(refs.Tile, 0xB3) : SignalInk(refs.Tile, Color.FromArgb(255, 255, 179, 102));
    }

    // ==================== 小猫咪（简易代理）====================

    /// <summary>小猫咪磁贴的可刷新元素引用（连接状态或服务器变化时只改文字与圆点，不重建磁贴）</summary>
    public sealed class ProxyTileRefs
    {
        public Border Tile = null!;                          // 磁贴外壳
        public Microsoft.UI.Xaml.Shapes.Ellipse Dot = null!; // 连接状态圆点
        public TextBlock Status = null!;                     // 已连接/已断开
        public TextBlock Node = null!;                       // 当前服务器（长/大尺寸才有）
        public TextBlock Summary = null!;                    // 按键摘要（仅大尺寸）
    }

    /// <summary>小猫咪线条图标：统一由 WidgetIcons 提供</summary>
    private static UIElement MakeCatIcon(double size, Brush brush) =>
        WidgetIcons.Create(WidgetKind.Clash, size, brush);

    /// <summary>
    /// 构建小猫咪小组件磁贴：外壳与普通磁贴一致，内容按尺寸分档——
    /// 小(1×1)=图标+连接状态；长(2×1)=图标+名称+状态+服务器；大(2×2)=再加班按键摘要。
    /// 状态与服务器由 FillProxyTile 写入。
    /// </summary>
    public static (Border Tile, ProxyTileRefs Refs) BuildProxyTile(
        LaunchItem item, double width, double height, Windows.UI.Color accent, bool noColor)
    {
        var (background, darkInk) = TileLook(accent, noColor);
        var ink = TileInk(darkInk);
        var glyphBrush = TileGlyphInk(darkInk, accent, noColor);
        var label = string.IsNullOrWhiteSpace(item.Name) ? "Clash" : item.Name;

        var refs = new ProxyTileRefs();

        Grid StatusRow(double fontSize)
        {
            var host = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
            var stack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            refs.Dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = TileInk(darkInk, 0x66),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            refs.Status = new TextBlock
            {
                Text = "已断开",
                FontSize = fontSize,
                Opacity = 0.85,
                Foreground = ink,
                IsHitTestVisible = false
            };
            stack.Children.Add(refs.Dot);
            stack.Children.Add(refs.Status);
            host.Children.Add(stack);
            return host;
        }

        TextBlock NodeText(double fontSize, double maxWidth) => new()
        {
            Text = "服务器 —",
            FontSize = fontSize,
            Opacity = 0.7,
            Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = maxWidth,
            IsHitTestVisible = false
        };

        var grid = new Grid();
        if (item.Size == TileSize.Small)
        {
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
            var stack = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(MakeCatIcon(30, glyphBrush));
            stack.Children.Add(StatusRow(10));
            refs.Node = new TextBlock { Visibility = Visibility.Collapsed };
            grid.Children.Add(stack);
        }
        else if (item.Size == TileSize.Wide)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(MakeCatIcon(36, glyphBrush));
            var col = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(68, width - 80),
                IsHitTestVisible = false
            });
            var statusRow = StatusRow(12);
            statusRow.HorizontalAlignment = HorizontalAlignment.Left;
            col.Children.Add(statusRow);
            refs.Node = NodeText(11, Math.Max(68, width - 80));
            refs.Node.HorizontalAlignment = HorizontalAlignment.Left;
            col.Children.Add(refs.Node);
            row.Children.Add(col);
            grid.Children.Add(row);
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
        }
        else
        {
            var stack = new StackPanel
            {
                Spacing = 5,
                Margin = new Thickness(12, 10, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(MakeCatIcon(46, glyphBrush));
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 18,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = width - 28,
                IsHitTestVisible = false
            });
            stack.Children.Add(StatusRow(13));
            refs.Node = NodeText(12, width - 28);
            stack.Children.Add(refs.Node);
            refs.Summary = new TextBlock { Visibility = Visibility.Collapsed };
            stack.Children.Add(BuildTileKeyHints(ink, 11, 12.5, ("A", "连接"), ("Y", "最快")));
            grid.Children.Add(stack);
        }

        var tile = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = background,
            BorderBrush = new SolidColorBrush(TileBorderColorFor(noColor ? null : accent)),
            BorderThickness = new Thickness(TileBorderThickness),
            Child = grid
        };
        ApplyTileAppearance(tile, darkInk, accent);
        refs.Tile = tile;
        return (tile, refs);
    }

    /// <summary>把连接状态与当前节点写入磁贴引用</summary>
    public static void FillProxyTile(ProxyTileRefs refs, LaunchItem item)
    {
        var s = ProxyService.Current;

        refs.Dot.Fill = SignalInk(refs.Tile,
            s.Connected ? Windows.UI.Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A)      // 绿：已连接
            : s.Running ? Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF)       // 蓝：内核已启动未连代理
            : Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));                 // 灰白：未启动
        refs.Status.Text = s.Connected ? "已连接" : s.Running ? "已启动" : "未连接";

        if (refs.Node.Visibility != Visibility.Collapsed)
            refs.Node.Text = s.Running
                ? (s.Node.Length > 0 ? s.Node : "未选择节点")
                : string.IsNullOrWhiteSpace(item.ProxySubscription) ? "未配置订阅" : "待连接";
    }
}
