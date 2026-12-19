using System.Runtime.InteropServices;
using System.Text;

namespace GameLocker.Services;

// 协议来源及模式限制见 docs/handheld-back-buttons.md。只识别已核对过的设备和报告。
internal static class HandheldBackReports
{
    private const GamepadButtons L = GamepadButtons.BackLeft, R = GamepadButtons.BackRight;
    private const GamepadButtons L2 = GamepadButtons.BackLeft2, R2 = GamepadButtons.BackRight2;

    internal enum Protocol { Unknown, Legion, LegionS, GpdWin5, OneX, OneXApex }

    internal static Protocol Identify(uint vid, uint pid, ushort page, string model) => (vid, pid) switch
    {
        (0x17EF, >= 0x6182 and <= 0x6185 or >= 0x61EB and <= 0x61EE) => Protocol.Legion,
        (0x1A86, 0xE310 or 0xE311) => Protocol.LegionS,
        (0x2F24, 0x0137) when page == 0xFF00 => Protocol.GpdWin5,
        (0x1A86, 0xFE00) when page >= 0xFF00 =>
            model.Contains("APEX", StringComparison.OrdinalIgnoreCase) ? Protocol.OneXApex : Protocol.OneX,
        _ => Protocol.Unknown
    };

    // 未知包、命令应答和截断包均保留原状态。OneX 每帧只更新一个键。
    internal static GamepadButtons Decode(Protocol protocol, ReadOnlySpan<byte> data, GamepadButtons held)
    {
        // Windows 为没有 report ID 的集合补一个零字节。
        if (data.Length is 33 or 65 && data[0] == 0) data = data[1..];
        switch (protocol)
        {
            case Protocol.Legion when data.Length == 60 && data[0] == 4 && data[2] == 0x74:
                var bits = data[20];
                return ((bits & 0x80) != 0 ? L : 0) | ((bits & 0x40) != 0 ? L2 : 0)
                    | ((bits & 0x20) != 0 ? R : 0) | ((bits & 0x04) != 0 ? R2 : 0);
            case Protocol.LegionS when data.Length == 32:
                return ((data[3] & 1) != 0 ? L : 0) | ((data[3] & 2) != 0 ? R : 0);
            case Protocol.GpdWin5 when data is [1, 0xA5, 0, 0x5A, 0xFF, 0, 1, 9, _, 0 or 0x69, 0 or 0x6A, ..]:
                return (data[9] != 0 ? L : 0) | (data[10] != 0 ? R : 0);
            case Protocol.OneX or Protocol.OneXApex when data.Length == 64 && data[0] == 0xB2
                && data[1] == 0x3F && data[62] == 0x3F && data[6] is 0x22 or 0x23 && data[12] <= 1:
                var button = (data[6] == 0x22) ^ (protocol == Protocol.OneXApex) ? L : R;
                return data[12] == 1 ? held | button : held & ~button;
            default:
                return held;
        }
    }

    internal static string DevicePath(nint device)
    {
        const uint name = 0x20000007; // RIDI_DEVICENAME
        uint count = 0;
        if (device == 0 || GetRawInputDeviceInfoW(device, name, null, ref count) != 0 || count is 0 or > 4096)
            return "";
        var text = new StringBuilder((int)count);
        return GetRawInputDeviceInfoW(device, name, text, ref count) == uint.MaxValue
            ? "" : text.ToString();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetRawInputDeviceInfoW(nint device, uint command, StringBuilder? data, ref uint size);

    internal static bool IsClawKeyboard(string path) =>
        path.Contains("VID_0DB0&PID_1901", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("VID_0DB0&PID_1902", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("VID_0DB0&PID_1903", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("VID_0DB0&PID_1904", StringComparison.OrdinalIgnoreCase);

    internal static GamepadButtons FromKeyboard(string brand, string model, string path, int vk, int mods,
        MsiBackProfile? profile = null, int scanCode = 0)
    {
        bool Has(string id) => path.Contains(id, StringComparison.OrdinalIgnoreCase);
        switch (brand)
        {
            case "MSI Claw" when IsClawKeyboard(path):
                // 非美式布局可能将物理方括号转换为其他 VK。只在手柄自己的键盘端点使用扫描码。
                var key = scanCode switch { 0x1A => 0xDB, 0x1B => 0xDD, _ => vk };
                if (profile is not null && Has("PID_1901") && (profile.M1 != 0 || profile.M2 != 0))
                {
                    var match = profile.Match(key);
                    if (match != 0 || profile.M1 == profile.M2) return match;
                    if (profile.M2 == 0 && key is 0xDB or 0x2E or 0x7D or 0x80 or 0x86) return L;
                    if (profile.M1 == 0 && key is 0xDD or 0x2D or 0x7E or 0x81 or 0x87) return R;
                    return 0;
                }
                // InputPlumber 使用 [ / ]，Handheld Companion 使用 Delete / Insert，
                // 同时兼容用户在 MSI Center M 中常绑定的 F14/F15、F17/F18、F23/F24 独立功能键。
                return key switch
                {
                    0xDB or 0x2E or 0x7D or 0x80 or 0x86 => L,
                    0xDD or 0x2D or 0x7E or 0x81 or 0x87 => R,
                    _ => 0
                };
            case "ROG" when Has("VID_0B05&PID_1ABE") || Has("VID_0B05&PID_1B4C"):
                return vk switch { 0x7D or 0x80 => L, 0x7E or 0x81 => R, _ => 0 };
            case "GPD" when Has("VID_2F24&PID_0135&MI_01") || Has("VID_2F24&PID_0137"):
                return vk switch { 0x7D or 0x83 => L, 0x7E or 0x84 => R, _ => 0 };
            case "AYANEO" when model.Contains("FLIP 1S", StringComparison.OrdinalIgnoreCase)
                || model.Equals("AYANEO 3", StringComparison.OrdinalIgnoreCase):
                return vk switch { 0x84 => L, 0x85 => R, _ => 0 };
            case "AYANEO" when mods == (KeySendService.ModCtrl | KeySendService.ModWin):
                if (model.Equals("AIR", StringComparison.OrdinalIgnoreCase) || model.Equals("AIR Pro", StringComparison.OrdinalIgnoreCase))
                    return vk switch { 0x7A => L, 0x79 => R, _ => 0 };
                return vk switch { 0x7E => L, 0x7F => R, _ => 0 };
            default:
                return 0;
        }
    }

    /// <summary>
    /// 供 WH_KEYBOARD_LL 在映射开启期间拦截不会误伤日常打字的掌机固件功能键（F14-F22 / AYANEO 组合键），
    /// 避免映射开启时原厂快捷功能同时触发；映射关闭时自动放行恢复原厂行为。
    /// </summary>
    internal static GamepadButtons FromKeyboardHook(string brand, string model, int vk, int mods) => brand switch
    {
        "ROG" when mods == 0 => vk switch { 0x7D or 0x80 => L, 0x7E or 0x81 => R, _ => 0 },
        "GPD" when mods == 0 => vk switch { 0x7D or 0x83 => L, 0x7E or 0x84 => R, _ => 0 },
        "AYANEO" when mods == 0 && (model.Contains("FLIP 1S", StringComparison.OrdinalIgnoreCase)
            || model.Equals("AYANEO 3", StringComparison.OrdinalIgnoreCase)) => vk switch { 0x84 => L, 0x85 => R, _ => 0 },
        "AYANEO" when mods == (KeySendService.ModCtrl | KeySendService.ModWin) =>
            (model.Equals("AIR", StringComparison.OrdinalIgnoreCase) || model.Equals("AIR Pro", StringComparison.OrdinalIgnoreCase))
                ? (vk switch { 0x7A => L, 0x79 => R, _ => 0 })
                : (vk switch { 0x7E => L, 0x7F => R, _ => 0 }),
        _ => 0
    };
}
