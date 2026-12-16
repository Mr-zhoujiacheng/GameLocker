using System.Globalization;

namespace GameLocker.Services;

/// <summary>
/// 掌机与手柄物理背键信号管理与路由：
/// - 支持内置免配置识别（如 ROG Ally / Ally X 的 ASUS 0xFF31 HID 通道 M2=0xA4 / M1=0xA5）；
/// - 支持所有品牌（MSI Claw / GPD / 一号本 / 拯救者 / AYANEO / 精英手柄）通过“校准物理背键”绑定
///   Raw Input HID 信号（hid:VVVV:PPPP:UUUU:CCCC）或固件映射的键盘键（key:VK:MODS）；
/// - 统一将物理背键按下/松开转成 GamepadButtons.BackLeft / BackRight / BackLeft2 / BackRight2，
///   从而无缝参与单键映射、组合键、长按保持、映射组件和游戏卡包映射卡片。
/// </summary>
internal static class BackButtonInputService
{
    internal readonly record struct KeyTrigger(GamepadButtons Button, int Vk, int Mods);

    private const uint VidAsus = 0x0B05;
    private const ushort PageAsusVendor = 0xFF31;
    private const ushort CodeRogM2 = 0x00A4;
    private const ushort CodeRogM1 = 0x00A5;

    internal static readonly GamepadButtons[] AllBackButtons =
    [
        GamepadButtons.BackLeft,
        GamepadButtons.BackRight,
        GamepadButtons.BackLeft2,
        GamepadButtons.BackRight2
    ];

    internal static string? KeyFor(GamepadButtons button) => button switch
    {
        GamepadButtons.BackLeft => "BackLeft",
        GamepadButtons.BackRight => "BackRight",
        GamepadButtons.BackLeft2 => "BackLeft2",
        GamepadButtons.BackRight2 => "BackRight2",
        _ => null
    };

    internal static bool TryParseButtonKey(string? key, out GamepadButtons button)
    {
        button = key switch
        {
            "BackLeft" => GamepadButtons.BackLeft,
            "BackRight" => GamepadButtons.BackRight,
            "BackLeft2" => GamepadButtons.BackLeft2,
            "BackRight2" => GamepadButtons.BackRight2,
            _ => GamepadButtons.None
        };
        return button != GamepadButtons.None;
    }

    internal static string FormatKeySignal(int vk, int mods)
    {
        mods &= ~KeySendService.ModFlag(vk);
        return $"key:{vk:X2}:{mods}";
    }

    internal static bool TryParseKeySignal(string? signal, out int vk, out int mods)
    {
        vk = mods = 0;
        if (string.IsNullOrWhiteSpace(signal) || !signal.StartsWith("key:", StringComparison.OrdinalIgnoreCase))
            return false;
        var parts = signal.Split(':');
        return parts.Length == 3
            && int.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vk)
            && vk is > 0 and < 0xFF
            && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out mods)
            && mods is >= 0 and <= 15;
    }

    internal static bool IsValidSignal(string? signal) =>
        HandheldButtonService.TryParseHidId(signal, out _, out _, out _, out _)
        || TryParseKeySignal(signal, out _, out _);

    internal static string? GetConfiguredSignal(GamepadButtons button)
    {
        var key = KeyFor(button);
        if (key is null) return null;
        var map = SettingsService.Current.BackButtonSignals;
        if (map is null || !map.TryGetValue(key, out var val)) return null;
        return IsValidSignal(val) ? val : null;
    }

    internal static void SetConfiguredSignal(GamepadButtons button, string? signal)
    {
        var key = KeyFor(button);
        if (key is null) return;
        var clean = IsValidSignal(signal) ? signal!.Trim() : null;
        SettingsService.Update(s =>
        {
            s.BackButtonSignals ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (clean is null)
            {
                s.BackButtonSignals.Remove(key);
            }
            else
            {
                // 同一个物理信号只归属一个背键，避免两个背键同时触发
                var duplicates = s.BackButtonSignals
                    .Where(kv => !kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(kv.Value, clean, StringComparison.OrdinalIgnoreCase))
                    .Select(kv => kv.Key)
                    .ToArray();
                foreach (var dup in duplicates) s.BackButtonSignals.Remove(dup);
                s.BackButtonSignals[key] = clean;
            }
        });
        App.Main?.SyncBackButtonListeners();
    }

    internal static string DescribeSignal(GamepadButtons button, GamepadDiagramBrand brand)
    {
        var configured = GetConfiguredSignal(button);
        if (configured is not null)
        {
            if (TryParseKeySignal(configured, out var vk, out var mods))
                return $"已校准：{KeySendService.Describe(vk, mods)}";
            return $"已校准：{HandheldButtonService.Describe(configured)}";
        }
        if (brand == GamepadDiagramBrand.Rog || HandheldButtonService.DetectedBrand == "ROG")
        {
            if (button == GamepadButtons.BackLeft) return "自动识别：ROG M2 键（HID）";
            if (button == GamepadButtons.BackRight) return "自动识别：ROG M1 键（HID）";
        }
        return "未校准（点击“校准物理背键”录入该背键信号）";
    }

    /// <summary>
    /// 将 Raw Input HID 按键 ID 解析为对应的背键标志（若该 ID 已被绑定为软件/卡包呼出键则让位给呼出键）。
    /// </summary>
    internal static GamepadButtons ResolveHidButton(
        string hidId,
        IReadOnlyDictionary<string, string>? configuredSignals,
        bool isRogHardware,
        string? reservedLauncherId = null,
        string? reservedLibraryId = null)
    {
        if (string.IsNullOrWhiteSpace(hidId)) return GamepadButtons.None;
        if (string.Equals(hidId, reservedLauncherId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(hidId, reservedLibraryId, StringComparison.OrdinalIgnoreCase))
            return GamepadButtons.None;

        if (configuredSignals is not null)
        {
            foreach (var (key, val) in configuredSignals)
            {
                if (TryParseButtonKey(key, out var btn)
                    && string.Equals(val, hidId, StringComparison.OrdinalIgnoreCase))
                    return btn;
            }
        }

        // ROG Ally / Ally X 内置免配置：ASUS 0xFF31 通道的 M2(0xA4) / M1(0xA5)
        if (isRogHardware
            && HandheldButtonService.TryParseHidId(hidId, out var vid, out _, out var page, out var code)
            && vid == VidAsus && page == PageAsusVendor)
        {
            if (code == CodeRogM2) return GamepadButtons.BackLeft;
            if (code == CodeRogM1) return GamepadButtons.BackRight;
        }

        return GamepadButtons.None;
    }

    internal static KeyTrigger[] GetActiveKeyboardTriggers(IReadOnlyDictionary<string, string>? configuredSignals)
    {
        if (configuredSignals is null || configuredSignals.Count == 0) return [];
        var list = new List<KeyTrigger>();
        foreach (var (key, val) in configuredSignals)
        {
            if (TryParseButtonKey(key, out var btn) && TryParseKeySignal(val, out var vk, out var mods))
                list.Add(new KeyTrigger(btn, vk, mods));
        }
        return [.. list];
    }

    internal static string[] GetRequiredHidIds(IReadOnlyDictionary<string, string>? configuredSignals)
    {
        if (configuredSignals is null || configuredSignals.Count == 0) return [];
        var list = new List<string>();
        foreach (var (key, val) in configuredSignals)
        {
            if (TryParseButtonKey(key, out _) && HandheldButtonService.TryParseHidId(val, out _, out _, out _, out _))
                list.Add(val);
        }
        return [.. list];
    }

    internal static bool NeedsHidListener(IReadOnlyDictionary<string, string>? configuredSignals, bool isRogHardware, bool hasActiveBackMappings)
    {
        if (GetRequiredHidIds(configuredSignals).Length > 0) return true;
        return isRogHardware && hasActiveBackMappings;
    }
}
