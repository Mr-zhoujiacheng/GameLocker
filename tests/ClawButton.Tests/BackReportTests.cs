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
        const string path = @"\\?\HID#VID_0DB0&PID_1901&MI_02&Col01#fixture";
        check(HandheldButtonService.DetectBrandFromStrings("Micro-Star International Co., Ltd.", model, "MS-1T52") == claw
            && BackButtonInputService.NeedsHidListener(null, claw, true), "A2VM enables profile detection without a calibration");
        check(FromKeyboard(claw, model, path, 0xDD, 0) == BackRight && FromKeyboard(claw, model, path, 0xDB, 0) == BackLeft,
            "MSI M1 right and M2 left bracket output");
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
