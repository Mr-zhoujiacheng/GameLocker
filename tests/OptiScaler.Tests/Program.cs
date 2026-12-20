using System.Text;
using GameLocker.Models;
using GameLocker.Services;

var failed = 0;

void Assert(bool cond, string message)
{
    if (cond)
    {
        Console.WriteLine($"[PASS] {message}");
    }
    else
    {
        Console.WriteLine($"[FAIL] {message}");
        failed++;
    }
}

// 1. Test v0.9.5 INI FSR4 patching (Fsr4Update, Fsr4ForceEnableInt8, UpscalerIndex, Dx12Upscaler, spaces around '=')
{
    var v095Ini = """
        [Upscalers]
        ; xess, fsr21, fsr22, fsr31 (also for FSR4), dlss - Default (auto) is xess
        Dx12Upscaler = xess

        [FSR]
        ; 0 = FSR 4.0.2 | 1 = FSR 3.1.5 | 2 = FSR 2.3.4
        UpscalerIndex = auto
        ; Enables updating of FSR3.X to FSR4
        Fsr4Update = auto
        ; Enables INT8 model for all GPUs
        ; 0 = Disabled, 1 = Force INT8, 2 = Force INT8 RDNA2, 3 = Force INT8 Lite
        ; 0 - 3 - Default (auto) is 0
        Fsr4ForceEnableInt8 = auto
        Fsr4Preset = auto
        """;

    var patchedFsr4Int8 = OptiScalerService.ApplyFsr4IniSettings(v095Ini, "fsr4", "1", "int8", "", enableFsr4Capability: true);
    Assert(patchedFsr4Int8.Contains("Dx12Upscaler=fsr31"), "v0.9.5 FSR4 writes Dx12Upscaler=fsr31");
    Assert(!patchedFsr4Int8.Contains("Dx12Upscaler = xess"), "v0.9.5 SetIniValue replaces spaced key without duplicating");
    Assert(patchedFsr4Int8.Contains("UpscalerIndex=0"), "v0.9.5 FSR4 writes UpscalerIndex=0");
    Assert(patchedFsr4Int8.Contains("Fsr4Update=true"), "v0.9.5 FSR4 writes Fsr4Update=true");
    Assert(patchedFsr4Int8.Contains("Fsr4ForceEnableInt8=1"), "v0.9.5 INT8 writes Fsr4ForceEnableInt8=1");
    Assert(patchedFsr4Int8.Contains("Fsr4Preset=1"), "v0.9.5 FSR4 writes Fsr4Preset=1");
    Assert(!patchedFsr4Int8.Contains("Fsr4ForceModel"), "v0.9.5 does NOT inject non-existent Fsr4ForceModel key");

    var patchedFsr4Lite = OptiScalerService.ApplyFsr4IniSettings(v095Ini, "fsr4", "auto", "int8", "FSR_4.1.2_Lite_RX7000_Exact", enableFsr4Capability: true);
    Assert(patchedFsr4Lite.Contains("Fsr4ForceEnableInt8=3"), "v0.9.5 INT8 Lite writes Fsr4ForceEnableInt8=3");

    var patchedFsr4Rdna2 = OptiScalerService.ApplyFsr4IniSettings(v095Ini, "fsr4", "auto", "int8", "FSR_4.1.2_RX6000_Exact", enableFsr4Capability: true);
    Assert(patchedFsr4Rdna2.Contains("Fsr4ForceEnableInt8=2"), "v0.9.5 INT8 RX6000 writes Fsr4ForceEnableInt8=2");

    var patchedFsr4Fp8 = OptiScalerService.ApplyFsr4IniSettings(v095Ini, "fsr4", "2", "fp8", "", enableFsr4Capability: true);
    Assert(patchedFsr4Fp8.Contains("Fsr4Update=true") && patchedFsr4Fp8.Contains("Fsr4ForceEnableInt8=0"), "v0.9.5 FP8 writes Fsr4Update=true and Fsr4ForceEnableInt8=0");

    var patchedFsr4Xmx = OptiScalerService.ApplyFsr4IniSettings(v095Ini, "fsr4", "auto", "xmx", OptiScalerService.XmxTag, enableFsr4Capability: true);
    Assert(patchedFsr4Xmx.Contains("Fsr4Update=true") && patchedFsr4Xmx.Contains("Fsr4ForceEnableInt8=1"), "v0.9.5 XMX writes Fsr4Update=true and Fsr4ForceEnableInt8=1");

    var patchedFsr31 = OptiScalerService.ApplyFsr4IniSettings(patchedFsr4Int8, "ffx", "auto", "int8", "", enableFsr4Capability: true);
    Assert(patchedFsr31.Contains("Dx12Upscaler=fsr31") && patchedFsr31.Contains("UpscalerIndex=1"), "Switching back to FSR 3.1 writes UpscalerIndex=1");

    var patchedAuto = OptiScalerService.ApplyFsr4IniSettings(v095Ini, "auto", "auto", "int8", "", enableFsr4Capability: true);
    Assert(patchedAuto.Contains("Dx12Upscaler=auto") && patchedAuto.Contains("Fsr4Update=true") && patchedAuto.Contains("Fsr4ForceEnableInt8=1"),
        "Injecting with Upscaler=auto + enableFsr4Capability pre-enables Fsr4Update & Fsr4ForceEnableInt8 for live switching");
}

// 2. Test v10 / bool-style INI compatibility
{
    var v10Ini = """
        [Upscalers]
        ; xess, ffx, dlss
        Dx12Upscaler=auto

        [FSR]
        UpscalerIndex=auto
        Fsr4Update=auto
        ; true or false - Default (auto) is false
        Fsr4ForceEnableInt8=auto
        Fsr4ForceModel=auto
        Fsr4Preset=auto
        """;

    var patched = OptiScalerService.ApplyFsr4IniSettings(v10Ini, "fsr4", "0", "int8", "", enableFsr4Capability: true);
    Assert(patched.Contains("Dx12Upscaler=ffx"), "v10 INI uses Dx12Upscaler=ffx");
    Assert(patched.Contains("Fsr4ForceEnableInt8=true"), "Bool-style INI writes Fsr4ForceEnableInt8=true");
    Assert(patched.Contains("Fsr4ForceModel=2"), "INI with existing Fsr4ForceModel writes Fsr4ForceModel=2 for INT8");
}

// 3. Test multi-version clean switching & backup preservation + independent FSR4 deployment
{
    var tempRoot = Path.Combine(Path.GetTempPath(), "GameLockerOptiTest_" + Guid.NewGuid().ToString("N"));
    var gameDir = Path.Combine(tempRoot, "game");
    var pkgV10 = Path.Combine(tempRoot, "pkg-v10");
    var pkgV095 = Path.Combine(tempRoot, "pkg-v095");
    var fsr4Xmx = Path.Combine(tempRoot, "fsr4-xmx");
    var backupKey = "OptiTestGame_" + Guid.NewGuid().ToString("N");
    try
    {
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(Path.Combine(pkgV10, "OptiScaler"));
        Directory.CreateDirectory(pkgV095);
        Directory.CreateDirectory(fsr4Xmx);

        // Original game file that must be preserved across multiple OptiScaler version switches!
        File.WriteAllText(Path.Combine(gameDir, "amd_fidelityfx_upscaler_dx12.dll"), "ORIGINAL_GAME_FFX_DLL");

        // Package A (v10 layout: OptiScaler\ subdir + ffx INI)
        File.WriteAllText(Path.Combine(pkgV10, "OptiScaler.dll"), "V10_OPTISCALER_DLL");
        File.WriteAllText(Path.Combine(pkgV10, "OptiScaler", "amd_fidelityfx_upscaler_dx12.dll"), "V10_FFX_DLL");
        File.WriteAllText(Path.Combine(pkgV10, "OptiScaler.ini"), "[Upscalers]\r\nDx12Upscaler=auto\r\n[FSR]\r\nUpscalerIndex=auto\r\nFsr4Update=auto\r\nFsr4ForceEnableInt8=auto\r\n");

        // Package B (v0.9.5 layout: root FFX + fsr31 INI)
        File.WriteAllText(Path.Combine(pkgV095, "OptiScaler.dll"), "V095_OPTISCALER_DLL");
        File.WriteAllText(Path.Combine(pkgV095, "amd_fidelityfx_upscaler_dx12.dll"), "V095_STOCK_FFX_DLL");
        File.WriteAllText(Path.Combine(pkgV095, "OptiScaler.ini"), "[Upscalers]\r\n; fsr31\r\nDx12Upscaler=auto\r\n[FSR]\r\nUpscalerIndex=auto\r\nFsr4Update=auto\r\n; 0 = Disabled, 1 = Force INT8\r\nFsr4ForceEnableInt8=auto\r\n");

        // FSR4 XMX package
        File.WriteAllText(Path.Combine(fsr4Xmx, "amd_fidelityfx_upscaler_dx12.dll"), "FSR4_XMX_MODEL_DLL");

        // Inject Version A (v10, proxy = dxgi.dll)
        var itemA = new LaunchItem { OptiChannel = "zh", OptiVersionTag = "v10-nightly", OptiDx12Upscaler = "auto" };
        var okA = OptiScalerService.InjectFiles(pkgV10, gameDir, "dxgi.dll", itemA, out var errA,
            backupKey: backupKey, gameName: "OptiTest", liveUpscaler: false);
        Assert(okA && string.IsNullOrEmpty(errA), $"Inject Version A succeeded ({errA})");
        Assert(File.Exists(Path.Combine(gameDir, "dxgi.dll")), "Version A dxgi.dll present");
        Assert(File.Exists(Path.Combine(gameDir, "OptiScaler", "amd_fidelityfx_upscaler_dx12.dll")), "Version A OptiScaler\\ subdir present");

        // Switch to Version B (v0.9.5, proxy = version.dll) + FSR4 XMX
        var itemB = new LaunchItem { OptiChannel = "stable", OptiVersionTag = "v0.9.5", OptiDx12Upscaler = "fsr4", OptiFsr4Files = "xmx", OptiFsr4VersionTag = OptiScalerService.XmxTag };
        var okB = OptiScalerService.InjectFiles(pkgV095, gameDir, "version.dll", itemB, out var errB,
            fsr4Root: fsr4Xmx, backupKey: backupKey, gameName: "OptiTest", liveUpscaler: false, enableFsr4Capability: true);
        Assert(okB && string.IsNullOrEmpty(errB), $"Switch to Version B succeeded ({errB})");
        Assert(!File.Exists(Path.Combine(gameDir, "dxgi.dll")), "Old proxy dxgi.dll cleanly removed on version switch");
        Assert(!Directory.Exists(Path.Combine(gameDir, "OptiScaler")), "Old v10 OptiScaler\\ subdir cleanly removed on version switch");
        Assert(File.Exists(Path.Combine(gameDir, "version.dll")), "New proxy version.dll present");
        Assert(File.ReadAllText(Path.Combine(gameDir, "amd_fidelityfx_upscaler_dx12.dll")) == "FSR4_XMX_MODEL_DLL", "FSR4 XMX DLL deployed to gameDir");

        // Verify manifest & FSR4 ready detection
        var manifestHit = OptiScalerService.GetBackupManifest(gameDir, backupKey);
        Assert(manifestHit is not null && manifestHit.Value.Manifest.Fsr4Variant == "xmx", "Manifest records deployed FSR4 variant = xmx");
        var fsr4Support = OptiScalerService.CheckFsr4SupportInDir(gameDir, manifestHit?.Manifest);
        Assert(fsr4Support.HasExtraFsr4 && fsr4Support.DeployedVariant == "xmx", "CheckFsr4SupportInDir accurately detects deployed XMX");

        // Verify IsFsr4ReadyForConfig
        var cfgXmx = new GameLibraryOptiConfig { Fsr4Files = "xmx", Fsr4VersionTag = OptiScalerService.XmxTag };
        Assert(GameLibraryOptiService.IsFsr4ReadyForConfig(cfgXmx, fsr4Support.HasExtraFsr4, false, fsr4Support.DeployedVariant),
            "IsFsr4ReadyForConfig true when XMX is deployed");
        Assert(!GameLibraryOptiService.IsFsr4ReadyForConfig(cfgXmx, hasExtraFsr4: false, hasBuiltInFsr4: true, deployedVariant: ""),
            "IsFsr4ReadyForConfig false for XMX when only stock v0.9.5 built-in DLL is present");
        var cfgInt8Auto = new GameLibraryOptiConfig { Fsr4Files = "int8", Fsr4VersionTag = "" };
        Assert(GameLibraryOptiService.IsFsr4ReadyForConfig(cfgInt8Auto, hasExtraFsr4: false, hasBuiltInFsr4: true, deployedVariant: ""),
            "IsFsr4ReadyForConfig true for INT8 auto when v0.9.5 built-in 4.x DLL is present");

        // Verify independent DeployFsr4Files does NOT clobber original game backup
        var fsr4Int8 = Path.Combine(tempRoot, "fsr4-int8");
        Directory.CreateDirectory(fsr4Int8);
        File.WriteAllText(Path.Combine(fsr4Int8, "amd_fidelityfx_upscaler_dx12.dll"), "FSR4_INT8_MODEL_DLL");
        var okDeploy = OptiScalerService.DeployFsr4Files(gameDir, fsr4Int8, "int8", "FSR_4.1.2_RX7000_Exact", backupKey, out var errDeploy);
        Assert(okDeploy && string.IsNullOrEmpty(errDeploy), $"Independent DeployFsr4Files succeeded ({errDeploy})");
        Assert(File.ReadAllText(Path.Combine(gameDir, "amd_fidelityfx_upscaler_dx12.dll")) == "FSR4_INT8_MODEL_DLL", "DeployFsr4Files updated DLL");

        // Restore must bring back the TRUE ORIGINAL game DLL (NOT v10, NOT v0.9.5, NOT XMX!)
        var restoreMsg = OptiScalerService.Restore(backupKey);
        Assert(restoreMsg.StartsWith("已还原"), $"Restore succeeded: {restoreMsg}");
        Assert(!File.Exists(Path.Combine(gameDir, "version.dll")), "Restore removed proxy DLL");
        Assert(File.ReadAllText(Path.Combine(gameDir, "amd_fidelityfx_upscaler_dx12.dll")) == "ORIGINAL_GAME_FFX_DLL",
            "Restore recovered TRUE original game DLL across multi-version switches & FSR4 deployments");
    }
    finally
    {
        try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        try
        {
            var bdir = Path.Combine(OptiScalerService.BackupDir, backupKey);
            if (Directory.Exists(bdir)) Directory.Delete(bdir, true);
        }
        catch { }
    }
}

// 4. Test GameOptiState DisplayUpscaler for live bridge, pending switch, and non-v0.9.5 versions
{
    var nonLiveRunning = new GameOptiState
    {
        IsInjected = true,
        IsGameRunning = true,
        SupportsLiveUpscaler = false,
        CurrentUpscaler = null,
        Menu = new OptiMenuSettings { Upscaler = "fsr4", Fsr4Preset = "1" }
    };
    Assert(nonLiveRunning.DisplayUpscaler == "fsr4", "Non-v0.9.5 running game displays Menu.Upscaler instead of blank");
    Assert(nonLiveRunning.DisplayPreset == "1", "Non-v0.9.5 running game displays Menu.Fsr4Preset");

    var livePending = new GameOptiState
    {
        IsInjected = true,
        IsGameRunning = true,
        SupportsLiveUpscaler = true,
        CurrentUpscaler = new OptiLiveUpscaler.Snapshot("xess", "auto"),
        UpscalerRequest = new OptiLiveUpscaler.Request(1234, 256),
        UpscalerResult = OptiSwitchResult.Pending,
        Menu = new OptiMenuSettings { Upscaler = "fsr4", Fsr4Preset = "2" }
    };
    Assert(livePending.DisplayUpscaler == "fsr4", "Pending live switch keeps requested FSR4 selected instead of snapping back");
    Assert(livePending.DisplayPreset == "2", "Pending live switch keeps requested FSR4 preset selected");

    var liveConfirmed = new GameOptiState
    {
        IsInjected = true,
        IsGameRunning = true,
        SupportsLiveUpscaler = true,
        CurrentUpscaler = new OptiLiveUpscaler.Snapshot("fsr4", "3"),
        UpscalerResult = OptiSwitchResult.Applied,
        Menu = new OptiMenuSettings { Upscaler = "fsr4", Fsr4Preset = "2" }
    };
    Assert(liveConfirmed.DisplayUpscaler == "fsr4" && liveConfirmed.DisplayPreset == "3", "Confirmed live bridge reflects game-reported engine and preset");
}

Console.WriteLine(failed == 0 ? "ALL OPTISCALER TESTS PASSED" : $"{failed} TESTS FAILED");
return failed == 0 ? 0 : 1;
