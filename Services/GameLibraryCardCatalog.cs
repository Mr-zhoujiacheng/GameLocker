using Windows.UI;

namespace GameLocker.Services;

/// <summary>游戏详情页导航卡片的稳定标识；后续新增卡片在此登记常量与目录项即可。</summary>
internal static class GameLibraryCardIds
{
    public const string Overview = "overview";
    public const string Save = "save";
    public const string Performance = "performance";
    public const string Trainer = "trainer";
    public const string OptiScaler = "optiscaler";
    public const string Display = "display";
    public const string GamepadMap = "gamepad-map";
    public const string Mod = "mod";
}

/// <summary>单张游戏详情页导航卡片的元数据定义。</summary>
internal sealed record GameLibraryCardDefinition(
    string Id,
    string Title,
    string Glyph,
    string Description,
    Color Accent,
    bool DefaultInPack = true,
    bool ComingSoon = false);

/// <summary>游戏详情页导航卡片注册表与卡包解析器。</summary>
internal static class GameLibraryCardCatalog
{
    public static IReadOnlyList<GameLibraryCardDefinition> All { get; } =
    [
        new(
            GameLibraryCardIds.Overview,
            "详情",
            "\uE7FC",
            "封面、启动、成就与资讯",
            Color.FromArgb(0xFF, 0x5B, 0xA4, 0xFF),
            DefaultInPack: true),
        new(
            GameLibraryCardIds.Save,
            "存档",
            "\uE74E",
            "存档路径、备份与恢复",
            Color.FromArgb(0xFF, 0x4C, 0xD9, 0x9A),
            DefaultInPack: true),
        new(
            GameLibraryCardIds.Performance,
            "性能",
            "\uE9D9",
            "功耗档位与游戏状态统计",
            Color.FromArgb(0xFF, 0xFF, 0xB3, 0x47),
            DefaultInPack: true),
        new(
            GameLibraryCardIds.Trainer,
            "修改器",
            "\uE90F",
            "下载风灵月影并手柄触发热键",
            Color.FromArgb(0xFF, 0xA8, 0x79, 0xFF),
            DefaultInPack: true),
        new(
            GameLibraryCardIds.OptiScaler,
            "Opti",
            "\uE8C8",
            "一键注入 OptiScaler 并面板直调画质与帧生成",
            Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8),
            DefaultInPack: true),
        new(
            GameLibraryCardIds.Display,
            "画面",
            "\uE7F4",
            "显卡驱动画面调整与进出游戏自动 HDR",
            Color.FromArgb(0xFF, 0x22, 0xD3, 0xEE),
            DefaultInPack: true),
        new(
            GameLibraryCardIds.GamepadMap,
            "映射",
            "\uE7FC",
            "按游戏设置手柄按键的键盘与鼠标输出",
            Color.FromArgb(0xFF, 0xF4, 0x72, 0xB6),
            DefaultInPack: true),
        new(
            GameLibraryCardIds.Mod,
            "MOD",
            "\uEA86",
            "近期上线，敬请期待",
            Color.FromArgb(0xFF, 0xFB, 0x92, 0x3C),
            DefaultInPack: false,
            ComingSoon: true)
    ];

    public static int PackableCount { get; } = All.Count(card => !card.ComingSoon);

    public static GameLibraryCardDefinition? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        foreach (var card in All)
            if (string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase))
                return card;
        return null;
    }

    /// <summary>
    /// 按用户配置的卡包顺序解析有效卡片；
    /// 配置为 null 时返回默认全部卡片；
    /// hideOverview 为 true 时移除「详情」卡片（全屏游戏库本身即详情页）；
    /// hideOnlineIncompatible 为 true 时移除「存档」与「修改器」卡片（联网/反作弊游戏用不上）；
    /// 若过滤后为空则保底保留第一张卡片，确保游戏页始终可展示。
    /// </summary>
    public static List<GameLibraryCardDefinition> ResolveActiveCards(
        IReadOnlyList<string>? configuredIds,
        bool hideOverview = false,
        bool hideOnlineIncompatible = false)
    {
        var result = new List<GameLibraryCardDefinition>();
        if (configuredIds is null)
        {
            foreach (var card in All)
                if (card.DefaultInPack && !card.ComingSoon) result.Add(card);
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in configuredIds)
            {
                var card = Find(raw);
                if (card is not null && !card.ComingSoon && seen.Add(card.Id))
                    result.Add(card);
            }
        }

        if (hideOverview)
        {
            var filtered = result
                .Where(c => !string.Equals(c.Id, GameLibraryCardIds.Overview, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (filtered.Count > 0) result = filtered;
        }

        if (hideOnlineIncompatible)
        {
            var filtered = result
                .Where(c => !string.Equals(c.Id, GameLibraryCardIds.Save, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(c.Id, GameLibraryCardIds.Trainer, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (filtered.Count > 0) result = filtered;
        }

        if (result.Count == 0 && All.Count > 0)
        {
            var fallback = All.FirstOrDefault(c => !c.ComingSoon) ?? All[0];
            result.Add(fallback);
        }

        return result;
    }

    public static List<string> ResolveActiveIds(IReadOnlyList<string>? configuredIds)
    {
        var cards = ResolveActiveCards(configuredIds);
        var ids = new List<string>(cards.Count);
        foreach (var card in cards) ids.Add(card.Id);
        return ids;
    }
}
