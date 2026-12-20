using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace GameLocker.Services;

/// <summary>
/// 通过 PawnIO 内核驱动直接读取硬件级 CPU 温度与封装功耗（同时支持 Intel 与 AMD 平台）：
/// - Intel：加载签名 IntelMSR.bin
///   · 温度：IA32_TEMPERATURE_TARGET(0x1A2) TjMax + IA32_PACKAGE_THERM_STATUS(0x1B1) / 每核 0x19C
///   · 功耗：MSR_RAPL_POWER_UNIT(0x606) + MSR_PKG_ENERGY_STATUS(0x611) 差分
/// - AMD：加载签名 RyzenSMU.bin（经 Global\Access_PCI 互斥锁安全访问）
///   · 温度：SMN 0x00059800 (THM_TCON_CUR_TMP)，按 Linux k10temp / LibreHardwareMonitor 标准解码（含 bit19 -49℃ 区间与早期 Zen1 Tctl 偏移）
///   · 功耗：已知移动/掌机 APU 平台读取 PM Table 实时 PPT 功耗（经上下限合法性校验防误读）
/// </summary>
internal static class PawnIoMsr
{
    private const uint DeviceType = 41394u << 16;
    private const int FnNameLength = 32;
    private const uint IoctlExecute = 0x841 << 2;
    private const uint IoctlLoad = 0x821 << 2;
    private const string DevicePath = @"\\?\GLOBALROOT\Device\PawnIO";

    // Intel MSRs
    private const uint MsrTemperatureTarget = 0x1A2;
    private const uint MsrPackageThermStatus = 0x1B1;
    private const uint MsrThermStatus = 0x19C;
    private const uint MsrRaplPowerUnit = 0x606;
    private const uint MsrPkgEnergyStatus = 0x611;

    // AMD SMN
    private const uint AmdSmnCurTemp = 0x00059800;

    private static readonly object Gate = new();
    private static readonly Mutex PciMutex = new(false, @"Global\Access_PCI");
    private static bool _tried;
    private static IntPtr _device = new(-1);
    private static bool _isAmd;
    private static bool _amdPmTableReady;
    private static int _amdCodeName;
    private static double _amdTctlOffset;

    // Intel RAPL 差分基线
    private static double _intelEnergyUnit;
    private static bool _hasIntelEnergyBaseline;
    private static uint _lastIntelEnergyRaw;
    private static long _lastIntelEnergyTick;
    private static double _lastIntelPower = double.NaN;

    /// <summary>初始化结果（写入诊断文件）</summary>
    public static string Status { get; private set; } = "未尝试";

    /// <summary>驱动与模块是否可用</summary>
    public static bool Available { get; private set; }

    /// <summary>当前识别的 CPU 平台是否為 AMD</summary>
    public static bool IsAmdCpu => _isAmd;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string path, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr device, uint code, byte[] inBuffer, uint inSize,
        byte[]? outBuffer, uint outSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

    /// <summary>
    /// 打开 PawnIO 设备并按 CPU 厂商加载 IntelMSR 或 RyzenSMU 模块（只尝试一次）。
    /// <paramref name="installIfMissing"/> 只在提权进程里传 true：驱动缺失时静默安装。
    /// </summary>
    public static bool EnsureReady(bool installIfMissing = false, CancellationToken cancellationToken = default)
    {
        lock (Gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Available) return true;
            // 若此前仅以只读方式探测失败（未尝试安装驱动），本次带 installIfMissing=true 允许重试并静默安装。
            if (_tried && !installIfMissing) return false;
            _tried = true;
            try
            {
                if (_device != new IntPtr(-1))
                {
                    try { CloseHandle(_device); } catch { }
                    _device = new IntPtr(-1);
                }
                (_isAmd, _amdTctlOffset) = DetectCpuVendor();

                _device = OpenDevice();
                if (_device == new IntPtr(-1) && installIfMissing)
                {
                    Status = "驱动未安装，正在静默安装…";
                    var installResult = InstallDriver(cancellationToken);
                    if (installResult.Length > 0)
                    {
                        Status = installResult;
                        return false;
                    }
                    // 安装器返回成功后设备节点可能还要一小会儿才就绪，短暂重试几次
                    for (var attempt = 0; attempt < 5 && _device == new IntPtr(-1); attempt++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Thread.Sleep(400);
                        _device = OpenDevice();
                    }
                }
                if (_device == new IntPtr(-1))
                {
                    Status = "PawnIO 设备打不开（需要管理员权限或驱动未安装）";
                    return false;
                }

                if (_isAmd)
                    return InitAmdLocked();
                return InitIntelLocked();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Status = "PawnIO 异常：" + ex.Message;
                return false;
            }
        }
    }

    private static bool InitIntelLocked()
    {
        var module = ReadModule("IntelMSR.bin");
        if (module is null)
        {
            Status = "安装包缺少 IntelMSR 模块";
            return false;
        }
        if (!DeviceIoControl(_device, DeviceType | IoctlLoad, module, (uint)module.Length,
                null, 0, out _, IntPtr.Zero))
        {
            Status = "IntelMSR 模块加载失败 err=" + Marshal.GetLastWin32Error();
            return false;
        }

        Available = true;
        // 预先读取 Intel RAPL 能量单位（bits 8..12 = 1/2^ESU 焦耳）
        if (ReadMsrUnlocked(MsrRaplPowerUnit, out var unitRaw))
        {
            var esu = (int)((unitRaw >> 8) & 0x1F);
            if (esu is > 0 and < 32) _intelEnergyUnit = Math.Pow(0.5, esu);
        }
        Status = "Intel 就绪（MSR 温度" + (_intelEnergyUnit > 0 ? " + RAPL 功耗" : "") + "）";
        return true;
    }

    private static bool InitAmdLocked()
    {
        var module = ReadModule("RyzenSMU.bin");
        if (module is null)
        {
            Status = "安装包缺少 RyzenSMU 模块";
            return false;
        }
        if (!DeviceIoControl(_device, DeviceType | IoctlLoad, module, (uint)module.Length,
                null, 0, out _, IntPtr.Zero))
        {
            Status = "RyzenSMU 模块加载失败 err=" + Marshal.GetLastWin32Error();
            return false;
        }

        Available = true;
        _amdPmTableReady = false;
        _amdCodeName = 0;

        if (TryEnterPci(300))
        {
            try
            {
                if (ExecuteSmuUnlocked("ioctl_get_code_name", [], 8, out var codeBytes))
                    _amdCodeName = (int)BinaryPrimitives.ReadInt64LittleEndian(codeBytes);

                // 仅在已知布局的 AMD 移动/掌机 APU 上解析 PM Table（用于实时功耗采集）
                if (IsKnownAmdApuCodeName(_amdCodeName)
                    && ExecuteSmuUnlocked("ioctl_resolve_pm_table", [], 16, out var pmInfo))
                {
                    var version = BinaryPrimitives.ReadUInt64LittleEndian(pmInfo);
                    var size = BinaryPrimitives.ReadUInt64LittleEndian(pmInfo.AsSpan(8));
                    _amdPmTableReady = version != 0 && size >= 24;
                }
            }
            catch { }
            finally { ExitPci(); }
        }

        Status = $"AMD 就绪（RyzenSMU code={_amdCodeName}" + (_amdPmTableReady ? "，含 PM Table 功耗" : "，SMN 温度") + "）";
        return true;
    }

    /// <summary>已知采用 RyzenAdj 标准 PM Table 头部布局（STAPM/Fast/Slow 偏移 0..20）的 AMD APU 代号</summary>
    private static bool IsKnownAmdApuCodeName(int code) => code is
        1 /* Renoir */ or 2 /* Picasso */ or 6 /* RavenRidge */ or 7 /* RavenRidge2 */
        or 10 /* Rembrandt */ or 12 /* VanGogh */ or 13 /* Cezanne */ or 15 /* Dali */
        or 22 /* Lucienne */ or 23 /* Phoenix */ or 24 /* Phoenix2 */ or 25 /* Mendocino */
        or 30 /* HawkPoint */ or 31 /* StrixPoint */ or 32 /* StrixHalo */
        or 33 /* KrackanPoint */ or 34 /* KrackanPoint2 */;

    private static (bool IsAmd, double TctlOffset) DetectCpuVendor()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var vendor = key?.GetValue("VendorIdentifier") as string ?? "";
            var name = key?.GetValue("ProcessorNameString") as string ?? "";
            var isAmd = vendor.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                || name.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);
            if (!isAmd) return (false, 0);

            // 早期 Zen1 / Zen+ X 系列存在固定 Tctl 偏移（k10temp 标准表）；Zen2/3/4/5 与所有 APU 偏移均为 0
            double offset = 0;
            if (name.Contains("1600X", StringComparison.OrdinalIgnoreCase)
                || name.Contains("1700X", StringComparison.OrdinalIgnoreCase)
                || name.Contains("1800X", StringComparison.OrdinalIgnoreCase))
                offset = 20.0;
            else if (name.Contains("2700X", StringComparison.OrdinalIgnoreCase))
                offset = 10.0;
            else if (name.Contains("Threadripper 19", StringComparison.OrdinalIgnoreCase)
                     || name.Contains("Threadripper 29", StringComparison.OrdinalIgnoreCase))
                offset = 27.0;
            return (true, offset);
        }
        catch
        {
            return (false, 0);
        }
    }

    private static bool TryEnterPci(int timeoutMs)
    {
        try { return PciMutex.WaitOne(timeoutMs); }
        catch (AbandonedMutexException) { return true; }
        catch { return false; }
    }

    private static void ExitPci()
    {
        try { PciMutex.ReleaseMutex(); } catch { }
    }

    internal static IntPtr OpenDevice() =>
        CreateFileW(DevicePath, 0xC0000000u, 3u, IntPtr.Zero, 3u, 0x80u, IntPtr.Zero);

    /// <summary>用随包附带的安装器静默安装驱动；成功返回空串，失败返回原因</summary>
    internal static string InstallDriver(CancellationToken cancellationToken)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "PawnIO_setup.exe");
        if (!File.Exists(exe)) return "未找到 PawnIO_setup.exe，无法安装驱动";
        cancellationToken.ThrowIfCancellationRequested();
        Process? process = null;
        try
        {
            var psi = new ProcessStartInfo(exe, "-install -silent")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            process = Process.Start(psi);
            if (process is null) return "PawnIO 安装器启动失败";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try { process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                }
                catch (Exception ex) { DebugLog.Write("[PawnIO] 安装器终止失败：" + ex.Message); }
                if (cancellationToken.IsCancellationRequested) throw;
                return "PawnIO 安装失败：等待 90 秒超时，已终止本次安装器";
            }
            // 0=成功；3010=需要重启（此时驱动一般已可用）
            return process.ExitCode is 0 or 3010
                ? ""
                : "PawnIO 安装失败 exit=" + process.ExitCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return "PawnIO 安装异常：" + ex.Message;
        }
        finally { process?.Dispose(); }
    }

    /// <summary>读取嵌入的签名 PawnIO 模块（签名校验由驱动完成）</summary>
    private static byte[]? ReadModule(string fileSuffix)
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var name = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(fileSuffix, StringComparison.OrdinalIgnoreCase));
            if (name is null) return null;
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null) return null;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static bool ReadMsrUnlocked(uint index, out ulong value)
    {
        value = 0;
        if (!Available || _isAmd || _device == new IntPtr(-1)) return false;
        byte[] input = new byte[FnNameLength + 8];
        var fnName = Encoding.ASCII.GetBytes("ioctl_read_msr");
        Buffer.BlockCopy(fnName, 0, input, 0, fnName.Length);
        Buffer.BlockCopy(BitConverter.GetBytes((ulong)index), 0, input, FnNameLength, 8);
        var output = new byte[8];
        if (!DeviceIoControl(_device, DeviceType | IoctlExecute, input, (uint)input.Length,
                output, (uint)output.Length, out var returned, IntPtr.Zero) || returned < 8)
            return false;
        value = BitConverter.ToUInt64(output, 0);
        return true;
    }

    private static bool ExecuteSmuUnlocked(string function, ulong[] arguments, int outputSize, out byte[] output)
    {
        output = outputSize > 0 ? new byte[outputSize] : [];
        if (!Available || !_isAmd || _device == new IntPtr(-1)) return false;
        var input = new byte[FnNameLength + sizeof(ulong) * arguments.Length];
        Encoding.ASCII.GetBytes(function, input);
        for (var i = 0; i < arguments.Length; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(FnNameLength + i * sizeof(ulong)), arguments[i]);
        return DeviceIoControl(_device, DeviceType | IoctlExecute, input, (uint)input.Length,
            outputSize > 0 ? output : null, (uint)outputSize, out var returned, IntPtr.Zero)
            && returned >= outputSize;
    }

    /// <summary>读一个 Intel MSR（EAX 在低 32 位、EDX 在高 32 位）</summary>
    internal static bool ReadMsr(uint index, out ulong value)
    {
        lock (Gate)
        {
            return ReadMsrUnlocked(index, out value);
        }
    }

    internal static bool WritePackagePowerLimit(ulong value)
    {
        lock (Gate)
        {
            if (!Available || _isAmd || _device == new IntPtr(-1)) return false;
            var input = new byte[FnNameLength + 16];
            Encoding.ASCII.GetBytes("ioctl_write_msr").CopyTo(input, 0);
            BitConverter.GetBytes(0x610UL).CopyTo(input, FnNameLength);
            BitConverter.GetBytes(value).CopyTo(input, FnNameLength + 8);
            return DeviceIoControl(_device, DeviceType | IoctlExecute, input, (uint)input.Length,
                null, 0, out _, IntPtr.Zero);
        }
    }

    /// <summary>读取 CPU 封装温度（℃）；Intel 走 MSR、AMD 走 RyzenSMU SMN 0x59800；不可用返回 NaN</summary>
    public static double ReadTemperature()
    {
        if (!Available) return double.NaN;
        return _isAmd ? ReadAmdTemperature() : ReadIntelTemperature();
    }

    private static double ReadIntelTemperature()
    {
        // TjMax（异常值按 100℃ 处理）
        var tjMax = 100u;
        if (ReadMsr(MsrTemperatureTarget, out var target))
        {
            var value = (uint)(target >> 16) & 0xFF;
            if (value is > 0 and < 130) tjMax = value;
        }

        // 封装温度（首选）
        if (ReadMsr(MsrPackageThermStatus, out var package) && (package & 0x8000_0000) != 0)
            return (double)tjMax - ((package >> 16) & 0x7F);

        // 回退：逐核读 0x19C 取最高（需要把当前线程临时绑到对应核心）
        var best = double.NaN;
        var cores = Math.Min(Environment.ProcessorCount, 64);
        for (var core = 0; core < cores; core++)
        {
            var previous = SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(1UL << core));
            if (previous == UIntPtr.Zero) continue;
            try
            {
                if (!ReadMsr(MsrThermStatus, out var status) || (status & 0x8000_0000) == 0) continue;
                var value = (double)tjMax - ((status >> 16) & 0x7F);
                if (double.IsNaN(best) || value > best) best = value;
            }
            finally
            {
                SetThreadAffinityMask(GetCurrentThread(), previous);
            }
        }
        return best;
    }

    private static double ReadAmdTemperature()
    {
        lock (Gate)
        {
            if (!Available || !_isAmd || _device == new IntPtr(-1)) return double.NaN;
            if (!TryEnterPci(200)) return double.NaN;
            try
            {
                if (!ExecuteSmuUnlocked("ioctl_read_smu_register", [AmdSmnCurTemp], 8, out var rawBytes))
                    return double.NaN;
                var reg = BinaryPrimitives.ReadUInt32LittleEndian(rawBytes);
                if (reg == 0 || reg == 0xFFFF_FFFF) return double.NaN;
                // Linux k10temp / LibreHardwareMonitor 标准解码：
                // bits[31:21] = raw * 0.125 ℃；bit[19] = 1 表示 -49℃~206℃ 扩展区间
                var temp = ((reg >> 21) & 0x7FFu) * 0.125;
                if ((reg & (1u << 19)) != 0) temp -= 49.0;
                temp -= _amdTctlOffset;
                return temp is > 0 and < 130 ? Math.Round(temp, 1) : double.NaN;
            }
            catch
            {
                return double.NaN;
            }
            finally
            {
                ExitPci();
            }
        }
    }

    /// <summary>
    /// 读取硬件级 CPU 封装功耗（W）：
    /// - Intel：MSR_PKG_ENERGY_STATUS(0x611) 能量计数器差分
    /// - AMD APU：RyzenSMU PM Table 实时 PPT 功耗（经限值合理性校验）
    /// 不可用时返回 NaN（由调用方回退 WMI EnergyMeter）。
    /// </summary>
    public static double ReadPackagePower()
    {
        if (!Available) return double.NaN;
        return _isAmd ? ReadAmdPackagePower() : ReadIntelPackagePower();
    }

    private static double ReadIntelPackagePower()
    {
        lock (Gate)
        {
            if (!Available || _isAmd || _intelEnergyUnit <= 0) return double.NaN;
            if (!ReadMsrUnlocked(MsrPkgEnergyStatus, out var raw)) return double.NaN;
            var cur = unchecked((uint)raw);
            var now = Environment.TickCount64;
            if (!_hasIntelEnergyBaseline)
            {
                _lastIntelEnergyRaw = cur;
                _lastIntelEnergyTick = now;
                _hasIntelEnergyBaseline = true;
                return double.NaN;
            }
            var dtMs = now - _lastIntelEnergyTick;
            if (dtMs < 250) return _lastIntelPower; // 避免过短采样窗口放大噪声
            var deltaTicks = unchecked(cur - _lastIntelEnergyRaw);
            _lastIntelEnergyRaw = cur;
            _lastIntelEnergyTick = now;
            var watts = deltaTicks * _intelEnergyUnit / (dtMs / 1000.0);
            if (double.IsFinite(watts) && watts is >= 0.1 and < 500)
            {
                _lastIntelPower = Math.Round(watts, 1);
                return _lastIntelPower;
            }
            return double.NaN;
        }
    }

    private static double ReadAmdPackagePower()
    {
        lock (Gate)
        {
            if (!Available || !_isAmd || !_amdPmTableReady || _device == new IntPtr(-1)) return double.NaN;
            if (!TryEnterPci(200)) return double.NaN;
            try
            {
                if (!ExecuteSmuUnlocked("ioctl_update_pm_table", [], 0, out _)) return double.NaN;
                if (!ExecuteSmuUnlocked("ioctl_read_pm_table", [], 24, out var table)) return double.NaN;

                // RyzenAdj 通用 APU PM Table 头部：[0]=stapm_limit [4]=stapm_val [8]=fast_limit [12]=fast_val [16]=slow_limit [20]=slow_val
                var stapmLimit = BinaryPrimitives.ReadSingleLittleEndian(table.AsSpan(0));
                var stapmVal = BinaryPrimitives.ReadSingleLittleEndian(table.AsSpan(4));
                var fastLimit = BinaryPrimitives.ReadSingleLittleEndian(table.AsSpan(8));
                var fastVal = BinaryPrimitives.ReadSingleLittleEndian(table.AsSpan(12));
                var slowLimit = BinaryPrimitives.ReadSingleLittleEndian(table.AsSpan(16));
                var slowVal = BinaryPrimitives.ReadSingleLittleEndian(table.AsSpan(20));

                // 严格校验三个上限均落在合理 APU 功耗区间，防止固件表偏移变化导致误读垃圾值
                if (!float.IsFinite(stapmLimit) || !float.IsFinite(fastLimit) || !float.IsFinite(slowLimit)
                    || stapmLimit is < 2f or > 250f || fastLimit is < 2f or > 250f || slowLimit is < 2f or > 250f)
                    return double.NaN;

                // 优先取实时瞬时功耗 fast_value，回退 slow_value / stapm_value
                var watts = float.IsFinite(fastVal) && fastVal is >= 0.2f and <= 300f ? fastVal
                    : float.IsFinite(slowVal) && slowVal is >= 0.2f and <= 300f ? slowVal
                    : float.IsFinite(stapmVal) && stapmVal is >= 0.2f and <= 300f ? stapmVal
                    : double.NaN;
                return double.IsFinite(watts) ? Math.Round(watts, 1) : double.NaN;
            }
            catch
            {
                return double.NaN;
            }
            finally
            {
                ExitPci();
            }
        }
    }

    /// <summary>释放设备句柄（助手退出时调用）</summary>
    public static void Close()
    {
        lock (Gate)
        {
            if (_device != new IntPtr(-1))
            {
                try { CloseHandle(_device); } catch { }
                _device = new IntPtr(-1);
            }
            Available = false;
            _tried = false;
            _amdPmTableReady = false;
            _hasIntelEnergyBaseline = false;
            _lastIntelPower = double.NaN;
        }
    }
}
