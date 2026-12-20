using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GameLocker.Services;

internal sealed class PawnIoRyzenSmu : IDisposable
{
    private const uint LoadModule = 0xA1B22084;
    private const uint Execute = 0xA1B22104;
    private const int FunctionNameSize = 32;
    private const uint SmuOk = 1;
    private readonly SafeFileHandle _device;
    private readonly Mutex _pci = new(false, @"Global\Access_PCI");
    private Mailbox _mp1;
    private uint _stapmCommand;
    private uint _slowCommand;
    private uint _fastCommand;

    private readonly record struct Mailbox(uint Message, uint Response, uint Arguments);

    private enum Cpu
    {
        Renoir = 1, Picasso = 2, RavenRidge = 6, RavenRidge2 = 7, Rembrandt = 10,
        VanGogh = 12, Cezanne = 13, Dali = 15, Lucienne = 22, Phoenix = 23, Phoenix2 = 24,
        Mendocino = 25, DragonRange = 28, HawkPoint = 30, StrixPoint = 31, StrixHalo = 32,
        KrackanPoint = 33, KrackanPoint2 = 34
    }

    private PawnIoRyzenSmu(SafeFileHandle device) => _device = device;

    public string Description { get; private set; } = "";

    public static PawnIoRyzenSmu Open(bool installIfMissing, CancellationToken cancellationToken)
    {
        SafeFileHandle OpenDevice(out int error)
        {
            IntPtr handle = PawnIoMsr.OpenDevice();
            error = Marshal.GetLastWin32Error();
            return new(handle, ownsHandle: true);
        }

        var device = OpenDevice(out int errorCode);
        if (device.IsInvalid && installIfMissing && errorCode is 2 or 3)
        {
            device.Dispose();
            string failure = PawnIoMsr.InstallDriver(cancellationToken);
            if (failure.Length > 0) throw new IOException(failure);
            for (int attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                device = OpenDevice(out errorCode);
                if (!device.IsInvalid || attempt == 4) break;
                device.Dispose();
                Thread.Sleep(400);
            }
        }
        if (device.IsInvalid)
        {
            var error = new Win32Exception(errorCode);
            device.Dispose();
            throw new IOException($"无法打开 PawnIO 设备（Windows {error.NativeErrorCode}）：{error.Message}", error);
        }

        PawnIoRyzenSmu? smu = null;
        try
        {
            smu = new(device);
            smu.EnterPciBus();
            try { smu.Initialize(); }
            finally { smu.ExitPciBus(); }
            return smu;
        }
        catch
        {
            smu?.Dispose();
            device.Dispose();
            throw;
        }
    }

    private void Initialize()
    {
        using var resource = typeof(PawnIoRyzenSmu).Assembly.GetManifestResourceStream("GameLocker.Resources.RyzenSMU.bin")
            ?? throw new IOException("安装包缺少签名的 RyzenSMU 模块");
        using var module = new MemoryStream();
        resource.CopyTo(module);
        byte[] data = module.ToArray();
        if (!DeviceIoControl(_device, LoadModule, data, data.Length, [], 0, out _, IntPtr.Zero))
            throw OperationError("RyzenSMU 模块加载失败");

        // CPU IDs are part of the pinned PawnIO.Modules 0.2.12 binary's interface.
        var cpu = (Cpu)BinaryPrimitives.ReadInt64LittleEndian(Call("ioctl_get_code_name", [], 8));
        _mp1 = cpu switch
        {
            Cpu.RavenRidge or Cpu.RavenRidge2 or Cpu.Picasso or Cpu.Dali
                or Cpu.Renoir or Cpu.Lucienne or Cpu.Cezanne => new(0x03B10528, 0x03B10564, 0x03B10998),
            Cpu.VanGogh or Cpu.Rembrandt or Cpu.Mendocino or Cpu.Phoenix or Cpu.Phoenix2
                or Cpu.HawkPoint => new(0x03B10528, 0x03B10578, 0x03B10998),
            Cpu.StrixPoint or Cpu.StrixHalo or Cpu.KrackanPoint or Cpu.KrackanPoint2
                => new(0x03B10928, 0x03B10978, 0x03B10998),
            Cpu.DragonRange => new(0x03B10530, 0x03B1057C, 0x03B109C4),
            _ => throw new NotSupportedException($"CPU 代号 {(int)cpu} 暂无已知的 AMD 功耗设置指令")
        };
        (_stapmCommand, _slowCommand, _fastCommand) = cpu switch
        {
            Cpu.RavenRidge or Cpu.RavenRidge2 or Cpu.Picasso or Cpu.Dali => (0x1Au, 0x1Cu, 0x1Bu),
            Cpu.DragonRange => (0x4Fu, 0x5Fu, 0x3Eu),
            _ => (0x14u, 0x16u, 0x15u)
        };
        Description = cpu.ToString();
        var table = Call("ioctl_resolve_pm_table", [], 16);
        ulong version = BinaryPrimitives.ReadUInt64LittleEndian(table);
        Description += $" / PM 0x{version:X}";
        if (version == 0 || BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(8)) == 0)
            throw new IOException($"{Description}，固件未提供有效的功耗数据表");
    }

    public void EnterPciBus()
    {
        try
        {
            if (!_pci.WaitOne(TimeSpan.FromMilliseconds(750)))
                throw new TimeoutException("AMD 功耗接口正忙，请重试");
        }
        catch (AbandonedMutexException) { /* Ownership has transferred to this thread. */ }
    }

    public void ExitPciBus() => _pci.ReleaseMutex();

    public double[] ReadLimits()
    {
        // Firmware can reject closely spaced transfers even after the mailbox becomes ready.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Call("ioctl_update_pm_table", [], 0);
                break;
            }
            catch (Win32Exception) when (attempt < 2)
            {
                Thread.Sleep(attempt == 0 ? 10 : 100);
            }
        }
        var table = Call("ioctl_read_pm_table", [], 24);
        // RyzenAdj uses these common offsets for STAPM, slow PPT and fast PPT.
        return [
            BinaryPrimitives.ReadSingleLittleEndian(table),
            BinaryPrimitives.ReadSingleLittleEndian(table.AsSpan(16)),
            BinaryPrimitives.ReadSingleLittleEndian(table.AsSpan(8))
        ];
    }

    public int SetLimit(int index, uint milliwatts)
    {
        uint command = index switch
        {
            0 => _stapmCommand,
            1 => _slowCommand,
            2 => _fastCommand,
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };

        // The module's high-level SMU call uses PSMU on these APUs. The limit commands use MP1.
        WaitForResponse();
        WriteRegister(_mp1.Response, 0);
        WriteRegister(_mp1.Arguments, milliwatts);
        for (uint offset = 4; offset < 24; offset += 4)
            WriteRegister(_mp1.Arguments + offset, 0);
        WriteRegister(_mp1.Message, command);
        uint status = WaitForResponse();
        if (index == 0 && _stapmCommand == 0x14 && status == 0xFE)
        {
            // RyzenAdj uses the PSMU STAPM command when MP1 does not implement it.
            var psmu = Call("ioctl_send_smu_command", [0x31, milliwatts, 0, 0, 0, 0, 0], 48);
            uint psmuStatus = BinaryPrimitives.ReadUInt32LittleEndian(psmu);
            return psmuStatus is SmuOk or 0 ? 0 : unchecked((int)psmuStatus);
        }
        return status == SmuOk ? 0 : unchecked((int)status);
    }

    private uint WaitForResponse()
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(Call("ioctl_read_smu_register", [_mp1.Response], 8));
            if (value != 0) return value;
            Thread.Sleep(1);
        } while (elapsed.ElapsedMilliseconds < 150);
        throw new TimeoutException($"AMD SMU 响应超时（{Description}）");
    }

    private void WriteRegister(uint address, uint value) => Call("ioctl_write_smu_register", [address, value], 0);

    private byte[] Call(string function, ulong[] arguments, int outputSize)
    {
        byte[] input = new byte[FunctionNameSize + sizeof(ulong) * arguments.Length];
        Encoding.ASCII.GetBytes(function, input);
        for (int i = 0; i < arguments.Length; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(FunctionNameSize + i * sizeof(ulong)), arguments[i]);
        byte[] output = new byte[outputSize];
        if (!DeviceIoControl(_device, Execute, input, input.Length, output, outputSize, out int returned, IntPtr.Zero))
            throw OperationError(function);
        if (returned != outputSize)
            throw new IOException($"{Description} / {function} 返回长度异常（{returned}/{outputSize}）");
        return output;
    }

    private Win32Exception OperationError(string operation)
    {
        int code = Marshal.GetLastWin32Error();
        return new(code, $"{Description} {operation}（Windows {code}）：{new Win32Exception(code).Message}".TrimStart());
    }

    public void Dispose()
    {
        _device.Dispose();
        _pci.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize,
        [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
