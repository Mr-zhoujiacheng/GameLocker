namespace GameLocker.Models
{
    internal sealed record GameLibraryMetadata(string? OriginalName = null);

    internal sealed class GameLibraryEntry
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "TestGame";
        public string DisplayName { get; set; } = "TestGame";
        public string MatchName { get; set; } = "TestGame";
        public string? InstallDirectory { get; set; }
        public string? Executable { get; set; }
        public string? GameExecutable { get; set; }
        public string? WorkingDirectory { get; set; }
        public string? Target { get; set; }
        public GameLibraryMetadata? Metadata { get; set; }
    }
}

namespace GameLocker.Services
{
    internal static class DebugLog
    {
        public static void Write(string _) { }
    }

    internal static class SecretProtector
    {
        private static readonly Dictionary<string, string> Store = new(StringComparer.OrdinalIgnoreCase);
        public static string? Load(string provider = "tianyi") => Store.GetValueOrDefault(provider);
        public static void Save(string secret, string provider = "tianyi") => Store[provider] = secret;
        public static void Clear(string provider = "tianyi") => Store.Remove(provider);
    }
}
