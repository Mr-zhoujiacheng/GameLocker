using GameLocker.Models;

namespace GameLocker.Services;

// AppSettings / OnboardingProfile 外部引用的最小测试占位，避免在纯逻辑单测中拉入整个 WinUI 渲染层。
public enum GameCoreMode { Auto, PerformanceFirst, EfficiencyFirst }
public enum BackupMode { Local, Cloud }

[Flags]
public enum GamepadButtons
{
    None = 0,
    LeftTrigger = 1 << 8,
    RightTrigger = 1 << 9,
    LeftShoulder = 1 << 10,
    RightShoulder = 1 << 11,
    LeftThumb = 1 << 12,
    RightThumb = 1 << 13,
    RightStickUp = 1 << 16,
    View = 1 << 17,
    Menu = 1 << 18
}

public readonly record struct KeyboardShortcut(int Key, int Mods);

internal sealed record KeyboardShortcuts(
    KeyboardShortcut Launcher,
    KeyboardShortcut GameLibrary,
    KeyboardShortcut Dock,
    KeyboardShortcut Fullscreen);

internal static class MsiClawButton
{
    internal static bool Supported => false;
}

internal static class HandheldButtonService
{
    internal const string MsiClawLeftId = "msi:claw-left";
    internal static bool IsMsiClawLeft(string id) => id == MsiClawLeftId;
    internal static bool IsMsiClawRight(string id) => id == "msi:claw-right";
}

internal static class LauncherAppearance
{
    internal const string LiquidGlassBackground = "#141923";
    internal const string MechaBackground = "#141821";
    internal const string WarmPaperBackground = "#F4EFE6";
    internal const string NightVoyageBackground = "#091322";
    internal const string SilverMistBackground = "#E5EEF8";
    internal const string BlackGoldBackground = "#0C0C0F";
    internal const string PixelArcadeBackground = "#191036";
    internal const string CyberpunkBackground = "#080C18";
    internal const string PopComicBackground = "#FAF3DF";
    internal const string RetroCrtBackground = "#040B06";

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
        _ => LiquidGlassBackground
    };
}
