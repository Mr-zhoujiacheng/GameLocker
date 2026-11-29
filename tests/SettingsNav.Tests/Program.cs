using GameLocker.Services;

namespace SettingsNav.Tests;

/// <summary>
/// 系统设置页两栏布局的光标上下移动规则。
/// 重点回归：从「启用系统」按下去到栏内第一行后，再按上必须能回到「启用系统」（3.5.3 的卡死问题）。
/// </summary>
internal static class Program
{
    private static int _failures;

    private static int Main()
    {
        // 行的顺序与真实页面一致：总开关、顶栏四行、底栏四行
        var twoPaneSections = new[]
        {
            SettingsRowSection.Wide,
            SettingsRowSection.Top, SettingsRowSection.Top, SettingsRowSection.Top, SettingsRowSection.Top,
            SettingsRowSection.Dock, SettingsRowSection.Dock, SettingsRowSection.Dock
        };
        var allVisible = Enumerable.Repeat(true, twoPaneSections.Length).ToArray();

        // 1. 两栏：总开关 ↓ 进左栏第一行，再 ↑ 必须回到总开关
        Expect("两栏：总开关往下进左栏", Next(twoPaneSections, allVisible, 0, +1), 1);
        Expect("两栏：左栏第一行往上回到总开关", Next(twoPaneSections, allVisible, 1, -1), 0);

        // 2. 左栏内上下
        Expect("两栏：左栏内往下", Next(twoPaneSections, allVisible, 1, +1), 2);
        Expect("两栏：左栏内往上", Next(twoPaneSections, allVisible, 3, -1), 2);

        // 3. 左栏末往下停住，不会跳进右栏
        Expect("两栏：左栏末往下停住", Next(twoPaneSections, allVisible, 4, +1), 4);

        // 4. 右栏第一行往上回到总开关；右栏内往上逐行
        Expect("两栏：右栏第一行往上回到总开关", Next(twoPaneSections, allVisible, 5, -1), 0);
        Expect("两栏：右栏内往上", Next(twoPaneSections, allVisible, 6, -1), 5);
        Expect("两栏：右栏末往下停住", Next(twoPaneSections, allVisible, 7, +1), 7);

        // 5. 来回一圈不会卡住
        var cursor = 0;
        foreach (var step in new[] { +1, +1, +1, -1, -1, -1, -1 })
            cursor = Next(twoPaneSections, allVisible, cursor, step);
        Expect("两栏：上下往返后回到总开关", cursor, 0);

        // 6. 总开关关掉（其余行不可用）时什么都不动
        var onlyMaster = allVisible.Select((_, i) => i == 0).ToArray();
        Expect("总开关关闭：往下不动", Next(twoPaneSections, onlyMaster, 0, +1), 0);
        Expect("总开关关闭：光标本就停在总开关", Next(twoPaneSections, onlyMaster, 0, -1), 0);

        // 7. 中间有隐藏行（顶栏控件折叠时）要被跳过
        var hidden = allVisible.ToArray();
        hidden[2] = false;
        Expect("跳过不可用的行", Next(twoPaneSections, hidden, 1, +1), 3);
        Expect("跳过不可用的行（往上）", Next(twoPaneSections, hidden, 3, -1), 1);

        // 8. 单列：整页顺序上下，到两端停住
        Expect("单列：往下逐行", Next(twoPaneSections, allVisible, 1, +1, twoPane: false), 2);
        Expect("单列：跨过分区继续往下", Next(twoPaneSections, allVisible, 4, +1, twoPane: false), 5);
        Expect("单列：最末一行往下停住", Next(twoPaneSections, allVisible, 7, +1, twoPane: false), 7);
        Expect("单列：最第一行往上停住", Next(twoPaneSections, allVisible, 0, -1, twoPane: false), 0);

        Console.WriteLine(_failures == 0 ? "ALL PASS" : $"{_failures} FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private static int Next(SettingsRowSection[] sections, bool[] visible, int index, int delta, bool twoPane = true) =>
        SettingsRowNavigation.NextVertical(sections, visible, index, delta, twoPane);

    private static void Expect(string name, int actual, int expected)
    {
        if (actual == expected)
        {
            Console.WriteLine($"PASS: {name}");
            return;
        }
        _failures++;
        Console.WriteLine($"FAIL: {name} (expected {expected}, actual {actual})");
    }
}
