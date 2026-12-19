using System.Security.Cryptography;
using System.Text;

namespace GameLocker.Services;

internal sealed partial record MsiBackProfile
{
    private const ushort RightAddress = 0x00BB, LeftAddress = 0x0164;
    private static readonly SemaphoreSlim ControllerLock = new(1, 1);
    private static readonly Slots Independent = new(0, "040059FFFFFFFF", "040058FFFFFFFF");

    // 两个槽各七字节，按控制器原样备份；只允许操作 A2VM 已核实的 XInput 布局。
    internal sealed record Slots(byte Function, string Right, string Left)
    {
        internal bool Valid => Function <= 2 && ValidSlot(Right) && ValidSlot(Left);
        private static bool ValidSlot(string hex) => hex.Length == 14 && hex.All(Uri.IsHexDigit);

        internal bool IsPartialUpdateOf(Slots original) =>
            (Function == original.Function || Function == Independent.Function) &&
            (Right == original.Right || Right == Independent.Right) &&
            (Left == original.Left || Left == Independent.Left);

        internal byte[] WritePacket(bool right)
        {
            if (!Valid) throw new InvalidDataException("背键备份格式异常。");
            var packet = Query(right ? RightAddress : LeftAddress);
            packet[4] = 0x21;
            Convert.FromHexString(right ? Right : Left).CopyTo(packet, 9);
            return packet;
        }

        internal MsiBackProfile? Profile => Function != 0 ? null :
            new(SingleVirtualKey(WritePacket(true)), SingleVirtualKey(WritePacket(false)));
    }

    internal sealed record SetupPlan(string Path, uint Firmware, Slots Before, Slots? After, string Status, bool Restore);

    internal enum AutoTakeoverResult { NativeReady, TakenOver, Unsupported }

    internal static bool CanConfigure(string model, uint firmware) =>
        model.Contains("Claw", StringComparison.OrdinalIgnoreCase) &&
        HasKnownLayout(firmware);

    private static async Task<T> WithController<T>(string path, CancellationToken token,
        Func<FileStream, CancellationToken, Task<T>> operation)
    {
        await ControllerLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(8000);
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.Asynchronous);
            using var stream = new FileStream(handle, FileAccess.ReadWrite, 1, isAsync: true);
            return await operation(stream, timeout.Token).ConfigureAwait(false);
        }
        finally { ControllerLock.Release(); }
    }

    private static async Task<byte[]> ReadReply(Stream stream, ushort address, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(1200);
        var buffer = new byte[65];
        await stream.WriteAsync(Query(address), timeout.Token).ConfigureAwait(false);
        for (var attempts = 0; attempts < 32; attempts++)
        {
            var read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (read == 0) break;
            if (read == 64 && IsReply(buffer.AsSpan(0, 64), address))
                return buffer[..64];
            if (read == 65 && buffer[0] == 0 && IsReply(buffer.AsSpan(1, 64), address))
                return buffer[1..65];
        }
        throw new InvalidDataException("背键配置回包超时或长度异常。");
    }

    internal static async Task<Slots> ReadSlots(Stream stream, CancellationToken ct)
    {
        var mode = await ReadReply(stream, 0, ct);
        if (mode[5] > 2 || mode[6] > 2)
            throw new InvalidDataException($"当前手柄控制模式不支持读取（模式={mode[5]}，M键={mode[6]}），请在 MSI Center M 中切到自动或手柄模式。");
        async Task<string> ReadSlot(ushort address)
        {
            var bytes = await ReadReply(stream, address, ct);
            if (bytes[8] != 7) throw new InvalidDataException("背键槽长度不匹配，已停止设置。");
            return Convert.ToHexString(bytes, 9, 7);
        }
        return new(mode[6], await ReadSlot(RightAddress), await ReadSlot(LeftAddress));
    }

    private static string BackupDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLocker");

    private static string BackupPath(string path, uint firmware)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..16];
        return Path.Combine(BackupDirectory, $"Claw-{firmware:X4}-{hash}.bak");
    }

    internal static bool HasPendingBackup()
    {
        try
        {
            var dir = BackupDirectory;
            return Directory.Exists(dir) && Directory.EnumerateFiles(dir, "Claw-*.bak").Any();
        }
        catch { return false; }
    }

    private static void WriteBackupFile(string file, Slots slots)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var mode = slots.Function.ToString();
        var content = $"{mode}\n{slots.Right}\n{slots.Left}\n{Checksum(mode, slots.Right, slots.Left)}";
        using var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        output.Write(Encoding.ASCII.GetBytes(content));
        output.Flush(true);
    }

    internal static async Task<AutoTakeoverResult> EnsureAutoTakeoverOnStreamAsync(
        Stream stream, string backupFile, CancellationToken ct)
    {
        var slots = await ReadSlots(stream, ct).ConfigureAwait(false);
        Current = slots.Profile;

        if (File.Exists(backupFile))
        {
            var backup = ReadBackup(backupFile);
            if (slots == Independent)
            {
                Current = Independent.Profile;
                return AutoTakeoverResult.TakenOver;
            }
            if (slots.IsPartialUpdateOf(backup))
            {
                await ProgramWithRollbackAsync(stream, slots, Independent, backup, ct).ConfigureAwait(false);
                Current = Independent.Profile;
                return AutoTakeoverResult.TakenOver;
            }
            // 用户在原厂软件里改成了新的有效独立键，清理过期备份，不再接管。
            if (slots.Profile is { M1: > 0, M2: > 0 } ext && ext.M1 != ext.M2)
            {
                TryDeleteFile(backupFile);
                Current = ext;
                return AutoTakeoverResult.NativeReady;
            }
            WriteBackupFile(backupFile, slots);
            await ProgramWithRollbackAsync(stream, slots, Independent, slots, ct).ConfigureAwait(false);
            Current = Independent.Profile;
            return AutoTakeoverResult.TakenOver;
        }

        // 两个背键已配置为不同的独立单键，直接识别无需接管。
        if (slots.Profile is { M1: > 0, M2: > 0 } ready && ready.M1 != ready.M2)
        {
            Current = ready;
            return AutoTakeoverResult.NativeReady;
        }

        WriteBackupFile(backupFile, slots);
        try
        {
            await ProgramWithRollbackAsync(stream, slots, Independent, slots, ct).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteFile(backupFile);
            throw;
        }
        Current = Independent.Profile;
        return AutoTakeoverResult.TakenOver;
    }

    internal static async Task<bool> RestoreAutoTakeoverOnStreamAsync(
        Stream stream, string backupFile, CancellationToken ct)
    {
        if (!File.Exists(backupFile)) return false;
        var backup = ReadBackup(backupFile);
        var current = await ReadSlots(stream, ct).ConfigureAwait(false);
        if (current == backup)
        {
            TryDeleteFile(backupFile);
            Current = backup.Profile;
            return true;
        }
        if (!current.IsPartialUpdateOf(backup))
        {
            DebugLog.Write("[背键] Claw 配置已被原厂工具修改，跳过覆盖并清理旧备份");
            TryDeleteFile(backupFile);
            Current = current.Profile;
            return false;
        }
        await ProgramSlots(stream, current, backup, ct).ConfigureAwait(false);
        Current = backup.Profile;
        TryDeleteFile(backupFile);
        return true;
    }

    private static async Task ProgramWithRollbackAsync(Stream stream, Slots from, Slots to, Slots backup, CancellationToken ct)
    {
        try
        {
            await ProgramSlots(stream, from, to, ct).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Current = null;
            DebugLog.Write($"[背键] Claw 自动写入未完成 {error.GetType().Name}，尝试回滚");
            try
            {
                using var rollback = new CancellationTokenSource(6000);
                var actual = await ReadSlots(stream, rollback.Token).ConfigureAwait(false);
                if (actual != from && actual.IsPartialUpdateOf(backup))
                    await ProgramSlots(stream, actual, from, rollback.Token).ConfigureAwait(false);
            }
            catch { }
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }

    internal static async Task<AutoTakeoverResult> EnsureAutoTakeoverAsync(CancellationToken ct)
    {
        var (path, fw) = HandheldButtonService.FindClawController();
        if (!CanConfigure(HandheldButtonService.Model, fw))
            return AutoTakeoverResult.Unsupported;
        var file = BackupPath(path, fw);
        return await WithController(path, ct, async (stream, innerCt) =>
        {
            var result = await EnsureAutoTakeoverOnStreamAsync(stream, file, innerCt).ConfigureAwait(false);
            DebugLog.Write($"[背键] Claw 自动接管结果={result} 固件={fw:X4}");
            return result;
        }).ConfigureAwait(false);
    }

    internal static async Task<bool> RestoreAutoTakeoverAsync(CancellationToken ct)
    {
        if (!HasPendingBackup()) return false;
        var (path, fw) = HandheldButtonService.FindClawController();
        if (!HasKnownLayout(fw)) return false;
        var file = BackupPath(path, fw);
        if (!File.Exists(file)) return false;
        return await WithController(path, ct, async (stream, innerCt) =>
        {
            var restored = await RestoreAutoTakeoverOnStreamAsync(stream, file, innerCt).ConfigureAwait(false);
            DebugLog.Write($"[背键] Claw 自动恢复原背键设置={restored} 固件={fw:X4}");
            return restored;
        }).ConfigureAwait(false);
    }

    private static Slots ReadBackup(string file)
    {
        var fields = File.ReadAllLines(file);
        if (fields.Length != 4 || !byte.TryParse(fields[0], out var function) ||
            fields[3] != Checksum(fields[0], fields[1], fields[2]))
            throw new InvalidDataException("背键备份校验失败，请使用 MSI Center M。");
        var slots = new Slots(function, fields[1], fields[2]);
        return slots.Valid ? slots : throw new InvalidDataException("背键备份无效。");
    }

    private static string Checksum(string mode, string right, string left) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes($"{mode}:{right}:{left}")));

    internal static async Task<SetupPlan> InspectAsync()
    {
        var (path, fw) = HandheldButtonService.FindClawController();
        DebugLog.Write($"[背键] 手动检测 Claw XInput 固件={fw:X4}");
        if (!HasKnownLayout(fw)) throw new InvalidOperationException($"固件 {fw:X4} 未核实，请在 MSI Center M 设置左右背键。");
        return await WithController(path, CancellationToken.None, async (stream, ct) =>
        {
            var slots = await ReadSlots(stream, ct);
            Current = slots.Profile;
            var mode = slots.Function switch { 1 => "已禁用", 2 => "组合模式", _ => "宏模式" };
            var detail = Current is { M1: > 0, M2: > 0 } p && p.M1 != p.M2
                ? $"已识别（左 M2={KeySendService.Describe(p.M2, 0)}，右 M1={KeySendService.Describe(p.M1, 0)}）"
                : "未识别到两个独立键";
            var status = $"固件 {fw:X4} · {mode} · {detail}";
            DebugLog.Write($"[背键] {status}");
            if (!CanConfigure(HandheldButtonService.Model, fw))
                return new SetupPlan(path, fw, slots, null, status + "。此固件仅支持检测，请在 MSI Center M 设置。", false);
            var file = BackupPath(path, fw);
            if (File.Exists(file))
            {
                var original = ReadBackup(file);
                if (original != slots)
                {
                    if (!slots.IsPartialUpdateOf(original))
                        throw new InvalidOperationException("背键已被其他程序更改，保留原备份并停止写入。");
                    return new SetupPlan(path, fw, slots, original, status, true);
                }
            }
            return new SetupPlan(path, fw, slots, slots == Independent ? null : Independent, status, false);
        });
    }

    internal static async Task ProgramSlots(Stream stream, Slots from, Slots to, CancellationToken ct)
    {
        if (!from.Valid || !to.Valid) throw new InvalidDataException("无效的背键槽。");
        if (from.Function != to.Function)
        {
            var mode = Query(0);
            mode[4] = 0x24;
            mode[5] = 1;
            mode[6] = to.Function;
            await stream.WriteAsync(mode, ct);
            await Task.Delay(300, ct);
            var reply = await ReadReply(stream, 0, ct);
            if (reply[5] != 1 || reply[6] != to.Function) throw new IOException("手柄模式切换未确认。");
        }
        foreach (var right in new[] { true, false })
        {
            if ((right ? from.Right == to.Right : from.Left == to.Left)) continue;
            await stream.WriteAsync(to.WritePacket(right), ct);
            await Task.Delay(300, ct);
        }
        if (await ReadSlots(stream, ct) != to) throw new IOException("手柄未接受背键配置。");
        var save = Query(0);
        save[4] = 0x22;
        await stream.WriteAsync(save, ct);
        await Task.Delay(500, ct);
        if (await ReadSlots(stream, ct) != to) throw new IOException("保存后背键回读不匹配。");
    }

    internal static async Task ApplyConfirmedAsync(SetupPlan plan)
    {
        var (path, fw) = HandheldButtonService.FindClawController();
        if (path != plan.Path || fw != plan.Firmware || !CanConfigure(HandheldButtonService.Model, fw) || plan.After is null)
            throw new InvalidOperationException("设备状态已变化，请重新检测。");
        await WithController(path, CancellationToken.None, async (stream, ct) =>
        {
            var before = await ReadSlots(stream, ct);
            if (before != plan.Before) throw new InvalidOperationException("检测后配置已变化，请重新检测。");
            var file = BackupPath(path, fw);
            if (!plan.Restore && !File.Exists(file))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var mode = before.Function.ToString();
                output.Write(Encoding.ASCII.GetBytes($"{mode}\n{before.Right}\n{before.Left}\n{Checksum(mode, before.Right, before.Left)}"));
                output.Flush(true);
            }
            var backup = ReadBackup(file);
            if (plan.Restore ? plan.After != backup || !before.IsPartialUpdateOf(backup)
                             : before != backup || plan.After != Independent)
                throw new InvalidDataException("备份与当前配置不匹配。");
            try { await ProgramSlots(stream, before, plan.After, ct); }
            catch (Exception error)
            {
                Current = null;
                DebugLog.Write($"[背键] 写入未完成 {error.GetType().Name}，尝试回滚");
                using var rollback = new CancellationTokenSource(6000);
                var actual = await ReadSlots(stream, rollback.Token);
                if (actual != before && actual.IsPartialUpdateOf(backup))
                    await ProgramSlots(stream, actual, before, rollback.Token);
                throw;
            }
            Current = plan.After.Profile;
            if (plan.Restore) File.Delete(file);
            DebugLog.Write($"[背键] Claw 双槽回读一致，恢复原设置={plan.Restore}");
            return true;
        });
    }
}
