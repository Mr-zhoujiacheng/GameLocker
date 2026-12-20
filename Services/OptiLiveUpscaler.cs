using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;

namespace GameLocker.Services;

internal enum OptiSwitchResult { Pending, Applied, Inactive, Unsupported, NoBridge }

/// <summary>只对匹配的稳定版使用卡片组件。通信协议见 tools/OptiScalerLive/GameLockerUpscaler.h。</summary>
internal static class OptiLiveUpscaler
{
    private const string OriginalHash = "E2300905B2B7E6E14C8C4B02C0C555C4582FAFC92A2E36E117CE027B7E259D59";
    private const string FirstBridgeHash = "37F30A8ED1BB512654A0DE246E9B9BFF3A6155A21CF82B11313C7DE4DCC94F2A";
    private const string LiveHash = "06A97CC65FAE2B7F8FE8F4A3EC8B41FDDC9986E58F65C3568F3B7E8284CD16F0";
    private static int _sequence = Random.Shared.Next(1, 0x7fffff);
    internal readonly record struct Request(int Pid, int Id);
    internal readonly record struct Snapshot(string Engine, string Preset);

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static bool IsSupportedOriginal(string path)
    {
        try { return File.Exists(path) && Hash(path) is OriginalHash or FirstBridgeHash; }
        catch (Exception) { return false; }
    }

    internal static bool IsLiveBridge(string? path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && File.Exists(path) && Hash(path) == LiveHash; }
        catch (Exception) { return false; }
    }

    internal static string SelectProxy(string original)
    {
        var live = Path.Combine(AppContext.BaseDirectory, "Resources", "OptiScalerLive", "OptiScaler.dll");
        if (!IsSupportedOriginal(original)) return original;
        if (!File.Exists(live)) throw new FileNotFoundException("未找到超分实时切换组件");
        if (Hash(live) != LiveHash) throw new InvalidDataException("超分实时切换组件校验失败");
        return live;
    }

    // 仅更新 GameLocker 已备份的原版代理，保留首次注入前的备份、INI 和模型。
    internal static void UpgradeProxy(string original)
    {
        var live = SelectProxy(original);
        if (live == original) throw new InvalidDataException("当前代理不是支持的 v0.9.5 原版");
        var temp = original + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(live, temp);
            if (Hash(temp) != LiveHash || !IsSupportedOriginal(original))
                throw new InvalidDataException("代理文件已变化，请刷新后重试");
            File.Replace(temp, original, null);
        }
        finally { File.Delete(temp); }
    }

    internal static Request? Send(string? exePath, string upscaler, string fsr4Preset)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        var engine = upscaler switch
        {
            "auto" => 1, "dlss" => 2, "ffx" or "fsr31" => 3, "fsr4" => 4, "xess" => 5, _ => 0
        };
        if (engine == 0) return null;
        if (engine == 4 && int.TryParse(fsr4Preset, out var value) && value is >= 0 and <= 5)
            engine |= (value + 1) << 4;
        return WithMailbox<Request>(exePath, true, (pid, view) =>
        {
            var id = (Interlocked.Increment(ref _sequence) & 0x7fffff) << 8;
            view.Write(0, id | engine);
            return new Request(pid, id);
        });
    }

    // null 表示未连接。已连接但还没有超分上下文时 Engine 为空。
    internal static Snapshot? ReadCurrent(string? exePath) =>
        WithMailbox<Snapshot>(exePath, false, (_, view) =>
        {
            var active = view.ReadInt32(8);
            var engine = (active & 15) switch
            {
                2 => "dlss", 3 => "ffx", 4 => "fsr4", 5 => "xess",
                6 => "fsr21", 7 => "fsr22", 8 => "other", _ => ""
            };
            var preset = ((active >> 4) & 15) - 1;
            return new Snapshot(engine, engine == "fsr4" && preset is >= 0 and <= 5 ? preset.ToString() : "auto");
        });

    private static T? WithMailbox<T>(string? exePath, bool write, Func<int, MemoryMappedViewAccessor, T> action)
        where T : struct
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath));
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (!string.Equals(AppWindows.ExePathOf(process.Id), exePath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    using var map = MemoryMappedFile.OpenExisting(MapName(process.Id),
                        write ? MemoryMappedFileRights.ReadWrite : MemoryMappedFileRights.Read);
                    using var view = map.CreateViewAccessor(0, 12,
                        write ? MemoryMappedFileAccess.ReadWrite : MemoryMappedFileAccess.Read);
                    return action(process.Id, view);
                }
                catch (FileNotFoundException) { } // 原版或菜单尚未初始化
                catch (Exception ex) { if (write) DebugLog.Write($"[Opti] 发送超分选择失败：{ex.Message}"); }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        return null;
    }

    internal static OptiSwitchResult ReadResult(Request request)
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName(request.Pid), MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 8, MemoryMappedFileAccess.Read);
            var result = view.ReadInt32(4);
            if ((result & ~255) != request.Id) return OptiSwitchResult.Pending;
            return (result & 255) switch
            {
                1 => OptiSwitchResult.Applied,
                2 => OptiSwitchResult.Inactive,
                3 => OptiSwitchResult.Unsupported,
                _ => OptiSwitchResult.Pending
            };
        }
        catch (Exception) { return OptiSwitchResult.NoBridge; }
    }

    private static string MapName(int pid) => $@"Local\GameLocker.Opti.v2.{pid}";
}
