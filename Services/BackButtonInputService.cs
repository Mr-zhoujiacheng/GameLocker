using System.Globalization;

namespace GameLocker.Services;

/// <summary>
/// 掌机与手柄物理背键信号管理与路由：
/// - 按设备识别连续 HID 报告和固件键盘输出；
/// - 支持所有品牌（MSI Claw / GPD / 一号本 / 拯救者 / AYANEO / 精英手柄）通过“校准物理背键”绑定
///   Raw Input HID 信号（hid:VVVV:PPPP:UUUU:CCCC）或固件映射的键盘键（key:VK:MODS）；
/// - 统一将物理背键按下/松开转成 GamepadButtons.BackLeft / BackRight / BackLeft2 / BackRight2，
///   从而无缝参与单键映射、组合键、长按保持、映射组件和游戏卡包映射卡片。
/// </summary>
internal static class BackButtonInputService
{
    internal readonly record struct KeyTrigger(GamepadButtons Button, int Vk, int Mods);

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
        if (brand == GamepadDiagramBrand.MsiClaw && MsiBackProfile.Current is { } msi)
        {
            var vk = button == GamepadButtons.BackLeft ? msi.M2 : button == GamepadButtons.BackRight ? msi.M1 : 0;
            if (vk > 0 && msi.M1 != msi.M2)
            {
                var side = button == GamepadButtons.BackLeft ? "左背键 M2" : "右背键 M1";
                return $"已自动识别：{side}（{KeySendService.Describe(vk, 0)}）";
            }
        }
        return brand switch
        {
            GamepadDiagramBrand.MsiClaw => button == GamepadButtons.BackLeft
                ? "左背键 M2 · 点下方「检测微星背键」一键配置为 [，或在 MSI Center M 设为独立键后校准。"
                : "右背键 M1 · 点下方「检测微星背键」一键配置为 ]，或在 MSI Center M 设为独立键后校准。",
            GamepadDiagramBrand.Rog => "支持 Ally 键盘输出，左 F14 / 右 F15 或左 F17 / 右 F18。其他键请校准。",
            GamepadDiagramBrand.LegionGo or GamepadDiagramBrand.LegionGoS => "支持 Go / Go 2 / Go S 背键报告。无响应时请校准独立键盘键。",
            GamepadDiagramBrand.Gpd => "支持 Win 5 背键报告及部分机型的 F14 / F15 输出。其他键请校准。",
            GamepadDiagramBrand.OneXPlayer => "支持 1A86:FE00 背键报告。串口机型请在原厂软件设为独立键后校准。",
            GamepadDiagramBrand.Ayaneo => "支持部分机型的 LC / RC 组合键及 F21 / F22。其他键请校准。",
            _ => "请将背键设为独立键盘键后校准。仅复制 ABXY 的背键无法单独区分。"
        };
    }

    /// <summary>
    /// 将 Raw Input HID 按键 ID 解析为对应的背键标志（若该 ID 已被绑定为软件/卡包呼出键则让位给呼出键）。
    /// </summary>
    internal static GamepadButtons ResolveHidButton(
        string hidId,
        IReadOnlyDictionary<string, string>? configuredSignals,
        GamepadButtons automatic,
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

        // ROG 的 0xA4 也用于模式切换，不能无条件认作背键。
        return AllowAutomatic(automatic, configuredSignals);
    }

    internal static GamepadButtons AllowAutomatic(GamepadButtons button, IReadOnlyDictionary<string, string>? signals)
    {
        if (KeyFor(button) is { } key && signals is not null && signals.TryGetValue(key, out var signal)
            && IsValidSignal(signal)) return GamepadButtons.None;
        return button;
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

    internal static bool NeedsHidListener(IReadOnlyDictionary<string, string>? configuredSignals, string brand, bool hasActiveBackMappings)
    {
        if (GetRequiredHidIds(configuredSignals).Length > 0) return true;
        return hasActiveBackMappings && brand is "ROG" or "MSI Claw" or "拯救者" or "拯救者 Go S" or "一号本" or "GPD";
    }
}
