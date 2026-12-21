using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>界面操作音效种类</summary>
internal enum UiSoundKind
{
    /// <summary>焦点移动（方向键 / 左摇杆 / 切卡）</summary>
    Move,
    /// <summary>确认 / 打开 / 进入</summary>
    Confirm,
    /// <summary>开关切换 / 标签切换 / 调节选项 / 应用</summary>
    Select,
    /// <summary>返回 / 收起 / 取消 / 关闭</summary>
    Back,
    /// <summary>报错 / 操作失败 / 不可用提示</summary>
    Error,
    /// <summary>全屏模式下按下“开始游戏”的专属启动音效</summary>
    LaunchGame
}

/// <summary>
/// 低延迟界面音效引擎：
/// - 优先使用 Windows 原生 WASAPI Shared-Mode 事件驱动混音流（约 10ms 周期，多音轨无阻塞混音，无 winmm 垫层与 Reset 卡顿）；
/// - 监听默认音频输出设备变更事件热切换，不在每次播放前同步查 WinRT 设备 ID；
/// - 静音 3 秒后自动暂停流释放音频会话，0 后台占用；启动时异步预热消除首次冷启动延迟；
/// - 若极端环境无法初始化 WASAPI，自动降级到多句柄 waveOut 轮询播放（同样无 Reset 阻塞）。
/// </summary>
internal static class UiSound
{
    private const int SampleRate = 44100;
    private const double Volume = 0.55;

    private const uint AudclntStreamFlagsEventCallback = 0x00040000;
    private const uint AudclntStreamFlagsSrcDefaultQuality = 0x08000000;
    private const uint AudclntStreamFlagsAutoConvertPcm = 0x80000000;
    private const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);
    private const uint WaveMapper = 0xFFFFFFFF;
    private const int MaxVoices = 4;
    private const int IdleStopMilliseconds = 3000;

    private static readonly object LifecycleGate = new();
    private static readonly object VoiceGate = new();
    private static readonly Dictionary<UiSoundKind, short[]> Samples = [];
    private static readonly Voice[] Voices = new Voice[MaxVoices];

    private static Thread? _audioThread;
    private static AutoResetEvent? _wakeEvent;
    private static ManualResetEvent? _stopEvent;
    private static bool _deviceEventHooked;
    private static volatile bool _deviceDirty;
    private static volatile bool _muted;
    private static volatile bool _closing;

    /// <summary>当前是否运行在原生 WASAPI 低延迟路径（供诊断与测试确认）</summary>
    internal static bool UsingWasapi { get; private set; }
    internal static string LastWasapiStatus { get; private set; } = "";

    /// <summary>静音开关：true 后不再发声</summary>
    public static bool Muted { get => _muted; set => _muted = value; }

    private struct Voice
    {
        public bool Active;
        public UiSoundKind Kind;
        public short[] Data;
        public int Position;
    }

    /// <summary>异步预热全部音效样本并启动低延迟音频线程，消除首次按键冷启动延迟。</summary>
    public static void WarmUp()
    {
        if (_muted) return;
        EnsureStarted();
    }

    private static void EnsureStarted()
    {
        lock (LifecycleGate)
        {
            if (_closing) return;
            EnsureSamplesLoaded();
            HookDeviceChangeEvent();
            if (_audioThread is { IsAlive: true }) return;

            _wakeEvent ??= new AutoResetEvent(false);
            _stopEvent ??= new ManualResetEvent(false);
            _stopEvent.Reset();

            _audioThread = new Thread(AudioThreadMain)
            {
                IsBackground = true,
                Name = "GameLocker.UiSound",
                Priority = ThreadPriority.AboveNormal
            };
            _audioThread.SetApartmentState(ApartmentState.MTA);
            _audioThread.Start();
        }
    }

    private static void EnsureSamplesLoaded()
    {
        if (Samples.Count > 0) return;
        foreach (var kind in Enum.GetValues<UiSoundKind>())
            Samples[kind] = LoadSamples(kind);
    }

    private static void HookDeviceChangeEvent()
    {
        if (_deviceEventHooked) return;
        _deviceEventHooked = true;
        try
        {
            Windows.Media.Devices.MediaDevice.DefaultAudioRenderDeviceChanged += (_, _) =>
            {
                _deviceDirty = true;
                try { _wakeEvent?.Set(); } catch { }
            };
        }
        catch { /* 无 WinRT 媒体服务时仅依赖流失效重连 */ }
    }

    private static Feedback? _feedback;
    private static long _playVersion;
    public static long PlayVersion => Interlocked.Read(ref _playVersion);

    public static IDisposable BeginFeedback(UiSoundKind? fallback, bool immediate = false, bool alreadyPlayed = false)
        => new Feedback(fallback, immediate, alreadyPlayed);

    private sealed class Feedback : IDisposable
    {
        private readonly Feedback? _previous = _feedback;
        private UiSoundKind? _kind;
        private bool _explicit;
        private bool _played;

        public Feedback(UiSoundKind? fallback, bool immediate, bool alreadyPlayed)
        {
            _kind = fallback;
            _played = alreadyPlayed;
            if (immediate && !alreadyPlayed && fallback is { } kind && SettingsService.Current.UiSoundEnabled)
            {
                Play(kind);
                _played = true;
            }
            _feedback = this;
        }

        public void Set(UiSoundKind kind)
        {
            if (_explicit && _kind == UiSoundKind.Error) return;
            if (_explicit && _kind == UiSoundKind.LaunchGame && kind != UiSoundKind.Error) return;
            _explicit = true;
            _kind = kind;
            if ((!_played || kind is UiSoundKind.Error or UiSoundKind.LaunchGame)
                && SettingsService.Current.UiSoundEnabled)
            {
                _feedback = _previous;
                try { Play(kind); }
                finally { _feedback = this; }
                _played = true;
            }
        }

        public void Dispose()
        {
            _feedback = _previous;
            if (!_played && _kind is { } kind && SettingsService.Current.UiSoundEnabled) Play(kind);
        }
    }

    /// <summary>请求立即播放一次音效（非阻塞，极低延迟）。</summary>
    public static void Play(UiSoundKind kind)
    {
        if (_feedback is { } feedback)
        {
            feedback.Set(kind);
            return;
        }
        if (_muted || _closing) return;
        Interlocked.Increment(ref _playVersion);
        EnsureStarted();
        if (!Samples.TryGetValue(kind, out var data) || data.Length == 0) return;

        lock (VoiceGate)
        {
            // 启动游戏音效清掉短促的 Move 音，让启动和弦清晰干净
            if (kind == UiSoundKind.LaunchGame)
            {
                for (var i = 0; i < Voices.Length; i++)
                    if (Voices[i].Active && Voices[i].Kind != UiSoundKind.LaunchGame)
                        Voices[i].Active = false;
            }
            // 同类 Move/Select 替换旧实例，连按方向键利落不糊；跨类（如 Move 后按 Confirm）允许自然叠加
            var slot = -1;
            if (kind == UiSoundKind.Move)
            {
                for (var i = 0; i < Voices.Length; i++)
                    if (Voices[i].Active && Voices[i].Kind == UiSoundKind.Move) { slot = i; break; }
            }
            if (slot < 0)
            {
                for (var i = 0; i < Voices.Length; i++)
                    if (!Voices[i].Active) { slot = i; break; }
            }
            if (slot < 0)
            {
                // 全部占满时回收播放进度最靠后的音轨
                var furthest = -1;
                for (var i = 0; i < Voices.Length; i++)
                {
                    if (Voices[i].Position > furthest)
                    {
                        furthest = Voices[i].Position;
                        slot = i;
                    }
                }
            }
            Voices[slot] = new Voice { Active = true, Kind = kind, Data = data, Position = 0 };
        }
        try { _wakeEvent?.Set(); } catch { }
    }

    /// <summary>关闭音频线程并释放设备资源（应用退出时调用）。</summary>
    public static void Close()
    {
        Thread? thread;
        lock (LifecycleGate)
        {
            _closing = true;
            thread = _audioThread;
            _audioThread = null;
            try { _stopEvent?.Set(); } catch { }
            try { _wakeEvent?.Set(); } catch { }
        }
        if (thread is { IsAlive: true })
        {
            try { thread.Join(800); } catch { }
        }
        lock (VoiceGate)
        {
            Array.Clear(Voices, 0, Voices.Length);
        }
        lock (LifecycleGate)
        {
            _wakeEvent?.Dispose();
            _wakeEvent = null;
            _stopEvent?.Dispose();
            _stopEvent = null;
            _closing = false;
        }
    }

    private static void AudioThreadMain()
    {
        var wake = _wakeEvent!;
        var stop = _stopEvent!;
        var wasapi = TryOpenWasapi();
        if (wasapi is not null)
        {
            UsingWasapi = true;
            RunWasapiLoop(wasapi, wake, stop);
            return;
        }
        UsingWasapi = false;
        RunWaveOutFallbackLoop(wake, stop);
    }

    private static void RunWasapiLoop(WasapiSession session, AutoResetEvent wake, ManualResetEvent stop)
    {
        WasapiSession? current = session;
        var running = false;
        var lastActiveTick = Environment.TickCount64;
        var waitIdle = new WaitHandle[] { stop, wake };

        try
        {
            while (!stop.WaitOne(0))
            {
                if (_deviceDirty || current is null)
                {
                    _deviceDirty = false;
                    current?.Dispose();
                    current = TryOpenWasapi();
                    running = false;
                    if (current is null)
                    {
                        RunWaveOutFallbackLoop(wake, stop);
                        return;
                    }
                }

                if (!running)
                {
                    if (!HasActiveVoice())
                    {
                        var hit = WaitHandle.WaitAny(waitIdle);
                        if (hit == 0) return;
                        if (_deviceDirty) continue;
                    }
                    if (!HasActiveVoice()) continue;

                    // 先写一帧首包再启动流，保证第一拍零延迟直出
                    if (!current.FillBuffer(out var anyVoice))
                    {
                        _deviceDirty = true;
                        continue;
                    }
                    if (!current.Start())
                    {
                        _deviceDirty = true;
                        continue;
                    }
                    running = true;
                    if (anyVoice) lastActiveTick = Environment.TickCount64;
                }

                var waitRunning = new WaitHandle[] { stop, current.BufferEvent, wake };
                var idx = WaitHandle.WaitAny(waitRunning, 50);
                if (idx == 0) return;
                if (_deviceDirty) continue;

                if (!current.FillBuffer(out var hadVoice))
                {
                    _deviceDirty = true;
                    continue;
                }
                if (hadVoice)
                {
                    lastActiveTick = Environment.TickCount64;
                }
                else if (Environment.TickCount64 - lastActiveTick >= IdleStopMilliseconds)
                {
                    current.StopAndReset();
                    running = false;
                }
            }
        }
        finally
        {
            current?.Dispose();
        }
    }

    private static bool HasActiveVoice()
    {
        lock (VoiceGate)
        {
            for (var i = 0; i < Voices.Length; i++)
                if (Voices[i].Active) return true;
            return false;
        }
    }

    /// <summary>将当前全部活跃音轨混音为立体声 PCM16 帧写入目标缓冲，返回是否存在非静音音轨。</summary>
    private static bool MixStereoPcm16(IntPtr dest, int frames)
    {
        if (frames <= 0) return false;
        var any = false;
        var temp = new short[frames * 2];

        lock (VoiceGate)
        {
            for (var i = 0; i < Voices.Length; i++)
            {
                if (!Voices[i].Active) continue;
                any = true;
                var data = Voices[i].Data;
                var pos = Voices[i].Position;
                var take = Math.Min(frames, data.Length - pos);
                for (var f = 0; f < take; f++)
                {
                    int s = data[pos + f];
                    int l = temp[f * 2] + s;
                    int r = temp[f * 2 + 1] + s;
                    temp[f * 2] = (short)Math.Clamp(l, short.MinValue, short.MaxValue);
                    temp[f * 2 + 1] = (short)Math.Clamp(r, short.MinValue, short.MaxValue);
                }
                pos += take;
                if (pos >= data.Length) Voices[i].Active = false;
                else Voices[i].Position = pos;
            }
        }

        Marshal.Copy(temp, 0, dest, temp.Length);
        return any;
    }

    // ==================== WASAPI 底层封装 ====================

    private static WasapiSession? TryOpenWasapi()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioRenderClient? render = null;
        AutoResetEvent? bufferEvent = null;
        try
        {
            var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
            var type = Type.GetTypeFromCLSID(clsid);
            if (type is null) return null;
            enumerator = Activator.CreateInstance(type) as IMMDeviceEnumerator;
            if (enumerator is null) return null;

            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 0 /* eConsole */, out device) != 0 || device is null)
            { LastWasapiStatus = "GetDefaultAudioEndpoint failed"; return null; }

            var iidAudioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
            var hrAct = device.Activate(ref iidAudioClient, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var clientObj);
            if (hrAct != 0)
            { LastWasapiStatus = $"Activate hr=0x{hrAct:X8}"; return null; }
            client = clientObj as IAudioClient;
            if (client is null)
            { LastWasapiStatus = "cast IAudioClient null"; return null; }

            var format = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = 2,
                nSamplesPerSec = SampleRate,
                nAvgBytesPerSec = SampleRate * 4,
                nBlockAlign = 4,
                wBitsPerSample = 16,
                cbSize = 0
            };

            var fmtPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEX>());
            int hr;
            try
            {
                Marshal.StructureToPtr(format, fmtPtr, false);
                var sessionGuid = Guid.Empty;
                uint flags = AudclntStreamFlagsEventCallback | AudclntStreamFlagsAutoConvertPcm | AudclntStreamFlagsSrcDefaultQuality;
                hr = client.Initialize(0 /* SHARED */, flags, 0, 0, fmtPtr, ref sessionGuid);
            }
            finally { Marshal.FreeHGlobal(fmtPtr); }

            if (hr != 0) { LastWasapiStatus = $"Initialize hr=0x{hr:X8}"; return null; }

            bufferEvent = new AutoResetEvent(false);
            var hrEvt = client.SetEventHandle(bufferEvent.SafeWaitHandle.DangerousGetHandle());
            if (hrEvt != 0) { LastWasapiStatus = $"SetEventHandle hr=0x{hrEvt:X8}"; return null; }

            var hrSz = client.GetBufferSize(out var bufferFrames);
            if (hrSz != 0 || bufferFrames == 0) { LastWasapiStatus = $"GetBufferSize hr=0x{hrSz:X8}"; return null; }

            var iidRender = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
            var hrSvc = client.GetService(ref iidRender, out var renderObj);
            if (hrSvc != 0) { LastWasapiStatus = $"GetService hr=0x{hrSvc:X8}"; return null; }
            render = renderObj as IAudioRenderClient;
            if (render is null) { LastWasapiStatus = "cast IAudioRenderClient null"; return null; }

            LastWasapiStatus = $"OK frames={bufferFrames}";
            var session = new WasapiSession(client, render, bufferEvent, (int)bufferFrames);
            client = null;
            render = null;
            bufferEvent = null;
            return session;
        }
        catch (Exception ex)
        {
            LastWasapiStatus = "EX: " + ex.GetType().Name + " " + ex.Message;
            return null;
        }
        finally
        {
            bufferEvent?.Dispose();
            if (render is not null) Marshal.ReleaseComObject(render);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private sealed class WasapiSession(
        IAudioClient client,
        IAudioRenderClient render,
        AutoResetEvent bufferEvent,
        int bufferFrames) : IDisposable
    {
        public AutoResetEvent BufferEvent => bufferEvent;

        public bool Start() => client.Start() == 0;

        public void StopAndReset()
        {
            try { client.Stop(); } catch { }
            try { client.Reset(); } catch { }
        }

        public bool FillBuffer(out bool hadVoice)
        {
            hadVoice = false;
            var hr = client.GetCurrentPadding(out var padding);
            if (hr == AudclntEDeviceInvalidated) return false;
            if (hr != 0) return false;

            var available = bufferFrames - (int)padding;
            if (available <= 0)
            {
                hadVoice = HasActiveVoice();
                return true;
            }

            hr = render.GetBuffer((uint)available, out var dataPtr);
            if (hr == AudclntEDeviceInvalidated || hr != 0) return false;

            try
            {
                hadVoice = MixStereoPcm16(dataPtr, available);
            }
            finally
            {
                render.ReleaseBuffer((uint)available, 0);
            }
            return true;
        }

        public void Dispose()
        {
            StopAndReset();
            bufferEvent.Dispose();
            try { Marshal.ReleaseComObject(render); } catch { }
            try { Marshal.ReleaseComObject(client); } catch { }
        }
    }

    // ==================== waveOut 降级后备（多句柄免 Reset 阻塞） ====================

    private static void RunWaveOutFallbackLoop(AutoResetEvent wake, ManualResetEvent stop)
    {
        var handles = new IntPtr[3];
        var next = 0;
        var wait = new WaitHandle[] { stop, wake };
        var format = new WAVEFORMATEX
        {
            wFormatTag = 1,
            nChannels = 1,
            nSamplesPerSec = SampleRate,
            nAvgBytesPerSec = SampleRate * 2,
            nBlockAlign = 2,
            wBitsPerSample = 16,
            cbSize = 0
        };
        var activeBuffers = new (GCHandle Pin, IntPtr Header)[handles.Length];

        void CloseAll()
        {
            for (var i = 0; i < handles.Length; i++)
            {
                if (handles[i] != IntPtr.Zero)
                {
                    try { waveOutReset(handles[i]); } catch { }
                    if (activeBuffers[i].Header != IntPtr.Zero)
                    {
                        try { waveOutUnprepareHeader(handles[i], activeBuffers[i].Header, (uint)Marshal.SizeOf<WAVEHDR>()); } catch { }
                        Marshal.FreeHGlobal(activeBuffers[i].Header);
                        activeBuffers[i].Header = IntPtr.Zero;
                    }
                    if (activeBuffers[i].Pin.IsAllocated) activeBuffers[i].Pin.Free();
                    try { waveOutClose(handles[i]); } catch { }
                    handles[i] = IntPtr.Zero;
                }
            }
        }

        try
        {
            while (WaitHandle.WaitAny(wait) == 1)
            {
                if (_deviceDirty)
                {
                    _deviceDirty = false;
                    CloseAll();
                }

                short[]? toPlay = null;
                lock (VoiceGate)
                {
                    for (var i = 0; i < Voices.Length; i++)
                    {
                        if (!Voices[i].Active) continue;
                        toPlay = Voices[i].Data;
                        Voices[i].Active = false;
                        break;
                    }
                }
                if (toPlay is null) continue;

                var slot = next++ % handles.Length;
                if (handles[slot] == IntPtr.Zero &&
                    waveOutOpen(out handles[slot], WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0)
                    continue;

                if (activeBuffers[slot].Header != IntPtr.Zero)
                {
                    waveOutUnprepareHeader(handles[slot], activeBuffers[slot].Header, (uint)Marshal.SizeOf<WAVEHDR>());
                    Marshal.FreeHGlobal(activeBuffers[slot].Header);
                    activeBuffers[slot].Header = IntPtr.Zero;
                }
                if (activeBuffers[slot].Pin.IsAllocated) activeBuffers[slot].Pin.Free();

                var bytes = new byte[toPlay.Length * 2];
                Buffer.BlockCopy(toPlay, 0, bytes, 0, bytes.Length);
                var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                var hdrPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEHDR>());
                Marshal.StructureToPtr(new WAVEHDR
                {
                    lpData = pin.AddrOfPinnedObject(),
                    dwBufferLength = (uint)bytes.Length
                }, hdrPtr, false);
                activeBuffers[slot] = (pin, hdrPtr);

                if (waveOutPrepareHeader(handles[slot], hdrPtr, (uint)Marshal.SizeOf<WAVEHDR>()) == 0)
                    waveOutWrite(handles[slot], hdrPtr, (uint)Marshal.SizeOf<WAVEHDR>());
            }
        }
        finally { CloseAll(); }
    }

    // ==================== 音效样本加载与合成 ====================

    internal static short[] LoadSamples(UiSoundKind kind)
    {
        var rawBytes = CreatePcm(kind);
        var count = rawBytes.Length / 2;
        var result = new short[count];
        for (var i = 0; i < count; i++)
        {
            var s = (short)(rawBytes[i * 2] | (rawBytes[i * 2 + 1] << 8));
            result[i] = (short)Math.Clamp(Math.Round(s * Volume), short.MinValue, short.MaxValue);
        }
        return result;
    }

    internal static byte[] CreatePcm(UiSoundKind kind) => kind switch
    {
        UiSoundKind.Move => SynthesizeMove(),
        UiSoundKind.LaunchGame => SynthesizeLaunchGame(),
        UiSoundKind.Confirm => LoadPcmResource("UiSoundConfirm.wav"),
        UiSoundKind.Select => LoadPcmResource("UiSoundSelect.wav"),
        UiSoundKind.Back => LoadPcmResource("UiSoundBack.wav"),
        _ => LoadPcmResource("UiSoundError.wav")
    };

    /// <summary>极短清脆的焦点移动“嗒”音（26ms），连按方向键利落不拖尾。</summary>
    private static byte[] SynthesizeMove()
    {
        const int durationMs = 26;
        var count = SampleRate * durationMs / 1000;
        var duration = durationMs / 1000.0;
        var bytes = new byte[count * 2];

        const double startHz = 660.0, endHz = 840.0, decay = 0.0052, gain = 0.62, harmonic = 0.16;
        var phase = 0.0;
        var fadeOut = Math.Min(0.0035, duration / 7);
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)SampleRate;
            var freq = startHz + (endHz - startHz) * (t / duration);
            phase += 2 * Math.PI * freq / SampleRate;
            var v = (Math.Sin(phase) + harmonic * Math.Sin(phase * 2))
                    * SoftAttack(t, 0.0012) * Math.Exp(-t / decay) * gain;
            var tail = duration - t;
            if (tail < fadeOut) v *= tail / fadeOut;
            WriteSample(bytes, i, v * 12000);
        }
        return bytes;
    }

    /// <summary>
    /// 全屏模式“开始游戏”专属启动音效（1.20s）：
    /// 主机级启动结构（参考 PS5 / Switch / Steam Deck）：
    /// 1) 确定性状态变量带通能量推升 Whoosh（0→135ms 上扫蓄力，135→480ms 展开消散）
    /// 2) 瞬间点火触发音（t=0ms FM 玻璃感短音 E4+A4 + 紧凑低频点按）
    /// 3) 135ms 英雄感启动冲击（低音下潜 Boom + A 大调开阔五度/八度/大三/九音 FM 水晶和弦 + 温暖铺底）
    /// 4) 紧凑厅堂空间混响（0.78 干声 / 0.22 湿声）与温和母带归一化。
    /// </summary>
    private static byte[] SynthesizeLaunchGame()
    {
        const int durationMs = 1200;
        const double impactAt = 0.135;
        var count = SampleRate * durationMs / 1000;
        var duration = durationMs / 1000.0;
        var dry = new double[count];

        // 确定性 LCG 白噪声 + 2 极点状态变量带通滤波器（SVF）状态
        uint rng = 0x51A7C3D9;
        double svfLow = 0, svfBand = 0;
        const double svfDamp = 1.0 / 2.4; // Q ≈ 2.4

        double pickupThumpPhase = 0;
        double boomPhase = 0;
        double bodyA2Phase = 0;
        double bodyE3Phase = 0;

        for (var i = 0; i < count; i++)
        {
            var t = i / (double)SampleRate;

            // 1) 能量推升 Whoosh（0 -> 480ms）
            double whoosh = 0;
            if (t < 0.480)
            {
                rng = rng * 1664525u + 1013904223u;
                var noise = ((rng >> 8) / 16777215.0) * 2.0 - 1.0;

                double cutoffHz, whooshEnv;
                if (t < impactAt)
                {
                    var p = t / impactAt;
                    cutoffHz = 320.0 + (2600.0 - 320.0) * (p * p);
                    whooshEnv = RaisedCosineAttack(t, impactAt);
                }
                else
                {
                    var dt = t - impactAt;
                    var p = Math.Clamp(dt / (0.480 - impactAt), 0.0, 1.0);
                    cutoffHz = 2600.0 * Math.Pow(550.0 / 2600.0, p);
                    whooshEnv = Math.Exp(-dt / 0.125);
                }

                var f = Math.Clamp(2.0 * Math.Sin(Math.PI * cutoffHz / SampleRate), 0.0, 0.85);
                svfLow += f * svfBand;
                var svfHigh = noise - svfLow - svfDamp * svfBand;
                svfBand += f * svfHigh;
                whoosh = svfBand * whooshEnv * 0.26;
            }

            // 2) 点火触发音（t = 0ms）：按下 A 瞬间即有干脆反馈
            var pickupHz = 85.0 + 75.0 * Math.Exp(-t / 0.022);
            pickupThumpPhase += 2 * Math.PI * pickupHz / SampleRate;
            var pickupThump = Math.Sin(pickupThumpPhase) * RaisedCosineAttack(t, 0.002) * Math.Exp(-t / 0.045) * 0.22;
            var pickupChime =
                FmCrystal(t, 0.000, 329.63, 0.002, 0.095, 0.22, 2.0, 0.90, 0.035) + // E4
                FmCrystal(t, 0.000, 440.00, 0.002, 0.095, 0.18, 2.0, 0.90, 0.035);  // A4

            // 3) 135ms 英雄感启动冲击（低音 Boom + FM 水晶和弦 + 温暖铺底）
            double boom = 0;
            double chord = 0;
            double bodyPad = 0;
            if (t >= impactAt)
            {
                var dt = t - impactAt;

                var boomHz = 55.0 + 85.0 * Math.Exp(-dt / 0.055);
                boomPhase += 2 * Math.PI * boomHz / SampleRate;
                var subBoom = Math.Sin(boomPhase) * RaisedCosineAttack(dt, 0.003) * Math.Exp(-dt / 0.230) * 0.48;

                bodyA2Phase += 2 * Math.PI * 110.00 / SampleRate;
                bodyE3Phase += 2 * Math.PI * 164.81 / SampleRate;
                var midBodyEnv = RaisedCosineAttack(dt, 0.006) * Math.Exp(-dt / 0.380);
                var midBody = (Math.Sin(bodyA2Phase) * 0.26 + Math.Sin(bodyE3Phase) * 0.18) * midBodyEnv;
                boom = subBoom + midBody;

                // 温暖展开的支撑铺底（135ms -> 1050ms）
                var padEnv = RaisedCosineAttack(dt, 0.028) * Math.Exp(-dt / 0.460);
                bodyPad = (
                    Math.Sin(2 * Math.PI * 220.00 * dt) * 0.13 +
                    Math.Sin(2 * Math.PI * 329.63 * dt) * 0.11 +
                    Math.Sin(2 * Math.PI * 554.37 * dt) * 0.10
                ) * padEnv;
            }

            chord =
                FmCrystal(t, 0.135, 440.00, 0.003, 0.46, 0.26, 2.0, 1.30, 0.065) + // A4
                FmCrystal(t, 0.135, 659.25, 0.004, 0.50, 0.25, 2.0, 1.10, 0.060) + // E5
                FmCrystal(t, 0.145, 880.00, 0.006, 0.54, 0.21, 2.0, 0.85, 0.055) + // A5
                FmCrystal(t, 0.210, 554.37, 0.012, 0.48, 0.17, 2.0, 0.65, 0.050) + // C#5
                FmCrystal(t, 0.245, 987.77, 0.018, 0.42, 0.08, 2.0, 0.35, 0.040);  // B5

            dry[i] = whoosh + pickupThump + pickupChime + boom + chord + bodyPad;
        }

        // 4) 确定性厅堂空间混响（4 早期反射 + 3 阻尼梳状滤波 + 1 全通扩散）
        int[] erDelays = [750, 1280, 1897, 2690];
        double[] erGains = [0.18, 0.14, 0.10, 0.07];
        int[] combDelays = [1553, 1907, 2311];
        const double combFeedback = 0.56;
        const double combDamp = 0.34;
        var combBufs = new[] { new double[combDelays[0]], new double[combDelays[1]], new double[combDelays[2]] };
        var combIdx = new int[3];
        var combLp = new double[3];

        const int apDelay = 347;
        const double apGain = 0.5;
        var apBuf = new double[apDelay];
        var apIdx = 0;

        var mix = new double[count];
        for (var i = 0; i < count; i++)
        {
            var x = dry[i];
            var wet = 0.0;
            for (var e = 0; e < erDelays.Length; e++)
            {
                var src = i - erDelays[e];
                if (src >= 0) wet += dry[src] * erGains[e];
            }

            var combSum = 0.0;
            for (var c = 0; c < combBufs.Length; c++)
            {
                var buf = combBufs[c];
                var idx = combIdx[c];
                var delayed = buf[idx];
                combLp[c] += combDamp * (delayed - combLp[c]);
                buf[idx] = x + combLp[c] * combFeedback;
                combIdx[c] = (idx + 1) % buf.Length;
                combSum += delayed;
            }
            wet += combSum * 0.32;

            var apDelayed = apBuf[apIdx];
            var apOut = -apGain * wet + apDelayed;
            apBuf[apIdx] = wet + apGain * apOut;
            apIdx = (apIdx + 1) % apDelay;

            mix[i] = x * 0.78 + apOut * 0.22;
        }

        // 5) 母带处理：一阶隔直高通 -> 软饱和 -> 220ms 余弦淡出 -> 峰值归一化（17500 raw -> ~9625 post-Volume）
        const double fadeOut = 0.220;
        double prevX = 0, prevY = 0, peak = 0;
        for (var i = 0; i < count; i++)
        {
            var hp = mix[i] - prevX + 0.996 * prevY;
            prevX = mix[i];
            prevY = hp;

            var v = Math.Tanh(hp * 1.15);
            var t = i / (double)SampleRate;
            var tail = duration - t;
            if (tail < fadeOut)
            {
                var p = Math.Clamp(tail / fadeOut, 0.0, 1.0);
                v *= 0.5 - 0.5 * Math.Cos(Math.PI * p);
            }
            mix[i] = v;
            var abs = Math.Abs(v);
            if (abs > peak) peak = abs;
        }

        var scale = peak > 1e-6 ? 17500.0 / peak : 0.0;
        var bytes = new byte[count * 2];
        for (var i = 0; i < count; i++)
            WriteSample(bytes, i, mix[i] * scale);
        return bytes;
    }

    private static double FmCrystal(
        double t, double onset, double hz, double attack, double decay, double gain,
        double modRatio, double modIndex, double modDecay)
    {
        var dt = t - onset;
        if (dt < 0) return 0;
        var w = 2 * Math.PI * hz * dt;
        var w2 = w * 1.0022;
        var index = modIndex * Math.Exp(-dt / modDecay);
        var s1 = Math.Sin(w + index * Math.Sin(modRatio * w));
        var s2 = Math.Sin(w2 + index * Math.Sin(modRatio * w2));
        return (s1 + s2) * 0.5 * RaisedCosineAttack(dt, attack) * Math.Exp(-dt / decay) * gain;
    }

    private static double RaisedCosineAttack(double dt, double attackSeconds) =>
        dt >= attackSeconds ? 1.0 : 0.5 - 0.5 * Math.Cos(Math.PI * dt / attackSeconds);

    private static void WriteSample(byte[] bytes, int index, double value)
    {
        var sample = (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
        bytes[index * 2] = (byte)(sample & 0xFF);
        bytes[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
    }

    private static byte[] LoadPcmResource(string name)
    {
        var asm = typeof(UiSound).Assembly;
        using var stream = asm.GetManifestResourceStream($"GameLocker.Resources.{name}")
            ?? throw new InvalidOperationException($"缺少音效资源 {name}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var bytes = ms.ToArray();

        var pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            var id = BitConverter.ToInt32(bytes, pos);
            var size = BitConverter.ToInt32(bytes, pos + 4);
            if (id == 0x61746164) // 'data'
            {
                var pcm = new byte[size];
                Array.Copy(bytes, pos + 8, pcm, 0, size);
                return pcm;
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidOperationException($"{name} 中找不到 data 块");
    }

    private static double SoftAttack(double t, double attackSeconds) =>
        t < attackSeconds ? t / attackSeconds : 1.0;

    // ==================== COM & WinMM Interop ====================

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr format, ref Guid audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint numBufferFrames);
        [PreserveSig] int GetStreamLatency(out long hnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr deviceFormat);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint numFramesRequested, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint numFramesWritten, uint flags);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out IntPtr hwo, uint deviceId, ref WAVEFORMATEX format,
        IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr hwo, IntPtr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr hwo);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr hwo);
}
