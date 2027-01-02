namespace GameLocker
{
    internal static class App
    {
        internal static MainWindowStub? Main => null;
    }

    internal sealed class DispatcherStub
    {
        internal bool TryEnqueue(Action a) { a(); return true; }
    }

    internal sealed class MainWindowStub
    {
        internal bool IsShown => false;
        internal DispatcherStub DispatcherQueue { get; } = new();
        internal void HideToTray() { }
        internal void HideToTrayAndResumeGame(bool animate = true) { }
        internal Task HideToTrayAndResumeGameAsync(bool animate = false) => Task.CompletedTask;
        internal void ShowFromTray() { }
    }
}

namespace GameLocker.Models
{
    public sealed class LaunchItem
    {
        public string FrameGenEngine { get; set; } = "LSFG";
        public string? LosslessPath { get; set; }
        public string? LosslessProfile { get; set; }
        public string FrayxelQuality { get; set; } = "balanced";
        public string FrayxelMode { get; set; } = "fixed";
        public int FrayxelMultiplier { get; set; } = 2;
        public int FrayxelTargetFps { get; set; } = 120;
        public bool FrayxelHdr { get; set; }
        public bool FrayxelAllowTearing { get; set; } = true;
        public bool FrayxelCaptureCursor { get; set; } = true;
    }
}

namespace GameLocker.Services
{
    internal static class DebugLog
    {
        internal static void Write(string _) { }
    }

    internal static class WindowFocusService
    {
        internal static readonly nint InjectMarker = (nint)0x474C4B53;
    }

    internal static class ElevatedFocusAssist
    {
        internal static bool TryAssistForeground(nint _, int timeoutMs = 80) => false;
    }

    public enum GamepadButtons { None = 0 }

    public static class GamepadService
    {
        public static string Describe(GamepadButtons _) => "";
    }

    public static class ForegroundWatcherService
    {
        public sealed record ForegroundApp(int ProcessId, string ProcessName, string? ExePath, string Title);
        public static ForegroundApp? Current { get; set; }
        public static IntPtr FrameGenTargetWindow { get; set; }
        public static void RefreshFrameGenTarget() { }
    }

    public static class TrainerService
    {
        public static bool IsGameLikeProcess(IntPtr _, string __) => true;
    }
}
