using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace GameLocker.Services;

public sealed record DataBackupManifest(
    int FormatVersion,
    string AppVersion,
    DateTime ExportedAtUtc,
    string SourceMachine,
    int FileCount,
    long TotalBytes,
    string[] Sections);

public sealed record DataTransferResult(
    int FileCount,
    long TotalBytes,
    string[] Sections,
    int SkippedCount = 0);

/// <summary>
/// 全量用户数据导出与导入服务（用于换设备一键迁移）：
/// 打包并恢复 %APPDATA%\GameLocker 下的全部用户配置、主页磁贴与抽屉、底栏配置、游戏库与封面、
/// 自定义图标、本地壁纸、本地存档备份、修改器关联与托盘配置；
/// 自动跳过临时日志、硬件诊断、本机 DPAPI 凭据及可自动重下的大体积内核缓存。
/// </summary>
public static class AppDataTransferService
{
    private const string ManifestEntryName = "gamelocker-backup.json";
    private const string DataPrefix = "data/";

    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly string[] CoreFiles =
    [
        "settings.json",
        "items.json",
        "game-library.json",
        "game-library-background.json",
        "game-library-opti.json",
        "game-library-trainers.json",
        "trainer-map.json",
        "tray-apps.json",
        "top-taskbar-size.txt"
    ];

    private static readonly (string Folder, string Label)[] CoreFolders =
    [
        ("dock",                "底栏配置"),
        ("icons",               "自定义图标"),
        ("game-library-covers", "游戏封面"),
        ("wallpapers",          "本地壁纸"),
        ("backups",             "本地存档备份"),
        ("trainers",            "修改器配置"),
    ];

    public static Task<DataTransferResult> ExportAsync(string destinationZipPath) =>
        Task.Run(() => ExportCore(destinationZipPath));

    public static DataBackupManifest? InspectBackup(string zipPath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath)) return null;
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var manifestEntry = zip.GetEntry(ManifestEntryName);
            if (manifestEntry is not null)
            {
                using var stream = manifestEntry.Open();
                var manifest = JsonSerializer.Deserialize<DataBackupManifest>(stream, JsonOptions);
                if (manifest is not null && manifest.FormatVersion >= 1)
                    return manifest;
            }

            // 兼容手动打包但包含 data/settings.json 或 settings.json 的压缩包
            var dataEntries = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
            bool hasConfig = dataEntries.Any(e =>
                e.FullName.EndsWith("settings.json", StringComparison.OrdinalIgnoreCase)
                || e.FullName.EndsWith("items.json", StringComparison.OrdinalIgnoreCase)
                || e.FullName.EndsWith("game-library.json", StringComparison.OrdinalIgnoreCase));
            if (!hasConfig) return null;

            return new DataBackupManifest(
                FormatVersion: 1,
                AppVersion: "未知版本",
                ExportedAtUtc: File.GetLastWriteTimeUtc(zipPath),
                SourceMachine: "未知设备",
                FileCount: dataEntries.Count,
                TotalBytes: dataEntries.Sum(e => e.Length),
                Sections: ["配置文件"]);
        }
        catch
        {
            return null;
        }
    }

    public static Task<DataTransferResult> ImportAsync(string sourceZipPath) =>
        Task.Run(() => ImportCore(sourceZipPath));

    private static DataTransferResult ExportCore(string destinationZipPath)
    {
        Directory.CreateDirectory(AppDataDir);
        var entries = new List<(string AbsPath, string RelPath)>();
        var sections = new List<string>();

        // 1) 核心配置文件 + 托盘图标 PNG
        var addedSettings = false;
        var addedTiles = false;
        var addedLibrary = false;

        foreach (var file in CoreFiles)
        {
            var full = Path.Combine(AppDataDir, file);
            if (!File.Exists(full)) continue;
            entries.Add((full, file));
            if (file.Equals("settings.json", StringComparison.OrdinalIgnoreCase)) addedSettings = true;
            else if (file.Equals("items.json", StringComparison.OrdinalIgnoreCase)) addedTiles = true;
            else if (file.StartsWith("game-library", StringComparison.OrdinalIgnoreCase)) addedLibrary = true;
        }

        try
        {
            foreach (var trayPng in Directory.GetFiles(AppDataDir, "tray-*.png"))
                entries.Add((trayPng, Path.GetFileName(trayPng)));
        }
        catch { }

        if (addedSettings) sections.Add("软件设置");
        if (addedTiles) sections.Add("主页磁贴与抽屉");
        if (addedLibrary) sections.Add("游戏库");

        // 2) 用户资产与子目录
        foreach (var (folder, label) in CoreFolders)
        {
            var dir = Path.Combine(AppDataDir, folder);
            if (!Directory.Exists(dir)) continue;
            int before = entries.Count;
            try
            {
                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (ShouldSkipFile(file)) continue;
                    var rel = Path.GetRelativePath(AppDataDir, file).Replace('\\', '/');
                    entries.Add((file, rel));
                }
            }
            catch { }
            if (entries.Count > before) sections.Add(label);
        }

        if (entries.Count == 0)
            throw new InvalidOperationException("当前没有可导出的用户数据。");

        long totalBytes = 0;
        var tmpPath = destinationZipPath + ".tmp";
        if (File.Exists(tmpPath)) File.Delete(tmpPath);

        try
        {
            using (var zip = ZipFile.Open(tmpPath, ZipArchiveMode.Create))
            {
                int written = 0;
                foreach (var (absPath, relPath) in entries)
                {
                    try
                    {
                        var info = new FileInfo(absPath);
                        if (!info.Exists) continue;
                        var entry = zip.CreateEntry(DataPrefix + relPath, CompressionLevel.Optimal);
                        using var src = new FileStream(absPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var dst = entry.Open();
                        src.CopyTo(dst);
                        totalBytes += info.Length;
                        written++;
                    }
                    catch { }
                }

                var ver = typeof(AppDataTransferService).Assembly.GetName().Version;
                var manifest = new DataBackupManifest(
                    FormatVersion: 1,
                    AppVersion: $"{ver?.Major ?? 1}.{ver?.Minor ?? 0}.{ver?.Build ?? 0}",
                    ExportedAtUtc: DateTime.UtcNow,
                    SourceMachine: Environment.MachineName,
                    FileCount: written,
                    TotalBytes: totalBytes,
                    Sections: sections.ToArray());

                var manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                using var ms = manifestEntry.Open();
                JsonSerializer.Serialize(ms, manifest, JsonOptions);
            }

            File.Move(tmpPath, destinationZipPath, overwrite: true);
            return new DataTransferResult(entries.Count, totalBytes, sections.ToArray());
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    private static DataTransferResult ImportCore(string sourceZipPath)
    {
        var manifest = InspectBackup(sourceZipPath)
            ?? throw new InvalidDataException("所选文件不是有效的 GameLocker 数据备份包。");

        Directory.CreateDirectory(AppDataDir);
        BackupCriticalFilesBeforeImport();

        var rootFull = Path.GetFullPath(AppDataDir);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
            rootFull += Path.DirectorySeparatorChar;

        int restored = 0;
        int skipped = 0;
        long totalBytes = 0;

        using (var zip = ZipFile.OpenRead(sourceZipPath))
        {
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var fullName = entry.FullName.Replace('\\', '/');
                if (fullName.Equals(ManifestEntryName, StringComparison.OrdinalIgnoreCase)) continue;

                var rel = fullName.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase)
                    ? fullName[DataPrefix.Length..]
                    : fullName;

                if (string.IsNullOrWhiteSpace(rel) || rel.StartsWith('/') || rel.Contains("..", StringComparison.Ordinal))
                {
                    skipped++;
                    continue;
                }

                // 防止导入旧包里的日志或本机 DPAPI 授权文件
                if (ShouldSkipFile(rel))
                {
                    skipped++;
                    continue;
                }

                var targetPath = Path.GetFullPath(Path.Combine(AppDataDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!targetPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                    continue;
                }

                try
                {
                    var parent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    var tmp = targetPath + ".importing";
                    using (var src = entry.Open())
                    using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                        src.CopyTo(dst);
                    File.Move(tmp, targetPath, overwrite: true);
                    restored++;
                    totalBytes += entry.Length;
                }
                catch
                {
                    skipped++;
                }
            }
        }

        if (restored == 0)
            throw new InvalidDataException("备份包内未找到可恢复的数据文件。");

        // 重载内存设置；跨设备迁移时清空绑定本机 GUID 的电源方案缓存
        SettingsService.ReloadFromDisk();
        if (!string.Equals(manifest.SourceMachine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            SettingsService.Update(s => s.PowerModeBaseScheme = "");
        }
        MascotWardrobeService.NotifyAppearanceChanged();

        return new DataTransferResult(restored, totalBytes, manifest.Sections, skipped);
    }

    private static void BackupCriticalFilesBeforeImport()
    {
        try
        {
            var rollbackDir = Path.Combine(AppDataDir, "pre-import-backup");
            Directory.CreateDirectory(rollbackDir);
            foreach (var f in CoreFiles)
            {
                var src = Path.Combine(AppDataDir, f);
                if (File.Exists(src))
                    File.Copy(src, Path.Combine(rollbackDir, f), overwrite: true);
            }
        }
        catch { }
    }

    private static bool ShouldSkipFile(string path)
    {
        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(name)) return true;
        return name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".auth", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".log.", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / 1024.0 / 1024.0:0.##} MB";
    }

    public static void RestartApplication()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
            {
                Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory
                });
            }
        }
        catch { }
        Microsoft.UI.Xaml.Application.Current.Exit();
    }
}
