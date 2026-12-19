using GameLocker.Services;
using System.Runtime.InteropServices;
using static GameLocker.Services.HandheldBackReports;
using static GameLocker.Services.GamepadButtons;

internal static class BackReportTests
{
    [DllImport("user32.dll")]
    private static extern uint GetRegisteredRawInputDevices(nint data, ref uint count, uint size);

    private static uint Registrations()
    {
        uint count = 0;
        if (GetRegisteredRawInputDevices(0, ref count, (uint)(8 + IntPtr.Size)) == uint.MaxValue)
            throw new InvalidOperationException("Cannot inspect Raw Input registrations");
        return count;
    }

    // 内存手柄只收发模拟帧，不访问实际 HID，也不写设备或用户配置。
    private sealed class MockClaw : MemoryStream
    {
        internal MsiBackProfile.Slots State = new(2, "040033FFFFFFFF", "040034FFFFFFFF");
        internal int Saves;
        internal bool RejectLeft;
        private byte[]? _reply;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> memory, CancellationToken cancellationToken = default)
        {
            var p = memory.ToArray();
            if (p.Length != 64 || p[0] != 15 || p[3] != 60) throw new Exception("Bad Claw header");
            var address = (p[6] << 8) | p[7];
            if (p[4] is 4 or 0x21 && (p[5] != 1 || p[8] != 7 || address is not (0xBB or 0x164)))
                throw new Exception("Bad slot");
            switch (p[4])
            {
                case 0x26:
                    p[0] = 16; p[4] = 0x27; p[5] = 1; p[6] = State.Function; _reply = p; break;
                case 4:
                    p[0] = 16; p[4] = 5;
                    Convert.FromHexString(address == 0xBB ? State.Right : State.Left).CopyTo(p, 9);
                    _reply = p; break;
                case 0x24 when p[5] == 1: State = State with { Function = p[6] }; break;
                case 0x21:
                    var value = Convert.ToHexString(p, 9, 7);
                    if (address == 0xBB) State = State with { Right = value };
                    else if (!RejectLeft) State = State with { Left = value };
                    break;
                case 0x22: Saves++; break;
                default: throw new Exception("Unexpected command");
            }
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_reply == null) throw new Exception("Missing reply");
            _reply.CopyTo(buffer);
            _reply = null;
            return ValueTask.FromResult(64);
        }
    }

    private static async Task CheckClawSetup(Action<bool,string> check)
    {
        using var fake = new MockClaw();
        var original = await MsiBackProfile.ReadSlots(fake, default);
        var independent = new MsiBackProfile.Slots(0, "040059FFFFFFFF", "040058FFFFFFFF");
        check(original.Function == 2 && fake.Saves == 0, "inspection never saves profiles");
        await MsiBackProfile.ProgramSlots(fake, original, independent, default);
        check(fake.State.Profile == new MsiBackProfile(0xDD,0xDB) && fake.Saves == 1, "A2VM independent macro slots verified");
        await MsiBackProfile.ProgramSlots(fake, independent, original, default);
        check(fake.State == original && fake.Saves == 2, "restore original slots and combination mode");
        fake.RejectLeft = true;
        var rejected = false;
        try { await MsiBackProfile.ProgramSlots(fake, original, independent, default); }
        catch (IOException) { rejected = true; }
        check(rejected && fake.Saves == 2 && fake.State.IsPartialUpdateOf(original), "refuse saving an unverified slot pair");
        check(!(fake.State with { Left = "040050FFFFFFFF" }).IsPartialUpdateOf(original), "do not overwrite unrelated changes");

        // Automatic takeover -> skip when already native -> automatic restore lifecycle
        var tempBak = Path.Combine(Path.GetTempPath(), $"gl-test-claw-{Guid.NewGuid():N}.bak");
        try
        {
            using var autoMock = new MockClaw();
            var r1 = await MsiBackProfile.EnsureAutoTakeoverOnStreamAsync(autoMock, tempBak, default);
            check(r1 == MsiBackProfile.AutoTakeoverResult.TakenOver && File.Exists(tempBak)
                && autoMock.State.Profile == new MsiBackProfile(0xDD, 0xDB), "auto takeover activates independent keys on unrecognized combo mode");

            var r2 = await MsiBackProfile.EnsureAutoTakeoverOnStreamAsync(autoMock, tempBak, default);
            check(r2 == MsiBackProfile.AutoTakeoverResult.TakenOver && autoMock.Saves == 1, "idempotent auto takeover does not rewrite flash");

            var restored = await MsiBackProfile.RestoreAutoTakeoverOnStreamAsync(autoMock, tempBak, default);
            check(restored && !File.Exists(tempBak) && autoMock.State == original, "auto restore reverts original slots and deletes backup");

            // Already native independent keys: skip takeover completely
            autoMock.State = new(0, "040095FFFFFFFF", "040096FFFFFFFF"); // F16 / F17
            var savesBefore = autoMock.Saves;
            var rNative = await MsiBackProfile.EnsureAutoTakeoverOnStreamAsync(autoMock, tempBak, default);
            check(rNative == MsiBackProfile.AutoTakeoverResult.NativeReady && !File.Exists(tempBak) && autoMock.Saves == savesBefore,
                "already recognized independent keys skip takeover");
        }
        finally
        {
            if (File.Exists(tempBak)) File.Delete(tempBak);
        }
    }

    private static void CheckListenerRestart(Action<bool,string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        var baseline = Registrations();
        using (var service = new HandheldButtonService())
        {
            service.BeginCapture(_ => { });
            check(SpinWait.SpinUntil(() => Registrations() > baseline, 3000), "Win32 Raw Input registration during calibration");
            service.EndCapture();
            service.Sync(true, false);
            // Allow the previous message loop to process WM_QUIT before checking the replacement.
            Thread.Sleep(350);
            check(SpinWait.SpinUntil(() => Registrations() > baseline, 3000), "immediate calibration-to-listener handoff");
        }
        check(SpinWait.SpinUntil(() => Registrations() == baseline, 3000), "Win32 Raw Input unregistration on shutdown");
    }

    internal static void Run(Action<bool,string> check)
    {
        const string claw = "MSI Claw", model = "Claw 8 AI+ A2VM";
        check(MsiBackProfile.CanConfigure(model, 0x217) && MsiBackProfile.CanConfigure(model, 0x219)
            && MsiBackProfile.CanConfigure(model, 0x221) && MsiBackProfile.CanConfigure(model, 0x224)
            && MsiBackProfile.CanConfigure("Claw 7 AI+ A2VM", 0x224)
            && MsiBackProfile.CanConfigure("Claw A1M", 0x166)
            && !MsiBackProfile.CanConfigure(model, 0x211) && !MsiBackProfile.CanConfigure(model, 0x500)
            && !MsiBackProfile.CanConfigure("ROG Ally", 0x219), "Claw verified layout auto-takeover allowlist");
        var rogTakeover = HandheldBackTakeoverService.BuildRogTakeoverPacket();
        var rogRestore = HandheldBackTakeoverService.BuildRogRestorePacket();
        var rogReady = HandheldBackTakeoverService.BuildRogReadyPacket();
        check(rogTakeover.Length == 64 && rogTakeover[0] == 0x5A && rogTakeover[1] == 0xD1 && rogTakeover[2] == 0x02 && rogTakeover[3] == 0x08
            && rogTakeover[7] == 0x28 && rogTakeover[29] == 0x30
            && rogRestore[7] == 0x8E && rogRestore[18] == 0x8E && rogRestore[29] == 0x8F && rogRestore[40] == 0x8F
            && rogReady[2] == 0x0A && rogReady[3] == 0x01, "ROG Ally M1/M2 F17/F18 takeover and default restore packets");
        var oxpOn = HandheldBackTakeoverService.BuildOneXInterceptPacket(true);
        var oxpOff = HandheldBackTakeoverService.BuildOneXInterceptPacket(false);
        check(oxpOn[0] == 0xB2 && oxpOn[1] == 0xFF && oxpOn[2] == 0x03 && oxpOff[2] == 0x00, "OneXPlayer 0xB2 intercept enable/disable packets");
        check(FromKeyboardHook("ROG", "", 0x80, 0) == BackLeft && FromKeyboardHook("ROG", "", 0x81, 0) == BackRight
            && FromKeyboardHook("GPD", "", 0x83, 0) == BackLeft && FromKeyboardHook("AYANEO", "KUN", 0x7E, 9) == BackLeft
            && FromKeyboardHook("MSI Claw", model, 0xDB, 0) == None, "LL hook swallows safe OEM back keys without blocking typing brackets");
        check(HandheldBackTakeoverService.AreAllRequestedCalibrated(BackLeft, new Dictionary<string, string> { ["BackLeft"] = "key:7D:0" })
            && !HandheldBackTakeoverService.AreAllRequestedCalibrated(BackLeft | BackRight, new Dictionary<string, string> { ["BackLeft"] = "key:7D:0" }),
            "manual calibration check requires all active back buttons");
        CheckClawSetup(check).GetAwaiter().GetResult();
        const string path = @"\\?\HID#VID_0DB0&PID_1901&MI_02&Col01#fixture";
        check(HandheldButtonService.DetectBrandFromStrings("Micro-Star International Co., Ltd.", model, "MS-1T52") == claw
            && BackButtonInputService.NeedsHidListener(null, claw, true), "A2VM enables profile detection without a calibration");
        check(FromKeyboard(claw, model, path, 0xDD, 0) == BackRight && FromKeyboard(claw, model, path, 0xDB, 0) == BackLeft,
            "MSI M1 right and M2 left bracket output");
        check(FromKeyboard(claw, model, path, 0x7D, 0) == BackLeft && FromKeyboard(claw, model, path, 0x7E, 0) == BackRight
            && FromKeyboard(claw, model, path, 0x86, 0) == BackLeft && FromKeyboard(claw, model, path, 0x87, 0) == BackRight,
            "MSI Center M F14/F15 and F23/F24 fallback output");
        check(FromKeyboard(claw, model, path, 0xBA, 0, new(0xDD,0xDB), 0x1A) == BackLeft &&
            FromKeyboard(claw, model, "VID_046D&PID_1901", 0xBA, 0, null, 0x1A) == None, "localized Claw keyboard scan code isolation");
        check(FromKeyboard(claw, model, path, 0xDD, 0, new(0,0x70)) == BackRight &&
            FromKeyboard(claw, model, path, 0xDB, 0, new(0,0x70)) == None, "partial profile fallback only on unassigned side");
        check(FromKeyboard(claw, model, path, 0x2D, 0) == BackRight && FromKeyboard(claw, model, path, 0x2E, 0) == BackLeft,
            "MSI Insert and Delete profile");
        check(FromKeyboard(claw, model, "VID_046D&PID_1901", 0xDB, 0) == None && FromKeyboard(claw, model, path, 0x47, 8) == None,
            "external keyboard and Claw front key are not back buttons");
        check(MsiBackProfile.HasKnownLayout(0x217) && MsiBackProfile.HasKnownLayout(0x219)
            && !MsiBackProfile.HasKnownLayout(0x211) && !MsiBackProfile.HasKnownLayout(0), "no guessed legacy addresses");
        var packet = MsiBackProfile.Query(0x0164);
        check(packet.Length == 64 && packet.Take(9).SequenceEqual(new byte[] { 15,0,0,60,4,1,1,0x64,7 })
            && MsiBackProfile.Query(0)[4] == 0x26, "only query commands, big-endian profile address");
        packet[0] = 0x10; packet[4] = 5; packet[9] = 4; packet[11] = 0x33;
        Array.Fill(packet, (byte)0xFF, 12, 4);
        check(MsiBackProfile.IsReply(packet, 0x164) && !MsiBackProfile.IsReply(packet, 0xBB)
            && !MsiBackProfile.IsReply(packet.AsSpan(0, 12), 0x164), "ignore stale or partial Claw replies");
        check(MsiBackProfile.SingleVirtualKey(packet) == 0x70 &&
            FromKeyboard(claw, model, path, 0x70, 0, new(0x71, 0x70)) == BackLeft, "read custom single key from M2");
        packet[13] = 0x34;
        check(MsiBackProfile.SingleVirtualKey(packet) == 0 && new MsiBackProfile(0x70,0x70).Match(0x70) == None,
            "reject ambiguous macro and duplicate assignments");
        check(FromKeyboard("ROG", "", "VID_0B05&PID_1ABE", 0x7D, 0) == BackLeft &&
            FromKeyboard("ROG", "", "VID_0B05&PID_1B4C", 0x81, 0) == BackRight, "Ally and Ally X firmware key profiles");
        check(FromKeyboard("AYANEO", "KUN", "ACPI", 0x7E, 9) == BackLeft &&
            FromKeyboard("AYANEO", "AYANEO 3", "ACPI", 0x85, 0) == BackRight, "AYANEO LC and RC");
        check(FromKeyboard("GPD", "", "VID_2F24&PID_0135&MI_01", 0x83, 0) == BackLeft
            && FromKeyboard("GPD", "", "VID_2F24&PID_0135&MI_00", 0x83, 0) == None, "GPD keyboard interface isolation");
        byte[] win5 = [1,0xA5,0,0x5A,0xFF,0,1,9,0x68,0x69,0x6A,0];
        check(Decode(Identify(0x2F24, 0x137, 0xFF00,""), win5, 0) == (BackLeft|BackRight), "Win 5 simultaneous paddles");
        win5[9] = win5[10] = 0;
        check(Decode(Protocol.GpdWin5, win5, BackLeft|BackRight) == 0, "Win 5 release independent of mode switch");
        var go = new byte[60]; go[0] = 4; go[2] = 0x74;
        foreach (var (bit, button) in new[] { (0x80,BackLeft), (0x40,BackLeft2), (0x20,BackRight), (4,BackRight2), (0x1B,None) })
        {
            go[20] = (byte)bit;
            check(Decode(Identify(0x17EF,0x6182,0xFF00,""),go,None) == button &&
                Decode(Identify(0x17EF,0x61EB,0xFF00,""),go,None) == button, $"Go and Go 2 mask {bit:X2}");
        }
        go[2] = 5;
        check(Decode(Protocol.Legion,go,BackRight) == BackRight, "ignore Legion config ACK");
        check(HandheldButtonService.DetectBrandFromStrings("LENOVO","83E1","") == "拯救者" &&
            HandheldButtonService.DetectBrandFromStrings("LENOVO","83N1","") == "拯救者" &&
            HandheldButtonService.DetectBrandFromStrings("LENOVO","83L3","") == "拯救者 Go S" &&
            GamepadBrandProfiles.Get(GamepadDiagramBrand.LegionGoS).Zones.Where(z => z.IsBackButton)
                .Select(z => z.Label).SequenceEqual(["Y1","Y2"]), "Lenovo machine types and Go S two-button layout");
        check(HandheldButtonService.DetectBrandFromStrings("ASUSTeK COMPUTER INC.", "ROG Flow Z13", "") == ""
            && HandheldButtonService.DetectBrandFromStrings("LENOVO","Legion laptop","") == "",
            "gaming laptops do not activate handheld profiles");
        var goS = new byte[33]; goS[4] = 2;
        check(Decode(Identify(0x1A86,0xE310,0xFF00,""),goS,0) == BackRight, "Go S unnumbered report");
        var oxp = new byte[64]; oxp[0] = oxp[63] = 0xB2; oxp[1] = oxp[62] = 0x3F; oxp[6] = 0x22; oxp[12] = 1;
        check(Decode(Protocol.OneX,oxp,BackRight) == (BackLeft|BackRight)
            && Decode(Identify(0x1A86,0xFE00,0xFF00,"ONEXPLAYER APEX"),oxp,0) == BackRight, "OneX and reversed Apex");
        oxp[12] = 0;
        check(Decode(Protocol.OneX,oxp,BackLeft|BackRight) == BackRight, "OneX independent release");
        check(BackButtonInputService.AllowAutomatic(BackLeft, new Dictionary<string,string>{{"BackLeft","key:7C:0"}}) == None,
            "explicit calibration overrides automatic detection");
        check(BackButtonInputService.ResolveHidButton("hid:17EF:6182:FF00:F000",
            new Dictionary<string,string>{{"BackRight","hid:17EF:6182:FF00:F000"}},BackLeft) == BackRight,
            "manual HID calibration swaps physical sides");
        CheckListenerRestart(check);
        using var pad = new GamepadService();
        var edges = new List<GamepadButtons>();
        void Press(GamepadButtons button)
        {
            edges.Add(button);
            if (button == BackLeft) pad.SetExternalButtonState(BackRight, true);
        }
        void Release(GamepadButtons button, GamepadButtons state) => edges.Add(state);
        GamepadService.ButtonDown += Press;
        GamepadService.ButtonUp += Release;
        try
        {
            for (int i=0; i<100; ++i)
            {
                pad.SetExternalButtonState(BackLeft,true);
                pad.SetExternalButtonState(BackLeft,true);
                pad.SetExternalButtonState(BackLeft,false);
                pad.SetExternalButtonState(BackRight,false);
            }
            check(edges.Count == 400 && pad.Current == None &&
                edges.Chunk(4).All(e => e.SequenceEqual(new[]{BackLeft,BackRight,BackRight,None})), "100 rapid holds, reentrant chords and clean releases");
        }
        finally
        {
            GamepadService.ButtonDown -= Press;
            GamepadService.ButtonUp -= Release;
        }
    }
}
