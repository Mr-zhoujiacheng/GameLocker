using System.Text.Json;

namespace GameLocker.Services;

// 大屏预览和常驻程序可同时运行，独立保存此偏好，避免互相覆盖其他设置。
internal static class XboxBackgroundPreference
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(GameLibraryStore.DirectoryPath, "game-library-background.json");
    private sealed record Preference(bool UseVideo = true);
    private static bool? _cachedValue;
    private static long _cachedCheckedAtMs;
    private static DateTime _cachedWriteUtc;
    private static long _cachedLength = -1;
    private const long FastVerifyTtlMs = 5000;

    internal static bool Load()
    {
        lock (Gate)
        {
            var now = Environment.TickCount64;
            if (_cachedValue.HasValue && now - _cachedCheckedAtMs < FastVerifyTtlMs)
                return _cachedValue.Value;

            try
            {
                var info = new FileInfo(FilePath);
                if (!info.Exists)
                {
                    _cachedValue = true;
                    _cachedLength = -1;
                    _cachedWriteUtc = default;
                    _cachedCheckedAtMs = now;
                    return true;
                }
                if (_cachedValue.HasValue && info.LastWriteTimeUtc == _cachedWriteUtc && info.Length == _cachedLength)
                {
                    _cachedCheckedAtMs = now;
                    return _cachedValue.Value;
                }
                var value = ConfigurationFile.Read(FilePath) is not { } json
                    || JsonSerializer.Deserialize<Preference>(json)?.UseVideo != false;
                _cachedValue = value;
                _cachedWriteUtc = info.LastWriteTimeUtc;
                _cachedLength = info.Length;
                _cachedCheckedAtMs = now;
                return value;
            }
            catch (Exception error)
            {
                DebugLog.Write($"[大屏幕] 读取背景偏好失败：{error.Message}");
                return _cachedValue ?? true;
            }
        }
    }

    internal static bool Save(bool useVideo)
    {
        lock (Gate)
        {
            try
            {
                ConfigurationFile.Write(FilePath, JsonSerializer.Serialize(new Preference(useVideo)), ConfigurationFile.Read(FilePath));
                _cachedValue = useVideo;
                _cachedCheckedAtMs = Environment.TickCount64;
                try
                {
                    var info = new FileInfo(FilePath);
                    if (info.Exists)
                    {
                        _cachedWriteUtc = info.LastWriteTimeUtc;
                        _cachedLength = info.Length;
                    }
                }
                catch { }
                return true;
            }
            catch (Exception error)
            {
                DebugLog.Write($"[大屏幕] 保存背景偏好失败：{error.Message}");
                return false;
            }
        }
    }
}
