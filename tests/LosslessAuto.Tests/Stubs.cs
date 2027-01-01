namespace GameLocker
{
    internal static class App
    {
        internal static MainWindowStub? Main => null;
    }

    internal sealed class MainWindowStub
    {
        internal bool IsShown => false;
        internal void HideToTray() { }
    }
}

namespace GameLocker.Models
{
    public sealed class LaunchItem
    {
        public string? LosslessPath { get; set; }
        public string? LosslessProfile { get; set; }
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
