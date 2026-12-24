using System.Runtime.InteropServices;
using System.Text;

namespace GameLocker.Services;

/// <summary>
/// 通过 Intel 官方 Innovation Platform Framework（ipfsvc / ipfipc.dll）提权 IPC 会话读写封装功耗限制（PL1/PL2）。
/// IPF 通过 Intel 签名驱动直接写入 MCHBAR MMIO 镜像（0x59A0），不依赖关闭内存完整性（HVCI）；
/// 断开会话后 IPF 自动释放本客户端的限制请求，避免残留锁定。
/// </summary>
internal sealed class IntelIpfPower : IDisposable
{
    private const int EsifOk = 0;
    private const int PrimitiveGetRaplPowerLimit = 38;
    private const int PrimitiveSetRaplPowerLimit = 130;
    private const int PrimitiveSetRaplPowerLimitEnable = 222;
    private const uint EsifDataUint32 = 3;
    private const uint EsifDataString = 8;
    private const uint EsifDataPower = 26;
    private const byte InstancePl1 = 0;
    private const byte InstancePl2 = 1;

    private const string CpuParticipant = "TCPU";
    private const string ElevatedServer = "pipe://ipfsrv.elevated";
    private const string AppName = "GameLocker";
    private const string AppVersion = "1.0.0";
    private const string AppDescription = "GameLocker CPU Power";
    private const string ClientSdkVersion = "1.0.11402";

    private const int IpcInterfaceSize = 132;
    private const int IpcFunctionsOffset = 68;
    private const int AppInterfaceSetSize = 192;
    private const int SessionInfoSize = 4 + 64 + 20 + 64 + 1024 + 260 + 20;

    private static readonly object LifecycleGate = new();
    private static IntelIpfPower? _owner;

    private readonly object _gate = new();
    private readonly List<Delegate> _rooted = [];
    private readonly List<string> _seenParticipants = [];
    private IntPtr _library;
    private IntPtr _iface;
    private IntPtr _appSet;
    private IntPtr _sessionInfo;
    private ulong _session = ulong.MaxValue;
    private bool _initialized;
    private bool _connected;
    private bool _pumpStopped = true;
    private volatile bool _disposed;
    private volatile bool _created;
    private int _sessionLost;
    private ulong _esifHandle;
    private IntPtr _primitivePtr;
    private PrimitiveDelegate? _primitive;
    private ulong _cpuParticipant;
    private ulong _cpuDomain;
    private ulong _fallbackParticipant;
    private ulong _fallbackDomain;
    private string _cpuParticipantName = CpuParticipant;
    private string _fallbackParticipantName = "";

    private IpcExitDelegate? _ipcExit;
    private IpcSessionDestroyDelegate? _sessionDestroy;
    private IpcSessionDisconnectDelegate? _sessionDisconnect;

    internal bool IsActive =>
        !_disposed && _created && Volatile.Read(ref _sessionLost) == 0
        && _cpuParticipant != 0 && _cpuDomain != 0 && _primitive is not null;

    internal bool HasWritten { get; private set; }
    internal double LastReadbackPl1 { get; private set; }
    internal double LastReadbackPl2 { get; private set; }

    private IntelIpfPower() { }

    internal static string? ResolveIpcDllPath()
    {
        try
        {
            var store = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32", "DriverStore", "FileRepository");
            if (!Directory.Exists(store)) return null;

            foreach (var pattern in new[] { "ipf_cpu.inf_*", "ipf_*.inf_*" })
            {
                var hit = Directory.EnumerateDirectories(store, pattern)
                    .Select(dir => Path.Combine(dir, "ipfipc.dll"))
                    .Where(File.Exists)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (hit is not null) return hit;
            }
        }
        catch { }
        return null;
    }

    /// <summary>尝试连接本机 Intel IPF 提权会话；未安装或服务未运行时返回 null（不抛异常）。</summary>
    internal static IntelIpfPower? TryOpen(out string? reason)
    {
        reason = null;
        var dllPath = ResolveIpcDllPath();
        if (dllPath is null)
        {
            reason = "未检测到 Intel IPF（ipfipc.dll）";
            return null;
        }

        IntelIpfPower transport = new();
        lock (LifecycleGate)
        {
            if (_owner is not null)
            {
                reason = "上一个 Intel IPF 会话尚未释放";
                return null;
            }
            _owner = transport;
        }

        try
        {
            transport.Connect(dllPath);
            DebugLog.Write($"[功耗/IPF] 已连接 Intel IPF 会话：{transport._cpuParticipantName}={transport._cpuParticipant} domain={transport._cpuDomain}");
            return transport;
        }
        catch (Exception ex)
        {
            reason = "Intel IPF 连接失败：" + ex.Message;
            DebugLog.Write("[功耗/IPF] " + reason);
            transport.Dispose();
            return null;
        }
    }

    internal bool TryReadLimits(out double pl1Watts, out double pl2Watts)
    {
        pl1Watts = 0;
        pl2Watts = 0;
        lock (_gate)
        {
            if (!IsActive) return false;
            try
            {
                var p1 = GetPowerMilliwatts(InstancePl1);
                var p2 = GetPowerMilliwatts(InstancePl2);
                pl1Watts = p1 / 1000.0;
                pl2Watts = p2 / 1000.0;
                return pl1Watts is >= 1 and < 1000 && pl2Watts is >= 1 and < 1000;
            }
            catch (Exception ex)
            {
                DebugLog.Write("[功耗/IPF] 读取 RAPL 失败：" + ex.Message);
                return false;
            }
        }
    }

    internal (bool Ok, string Message) WriteLimits(int pl1Watts, int pl2Watts)
    {
        lock (_gate)
        {
            if (!IsActive) return (false, "Intel IPF 会话未就绪");
            try
            {
                var p1 = Math.Max(1, pl1Watts);
                var p2 = Math.Max(p1, pl2Watts);
                SetValue(PrimitiveSetRaplPowerLimitEnable, 1, EsifDataUint32, InstancePl1);
                SetValue(PrimitiveSetRaplPowerLimitEnable, 1, EsifDataUint32, InstancePl2);
                // 先写 PL2 再写 PL1，避免中间状态 PL1 > PL2
                SetValue(PrimitiveSetRaplPowerLimit, checked((uint)p2 * 1000u), EsifDataPower, InstancePl2);
                SetValue(PrimitiveSetRaplPowerLimit, checked((uint)p1 * 1000u), EsifDataPower, InstancePl1);
                HasWritten = true;

                Thread.Sleep(40);
                double rb1 = 0, rb2 = 0;
                var rbOk = false;
                try
                {
                    rb1 = GetPowerMilliwatts(InstancePl1) / 1000.0;
                    rb2 = GetPowerMilliwatts(InstancePl2) / 1000.0;
                    rbOk = rb1 is >= 1 and < 1000 && rb2 is >= 1 and < 1000;
                    if (rbOk)
                    {
                        LastReadbackPl1 = rb1;
                        LastReadbackPl2 = rb2;
                    }
                }
                catch { }

                DebugLog.Write(rbOk
                    ? $"[功耗/IPF] 已请求 PL1={p1}W PL2={p2}W，回读 MMIO/IPF={rb1:0.#}/{rb2:0.#}W"
                    : $"[功耗/IPF] 已请求 PL1={p1}W PL2={p2}W（未读回）");
                return (true, rbOk
                    ? $"Intel IPF 已写入 PL1={p1}W / PL2={p2}W（读回 {rb1:0.#}/{rb2:0.#}W）"
                    : $"Intel IPF 已写入 PL1={p1}W / PL2={p2}W");
            }
            catch (Exception ex)
            {
                DebugLog.Write("[功耗/IPF] 写入 RAPL 失败：" + ex.Message);
                return (false, "Intel IPF 写入失败：" + ex.Message);
            }
        }
    }

    private void Connect(string dllPath)
    {
        _library = NativeLibrary.Load(dllPath);
        _iface = AllocZeroed(256);
        Marshal.WriteInt32(_iface, 0, 8); // eIfaceTypeIpfIpc
        Marshal.WriteInt16(_iface, 4, 1); // IPC_INTERFACE_VERSION
        Marshal.WriteInt16(_iface, 6, IpcInterfaceSize);
        WriteAscii(_iface, 48, ClientSdkVersion);

        var getIfacePtr = NativeLibrary.GetExport(_library, "GetIpcInterface");
        var getIface = Marshal.GetDelegateForFunctionPointer<GetIpcInterfaceDelegate>(getIfacePtr);
        Check(getIface(_iface), "GetIpcInterface");

        var fnInit = ReadFn<IpcInitDelegate>(_iface, 0);
        _ipcExit = ReadFn<IpcExitDelegate>(_iface, 1);
        var fnSetApp = ReadFn<IpcSetAppIfaceDelegate>(_iface, 2);
        var fnCreate = ReadFn<IpcSessionCreateDelegate>(_iface, 3);
        _sessionDestroy = ReadFn<IpcSessionDestroyDelegate>(_iface, 4);
        var fnConnect = ReadFn<IpcSessionConnectDelegate>(_iface, 5);
        _sessionDisconnect = ReadFn<IpcSessionDisconnectDelegate>(_iface, 6);
        var fnWaitForStop = ReadFn<IpcSessionWaitForStopDelegate>(_iface, 7);

        Check(fnInit(), "Ipc_Init");
        _initialized = true;

        BuildAppInterfaceSet();
        Check(fnSetApp(_appSet), "Ipc_SetAppIface");

        _sessionInfo = AllocZeroed(SessionInfoSize);
        Marshal.WriteInt32(_sessionInfo, 0, 1);
        WriteAscii(_sessionInfo, 4, AppName);
        WriteAscii(_sessionInfo, 4 + 64, AppVersion);
        WriteAscii(_sessionInfo, 4 + 64 + 20, AppDescription);
        WriteAscii(_sessionInfo, 4 + 64 + 20 + 64 + 1024, ElevatedServer);

        _session = fnCreate(_sessionInfo);
        if (_session is ulong.MaxValue or 0)
            throw new IOException("无法创建 IPF 提权会话");

        Check(fnConnect(_session), "IpcSession_Connect");
        _connected = true;

        var currentSession = _session;
        _pumpStopped = false;
        var pump = new Thread(() => RunPump(currentSession, fnWaitForStop))
        {
            IsBackground = true,
            Name = "GameLocker.IntelIpf"
        };
        try { pump.Start(); }
        catch
        {
            _pumpStopped = true;
            throw;
        }

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!IsActive && Volatile.Read(ref _sessionLost) == 0 && DateTime.UtcNow < deadline)
            Thread.Sleep(25);

        if (!IsActive && _fallbackParticipant != 0 && _fallbackDomain != 0)
        {
            _cpuParticipant = _fallbackParticipant;
            _cpuDomain = _fallbackDomain;
            _cpuParticipantName = _fallbackParticipantName;
        }

        if (!IsActive)
        {
            string seen;
            lock (_gate) seen = string.Join(",", _seenParticipants);
            throw new IOException($"IPF 未在超时内返回 TCPU 封装域（已见参与者：{(seen.Length > 0 ? seen : "无")}）");
        }
    }

    private void RunPump(ulong currentSession, IpcSessionWaitForStopDelegate waitForStop)
    {
        try { waitForStop(currentSession); }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _sessionLost, 1);
            lock (_gate)
            {
                _pumpStopped = true;
                if (_disposed) ReleaseNativeResources();
            }
        }
    }

    private void BuildAppInterfaceSet()
    {
        _appSet = AllocZeroed(AppInterfaceSetSize);
        Marshal.WriteInt32(_appSet, 0, 0); // eIfaceTypeApplication
        Marshal.WriteInt16(_appSet, 4, 4); // APP_INTERFACE_VERSION (64-bit handles)
        Marshal.WriteInt16(_appSet, 6, AppInterfaceSetSize);

        void SetSlot(int index, IntPtr ptr) => Marshal.WriteIntPtr(_appSet, 8 + index * IntPtr.Size, ptr);

        SetSlot(0, Root<AppCreateDelegate>(OnCreate));
        SetSlot(1, Root<HandleDelegate>(_ => { Interlocked.Exchange(ref _sessionLost, 1); return EsifOk; }));
        SetSlot(2, Root<HandleDelegate>(_ => EsifOk));
        SetSlot(3, Root<HandleDelegate>(_ => EsifOk));
        SetSlot(4, Root<StringDelegate>(ptr => WriteEsifString(ptr, AppVersion)));
        SetSlot(5, Root<CommandDelegate>((_, _, _, _) => EsifOk));
        SetSlot(6, Root<IntroDelegate>((_, ptr) => WriteEsifString(ptr, AppName)));
        SetSlot(7, Root<StringDelegate>(ptr => WriteEsifString(ptr, AppDescription)));
        SetSlot(8, Root<StringDelegate>(ptr => WriteEsifString(ptr, AppName)));
        SetSlot(9, Root<StatusDelegate>((_, _, _, _) => EsifOk));
        SetSlot(10, Root<ParticipantCreateDelegate>(OnParticipant));
        SetSlot(11, Root<Handle2Delegate>((_, participant) =>
        {
            if (participant == _cpuParticipant) Interlocked.Exchange(ref _sessionLost, 1);
            return EsifOk;
        }));
        SetSlot(12, Root<DomainCreateDelegate>(OnDomain));
        SetSlot(13, Root<Handle3Delegate>((_, participant, domain) =>
        {
            if (participant == _cpuParticipant && domain == _cpuDomain)
                Interlocked.Exchange(ref _sessionLost, 1);
            return EsifOk;
        }));
        SetSlot(14, Root<EventDelegate>((_, _, _, _, _) => EsifOk));
    }

    private int OnCreate(IntPtr interfaceSet, ulong handle, IntPtr appHandleOut, IntPtr appData, int state)
    {
        _esifHandle = handle;
        if (appHandleOut != IntPtr.Zero)
            Marshal.WriteInt64(appHandleOut, 0x474C4B52); // 'GLKR'
        _primitivePtr = Marshal.ReadIntPtr(interfaceSet, 8 + 15 * IntPtr.Size + 2 * IntPtr.Size);
        if (_primitivePtr != IntPtr.Zero)
            _primitive = Marshal.GetDelegateForFunctionPointer<PrimitiveDelegate>(_primitivePtr);
        _created = true;
        return EsifOk;
    }

    private int OnParticipant(ulong app, ulong participant, IntPtr data, int state)
    {
        // AppParticipantData (pack 1): version+reserved(4), fDriverType(20), fDeviceType(20), fName(20)
        var name = ReadEsifString(data, 4 + 2 * Marshal.SizeOf<EsifData>());
        if (!string.IsNullOrWhiteSpace(name))
        {
            lock (_gate)
            {
                if (_seenParticipants.Count < 32 && !_seenParticipants.Contains(name, StringComparer.OrdinalIgnoreCase))
                    _seenParticipants.Add(name);
            }
        }
        if (string.Equals(name, CpuParticipant, StringComparison.OrdinalIgnoreCase))
        {
            _cpuParticipant = participant;
            _cpuParticipantName = name;
        }
        else if (_fallbackParticipant == 0
            && (string.Equals(name, "B0D4", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "PROC", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "INT3401", StringComparison.OrdinalIgnoreCase)))
        {
            _fallbackParticipant = participant;
            _fallbackParticipantName = name;
        }
        return EsifOk;
    }

    private int OnDomain(ulong app, ulong participant, ulong domain, IntPtr data, int state)
    {
        if (participant == _cpuParticipant && _cpuDomain == 0)
            _cpuDomain = domain;
        else if (participant == _fallbackParticipant && _fallbackDomain == 0)
            _fallbackDomain = domain;
        return EsifOk;
    }

    private uint GetPowerMilliwatts(byte instance)
    {
        var buf = Marshal.AllocHGlobal(sizeof(uint));
        try
        {
            Marshal.WriteInt32(buf, 0);
            var req = default(EsifData);
            var resp = new EsifData { Type = EsifDataPower, Buf = buf, BufLen = sizeof(uint) };
            Check(_primitive!(_esifHandle, _cpuParticipant, _cpuDomain, ref req, ref resp, PrimitiveGetRaplPowerLimit, instance),
                $"GET_RAPL_POWER_LIMIT/{instance}");
            return unchecked((uint)Marshal.ReadInt32(buf));
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private void SetValue(int primitiveId, uint value, uint dataType, byte instance)
    {
        var buf = Marshal.AllocHGlobal(sizeof(uint));
        try
        {
            Marshal.WriteInt32(buf, unchecked((int)value));
            var req = new EsifData { Type = dataType, Buf = buf, BufLen = sizeof(uint), DataLen = sizeof(uint) };
            var resp = default(EsifData);
            Check(_primitive!(_esifHandle, _cpuParticipant, _cpuDomain, ref req, ref resp, primitiveId, instance),
                $"primitive {primitiveId}/{instance}");
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_connected && _sessionDisconnect is not null)
                    _sessionDisconnect(_session);
            }
            catch { }
            if (_pumpStopped) ReleaseNativeResources();
        }
    }

    private void ReleaseNativeResources()
    {
        try
        {
            if (_session is not (ulong.MaxValue or 0) && _sessionDestroy is not null)
                _sessionDestroy(_session);
            if (_initialized && _ipcExit is not null)
                _ipcExit();
        }
        catch { return; }

        FreePtr(ref _sessionInfo);
        FreePtr(ref _appSet);
        FreePtr(ref _iface);
        if (_library != IntPtr.Zero)
        {
            NativeLibrary.Free(_library);
            _library = IntPtr.Zero;
        }
        _rooted.Clear();
        lock (LifecycleGate)
        {
            if (ReferenceEquals(_owner, this)) _owner = null;
        }
    }

    private static T ReadFn<T>(IntPtr iface, int index) where T : Delegate
    {
        var ptr = Marshal.ReadIntPtr(iface, IpcFunctionsOffset + index * IntPtr.Size);
        if (ptr == IntPtr.Zero) throw new IOException($"IPF 函数表索引 {index} 为空");
        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    private IntPtr Root<T>(T callback) where T : Delegate
    {
        _rooted.Add(callback);
        return Marshal.GetFunctionPointerForDelegate(callback);
    }

    private static IntPtr AllocZeroed(int size)
    {
        var ptr = Marshal.AllocHGlobal(size);
        for (var i = 0; i < size; i++) Marshal.WriteByte(ptr, i, 0);
        return ptr;
    }

    private static void FreePtr(ref IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        Marshal.FreeHGlobal(ptr);
        ptr = IntPtr.Zero;
    }

    private static void WriteAscii(IntPtr basePtr, int offset, string value)
    {
        var bytes = Encoding.ASCII.GetBytes(value);
        Marshal.Copy(bytes, 0, IntPtr.Add(basePtr, offset), bytes.Length);
    }

    private static string ReadEsifString(IntPtr structPtr, int fieldOffset)
    {
        if (structPtr == IntPtr.Zero) return "";
        var buf = Marshal.ReadIntPtr(structPtr, fieldOffset + 4);
        return buf == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(buf) ?? "";
    }

    private static int WriteEsifString(IntPtr esifDataPtr, string value)
    {
        if (esifDataPtr == IntPtr.Zero) return EsifOk;
        var data = Marshal.PtrToStructure<EsifData>(esifDataPtr);
        if (data.Buf == IntPtr.Zero || data.BufLen == 0) return EsifOk;
        var bytes = Encoding.ASCII.GetBytes(value + '\0');
        var count = Math.Min(bytes.Length, (int)data.BufLen);
        Marshal.Copy(bytes, 0, data.Buf, count);
        data.DataLen = (uint)count;
        data.Type = EsifDataString;
        Marshal.StructureToPtr(data, esifDataPtr, false);
        return EsifOk;
    }

    private static void Check(int rc, string what)
    {
        if (rc != EsifOk)
            throw new IOException($"{what} 失败（ESIF 0x{rc:X}）");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct EsifData
    {
        public uint Type;
        public IntPtr Buf;
        public uint BufLen;
        public uint DataLen;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetIpcInterfaceDelegate(IntPtr iface);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IpcInitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void IpcExitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IpcSetAppIfaceDelegate(IntPtr appSet);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong IpcSessionCreateDelegate(IntPtr sessionInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void IpcSessionDestroyDelegate(ulong session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IpcSessionConnectDelegate(ulong session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void IpcSessionDisconnectDelegate(ulong session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void IpcSessionWaitForStopDelegate(ulong session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int PrimitiveDelegate(
        ulong esifHandle, ulong participant, ulong domain,
        ref EsifData request, ref EsifData response, int primitiveId, byte instance);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AppCreateDelegate(IntPtr interfaceSet, ulong handle, IntPtr appHandleOut, IntPtr appData, int state);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int HandleDelegate(ulong handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Handle2Delegate(ulong first, ulong second);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Handle3Delegate(ulong first, ulong second, ulong third);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StringDelegate(IntPtr esifData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IntroDelegate(ulong app, IntPtr esifData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CommandDelegate(ulong app, uint argc, IntPtr argv, IntPtr response);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StatusDelegate(ulong app, int command, uint input, IntPtr output);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ParticipantCreateDelegate(ulong app, ulong participant, IntPtr data, int state);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DomainCreateDelegate(ulong app, ulong participant, ulong domain, IntPtr data, int state);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EventDelegate(ulong app, ulong participant, ulong domain, IntPtr data, IntPtr guid);
}
