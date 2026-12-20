namespace GameLocker.Models
{
    public class LaunchItem
    {
        public string Target { get; set; } = "";
        public string? Arguments { get; set; }
        public string? WorkingDirectory { get; set; }
        public string? OptiDllName { get; set; }
        public string OptiDx12Upscaler { get; set; } = "auto";
        public bool OptiFrameGen { get; set; } = true;
        public string OptiFgInput { get; set; } = "auto";
        public string OptiFgOutput { get; set; } = "auto";
        public string OptiFgMultiplier { get; set; } = "auto";
        public string OptiFsr4Preset { get; set; } = "auto";
        public string OptiFsr4Files { get; set; } = "int8";
        public string? OptiLocalPackage { get; set; }
        public string OptiChannel { get; set; } = "stable";
        public string OptiVersionTag { get; set; } = "";
        public string OptiFsr4VersionTag { get; set; } = "";
    }

    public class GameLibraryEntry
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string DisplayName { get; set; } = "TestGame";
        public string MatchName { get; set; } = "TestGame";
        public string? InstallDirectory { get; set; }
        public string? Executable { get; set; }
        public string? Target { get; set; }
        public bool IsPlatformGame { get; set; }
        public bool IsAvailable { get; set; } = true;
        public LaunchItem CreateLaunchItem() => new() { Target = Target ?? Executable ?? "" };
    }
}

namespace GameLocker.Services
{
    internal static class DebugLog
    {
        public static void Write(string _) { }
    }

    internal static class DownloadProgress
    {
        public static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0");
    }

    internal static class TrainerService
    {
        public static string? LastExeName => null;
        public static bool IsGameRunning() => false;
        public static bool IsLastGameActuallyForeground() => false;
        public static string CurrentGameName() => "TestGame";
        public static string? CurrentGameExePath() => null;
    }

    internal static class AppWindows
    {
        public static string? ExePathOf(int _) => null;
    }
}
