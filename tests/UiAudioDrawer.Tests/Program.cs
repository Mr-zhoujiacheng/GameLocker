using GameLocker.Services;

namespace GameLocker.Services
{
    internal static class SettingsService
    {
        public sealed class StubSettings { public bool UiSoundEnabled { get; set; } = true; }
        public static StubSettings Current { get; } = new();
    }
}

internal static class Program
{
    static void Check(bool ok, string desc)
    {
        if (!ok) throw new Exception("FAIL: " + desc);
        Console.WriteLine("PASS " + desc);
    }

    static void Main()
    {
        // 1) FanCardStyle responsive scaling
        var fullScale = FanCardStyle.ScaleForViewport(1120, 800, 4);
        var sidebarScale = FanCardStyle.ScaleForViewport(440, 800, 4);
        var crampedScale = FanCardStyle.ScaleForViewport(380, 720, 7);
        Check(Math.Abs(fullScale - 1.0) < 0.001, $"wide/fullscreen keeps 1.0 scale ({fullScale:0.##})");
        Check(sidebarScale is > 0.60 and < 0.78, $"narrow sidebar shrinks card scale ({sidebarScale:0.##})");
        Check(crampedScale < sidebarScale && crampedScale >= 0.54, $"extra-narrow many-card sidebar shrinks further ({crampedScale:0.##})");

        var wideW = FanCardStyle.CardWidth(1120, fullScale);
        var narrowW = FanCardStyle.CardWidth(440, sidebarScale);
        Check(wideW == 200, $"wide card width stays 200 ({wideW:0.#})");
        Check(narrowW < 120 && narrowW >= 80, $"sidebar card width shrinks proportionally ({narrowW:0.#})");

        var track = FanCardStyle.Arrange(440, narrowW, FanCardStyle.Height * sidebarScale, 5, sidebarScale);
        Check(track.Left(0) >= 4 && track.Left(4) + narrowW <= 444, $"sidebar cards stay within bounds (0={track.Left(0):0.#}, right={track.Left(4) + narrowW:0.#})");

        // 2) UiSound synthesis & WAV loading (all 6 kinds)
        foreach (var kind in Enum.GetValues<UiSoundKind>())
        {
            var samples = UiSound.LoadSamples(kind);
            Check(samples.Length > 500, $"{kind} has valid sample count ({samples.Length})");
            var peak = samples.Max(s => Math.Abs((int)s));
            Check(peak is > 500 and < 32700, $"{kind} has healthy peak amplitude ({peak})");
        }

        var launch = UiSound.LoadSamples(UiSoundKind.LaunchGame);
        var confirm = UiSound.LoadSamples(UiSoundKind.Confirm);
        var launchPeak = launch.Max(s => Math.Abs((int)s));
        var launchTail = Math.Abs((int)launch[^1]);
        Check(launch.Length >= 48000, $"LaunchGame ({launch.Length} samples) is long & spacious (>= 1.1s)");
        Check(launchPeak is > 4000 and < 32700, $"LaunchGame has rich non-clipping peak amplitude ({launchPeak})");
        Check(launchTail < 30, $"LaunchGame fades cleanly to silence at tail ({launchTail})");
        Check(launch.Length > confirm.Length, $"LaunchGame ({launch.Length}) is distinct & fuller than Confirm ({confirm.Length})");

        // 3) Live WASAPI engine warm-up & clean close (never calls Play so test stays silent)
        UiSound.Muted = false;
        UiSound.WarmUp();
        for (var i = 0; i < 30 && !UiSound.UsingWasapi; i++) Thread.Sleep(50);
        var wasapiActive = UiSound.UsingWasapi;
        UiSound.Close();
        Console.WriteLine($"INFO UsingWasapi={wasapiActive} Status={UiSound.LastWasapiStatus}");
        Check(wasapiActive, "Native WASAPI low-latency audio session initialized");

        Console.WriteLine("All UiAudioDrawer tests passed.");
    }
}
