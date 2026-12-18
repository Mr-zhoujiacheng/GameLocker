// 在内存中模拟配置文件，避免测试读写用户的游戏库。
namespace GameLocker.Services
{
    internal static class ConfigurationFile
    {
        private static readonly Dictionary<string, string> Files = new();
        internal static string? Read(string path) => Files.GetValueOrDefault(path);
        internal static void Write(string path, string contents, string? original) => Files[path] = contents;
    }
    internal sealed record SearchEntry(string Name, string Target);
    internal static class AppSearchService { internal static SearchEntry[] EnumerateShellApps() => []; }
    internal static class DebugLog { internal static void Write(string message) { } }
    internal static class IconExtractService { internal static string? CachedIconPath(string path) => null; }
    internal static class GameLibraryScraper { internal static bool IsPending(Guid id) => false; }
}

namespace GameLocker.Models
{
    public enum LaunchKind { App, Url, Folder }
    public enum TileSize { Small }
    public sealed class LaunchItem
    {
        public string Name { get; set; } = "";
        public string Target { get; set; } = "";
        public string? Arguments { get; set; }
        public string? WorkingDirectory { get; set; }
        public string? LaunchIdentity { get; set; }
        public LaunchKind Kind { get; set; }
        public TileSize Size { get; set; }
    }
    internal sealed class PowerProfile;
    internal sealed class GamepadMapping;
    internal enum MonitorPosition { TopCenter }
    internal enum MonitorLayout { Horizontal }
    internal enum MonitorMetric { All }
}
