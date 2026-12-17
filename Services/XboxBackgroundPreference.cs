using System.Text.Json;

namespace GameLocker.Services;

// 大屏预览和常驻程序可同时运行，独立保存此偏好，避免互相覆盖其他设置。
internal static class XboxBackgroundPreference
{
    private static string FilePath => Path.Combine(GameLibraryStore.DirectoryPath, "game-library-background.json");
    private sealed record Preference(bool UseVideo = true);

    internal static bool Load()
    {
        try
        {
            return ConfigurationFile.Read(FilePath) is not { } json
                || JsonSerializer.Deserialize<Preference>(json)?.UseVideo != false;
        }
        catch (Exception error)
        {
            DebugLog.Write($"[大屏幕] 读取背景偏好失败：{error.Message}");
            return true;
        }
    }

    internal static bool Save(bool useVideo)
    {
        try
        {
            ConfigurationFile.Write(FilePath, JsonSerializer.Serialize(new Preference(useVideo)), ConfigurationFile.Read(FilePath));
            return true;
        }
        catch (Exception error)
        {
            DebugLog.Write($"[大屏幕] 保存背景偏好失败：{error.Message}");
            return false;
        }
    }
}
