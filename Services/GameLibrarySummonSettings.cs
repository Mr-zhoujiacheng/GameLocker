using GameLocker.Models;

namespace GameLocker.Services;

internal static class GameLibrarySummonSettings
{
    internal static (DockSide Side, bool Conflict) ResolveSide(GameLibrarySide preference, DockSide launcherSide)
    {
        var requested = preference switch
        {
            GameLibrarySide.Left => DockSide.Left,
            GameLibrarySide.Right => DockSide.Right,
            _ => launcherSide == DockSide.Right ? DockSide.Left : DockSide.Right
        };
        if (requested != launcherSide) return (requested, false);
        return (requested == DockSide.Left ? DockSide.Right : DockSide.Left, true);
    }

    internal static string SideName(DockSide side) => side == DockSide.Left ? "左侧" : "右侧";

    internal static bool GamepadConflict(GamepadButtons combo, GamepadButtons launcher, GamepadButtons dock, GamepadButtons fullscreen)
        => combo != GamepadButtons.None && (IsSubsetOf(launcher, combo) || IsSubsetOf(dock, combo) || IsSubsetOf(fullscreen, combo)
            || (combo & GamepadButtons.RightStickUp) != 0);

    private static bool IsSubsetOf(GamepadButtons subset, GamepadButtons value) =>
        subset != GamepadButtons.None && (value & subset) == subset;
}
