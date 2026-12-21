using System.Text.Json;
using Microsoft.Win32;

namespace GameLocker.Services;

/// <summary>
/// 当用户将软件本体或游戏卡包的呼出快捷键绑定为 Win+G 或 MSI Claw 右键时，
/// 通过 Windows 当前用户级（HKCU，无需管理员权限）官方 Game Bar 偏好项临时关闭系统 Game Bar 弹出，
/// 并在用户改绑其他按键或退出软件时自动恢复用户原先的设置。
/// </summary>
internal static class GameBarSuppression
{
    internal const string GameDvrSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    internal const string AppCaptureValue = "AppCaptureEnabled";
    internal const string GameBarSubKey = @"Software\Microsoft\GameBar";
    internal const string UseNexusValue = "UseNexusForGameBarEnabled";
    internal const string ShowStartupPanelValue = "ShowStartupPanel";
    internal const string GameConfigSubKey = @"System\GameConfigStore";
    internal const string GameDvrEnabledValue = "GameDVR_Enabled";

    internal interface IRegistryStore
    {
        int? ReadDword(string subKey, string valueName);
        void WriteDword(string subKey, string valueName, int value);
        void DeleteValue(string subKey, string valueName);
        string? ReadSnapshot();
        void WriteSnapshot(string json);
        void DeleteSnapshot();
    }

    private sealed class Snapshot
    {
        public bool HadAppCapture { get; set; }
        public int AppCapture { get; set; }
        public bool HadUseNexus { get; set; }
        public int UseNexus { get; set; }
        public bool HadShowStartupPanel { get; set; }
        public int ShowStartupPanel { get; set; }
        public bool HadGameDvrEnabled { get; set; }
        public int GameDvrEnabled { get; set; }
    }

    private sealed class WindowsRegistryStore : IRegistryStore
    {
        private static string SnapshotPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameLocker", "gamebar_restore.json");

        public int? ReadDword(string subKey, string valueName)
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            var raw = key?.GetValue(valueName);
            return raw is int i ? i : raw is long l ? (int)l : null;
        }

        public void WriteDword(string subKey, string valueName, int value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            key?.SetValue(valueName, value, RegistryValueKind.DWord);
        }

        public void DeleteValue(string subKey, string valueName)
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
            key?.DeleteValue(valueName, throwOnMissingValue: false);
        }

        public string? ReadSnapshot() => File.Exists(SnapshotPath) ? File.ReadAllText(SnapshotPath) : null;

        public void WriteSnapshot(string json)
        {
            var dir = Path.GetDirectoryName(SnapshotPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(SnapshotPath, json);
        }

        public void DeleteSnapshot()
        {
            if (File.Exists(SnapshotPath)) File.Delete(SnapshotPath);
        }
    }

    private static readonly object Gate = new();
    private static bool _active;

    internal static void SetEnabled(bool enabled) => SetEnabled(enabled, new WindowsRegistryStore());

    internal static void Restore() => SetEnabled(false, new WindowsRegistryStore());

    internal static void SetEnabled(bool enabled, IRegistryStore store)
    {
        lock (Gate)
        {
            try
            {
                if (enabled)
                {
                    // 仅在首次接管（且尚无上次未恢复快照）时记录用户原始值，避免异常退出重启后丢失原设置
                    var existingRaw = store.ReadSnapshot();
                    if (existingRaw is null)
                    {
                        var appCap = store.ReadDword(GameDvrSubKey, AppCaptureValue);
                        var nexus = store.ReadDword(GameBarSubKey, UseNexusValue);
                        var startup = store.ReadDword(GameBarSubKey, ShowStartupPanelValue);
                        var dvrEnabled = store.ReadDword(GameConfigSubKey, GameDvrEnabledValue);
                        var snap = new Snapshot
                        {
                            HadAppCapture = appCap.HasValue,
                            AppCapture = appCap ?? 0,
                            HadUseNexus = nexus.HasValue,
                            UseNexus = nexus ?? 0,
                            HadShowStartupPanel = startup.HasValue,
                            ShowStartupPanel = startup ?? 0,
                            HadGameDvrEnabled = dvrEnabled.HasValue,
                            GameDvrEnabled = dvrEnabled ?? 0
                        };
                        store.WriteSnapshot(JsonSerializer.Serialize(snap));
                    }
                    else
                    {
                        // 兼容旧版升级：旧版曾将 UseNexusForGameBarEnabled 置 0（影响 Xbox/Nexus 长按任务切换），此处自动还原。
                        var legacySnap = JsonSerializer.Deserialize<Snapshot>(existingRaw);
                        if (legacySnap is not null && store.ReadDword(GameBarSubKey, UseNexusValue) == 0)
                        {
                            if (legacySnap.HadUseNexus && legacySnap.UseNexus != 0)
                                store.WriteDword(GameBarSubKey, UseNexusValue, legacySnap.UseNexus);
                            else if (!legacySnap.HadUseNexus)
                                store.DeleteValue(GameBarSubKey, UseNexusValue);
                        }
                    }
                    store.WriteDword(GameDvrSubKey, AppCaptureValue, 0);
                    store.WriteDword(GameBarSubKey, ShowStartupPanelValue, 0);
                    store.WriteDword(GameConfigSubKey, GameDvrEnabledValue, 0);
                    if (!_active)
                        DebugLog.Write("[GameBar 屏蔽] 已按当前绑定的 MSI 右键 / Win+G 临时关闭系统 Game Bar 弹出（保留 UseNexusForGameBarEnabled 以维持长按任务视图）");
                    _active = true;
                }
                else
                {
                    var raw = store.ReadSnapshot();
                    if (raw is not null)
                    {
                        var snap = JsonSerializer.Deserialize<Snapshot>(raw);
                        if (snap is not null)
                        {
                            if (snap.HadAppCapture) store.WriteDword(GameDvrSubKey, AppCaptureValue, snap.AppCapture);
                            else store.DeleteValue(GameDvrSubKey, AppCaptureValue);

                            if (snap.HadUseNexus) store.WriteDword(GameBarSubKey, UseNexusValue, snap.UseNexus);
                            else store.DeleteValue(GameBarSubKey, UseNexusValue);

                            if (snap.HadShowStartupPanel) store.WriteDword(GameBarSubKey, ShowStartupPanelValue, snap.ShowStartupPanel);
                            else store.DeleteValue(GameBarSubKey, ShowStartupPanelValue);

                            if (snap.HadGameDvrEnabled) store.WriteDword(GameConfigSubKey, GameDvrEnabledValue, snap.GameDvrEnabled);
                            else store.DeleteValue(GameConfigSubKey, GameDvrEnabledValue);
                        }
                        store.DeleteSnapshot();
                        DebugLog.Write("[GameBar 屏蔽] 已恢复用户原有系统 Game Bar 设置");
                    }
                    _active = false;
                }
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[GameBar 屏蔽] 切换失败 enabled={enabled}: {ex.Message}");
            }
        }
    }
}
