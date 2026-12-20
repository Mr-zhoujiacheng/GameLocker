using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameLocker.Models;

namespace GameLocker.Services;

internal enum GameSaveSyncState
{
    Idle,
    Pending,
    Uploading,
    Synced,
    Failed,
    NotSignedIn
}

internal sealed record GameSaveSyncInfo(
    GameSaveSyncState State,
    bool IsCloud,
    string? ProviderName,
    string? Detail,
    DateTimeOffset? UpdatedAtUtc);

/// <summary>
/// 跟踪每款游戏的自动/手动云存档同步状态（排队中、上传中、已上传、上传失败、未登录、待同步），
/// 并在内存中实时广播给大屏主页与游戏库，同时持久化最近一次成功/失败结果以跨重启保留图标状态。
/// </summary>
internal static class GameSaveSyncTracker
{
    private sealed class DiskEntry
    {
        public GameSaveSyncState State { get; set; }
        public bool IsCloud { get; set; }
        public string? ProviderName { get; set; }
        public string? Detail { get; set; }
        public DateTimeOffset? UpdatedAtUtc { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly object DiskLock = new();
    private static readonly ConcurrentDictionary<Guid, GameSaveSyncInfo> LiveStates = new();
    private static readonly ConcurrentDictionary<Guid, long> LastProbeAtMs = new();
    private static readonly ConcurrentDictionary<Guid, byte> Probing = new();
    private const long ProbeCooldownMs = 5 * 60_000;
    private static bool _diskLoaded;

    private static string StateFilePath => Path.Combine(GameLibraryMediaCache.CacheRoot, "save-sync-state.json");

    internal static event Action<Guid>? StateChanged;

    private static void EnsureLoaded()
    {
        if (_diskLoaded) return;
        lock (DiskLock)
        {
            if (_diskLoaded) return;
            _diskLoaded = true;
            try
            {
                if (!File.Exists(StateFilePath)) return;
                var map = JsonSerializer.Deserialize<Dictionary<string, DiskEntry>>(File.ReadAllText(StateFilePath), JsonOptions);
                if (map is null) return;
                foreach (var (rawId, entry) in map)
                {
                    if (!Guid.TryParse(rawId, out var id) || entry is null) continue;
                    // 重启后不恢复历史上的 Pending/Uploading 进行中态
                    if (entry.State is GameSaveSyncState.Pending or GameSaveSyncState.Uploading) continue;
                    LiveStates.TryAdd(id, new GameSaveSyncInfo(
                        entry.State,
                        entry.IsCloud,
                        entry.ProviderName,
                        entry.Detail,
                        entry.UpdatedAtUtc));
                }
            }
            catch { }
        }
    }

    private static void PersistToDisk()
    {
        lock (DiskLock)
        {
            try
            {
                Directory.CreateDirectory(GameLibraryMediaCache.CacheRoot);
                var snapshot = new Dictionary<string, DiskEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var (id, info) in LiveStates)
                {
                    if (info.State is not (GameSaveSyncState.Synced or GameSaveSyncState.Failed)) continue;
                    snapshot[id.ToString("N")] = new DiskEntry
                    {
                        State = info.State,
                        IsCloud = info.IsCloud,
                        ProviderName = info.ProviderName,
                        Detail = info.Detail,
                        UpdatedAtUtc = info.UpdatedAtUtc
                    };
                }
                var tmp = StateFilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOptions));
                File.Move(tmp, StateFilePath, overwrite: true);
            }
            catch { }
        }
    }

    internal static GameSaveSyncInfo GetState(GameLibraryEntry game)
    {
        EnsureLoaded();
        var settings = SettingsService.Current;
        var wantCloud = settings.GameLibraryBackupMode == BackupMode.Cloud;
        var providerName = wantCloud ? CloudBackupProvider.DisplayName : "本地";

        if (LiveStates.TryGetValue(game.Id, out var current))
        {
            if (current.State is GameSaveSyncState.Pending or GameSaveSyncState.Uploading)
                return current;

            if (wantCloud && !CloudBackupProvider.IsSignedIn)
                return new GameSaveSyncInfo(GameSaveSyncState.NotSignedIn, true, providerName, $"{providerName}未登录", current.UpdatedAtUtc);

            if (current.IsCloud == wantCloud
                && current.State is GameSaveSyncState.Synced or GameSaveSyncState.Failed)
                return current;
        }

        if (wantCloud && !CloudBackupProvider.IsSignedIn)
            return new GameSaveSyncInfo(GameSaveSyncState.NotSignedIn, true, providerName, $"{providerName}未登录", null);

        return new GameSaveSyncInfo(GameSaveSyncState.Idle, wantCloud, providerName, null, null);
    }

    internal static void MarkPending(Guid gameId, bool isCloud, string? providerName)
    {
        EnsureLoaded();
        if (LiveStates.TryGetValue(gameId, out var existing) && existing.State == GameSaveSyncState.Uploading)
            return;
        LiveStates[gameId] = new GameSaveSyncInfo(GameSaveSyncState.Pending, isCloud, providerName, "等待上传…", DateTimeOffset.UtcNow);
        Notify(gameId);
    }

    internal static void ClearPending(Guid gameId)
    {
        EnsureLoaded();
        if (LiveStates.TryGetValue(gameId, out var existing) && existing.State == GameSaveSyncState.Pending)
        {
            LiveStates.TryRemove(gameId, out _);
            Notify(gameId);
        }
    }

    internal static void MarkUploading(Guid gameId, bool isCloud, string? providerName, string? stage)
    {
        EnsureLoaded();
        LiveStates[gameId] = new GameSaveSyncInfo(
            GameSaveSyncState.Uploading,
            isCloud,
            providerName,
            string.IsNullOrWhiteSpace(stage) ? (isCloud ? "上传中…" : "备份中…") : stage,
            DateTimeOffset.UtcNow);
        Notify(gameId);
    }

    internal static void MarkSynced(
        Guid gameId,
        bool isCloud,
        string? providerName,
        string? summary,
        DateTimeOffset? syncedAtUtc = null)
    {
        EnsureLoaded();
        LiveStates[gameId] = new GameSaveSyncInfo(
            GameSaveSyncState.Synced,
            isCloud,
            providerName,
            summary,
            syncedAtUtc ?? DateTimeOffset.UtcNow);
        PersistToDisk();
        Notify(gameId);
    }

    internal static void MarkSyncedIfIdle(
        Guid gameId,
        bool isCloud,
        string? providerName,
        string? summary,
        DateTimeOffset? syncedAtUtc = null)
    {
        EnsureLoaded();
        if (LiveStates.TryGetValue(gameId, out var existing)
            && existing.IsCloud == isCloud
            && existing.State is GameSaveSyncState.Pending or GameSaveSyncState.Uploading or GameSaveSyncState.Synced or GameSaveSyncState.Failed)
            return;
        MarkSynced(gameId, isCloud, providerName, summary, syncedAtUtc);
    }

    internal static void MarkFailed(Guid gameId, bool isCloud, string? providerName, string? errorMessage)
    {
        EnsureLoaded();
        var msg = string.IsNullOrWhiteSpace(errorMessage) ? "存档同步失败" : errorMessage.Trim();
        if (msg.Length > 120) msg = msg[..120].TrimEnd() + "…";
        LiveStates[gameId] = new GameSaveSyncInfo(
            GameSaveSyncState.Failed,
            isCloud,
            providerName,
            msg,
            DateTimeOffset.UtcNow);
        PersistToDisk();
        Notify(gameId);
    }

    /// <summary>
    /// 当游戏尚无本地状态记录（Idle）时，在后台轻量探测一次是否已有云端/本地存档，
    /// 让历史已同步过的游戏自动亮起「已上传」状态图标（带 5 分钟冷却防重复请求）。
    /// </summary>
    internal static void EnqueueProbeIfIdle(GameLibraryEntry game)
    {
        var state = GetState(game);
        if (state.State != GameSaveSyncState.Idle) return;

        var now = Environment.TickCount64;
        if (LastProbeAtMs.TryGetValue(game.Id, out var last) && now - last < ProbeCooldownMs)
            return;
        if (!Probing.TryAdd(game.Id, 0)) return;

        LastProbeAtMs[game.Id] = now;
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var wantCloud = SettingsService.Current.GameLibraryBackupMode == BackupMode.Cloud;
                if (wantCloud)
                {
                    if (!CloudBackupProvider.IsSignedIn) return;
                    var result = await SaveBackupService.ListLibraryCloudBackupsAsync(game, cts.Token).ConfigureAwait(false);
                    if (result.Items.Count > 0)
                    {
                        var latest = result.Items[0];
                        var provider = latest.Provider == CloudProvider.Baidu ? "百度网盘"
                            : latest.Provider == CloudProvider.Tianyi ? "天翼云"
                            : CloudBackupProvider.DisplayName;
                        MarkSyncedIfIdle(game.Id, isCloud: true, provider,
                            $"已上传至{provider}（{SaveBackupService.FormatSize(latest.Size)}）",
                            new DateTimeOffset(latest.Created).ToUniversalTime());
                    }
                }
                else
                {
                    var local = SaveBackupService.ListLibraryLocalBackups(game);
                    if (local.Count > 0)
                    {
                        var latest = local[0];
                        MarkSyncedIfIdle(game.Id, isCloud: false, "本地",
                            $"已备份到本地（{SaveBackupService.FormatSize(latest.Size)}）",
                            new DateTimeOffset(latest.Created).ToUniversalTime());
                    }
                }
            }
            catch { }
            finally
            {
                Probing.TryRemove(game.Id, out _);
            }
        });
    }

    private static void Notify(Guid gameId)
    {
        try { StateChanged?.Invoke(gameId); }
        catch { }
    }
}
