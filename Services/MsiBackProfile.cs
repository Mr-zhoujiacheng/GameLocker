namespace GameLocker.Services;

// 自动识别只读。仅在用户确认后由 MsiBackSetup 调用配置流程。
internal sealed partial record MsiBackProfile(int M1, int M2)
{
    internal static volatile MsiBackProfile? Current;

    internal GamepadButtons Match(int vk) => vk == 0 || M1 == M2 ? 0 :
        vk == M1 ? GamepadButtons.BackRight : vk == M2 ? GamepadButtons.BackLeft : 0;

    // 老版 XInput 地址在社区实现间存在分歧，不猜测地址。
    internal static bool HasKnownLayout(uint firmware) =>
        firmware is >= 0x0166 and <= 0x01FF or >= 0x0217 and <= 0x04FF;

    internal static byte[] Query(ushort address)
    {
        var packet = new byte[64];
        packet[0] = 0x0F;
        packet[3] = 0x3C;
        packet[4] = address == 0 ? (byte)0x26 : (byte)0x04;
        if (address != 0)
        {
            packet[5] = 1;
            packet[6] = (byte)(address >> 8);
            packet[7] = (byte)address;
            packet[8] = 7;
        }
        return packet;
    }

    internal static bool IsReply(ReadOnlySpan<byte> packet, ushort address) =>
        packet.Length == 64 && packet[0] == 0x10 && packet[3] == 0x3C &&
        (address == 0 ? packet[4] == 0x27 :
            packet[4] == 5 && packet[5] == 1 && ((packet[6] << 8) | packet[7]) == address);

    internal static int SingleVirtualKey(ReadOnlySpan<byte> packet)
    {
        // 只识别单个键盘键，不能把组合/连发宏中的普通按键单独触发。
        if (packet.Length != 64 || packet[8] != 7 || packet[9] != 4 || packet[10] != 0
            || packet[12..16].ContainsAnyExcept((byte)0xFF)) return 0;
        var code = packet[11];
        return code switch
        {
            0x32 => 0x1B, >= 0x33 and <= 0x3E => 0x70 + code - 0x33,
            >= 0x40 and <= 0x49 => "1234567890"[code - 0x40],
            >= 0x4E and <= 0x57 => "QWERTYUIOP"[code - 0x4E],
            >= 0x5C and <= 0x64 => "ASDFGHJKL"[code - 0x5C],
            >= 0x69 and <= 0x6F => "ZXCVBNM"[code - 0x69],
            0x3F => 0xC0, 0x4A => 0xBD, 0x4B => 0xBB, 0x4C => 8, 0x4D => 9,
            0x58 => 0xDB, 0x59 => 0xDD, 0x5A => 0xDC, 0x5B => 0x14,
            0x65 => 0xBA, 0x66 => 0xDE, 0x67 or 0x8A => 0x0D,
            0x70 => 0xBC, 0x71 => 0xBE, 0x72 => 0xBF, 0x77 => 0x20,
            0x7A => 0x2D, 0x7B => 0x24, 0x7C => 0x21, 0x7D => 0x2E, 0x7E => 0x23, 0x7F => 0x22,
            >= 0x8B and <= 0x94 => 0x60 + code - 0x8B,
            >= 0x95 and <= 0x9D => 0x7F + code - 0x95, // F16–F24（含已验证的 0x9C -> F23）
            _ => 0
        };
    }

    internal static async Task<MsiBackProfile?> ReadAsync(string path, uint firmware, CancellationToken token)
    {
        if (!HasKnownLayout(firmware) || !path.Contains("VID_0DB0&PID_1901", StringComparison.OrdinalIgnoreCase))
            return null;
        return await WithController(path, token, async (stream, ct) =>
        {
            var mode = await ReadReply(stream, 0, ct);
            DebugLog.Write($"[背键] Claw 模式={mode[5]} M键功能={mode[6]}（0=宏，1=禁用，2=组合）");
            // 自动/桌面模式下（mode[5] 为 0/2）同样可读 XInput 槽位（packet[5]=1），避免切进游戏后背键未识别
            if (mode[5] > 2 || mode[6] != 0) return null;
            var right = await ReadReply(stream, RightAddress, ct);
            var left = await ReadReply(stream, LeftAddress, ct);
            var profile = new MsiBackProfile(SingleVirtualKey(right), SingleVirtualKey(left));
            DebugLog.Write($"[背键] Claw 单键输出 M1右={profile.M1:X2} M2左={profile.M2:X2} 同键冲突={profile.M1 != 0 && profile.M1 == profile.M2}");
            return profile;
        });
    }
}
