using System.Runtime.InteropServices;
using System.Text.Json;

namespace GameLocker.Services;

internal sealed class NexusWebSessionInfo
{
    public bool IsLoggedIn { get; set; }
    public string? Username { get; set; }
    public bool IsPremium { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 内置精简下载弹窗的 Nexus Mods 会话状态与目录配置：
/// - Cookie 与登录状态持久化于 %LOCALAPPDATA%\GameLocker\WebView2-Nexus（首次登录一次即永久记住）
/// - 轻量状态缓存于 %APPDATA%\GameLocker\nexus-web-session.json 供卡片即时展示
/// - 同时提供系统真实 Downloads 目录查询供「本地导入」快捷扫描使用
/// </summary>
internal static class NexusWebSessionService
{
    internal const string SignInUrl = "https://users.nexusmods.com/auth/sign_in";
    internal const string HomeUrl = "https://www.nexusmods.com/";

    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static string WebViewUserDataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GameLocker",
        "WebView2-Nexus");

    private static string SessionMetaPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GameLocker",
        "nexus-web-session.json");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    internal static string GetSystemDownloadsDirectory()
    {
        try
        {
            var guid = FolderIdDownloads;
            if (SHGetKnownFolderPath(ref guid, 0, IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    var path = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                        return path;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(ptr);
                }
            }
        }
        catch { }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    internal static NexusWebSessionInfo Load()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(SessionMetaPath)) return new NexusWebSessionInfo();
                var json = File.ReadAllText(SessionMetaPath);
                return JsonSerializer.Deserialize<NexusWebSessionInfo>(json) ?? new NexusWebSessionInfo();
            }
            catch
            {
                return new NexusWebSessionInfo();
            }
        }
    }

    internal static void Save(NexusWebSessionInfo info)
    {
        lock (Gate)
        {
            try
            {
                info.UpdatedAt = DateTimeOffset.UtcNow;
                var dir = Path.GetDirectoryName(SessionMetaPath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                var tmp = SessionMetaPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(info, JsonOptions));
                File.Move(tmp, SessionMetaPath, overwrite: true);
            }
            catch (Exception ex)
            {
                DebugLog.Write("[MOD登录] 保存 N 网登录状态失败：" + ex.Message);
            }
        }
    }

    internal static void ClearMetadata()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(SessionMetaPath)) File.Delete(SessionMetaPath);
            }
            catch { }
        }
    }
}
