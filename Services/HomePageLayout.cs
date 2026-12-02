using GameLocker.Models;

namespace GameLocker.Services;

internal readonly record struct HomeTileGrid(int Columns, int Rows, double Scale, double Gap)
{
    public static HomeTileGrid Measure(double width, double height, double unit, double gap)
    {
        // 极窄或极矮的窗口仍要能完整显示最大的 2×2 磁贴。
        var scale = Math.Min(1, Math.Min(width, height) / (2 * unit + gap));
        var pitch = (unit + gap) * scale;
        var columns = (int)Math.Floor((width + gap * scale) / pitch + 1e-6);
        var rows = (int)Math.Floor((height + gap * scale) / pitch + 1e-6);
        return new(Math.Max(2, columns), Math.Max(2, rows), scale, gap);
    }
}

internal sealed class HomePageSlice(int sourcePage, int part)
{
    public int SourcePage { get; } = sourcePage;
    public int Part { get; } = part;
    public List<HomeTilePlacement> Tiles { get; } = [];
}

internal readonly record struct HomeTilePlacement(
    LaunchItem Item, LaunchItem? Group, int Column, int Row, int Width, int Height);

internal static class HomePageLayout
{
    private static bool IsMainShortcut(LaunchItem item) =>
        item.Kind == LaunchKind.Widget && item.WidgetKind is WidgetKind.Settings or WidgetKind.Power &&
        !item.SubPageSettings;

    internal static int SourcePageOf(LaunchItem item) => IsMainShortcut(item) ? 0 : item.PageIndex;

    internal static List<HomePageSlice> Build(IEnumerable<LaunchItem> items, int savedPageCount,
        HomeTileGrid grid, LaunchItem? expandedGroup)
    {
        var byPage = items.Where(item => !item.LauncherHidden && !DrawerService.IsDrawer(item))
            .ToLookup(item => Math.Clamp(SourcePageOf(item), 0, savedPageCount - 1));
        var pages = new List<HomePageSlice>();
        for (var sourcePage = 0; sourcePage < savedPageCount; sourcePage++)
        {
            var entries = new List<(LaunchItem Item, LaunchItem? Group)>();
            foreach (var item in byPage[sourcePage])
            {
                entries.Add((item, null));
                if (ReferenceEquals(item, expandedGroup) && item.Kind == LaunchKind.Group)
                    foreach (var member in item.Members)
                        if (!member.LauncherHidden) entries.Add((member, item));
            }

            var parts = Pack(entries, sourcePage, grid);
            // 通常保留设置和电源的原位置。若它们会溢出，优先保证主页仍有这两个入口。
            if (sourcePage == 0 && parts.Skip(1).Any(part =>
                    part.Tiles.Any(tile => tile.Group is null && IsMainShortcut(tile.Item))))
                parts = Pack(entries.OrderByDescending(entry => entry.Group is null && IsMainShortcut(entry.Item)),
                    sourcePage, grid);
            pages.AddRange(parts);
        }
        return pages;
    }

    private static List<HomePageSlice> Pack(IEnumerable<(LaunchItem Item, LaunchItem? Group)> entries,
        int sourcePage, HomeTileGrid grid)
    {
        var pages = new List<HomePageSlice> { new(sourcePage, 0) };
        List<HashSet<(int, int)>> occupiedCells = [new()];
        var firstAvailablePart = new Dictionary<(int, int), int>();
        var groupPart = 0;
        foreach (var (item, group) in entries)
        {
            var (width, height) = CellsOf(item);
            var part = firstAvailablePart.GetValueOrDefault((width, height));
            if (group is not null) part = Math.Max(part, groupPart);

            // 尺寸相同的磁贴可跳过已经放不下的页。小磁贴仍能补进前面的空位。
            (int Column, int Row) spot = default;
            while (part < pages.Count &&
                   !Packing.TryPlace(occupiedCells[part], grid.Columns, grid.Rows, width, height, out spot))
                part++;
            if (part == pages.Count)
            {
                pages.Add(new(sourcePage, part));
                occupiedCells.Add([]);
                Packing.TryPlace(occupiedCells[part], grid.Columns, grid.Rows, width, height, out spot);
            }
            if (group is null) firstAvailablePart[(width, height)] = part;
            if (group is not null || item.Kind == LaunchKind.Group) groupPart = part;
            pages[part].Tiles.Add(new(item, group, spot.Column, spot.Row, width, height));
        }
        return pages;
    }

    private static (int Width, int Height) CellsOf(LaunchItem item) => item.Kind == LaunchKind.Widget
        ? item.WidgetKind switch
        {
            WidgetKind.Music or WidgetKind.Wallpaper => (2, 2),
            WidgetKind.System => (2, 1),
            WidgetKind.Settings or WidgetKind.Power => (1, 1),
            _ => Packing.CellsOf(item.Size)
        }
        : Packing.CellsOf(item.Size);
}
