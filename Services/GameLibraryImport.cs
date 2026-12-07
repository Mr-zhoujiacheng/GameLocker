using GameLocker.Models;

namespace GameLocker.Services;

internal static class GameLibraryImport
{
    internal static GameLibraryEntry? FromFile(string file)
    {
        if (!File.Exists(file)) return null;
        var path = Path.GetFullPath(file);
        var name = Path.GetFileNameWithoutExtension(path);
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".exe":
                return new() { Name = name, Target = path, Executable = path };
            case ".lnk":
                var exe = DropImportService.ResolveShortcutTarget(path);
                if (exe is not null && !Path.GetExtension(exe).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    return null;
                return new() { Name = name, Target = path, Executable = exe };
            case ".url":
                var url = DropImportService.FromDroppedPath(path)?.Target;
                return url is null ? null : FromPlatformUrl(name, url);
            default:
                return null;
        }
    }

    internal static GameLibraryEntry? FromPlatformUrl(string name, string target)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme == "steam" && (uri.Host is "rungameid" or "run")
            && uint.TryParse(uri.AbsolutePath.Trim('/'), out var steamId) && steamId != 0
            && uri.Query.Length == 0 && uri.Fragment.Length == 0)
            return new() { Name = name, Target = $"steam://rungameid/{steamId}", Platform = "Steam", PlatformId = steamId.ToString() };
        if (uri.Scheme == "com.epicgames.launcher" && uri.Host == "apps" && uri.AbsolutePath.Length > 1)
        {
            var id = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
            if (!id.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_')
                || !uri.Query.TrimStart('?').Split('&').Any(value => value.Equals("action=launch", StringComparison.OrdinalIgnoreCase)))
                return null;
            return new() { Name = name, Platform = "Epic", PlatformId = id,
                Target = $"com.epicgames.launcher://apps/{Uri.EscapeDataString(id)}?action=launch&silent=true" };
        }
        if (uri.Scheme == "uplay" && uri.Host == "launch" && uri.Query.Length == 0 && uri.Fragment.Length == 0)
        {
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1] == "0" && uint.TryParse(parts[0], out var id) && id != 0)
                return new() { Name = name, Platform = "Ubisoft Connect", PlatformId = id.ToString(), Target = $"uplay://launch/{id}/0" };
        }
        return null;
    }
}
