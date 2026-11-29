namespace GameLocker.Services;

/// <summary>设置页里一行所属的栏：Wide = 横跨整行（总开关），其余按左右两栏分。</summary>
internal enum SettingsRowSection
{
    Wide,
    Top,
    Dock
}

/// <summary>
/// 设置页两栏布局的光标上下移动规则（纯逻辑，便于单测）：
/// 栏内只在本栏上下；栏首再往上回到横跨整行的总开关（否则进了栏就出不来）；
/// 总开关往下进第一栏；栏末停住，换栏交给左右。
/// </summary>
internal static class SettingsRowNavigation
{
    /// <param name="sections">每行的栏归属</param>
    /// <param name="visible">每行当前是否可见且可用</param>
    /// <param name="index">当前行下标</param>
    /// <param name="delta">-1 = 上，+1 = 下</param>
    /// <param name="twoPane">是否两栏布局（窄窗口为单列）</param>
    /// <returns>新的行下标；没有可去的地方时返回原下标</returns>
    internal static int NextVertical(IReadOnlyList<SettingsRowSection> sections, IReadOnlyList<bool> visible,
        int index, int delta, bool twoPane)
    {
        if (sections.Count == 0 || index < 0 || index >= sections.Count || delta == 0) return index;
        if (!twoPane)
        {
            // 单列：整页顺序上下，和两栏之前的行为一致
            for (var i = index + delta; i >= 0 && i < sections.Count; i += delta)
                if (visible[i]) return i;
            return index;
        }

        if (sections[index] == SettingsRowSection.Wide)
            return delta > 0 ? Fallback(FirstBelowWide(sections, visible), index) : index;

        for (var i = index + delta; i >= 0 && i < sections.Count; i += delta)
            if (sections[i] == sections[index] && visible[i]) return i;

        // 栏首再往上：回到总开关
        return delta < 0 ? Fallback(WideIndex(sections, visible), index) : index;
    }

    /// <summary>总开关那一行（没有或不可用时 -1）。</summary>
    internal static int WideIndex(IReadOnlyList<SettingsRowSection> sections, IReadOnlyList<bool> visible)
    {
        if (sections.Count == 0 || sections[0] != SettingsRowSection.Wide) return -1;
        return visible[0] ? 0 : -1;
    }

    /// <summary>总开关下面、栏内第一行（左栏优先；都不可用时 -1）。</summary>
    internal static int FirstBelowWide(IReadOnlyList<SettingsRowSection> sections, IReadOnlyList<bool> visible)
    {
        for (var i = 0; i < sections.Count && i < visible.Count; i++)
            if (sections[i] != SettingsRowSection.Wide && visible[i]) return i;
        return -1;
    }

    private static int Fallback(int target, int index) => target < 0 ? index : target;
}
