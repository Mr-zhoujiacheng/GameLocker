using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>
/// 全掌机统一的背键自动接管与恢复服务：
/// - 只要开启包含背键的映射（或进入按手柄选键录入），若当前掌机背键无法直接识别（如微星 Claw 处于组合/禁用模式、
///   ROG Ally 处于默认宏修饰态、一号本需开启 HID 拦截态等），自动备份/接管背键为独立信号；
/// - 关闭映射或退出 GameLocker 时自动恢复原厂背键设置；
/// - 异常退出后下次启动若无活跃映射也会自动检测残留标记并恢复。
/// </summary>
internal static class HandheldBackTakeoverService
{
    internal enum BackTakeoverState
    {
        Idle,
        Working,
        NativeReady,
        TakenOver,
        Failed
    }

    private const uint RIM_TYPEHID = 2;
    private const uint RIDI_DEVICEINFO = 0x2000000B;

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object StateLock = new();
    private static volatile BackTakeoverState _state = BackTakeoverState.Idle;
    private static volatile string _detail = "";
    private static volatile bool _desiredActive;
    private static volatile bool _forceReapply;
    private static volatile bool _shuttingDown;
    private static volatile bool _rogTakenOver;
    private static volatile bool _oneXTakenOver;
    private static volatile bool _msiTakenOver;
    private static volatile bool _observedNativeRog;
    private static GamepadButtons _desiredButtons;
    private static IReadOnlyDictionary<string, string>? _desiredSignals;
    private static int _reconcileQueued;
    private static CancellationTokenSource? _delayedRestoreCts;

    internal static BackTakeoverState State => _state;
    internal static string Detail => _detail;
    internal static bool IsTakenOver => _msiTakenOver || _rogTakenOver || _oneXTakenOver;

    internal static event Action? StateChanged;

    private static string StateDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLocker");

    private static string RogMarkerPath => Path.Combine(StateDir, "RogAlly-back.takeover");
    private static string OneXMarkerPath => Path.Combine(StateDir, "OneX-back.takeover");

    internal static void NotifyNativeBackInput(string brand)
    {
        if (string.Equals(brand, "ROG", StringComparison.OrdinalIgnoreCase) && !_rogTakenOver)
            _observedNativeRog = true;
    }

    internal static bool AreAllRequestedCalibrated(GamepadButtons requested, IReadOnlyDictionary<string, string>? signals)
    {
        var masked = requested & GamepadService.BackButtonMask;
        if (masked == GamepadButtons.None || signals is null || signals.Count == 0) return false;
        foreach (var btn in BackButtonInputService.AllBackButtons)
        {
            if ((masked & btn) == 0) continue;
            var key = BackButtonInputService.KeyFor(btn);
            if (key is null || !signals.TryGetValue(key, out var val) || !BackButtonInputService.IsValidSignal(val))
                return false;
        }
        return true;
    }

    internal static void SyncDemand(
        bool wantActive,
        GamepadButtons activeBackButtons,
        IReadOnlyDictionary<string, string>? configuredSignals = null,
        bool immediateRestore = true)
    {
        if (_shuttingDown) return;

        var brand = HandheldButtonService.DetectedBrand;
        if (string.IsNullOrEmpty(brand))
        {
            SetState(BackTakeoverState.Idle, "");
            return;
        }

        // 所有用到的背键均已手动校准时，无需接管硬件，若此前已接管则恢复。
        var effectiveWant = wantActive && !AreAllRequestedCalibrated(activeBackButtons, configuredSignals);

        lock (StateLock)
        {
            _desiredActive = effectiveWant;
            _desiredButtons = activeBackButtons;
            _desiredSignals = configuredSignals;
            _delayedRestoreCts?.Cancel();
            _delayedRestoreCts?.Dispose();
            _delayedRestoreCts = null;

            if (!effectiveWant && !immediateRestore && IsTakenOver)
            {
                var cts = new CancellationTokenSource();
                _delayedRestoreCts = cts;
                _ = DelayRestoreAsync(cts);
                return;
            }
        }

        ScheduleReconcile();
    }

    internal static void RecoverOrphanedOnStartup()
    {
        if (_shuttingDown || _desiredActive) return;
        if (MsiBackProfile.HasPendingBackup() || File.Exists(RogMarkerPath) || File.Exists(OneXMarkerPath))
            ScheduleReconcile();
    }

    internal static void ReapplyAfterResume()
    {
        if (_shuttingDown || !_desiredActive) return;
        if (HandheldButtonService.DetectedBrand is "ROG" or "一号本" or "MSI Claw")
        {
            _forceReapply = true;
            ScheduleReconcile();
        }
    }

    internal static async Task ShutdownAsync()
    {
        _shuttingDown = true;
        lock (StateLock)
        {
            _desiredActive = false;
            _delayedRestoreCts?.Cancel();
            _delayedRestoreCts?.Dispose();
            _delayedRestoreCts = null;
        }

        if (!IsTakenOver && !MsiBackProfile.HasPendingBackup()
            && !File.Exists(RogMarkerPath) && !File.Exists(OneXMarkerPath))
            return;

        using var timeout = new CancellationTokenSource(6000);
        try
        {
            if (!await Gate.WaitAsync(5000, timeout.Token).ConfigureAwait(false)) return;
            try
            {
                await RestoreAllHardwareAsync(timeout.Token).ConfigureAwait(false);
            }
            finally { Gate.Release(); }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[背键] 退出恢复掌机背键异常：{ex.GetType().Name} {ex.Message}");
        }
    }

    internal static string DescribeStatus(GamepadDiagramBrand brand)
    {
        return _state switch
        {
            BackTakeoverState.Working => string.IsNullOrEmpty(_detail) ? "正在自动同步掌机背键状态…" : _detail,
            BackTakeoverState.TakenOver => string.IsNullOrEmpty(_detail)
                ? "已自动接管背键，关闭映射后自动恢复原设置。"
                : _detail,
            BackTakeoverState.NativeReady => string.IsNullOrEmpty(_detail)
                ? "已自动识别物理背键，关闭映射后自动释放。"
                : _detail,
            BackTakeoverState.Failed => string.IsNullOrEmpty(_detail)
                ? "自动接管背键未成功，请关闭其他手柄工具或使用手动校准。"
                : _detail,
            _ => brand switch
            {
                GamepadDiagramBrand.GenericPc => "通用手柄请将背键设为独立键盘键后校准。仅复制 ABXY 的背键无法单独区分。",
                _ => "开启映射时若未识别背键将自动接管，关闭映射后自动恢复原设置。"
            }
        };
    }

    private static async Task DelayRestoreAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(1500, cts.Token).ConfigureAwait(false);
            if (!cts.IsCancellationRequested && !_desiredActive && !_shuttingDown)
                ScheduleReconcile();
        }
        catch (OperationCanceledException) { }
    }

    private static void ScheduleReconcile()
    {
        if (Interlocked.Exchange(ref _reconcileQueued, 1) != 0) return;
        _ = Task.Run(ReconcileLoopAsync);
    }

    private static async Task ReconcileLoopAsync()
    {
        try
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                while (true)
                {
                    Interlocked.Exchange(ref _reconcileQueued, 0);
                    var want = _desiredActive && !_shuttingDown;
                    var force = _forceReapply;
                    _forceReapply = false;

                    using var cts = new CancellationTokenSource(10000);
                    if (want)
                        await EnsureActiveForCurrentBrandAsync(force, cts.Token).ConfigureAwait(false);
                    else
                        await RestoreAllHardwareAsync(cts.Token).ConfigureAwait(false);

                    if (Volatile.Read(ref _reconcileQueued) == 0) break;
                }
            }
            finally { Gate.Release(); }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[背键] 自动接管调度异常：{ex.GetType().Name} {ex.Message}");
        }
    }

    private static async Task EnsureActiveForCurrentBrandAsync(bool force, CancellationToken ct)
    {
        var brand = HandheldButtonService.DetectedBrand;
        switch (brand)
        {
            case "MSI Claw":
                await EnsureMsiClawAsync(force, ct).ConfigureAwait(false);
                break;

            case "ROG":
                EnsureRogAlly(force);
                break;

            case "一号本":
                EnsureOneXPlayer(force);
                break;

            case "拯救者":
            case "拯救者 Go S":
                SetState(BackTakeoverState.NativeReady, "已自动启用拯救者背键识别（关闭映射后自动释放）。");
                break;

            case "GPD":
                SetState(BackTakeoverState.NativeReady, "已自动启用 GPD 背键识别（关闭映射后自动释放）。");
                break;

            case "AYANEO":
                SetState(BackTakeoverState.NativeReady, "已自动启用 AYANEO 背键识别（关闭映射后自动释放）。");
                break;

            default:
                SetState(BackTakeoverState.Idle, "");
                break;
        }
    }

    private static async Task EnsureMsiClawAsync(bool force, CancellationToken ct)
    {
        if (!force && _msiTakenOver && MsiBackProfile.Current is { M1: > 0, M2: > 0 } cur && cur.M1 != cur.M2)
        {
            SetState(BackTakeoverState.TakenOver, "已自动接管微星背键（左 M2=[、右 M1=]），关闭映射后自动恢复原设置。");
            return;
        }

        SetState(BackTakeoverState.Working, "正在检测并自动接管微星背键…");
        try
        {
            var result = await MsiBackProfile.EnsureAutoTakeoverAsync(ct).ConfigureAwait(false);
            switch (result)
            {
                case MsiBackProfile.AutoTakeoverResult.TakenOver:
                    _msiTakenOver = true;
                    SetState(BackTakeoverState.TakenOver, "已自动接管微星背键（左 M2=[、右 M1=]），关闭映射后自动恢复原设置。");
                    break;
                case MsiBackProfile.AutoTakeoverResult.NativeReady:
                    _msiTakenOver = false;
                    var p = MsiBackProfile.Current;
                    var desc = p is { M1: > 0, M2: > 0 }
                        ? $"已自动识别微星背键（左 M2={KeySendService.Describe(p.M2, 0)}、右 M1={KeySendService.Describe(p.M1, 0)}）。"
                        : "已自动识别微星背键。";
                    SetState(BackTakeoverState.NativeReady, desc);
                    break;
                default:
                    SetState(BackTakeoverState.Failed, "当前微星手柄固件暂不支持自动接管，请在 MSI Center M 设为独立键或使用手动校准。");
                    break;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[背键] Claw 自动接管失败：{ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            var reason = ex switch
            {
                UnauthorizedAccessException => "微星手柄接口被占用，请关闭其他手柄工具后重新开启映射。",
                InvalidOperationException or InvalidDataException => ex.Message,
                OperationCanceledException => "微星手柄响应超时，请确认处于手柄模式后重试。",
                _ => $"微星背键自动接管失败（0x{ex.HResult:X8}），可尝试手动校准。"
            };
            SetState(BackTakeoverState.Failed, reason);
        }
    }

    private static void EnsureRogAlly(bool force)
    {
        if (!force && _rogTakenOver)
        {
            SetState(BackTakeoverState.TakenOver, "已自动接管 ROG 背键（M2=F17、M1=F18），关闭映射后自动恢复原设置。");
            return;
        }
        if (!force && _observedNativeRog && !File.Exists(RogMarkerPath))
        {
            SetState(BackTakeoverState.NativeReady, "已自动识别 ROG 背键，关闭映射后自动释放。");
            return;
        }

        SetState(BackTakeoverState.Working, "正在自动接管 ROG 背键…");
        if (TrySendRogFeaturePackets(BuildRogTakeoverPacket(), BuildRogReadyPacket()))
        {
            WriteMarker(RogMarkerPath);
            _rogTakenOver = true;
            DebugLog.Write("[背键] ROG Ally 已自动接管 M2=F17 / M1=F18");
            SetState(BackTakeoverState.TakenOver, "已自动接管 ROG 背键（M2=F17、M1=F18），关闭映射后自动恢复原设置。");
        }
        else
        {
            DebugLog.Write("[背键] ROG Ally 自动接管未命中 0xFF31 接口，保留键盘识别与校准");
            SetState(BackTakeoverState.NativeReady, "已启用 ROG 背键监听（若无响应请确认处于手柄模式或使用手动校准）。");
        }
    }

    private static void EnsureOneXPlayer(bool force)
    {
        if (!force && _oneXTakenOver)
        {
            SetState(BackTakeoverState.TakenOver, "已自动接管一号本背键，关闭映射后自动恢复原设置。");
            return;
        }

        SetState(BackTakeoverState.Working, "正在自动接管一号本背键…");
        if (TrySendOneXIntercept(enable: true))
        {
            WriteMarker(OneXMarkerPath);
            _oneXTakenOver = true;
            DebugLog.Write("[背键] 一号本 1A86:FE00 已开启 HID 背键接管");
            SetState(BackTakeoverState.TakenOver, "已自动接管一号本背键，关闭映射后自动恢复原设置。");
        }
        else
        {
            SetState(BackTakeoverState.NativeReady, "已启用一号本背键监听（串口机型请使用手动校准）。");
        }
    }

    private static async Task RestoreAllHardwareAsync(CancellationToken ct)
    {
        var hadAny = IsTakenOver || MsiBackProfile.HasPendingBackup()
            || File.Exists(RogMarkerPath) || File.Exists(OneXMarkerPath);
        if (!hadAny)
        {
            SetState(BackTakeoverState.Idle, "");
            return;
        }

        SetState(BackTakeoverState.Working, "正在恢复掌机原背键设置…");

        if (_msiTakenOver || MsiBackProfile.HasPendingBackup())
        {
            try
            {
                await MsiBackProfile.RestoreAutoTakeoverAsync(ct).ConfigureAwait(false);
                _msiTakenOver = false;
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[背键] Claw 自动恢复失败：{ex.GetType().Name} {ex.Message}");
            }
        }

        if (_rogTakenOver || File.Exists(RogMarkerPath))
        {
            if (TrySendRogFeaturePackets(BuildRogRestorePacket(), BuildRogReadyPacket()))
                DebugLog.Write("[背键] ROG Ally 已自动恢复默认 M1/M2 设置");
            DeleteMarker(RogMarkerPath);
            _rogTakenOver = false;
        }

        if (_oneXTakenOver || File.Exists(OneXMarkerPath))
        {
            if (TrySendOneXIntercept(enable: false))
                DebugLog.Write("[背键] 一号本 1A86:FE00 已自动恢复默认背键设置");
            DeleteMarker(OneXMarkerPath);
            _oneXTakenOver = false;
        }

        SetState(BackTakeoverState.Idle, "");
    }

    private static void SetState(BackTakeoverState state, string detail)
    {
        if (_state == state && string.Equals(_detail, detail, StringComparison.Ordinal)) return;
        _state = state;
        _detail = detail;
        try { StateChanged?.Invoke(); }
        catch { }
    }

    // =========================================================================
    // 已核实的硬件 HID 接管 / 恢复数据包构造（可单元测试）
    // =========================================================================

    /// <summary>ASUS ROG Ally / Ally X (0x5A, 0xD1, 0x02, btn_pair_m1_m2=0x08)：将左 M2 设为 F17(0x28)、右 M1 设为 F18(0x30)。</summary>
    internal static byte[] BuildRogTakeoverPacket()
    {
        var buf = new byte[64];
        buf[0] = 0x5A;
        buf[1] = 0xD1;
        buf[2] = 0x02; // xpad_cmd_set_mapping
        buf[3] = 0x08; // btn_pair_m1_m2
        buf[4] = 0x2C; // length = 44 (4 x 11-byte slots)
        // M2 primary -> Keyboard F17 (0x28)
        buf[5] = 0x02; buf[6] = 0x00; buf[7] = 0x28;
        // M1 primary -> Keyboard F18 (0x30)
        buf[27] = 0x02; buf[28] = 0x00; buf[29] = 0x30;
        return buf;
    }

    /// <summary>ASUS ROG Ally / Ally X 恢复默认：M2=KB_M2(0x8E)、M1=KB_M1(0x8F)。</summary>
    internal static byte[] BuildRogRestorePacket()
    {
        var buf = new byte[64];
        buf[0] = 0x5A;
        buf[1] = 0xD1;
        buf[2] = 0x02;
        buf[3] = 0x08;
        buf[4] = 0x2C;
        buf[5] = 0x02; buf[6] = 0x00; buf[7] = 0x8E;
        buf[16] = 0x02; buf[17] = 0x00; buf[18] = 0x8E;
        buf[27] = 0x02; buf[28] = 0x00; buf[29] = 0x8F;
        buf[38] = 0x02; buf[39] = 0x00; buf[40] = 0x8F;
        return buf;
    }

    internal static byte[] BuildRogReadyPacket()
    {
        var buf = new byte[64];
        buf[0] = 0x5A;
        buf[1] = 0xD1;
        buf[2] = 0x0A; // xpad_cmd_check_ready / apply
        buf[3] = 0x01;
        return buf;
    }

    /// <summary>OneXPlayer 1A86:FE00 0xB2 拦截开关包（enable=true 接管背键报告，enable=false 恢复原厂行为）。</summary>
    internal static byte[] BuildOneXInterceptPacket(bool enable)
    {
        var buf = new byte[64];
        buf[0] = 0xB2;
        buf[1] = 0xFF;
        buf[2] = enable ? (byte)0x03 : (byte)0x00;
        buf[3] = 0x01;
        buf[4] = 0x02;
        return buf;
    }

    private static bool TrySendRogFeaturePackets(params byte[][] packets)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var paths = FindHidDevicePaths(0x0B05, [0x1ABE, 0x1B4C], 0xFF31, 0xFF31);
        foreach (var path in paths)
        {
            try
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                var ok = true;
                foreach (var pkt in packets)
                {
                    if (!HidD_SetFeature(handle, pkt, pkt.Length))
                    {
                        ok = false;
                        break;
                    }
                    Thread.Sleep(25);
                }
                if (ok) return true;
            }
            catch { }
        }
        return false;
    }

    private static bool TrySendOneXIntercept(bool enable)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var paths = FindHidDevicePaths(0x1A86, [0xFE00], 0xFF00, 0xFFFF);
        var pkt = BuildOneXInterceptPacket(enable);
        var withReportId = new byte[65];
        Buffer.BlockCopy(pkt, 0, withReportId, 1, 64);

        foreach (var path in paths)
        {
            try
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                using var stream = new FileStream(handle, FileAccess.ReadWrite, 1, isAsync: false);
                try
                {
                    stream.Write(withReportId, 0, withReportId.Length);
                    stream.Flush();
                    return true;
                }
                catch
                {
                    stream.Write(pkt, 0, pkt.Length);
                    stream.Flush();
                    return true;
                }
            }
            catch { }
        }
        return false;
    }

    private static List<string> FindHidDevicePaths(uint vid, uint[] pids, ushort minUsagePage, ushort maxUsagePage)
    {
        var result = new List<string>();
        uint count = 0;
        var stride = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
        if (GetRawInputDeviceList(IntPtr.Zero, ref count, stride) != 0 || count == 0) return result;
        var buffer = Marshal.AllocHGlobal(checked((int)(count * stride)));
        try
        {
            var total = GetRawInputDeviceList(buffer, ref count, stride);
            if (total == uint.MaxValue) return result;
            for (var i = 0; i < total; i++)
            {
                var entry = Marshal.PtrToStructure<RAWINPUTDEVICELIST>(buffer + i * (int)stride);
                if (entry.dwType != RIM_TYPEHID) continue;
                var info = new RID_DEVICE_INFO { cbSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO>() };
                var size = info.cbSize;
                if (GetRawInputDeviceInfo(entry.hDevice, RIDI_DEVICEINFO, ref info, ref size) == uint.MaxValue) continue;
                if (info.hid.dwVendorId != vid) continue;
                if (Array.IndexOf(pids, info.hid.dwProductId) < 0) continue;
                if (info.hid.usUsagePage < minUsagePage || info.hid.usUsagePage > maxUsagePage) continue;
                var path = HandheldBackReports.DevicePath(entry.hDevice);
                if (!string.IsNullOrWhiteSpace(path)) result.Add(path);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return result;
    }

    private static void WriteMarker(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, DateTimeOffset.UtcNow.ToString("O"));
        }
        catch { }
    }

    private static void DeleteMarker(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICELIST { public nint hDevice; public uint dwType; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RID_DEVICE_INFO_HID
    {
        public uint dwVendorId, dwProductId, dwVersionNumber;
        public ushort usUsagePage, usUsage;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RID_DEVICE_INFO
    {
        [FieldOffset(0)] public uint cbSize;
        [FieldOffset(4)] public uint dwType;
        [FieldOffset(8)] public RID_DEVICE_INFO_HID hid;
        [FieldOffset(32)] private readonly ulong _pad;
    }

    [DllImport("user32.dll")]
    private static extern uint GetRawInputDeviceList(nint data, ref uint count, uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")]
    private static extern uint GetRawInputDeviceInfo(nint device, uint command, ref RID_DEVICE_INFO info, ref uint size);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);
}
