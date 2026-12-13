using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using GameLocker.Models;
using GameLocker.Services;

namespace GameLocker.Models
{
    internal record GameLibraryEntry(Guid Id);
}

namespace GameLocker.Services
{
    internal static class DebugLog { public static void Write(string message) => Console.Error.WriteLine(message); }
    internal static class AppWindows
    {
        public static string? ExePathOf(int pid)
        {
            using var process = Process.GetProcessById(pid);
            return process.MainModule?.FileName;
        }
    }
    internal static class GameLibraryTrainerService
    {
        public static Guid Cleared;
        public static string? RegisteredPath(Guid id) => Environment.GetEnvironmentVariable("GL_TEST_TRAINER");
        public static void ClearActiveHotkeys(Guid id) => Cleared = id;
    }
    internal static class LaunchService
    {
        public static volatile bool Running;
        public static volatile int TrainerPid;
        public static HashSet<int> FindRunningLibraryGamePids(GameLibraryEntry _) =>
            Running ? [TrainerPid, Environment.ProcessId] : TrainerPid == 0 ? [] : [TrainerPid];
    }
}

internal static class Program
{
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string? cls, string title);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static async Task Main(string[] args)
    {
        if (args[0] == TrainerWindowHost.Argument)
        {
            Environment.ExitCode = TrainerWindowHost.RunHelper(Environment.GetCommandLineArgs());
            return;
        }
        var exe = Path.GetFullPath(args[0]);
        foreach (var label in new[] { "Edit Max Health", "Damage Multiplier", "Set Game Speed", "设置金钱", "编辑细胞" })
            Check(TrainerValueEditor.IsEditableLabel(label), "missing editor for " + label);
        foreach (var label in new[] { "Add 1000 Gold", "Infinite Health", "Freeze Timer" })
            Check(!TrainerValueEditor.IsEditableLabel(label), "unexpected editor for " + label);
        Console.WriteLine("PASS numeric and trigger label classification");
        foreach (var mode in new[] { "desktop", "paused" })
        {
            using var target = Process.Start(new ProcessStartInfo(exe, mode) { UseShellExecute = false })!;
            try
            {
                nint popup = 0;
                for (int i = 0; i < 100 && !IsWindowVisible(popup); i++)
                {
                    await Task.Delay(25);
                    popup = FindWindowW(null, $"CardFixture-{target.Id}");
                }
                Check(IsWindowVisible(popup), "fixture not shown");
                await DesktopReturn.MinimizeGameAsync(popup, (uint)target.Id + 1);
                Check(!IsIconic(popup), "minimized another process");
                var timer = Stopwatch.StartNew();
                var minimized = await DesktopReturn.MinimizeGameAsync(popup, (uint)target.Id);
                Console.WriteLine($"{mode} elapsed={timer.ElapsedMilliseconds} iconic={IsIconic(popup)} visible={IsWindowVisible(popup)} exited={target.HasExited}");
                Check(minimized && !target.HasExited && (IsIconic(popup) || !IsWindowVisible(popup)) && timer.ElapsedMilliseconds < 2500, mode + " minimize");
                Console.WriteLine("PASS minimize " + mode + " popup with owner verification");
            }
            finally { if (!target.HasExited) target.Kill(); await target.WaitForExitAsync(); }
        }
        var edges = new EdgeSummonGate();
        for (int i = 0; i < 1000; i++)
        {
            Check(edges.Accept(i % 2, i * 125), "opposite swipe was dropped");
            Check(!edges.Accept(i % 2, i * 125 + 8), "duplicate HID and mouse gesture");
        }
        Console.WriteLine("PASS 1000 alternating swipes with duplicate touch events");
        if (args.Length > 1)
        {
            var live = OptiLiveUpscaler.SelectProxy(args[1]);
            Check(live != args[1], "stock v0.9.5 not matched");
            var copy = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dll");
            File.Copy(args[1], copy);
            try
            {
                OptiLiveUpscaler.UpgradeProxy(copy);
                Check(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(live)), "proxy upgrade");
            }
            finally { File.Delete(copy); }
        }
        Check(OptiLiveUpscaler.SelectProxy(exe) == exe, "unknown package replaced");
        Check(OptiLiveUpscaler.Send(exe, "xess", "auto") == null, "missing game");
        var game = new GameLibraryEntry(Guid.NewGuid());
        try
        {
            var error = await CardTrainerSession.StartAsync(game, exe);
            if (error != null) throw new Exception(error);
            await Task.Delay(900);
            using var child = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe))
                .Single(p => p.MainModule?.FileName == exe);
            LaunchService.TrainerPid = child.Id;
            Check(CardTrainerSession.OwnsWindow(child.Id), "card trainer not excluded from Dock");
            Check(CardTrainerSession.RunningPid(exe) == child.Id, "trainer PID mismatch");
            var window = FindWindowW(null, $"CardFixture-{child.Id}");
            Check(window != 0 && !IsWindowVisible(window), "delayed trainer window not hidden");
            var fields = TrainerWindowHost.Values(child.Id);
            Check(fields.Length == 2 && fields[0].Value == "120" && fields[1].Value == "1.5", "numeric inputs sorted and filtered");
            Check(TrainerValueEditor.Match(fields, "Ctrl+Num 3", "Set speed", 0, 2) == 1, "hotkey beats ordinal");
            Check(TrainerValueEditor.Match(fields, "Num 3", "Health", 1, 2) == 0, "unmodified hotkey");
            Check(TrainerValueEditor.Match(fields, "Num 9", "Unknown", 0, 3) == -1, "unclear match requires choice");
            Check(!TrainerValueEditor.TryNumber("not a number", out _), "reject non-number");
            var changed = TrainerWindowHost.Values(child.Id, fields[1].Id, 2.75m);
            Check(changed[0].Value == "120" && changed[1].Value == "2.75" && !IsWindowVisible(window), "hidden value edit");
            try { TrainerWindowHost.Values(child.Id, window.ToInt64(), 55m); throw new Exception("accepted non-edit"); }
            catch (InvalidOperationException) { }
            Console.WriteLine("PASS select, write, read back hidden numeric field without disturbing its neighbours");
            Check(OptiLiveUpscaler.ReadCurrent(exe)?.Engine == "xess", "initial game state");
            Check(OptiLiveUpscaler.Send(exe, "invalid", "auto") == null, "invalid engine");
            Check(OptiLiveUpscaler.Send(Path.Combine(Path.GetTempPath(), Path.GetFileName(exe)), "xess", "auto") == null,
                "same name in another folder");
            async Task Switch(string engine, string preset, OptiSwitchResult expected)
            {
                var request = OptiLiveUpscaler.Send(exe, engine, preset) ?? throw new Exception("missing mailbox");
                for (var i = 0; i < 60 && OptiLiveUpscaler.ReadResult(request) == OptiSwitchResult.Pending; i++)
                    await Task.Delay(25);
                Check(OptiLiveUpscaler.ReadResult(request) == expected, engine + " " + preset);
            }
            await Switch("dlss", "auto", OptiSwitchResult.Unsupported);
            Check(OptiLiveUpscaler.ReadCurrent(exe)?.Engine == "xess", "unsupported request changed actual engine");
            await Switch("ffx", "auto", OptiSwitchResult.Applied);
            Check(OptiLiveUpscaler.ReadCurrent(exe)?.Engine == "ffx", "FSR3 readback");
            await Switch("fsr4", "2", OptiSwitchResult.Applied);
            Check(OptiLiveUpscaler.ReadCurrent(exe) == new OptiLiveUpscaler.Snapshot("fsr4", "2"), "FSR4 preset readback");
            await Switch("fsr4", "auto", OptiSwitchResult.Applied);
            Check(OptiLiveUpscaler.ReadCurrent(exe)?.Preset == "auto", "automatic preset readback");
            await Switch("xess", "auto", OptiSwitchResult.Applied);
            await Switch("auto", "auto", OptiSwitchResult.Applied);
            Console.WriteLine("PASS native render loop fixture, replies and package selection");
            await Task.Delay(2500);
            Check(OptiLiveUpscaler.ReadCurrent(exe)?.Engine == "fsr22", "game-side change without card input");
            Console.WriteLine("PASS bidirectional live sync, no menu input");
            Check(!IsWindowVisible(window), "trainer window showed again");
            Check(!child.HasExited, "trainer started before game");
            LaunchService.Running = true;
            await Task.Delay(1500);
            LaunchService.Running = false;
            await Task.Delay(1300);
            Check(!child.HasExited, "transient miss");
            using var timeout = new CancellationTokenSource(4500);
            await child.WaitForExitAsync(timeout.Token);
            Console.WriteLine("PASS hidden trainer, delayed start, transient miss, game exit");
        }
        finally { await CardTrainerSession.ShutdownAsync(); }
        Check(GameLibraryTrainerService.Cleared == game.Id, "hotkey state not cleared");
        Check(!CardTrainerSession.OwnsWindow(LaunchService.TrainerPid), "trainer PID leaked");
        await CheckHelperAsync(exe, game);
    }

    // 与正式助手使用相同的父进程校验、就绪握手、窗口监听和关闭流程。测试无需提权。
    private static async Task CheckHelperAsync(string exe, GameLibraryEntry game)
    {
        using var parent = Process.GetCurrentProcess();
        var token = Guid.NewGuid();
        using var map = MemoryMappedFile.CreateNew($@"Local\GameLocker.Trainer.{token:N}", TrainerWindowHost.MapSize);
        using var view = map.CreateViewAccessor();
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe)));
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            Arguments = $"{TrainerWindowHost.Argument} {parent.Id} {parent.StartTime.ToUniversalTime().Ticks} {token:N} {game.Id:N} {hash}"
        };
        info.Environment["GL_TEST_TRAINER"] = exe;
        using var helper = Process.Start(info)!;
        view.Write(0, helper.Id);
        try
        {
            for (var i = 0; i < 100 && !helper.HasExited && view.ReadInt32(4) == 0; i++) await Task.Delay(50);
            var pid = view.ReadInt32(4);
            Check(pid > 0, "helper handshake failed");
            using var child = Process.GetProcessById(pid);
            await Task.Delay(600);
            var window = FindWindowW(null, $"CardFixture-{pid}");
            Check(window != 0 && !IsWindowVisible(window), "helper failed to hide trainer");
            var numeric = TrainerValueEditor.Read(pid);
            view.Write(16, numeric[0].Id);
            view.WriteArray(24, decimal.GetBits(432m), 0, 4);
            view.Write(8, 1);
            for (var n = 0; n < 50 && view.ReadInt32(12) != 1; n++) await Task.Delay(30);
            Check(view.ReadInt32(12) == 1 && view.ReadInt32(40) > 0 && TrainerValueEditor.Read(pid)[0].Value == "432",
                "helper edited scoped field");
            Console.WriteLine("PASS numeric edit through trainer helper");
            view.Write(0, -1);
            using var timeout = new CancellationTokenSource(4000);
            await helper.WaitForExitAsync(timeout.Token);
            Check(child.HasExited && helper.ExitCode == 0, "helper failed to close trainer");
            Console.WriteLine("PASS helper handshake, hide, stop, exit");
        }
        finally { view.Write(0, -1); }
    }
}
