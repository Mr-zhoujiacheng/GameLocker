namespace GameLocker.Services;

// 仅查询 Claw XInput 的当前模式和两个按键槽。不切换模式，不写配置或 ROM。
internal sealed record MsiBackProfile(int M1, int M2)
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
            0x58 => 0xDB, 0x59 => 0xDD, 0x77 => 0x20,
            0x7A => 0x2D, 0x7B => 0x24, 0x7C => 0x21, 0x7D => 0x2E, 0x7E => 0x23, 0x7F => 0x22,
            >= 0x8B and <= 0x94 => 0x60 + code - 0x8B, 0x9C => 0x86,
            _ => 0
        };
    }

    internal static async Task<MsiBackProfile?> ReadAsync(string path, uint firmware, CancellationToken token)
    {
        if (!HasKnownLayout(firmware) || !path.Contains("VID_0DB0&PID_1901", StringComparison.OrdinalIgnoreCase))
            return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(1500);
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.Asynchronous);
        using var stream = new FileStream(handle, FileAccess.ReadWrite, 1, isAsync: true);
        async Task<byte[]> ReadReply(ushort address)
        {
            var buffer = new byte[64];
            await stream.WriteAsync(Query(address), timeout.Token).ConfigureAwait(false);
            while (await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false) == 64)
                if (IsReply(buffer, address)) return buffer;
            throw new InvalidDataException("Claw 配置回包长度异常");
        }

        var mode = await ReadReply(0);
        DebugLog.Write($"[背键] Claw 模式={mode[5]} M键功能={mode[6]}（0=宏，1=禁用，2=组合）");
        if (mode[5] != 1 || mode[6] != 0) return null;
        var right = await ReadReply(0x00BB);
        var left = await ReadReply(0x0164);
        var profile = new MsiBackProfile(SingleVirtualKey(right), SingleVirtualKey(left));
        DebugLog.Write($"[背键] Claw 单键输出 M1右={profile.M1 != 0} M2左={profile.M2 != 0} 同键冲突={profile.M1 != 0 && profile.M1 == profile.M2}");
        return profile;
    }
}
