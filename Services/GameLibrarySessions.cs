using GameLocker.Models;
using Microsoft.UI.Dispatching;

namespace GameLocker.Services;

internal static class GameLibrarySessions
{
    private static DispatcherQueueTimer? _timer;
    private static DispatcherQueueTimer? _playtimeTimer;
    private static GameLibraryEntry[] _allGames = [];
    private static GameLibraryEntry[] _configured = [];
    private static GameLibraryEntry[] _playtimeTracked = [];
    private static GameLibraryEntry? _active;
    private static readonly HashSet<Guid> ManualPerformance = [];
    private static readonly HashSet<Guid> ManualMapping = [];
    private static readonly Dictionary<Guid, DateTimeOffset> ActivePlaySessions = [];
    private static readonly Dictionary<Guid, int> PendingPlaySeconds = [];
    private static readonly Dictionary<Guid, int> ActiveSessionSeconds = [];
    private static readonly HashSet<Guid> CountedSessions = [];
    private sealed record AutoBackupObservation(GameLibraryEntry Game, int MissedTicks, bool IsOnline, string? OnlineReason);
    private static readonly Dictionary<Guid, AutoBackupObservation> ObservedRunningForAutoBackup = [];
    private static readonly HashSet<Guid> PendingAutoBackups = [];
    private static readonly SemaphoreSlim AutoBackupGate = new(1, 1);
    private static nint _gameWindow;
    private static PerformanceService.TemporaryOverlay? _overlay;
    private static PowerProfileService.GamePerformanceSnapshot? _gamePerfSnapshot;
    private static LaunchItem? _monitorSettings;
    private static bool _tickBusy;
    private static bool _playtimeBusy;
    private static bool _shuttingDown;

    internal static event Action<Guid>? PlaytimeUpdated;
    internal static event Action<Guid>? SaveBackupsChanged;

    internal static LaunchService.PauseTarget? FindPauseTarget(nint window)
    {
        var target = LaunchService.FindPauseTarget(_allGames, window);
        if (target?.GameId is { } id) TryLearnRealGameExecutable(id, window);
        return target;
    }

    /// <summary>前台切入游戏时后台预热联网/反作弊探测缓存，避免首次呼出卡包或软件时阻塞 UI 线程。</summary>
    internal static void WarmupOnlineDetection(int pid, nint window, Guid? knownGameId = null)
    {
        var settings = SettingsService.Current;
        if (pid <= 4 || window == 0
            || (!settings.PauseGameOnSummon && !settings.GameLibraryEnabled && !settings.XboxBigScreenMode))
            return;
        var exePath = KeyboardHookService.ProcessImagePath((uint)pid);
        if (string.IsNullOrWhiteSpace(exePath)) return;
        GameLibraryEntry? game = null;
        if (knownGameId is { } gid && gid != Guid.Empty)
            game = _allGames.FirstOrDefault(g => g.Id == gid);
        OnlineGameDetector.WarmupAsync(
            pid,
            exePath,
            game?.MatchName ?? game?.Name,
            game?.InstallDirectory,
            game?.Metadata?.Genre);
    }

    internal static bool IsObservedOnline(Guid gameId) =>
        ObservedRunningForAutoBackup.TryGetValue(gameId, out var obs) && obs.IsOnline;

    internal static GameFrameHistory.Target? FindPerformanceGame(nint window)
    {
        var settings = SettingsService.Current;
        if (window == 0 || _allGames.Length == 0 || (!settings.GameLibraryEnabled && !settings.XboxBigScreenMode) ||
            (settings.GameLibraryCardPack is { } pack &&
             !pack.Contains(GameLibraryCardIds.Performance, StringComparer.OrdinalIgnoreCase))) return null;
        var target = LaunchService.FindPerformanceTarget(_allGames, window);
        if (target is not null) TryLearnRealGameExecutable(target.Game, window);
        return target;
    }

    private static readonly HashSet<Guid> LearnedGameExecutables = [];

    /// <summary>
    /// 运行时学习：当通过启动器拉起真实游戏后，自动把识别到的真实游戏主程序写入 GameExecutable，
    /// 即使启动器与游戏本体位于不同目录也能在后续会话直接识别游戏本体。
    /// </summary>
    private static void TryLearnRealGameExecutable(Guid gameId, nint window)
    {
        if (LearnedGameExecutables.Contains(gameId)) return;
        var game = _allGames.FirstOrDefault(g => g.Id == gameId);
        if (game is null) return;
        if (!string.IsNullOrWhiteSpace(game.GameExecutable) && File.Exists(game.GameExecutable))
        {
            LearnedGameExecutables.Add(gameId);
            return;
        }
        var actualPath = LaunchService.ReadWindowExecutablePath(window);
        if (string.IsNullOrWhiteSpace(actualPath)
            || string.Equals(actualPath, game.Executable, StringComparison.OrdinalIgnoreCase)
            || LaunchService.IsIgnoredAuxiliaryProcess(actualPath)
            || GameLibraryImport.IsLauncherExecutable(actualPath))
            return;
        if (!string.IsNullOrWhiteSpace(game.Executable)
            && !GameLibraryImport.IsLauncherExecutable(game.Executable)
            && GameLibraryImport.TryFindUnrealShippingBinary(game.Executable) is null)
            return;

        LearnedGameExecutables.Add(gameId);
        var learnedExe = actualPath;
        var learnedDir = string.IsNullOrWhiteSpace(game.InstallDirectory)
            ? GameLibraryImport.TryResolveGameInstallRoot(learnedExe)
            : game.InstallDirectory;
        _ = Task.Run(() =>
        {
            try
            {
                GameLibraryStore.Update(gameId, current => current with
                {
                    GameExecutable = learnedExe,
                    InstallDirectory = string.IsNullOrWhiteSpace(current.InstallDirectory) ? learnedDir : current.InstallDirectory
                });
                DebugLog.Write($"[游戏库] 自动学习真实游戏主程序：{game.DisplayName} -> {learnedExe}");
            }
            catch { }
        });
    }

    internal static void Load()
    {
        try { Update(GameLibraryStore.Load()); }
        catch (Exception error) { DebugLog.Write($"[游戏库] 读取组件配置失败：{error.GetType().Name}"); }
    }

    internal static void OnAutoBackupSettingChanged()
    {
        if (!SettingsService.Current.GameLibraryAutoBackup)
        {
            ObservedRunningForAutoBackup.Clear();
            if (_playtimeTracked.Length == 0 && ActivePlaySessions.Count == 0)
                _playtimeTimer?.Stop();
            return;
        }
        if (_allGames.Length == 0) Load();
        else EnsurePlaytimeTimer();
    }

    internal static void Update(IEnumerable<GameLibraryEntry> games)
    {
        var list = games as GameLibraryEntry[] ?? games.ToArray();
        _allGames = list;
        ManualMapping.RemoveWhere(id => !list.Any(game => game.Id == id));
        GamepadRemapService.SetLibraryMappings(list, list.Where(game =>
            game.Profile.AutoApplyMappings || IsMappingEnabledForSession(game.Id)));
        _configured = list.Where(game => game.Profile.AutoApplyPerformance
            || (game.Profile.UseCustomPerformance && game.Profile.CustomPerformance is not null)
            || GameDisplaySession.NeedsDisplayMonitoring(game)
            || ManualPerformance.Contains(game.Id)).ToArray();

        // 非平台导入游戏由 GameLocker 自主记录游玩时长；非 Steam 平台也保留本地计时兜底
        _playtimeTracked = list.Where(ShouldTrackLocalPlaytime).ToArray();

        if (_configured.Length == 0 && _active is null) _timer?.Stop();
        else EnsureOverlayTimer();

        var hasAutoHdr = list.Any(game => game.Profile.DisplayProfile is { AutoHdr: true } or { AutoLossless: true });
        var needMonitor = _playtimeTracked.Length > 0 || ActivePlaySessions.Count > 0
            || hasAutoHdr || GameDisplaySession.HasActiveOrPendingHdr
            || (SettingsService.Current.GameLibraryAutoBackup && _allGames.Length > 0);
        if (!needMonitor) _playtimeTimer?.Stop();
        else EnsurePlaytimeTimer();
    }

    internal static void NotifyLaunched(GameLibraryEntry game)
    {
        // 启动后清理成就缓存，便于退出游戏返回详情页时读取最新平台成就与游玩时长
        GameLibraryPlatformDataService.InvalidateAchievements(game.Id);
        if (!_allGames.Any(item => item.Id == game.Id))
            _allGames = [.. _allGames, game];
        if (game.Profile.DisplayProfile is { AutoHdr: true } or { AutoLossless: true })
        {
            GameDisplaySession.NotifyGameLaunched(game);
            EnsurePlaytimeTimer();
        }
        if (ShouldTrackLocalPlaytime(game))
        {
            if (!_playtimeTracked.Any(item => item.Id == game.Id))
                _playtimeTracked = [.. _playtimeTracked, game];
            // 走启动器的游戏等真实游戏本体启动后再开始计时，避免在启动器里更新/停留时把等待时间算作游玩时长
            if (!LaunchService.WillOpenLauncher(game))
            {
                ActivePlaySessions[game.Id] = DateTimeOffset.UtcNow;
                ActiveSessionSeconds[game.Id] = 0;
                CountedSessions.Add(game.Id);
            }
            EnsurePlaytimeTimer();
        }
        else if (SettingsService.Current.GameLibraryAutoBackup)
        {
            EnsurePlaytimeTimer();
        }
    }

    private static bool ShouldTrackLocalPlaytime(GameLibraryEntry game) =>
        !game.IsPlatformGame || !string.Equals(game.Platform, "Steam", StringComparison.OrdinalIgnoreCase);

    private static void EnsureOverlayTimer()
    {
        if (_timer is null && App.Main?.DispatcherQueue is { } dispatcher)
        {
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(750);
            _timer.Tick += async (_, _) => await RefreshAsync();
        }
        _timer?.Start();
    }

    private static void EnsurePlaytimeTimer()
    {
        if (_playtimeTimer is null && App.Main?.DispatcherQueue is { } dispatcher)
        {
            _playtimeTimer = dispatcher.CreateTimer();
            _playtimeTimer.Interval = TimeSpan.FromSeconds(5);
            _playtimeTimer.Tick += async (_, _) => await RefreshPlaytimeAsync();
        }
        _playtimeTimer?.Start();
    }

    internal static void Arm(Guid id, bool performance)
    {
        (performance ? ManualPerformance : ManualMapping).Add(id);
        Load();
    }

    internal static bool IsMappingEnabledForSession(Guid id) => ManualMapping.Contains(id);

    internal static void SetMappingEnabledForSession(Guid id, bool enabled)
    {
        if (enabled) ManualMapping.Add(id);
        else ManualMapping.Remove(id);
    }

    internal static async Task SyncRunningGamePerformanceAsync(GameLibraryEntry game)
    {
        if (_shuttingDown) return;
        var isActiveGame = _active?.Id == game.Id;
        var pids = await Task.Run(() => LaunchService.FindRunningLibraryGamePids(game));
        var isRunning = isActiveGame || pids.Count > 0;
        if (!isRunning) return;

        if (pids.Count > 0)
        {
            await Task.Run(() =>
            {
                foreach (var pid in pids) GameCpuService.Register(pid);
            });
        }

        if (game.Profile.UseCustomPerformance && game.Profile.CustomPerformance is { } custom)
        {
            _active = game;
            _gamePerfSnapshot = await PowerProfileService.ApplyGameOverrideAsync(custom, _gamePerfSnapshot);
            EnsureOverlayTimer();
        }
        else if (_gamePerfSnapshot is { } snap && isActiveGame)
        {
            _gamePerfSnapshot = null;
            await PowerProfileService.RestoreGameOverrideAsync(snap);
        }
    }

    private static async Task RefreshAsync()
    {
        if (_tickBusy) return;
        _tickBusy = true;
        try
        {
            var window = LaunchService.Foreground;
            if (App.Main?.IsLauncherForeground == true && _active is not null
                && (LaunchService.MatchesLibraryGame(_active, _gameWindow) || LaunchService.IsLibraryGameRunning(_active))
                && _configured.Any(game => game.Id == _active.Id)) return;
            var matching = Match(window);
            if (_active?.Id == matching?.Id && _active?.Profile == matching?.Profile)
            {
                if (matching is not null && matching.Profile.DisplayProfile is { AutoLossless: true }
                    && GameDisplaySession.NeedsAutoLosslessRetry(matching.Id))
                {
                    GameDisplaySession.RetryAutoLosslessIfNeeded(matching, window);
                }
                return;
            }
            await ReleaseAsync();
            if (matching is null) return;
            if (!LaunchService.MatchesLibraryGame(matching, window)) return;
            TryLearnRealGameExecutable(matching.Id, window);
            _active = matching;
            _gameWindow = window;
            // 确保通过平台启动器或无边框/窗口模式运行的库内游戏也能被 CPU Sets（核心调度/核心选择）接管
            var matchedPids = await Task.Run(() => LaunchService.FindRunningLibraryGamePids(matching));
            if (matchedPids.Count > 0)
            {
                await Task.Run(() =>
                {
                    foreach (var pid in matchedPids) GameCpuService.Register(pid);
                });
            }
            var profile = matching.Profile;
            if (profile.UseCustomPerformance && profile.CustomPerformance is { } custom)
            {
                _gamePerfSnapshot = await PowerProfileService.ApplyGameOverrideAsync(custom);
            }
            else if (profile.AutoApplyPerformance || ManualPerformance.Contains(matching.Id))
            {
                if (Enum.TryParse<PerformanceLevel>(profile.PerformanceLevel, out var level))
                {
                    _overlay = PerformanceService.ApplyTemporaryOverlay(level);
                    if (_overlay is null) FloatingToastService.Show("此设备无法临时应用游戏性能档位", warning: true);
                }
                if (profile.ShowMonitor && !MonitorService.IsRunning)
                {
                    _monitorSettings = new LaunchItem { MonitorPos = profile.MonitorPosition, MonitorLayout = profile.MonitorLayout, MonitorMetrics = profile.MonitorMetrics };
                    MonitorService.Start(_monitorSettings);
                }
            }
            await GameDisplaySession.SyncForegroundGameAsync(matching, window);
        }
        catch (Exception error) { DebugLog.Write($"[游戏库] 切换组件配置失败：{error}"); }
        finally
        {
            _tickBusy = false;
            if (_configured.Length == 0 && _active is null) _timer?.Stop();
        }
    }

    private static async Task RefreshPlaytimeAsync()
    {
        if (_playtimeBusy || _shuttingDown) return;
        var autoBackupEnabled = SettingsService.Current.GameLibraryAutoBackup;
        var hasAutoHdr = _allGames.Any(g => g.Profile.DisplayProfile is { AutoHdr: true } or { AutoLossless: true }) || GameDisplaySession.HasActiveOrPendingHdr;
        var playtimeSnapshot = _playtimeTracked;
        var probeSnapshot = (autoBackupEnabled || hasAutoHdr) ? _allGames : playtimeSnapshot;
        if (probeSnapshot.Length == 0 && ActivePlaySessions.Count == 0 && ObservedRunningForAutoBackup.Count == 0)
        {
            _playtimeTimer?.Stop();
            return;
        }

        _playtimeBusy = true;
        try
        {
            // 后台仍需统计时长和检测游戏退出。共用本轮快照，真正备份前仍实时复查。
            var runningIds = await Task.Run(() => LaunchService.ScanRunningLibraryGames(probeSnapshot, static () => false));
            if (hasAutoHdr && !_shuttingDown)
                await GameDisplaySession.TickRunningGamesAsync(runningIds, probeSnapshot);

            var now = DateTimeOffset.UtcNow;
            var toFlush = new List<Guid>();
            var playtimeIdSet = new HashSet<Guid>(playtimeSnapshot.Select(g => g.Id));

            foreach (var id in runningIds)
            {
                if (!playtimeIdSet.Contains(id)) continue;
                if (ActivePlaySessions.TryGetValue(id, out var lastTick))
                {
                    var delta = (int)Math.Round((now - lastTick).TotalSeconds);
                    // 限制单次增量，避免休眠唤醒产生异常时长跳变
                    if (delta is > 0 and <= 30)
                    {
                        PendingPlaySeconds[id] = PendingPlaySeconds.GetValueOrDefault(id) + delta;
                        if (PendingPlaySeconds[id] >= 30) toFlush.Add(id);
                    }
                }
                else
                {
                    ActiveSessionSeconds[id] = 0;
                }
                ActivePlaySessions[id] = now;
            }

            var endedSessions = new List<Guid>();
            foreach (var id in ActivePlaySessions.Keys.ToArray())
            {
                if (runningIds.Contains(id)) continue;
                var lastTick = ActivePlaySessions[id];
                var elapsed = (now - lastTick).TotalSeconds;
                // 给刚启动但窗口尚未出现的游戏留 20 秒缓冲，超过则判定为已退出
                if (elapsed < 20 && !PendingPlaySeconds.ContainsKey(id)) continue;
                ActivePlaySessions.Remove(id);
                endedSessions.Add(id);
                if (PendingPlaySeconds.GetValueOrDefault(id) > 0) toFlush.Add(id);
            }

            foreach (var id in toFlush.Distinct())
                FlushPlaytime(id);

            foreach (var id in endedSessions)
            {
                ActiveSessionSeconds.Remove(id);
                CountedSessions.Remove(id);
            }

            // 自动存档监听：开启时记录正在运行的库内单机游戏，联网游戏自动跳过，待连续确认退出后自动触发备份
            if (autoBackupEnabled && !_shuttingDown)
            {
                var lookup = probeSnapshot.ToDictionary(g => g.Id);
                foreach (var id in runningIds)
                {
                    if (!lookup.TryGetValue(id, out var runningGame)) continue;
                    ObservedRunningForAutoBackup.TryGetValue(id, out var prev);
                    var isOnline = prev?.IsOnline ?? false;
                    var reason = prev?.OnlineReason;
                    if (!isOnline)
                    {
                        var detected = DetectOnlineForAutoBackup(runningGame);
                        if (detected.IsOnline)
                        {
                            isOnline = true;
                            reason = detected.Reason;
                        }
                    }
                    ObservedRunningForAutoBackup[id] = new AutoBackupObservation(runningGame, 0, isOnline, reason);
                }

                foreach (var (id, state) in ObservedRunningForAutoBackup.ToArray())
                {
                    if (runningIds.Contains(id)) continue;
                    // 留一次轮询缓冲（约 5 秒），等待启动器交接或游戏落盘存档
                    if (state.MissedTicks == 0)
                    {
                        ObservedRunningForAutoBackup[id] = state with { MissedTicks = 1 };
                        continue;
                    }
                    ObservedRunningForAutoBackup.Remove(id);
                    if (state.IsOnline)
                    {
                        DebugLog.Write($"[游戏库] 跳过联网游戏自动存档：{state.Game.DisplayName}（{state.OnlineReason ?? "检测到联网特征"}）");
                        continue;
                    }
                    EnqueueAutoBackup(state.Game);
                }
            }
            else if (!autoBackupEnabled && ObservedRunningForAutoBackup.Count > 0)
            {
                ObservedRunningForAutoBackup.Clear();
            }
        }
        catch (Exception error)
        {
            DebugLog.Write($"[游戏库] 运行状态刷新失败：{error.GetType().Name}");
        }
        finally
        {
            _playtimeBusy = false;
            var keepRunning = _playtimeTracked.Length > 0 || ActivePlaySessions.Count > 0
                || _allGames.Any(g => g.Profile.DisplayProfile is { AutoHdr: true } or { AutoLossless: true })
                || GameDisplaySession.HasActiveOrPendingHdr
                || (SettingsService.Current.GameLibraryAutoBackup && _allGames.Length > 0);
            if (!keepRunning) _playtimeTimer?.Stop();
        }
    }

    private static void EnqueueAutoBackup(GameLibraryEntry game)
    {
        lock (PendingAutoBackups)
        {
            if (!PendingAutoBackups.Add(game.Id)) return;
        }
        var isCloud = SettingsService.Current.GameLibraryBackupMode == BackupMode.Cloud;
        GameSaveSyncTracker.MarkPending(game.Id, isCloud, isCloud ? CloudBackupProvider.DisplayName : "本地");
        _ = RunAutoBackupAsync(game);
    }

    internal static OnlineGameDetector.DetectionResult DetectOnlineForAutoBackup(GameLibraryEntry game)
    {
        var exe = game.GameExecutable ?? game.Executable;
        var genre = game.Metadata?.Genre;
        var staticHit = OnlineGameDetector.DetectForCardPack(
            0, exe, game.DisplayName, game.MatchName, game.InstallDirectory, genre);
        if (staticHit.IsOnline) return staticHit;
        try
        {
            var pids = LaunchService.FindRunningLibraryGamePids(game);
            foreach (var pid in pids)
            {
                var live = OnlineGameDetector.DetectForCardPack(
                    pid, exe, game.DisplayName, game.MatchName, game.InstallDirectory, genre);
                if (live.IsOnline) return live;
            }
        }
        catch { }
        return new(false, null);
    }

    private static async Task RunAutoBackupAsync(GameLibraryEntry snapshot)
    {
        try
        {
            await AutoBackupGate.WaitAsync();
            try
            {
                if (_shuttingDown || !SettingsService.Current.GameLibraryAutoBackup)
                {
                    GameSaveSyncTracker.ClearPending(snapshot.Id);
                    return;
                }
                // 重新读取最新游戏配置（避免游玩期间用户修改过自定义存档路径）
                var latest = snapshot;
                try
                {
                    latest = GameLibraryStore.Load().Find(g => g.Id == snapshot.Id) ?? snapshot;
                }
                catch { }

                if (LaunchService.IsLibraryGameRunning(latest))
                {
                    GameSaveSyncTracker.ClearPending(snapshot.Id);
                    return;
                }

                var staticOnline = OnlineGameDetector.DetectByStaticHints(
                    latest.GameExecutable ?? latest.Executable,
                    latest.DisplayName,
                    latest.InstallDirectory,
                    latest.Metadata?.Genre);
                if (!staticOnline.IsOnline && !string.Equals(latest.MatchName, latest.DisplayName, StringComparison.OrdinalIgnoreCase))
                {
                    staticOnline = OnlineGameDetector.DetectByStaticHints(
                        latest.GameExecutable ?? latest.Executable,
                        latest.MatchName,
                        latest.InstallDirectory,
                        latest.Metadata?.Genre);
                }
                if (staticOnline.IsOnline)
                {
                    GameSaveSyncTracker.ClearPending(snapshot.Id);
                    DebugLog.Write($"[游戏库] 跳过联网游戏自动存档：{latest.DisplayName}（{staticOnline.Reason}）");
                    return;
                }

                DebugLog.Write($"[游戏库] 自动存档开始：{latest.DisplayName}");
                var result = await SaveBackupService.BackupLibraryGameAsync(latest, isAuto: true);
                DebugLog.Write($"[游戏库] 自动存档完成：{latest.DisplayName} -> {result.Summary}");
                SaveBackupsChanged?.Invoke(latest.Id);
                ShowToastOnUi($"已自动存档：{latest.DisplayName}（{SaveBackupService.FormatSize(result.Record.Size)}）");
            }
            finally
            {
                AutoBackupGate.Release();
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[游戏库] 自动存档失败（{snapshot.DisplayName}）：{ex.Message}");
            ShowToastOnUi($"自动存档失败（{snapshot.DisplayName}）：{ex.Message}", warning: true);
        }
        finally
        {
            lock (PendingAutoBackups) PendingAutoBackups.Remove(snapshot.Id);
        }
    }

    private static void ShowToastOnUi(string message, bool warning = false)
    {
        if (App.Main?.DispatcherQueue is { } dispatcher)
            dispatcher.TryEnqueue(() => FloatingToastService.Show(message, warning: warning));
    }

    private static void FlushPlaytime(Guid gameId)
    {
        if (!PendingPlaySeconds.TryGetValue(gameId, out var delta) || delta <= 0) return;
        PendingPlaySeconds.Remove(gameId);
        var sessionTotal = ActiveSessionSeconds.GetValueOrDefault(gameId) + delta;
        ActiveSessionSeconds[gameId] = sessionTotal;
        var countExternalLaunch = !CountedSessions.Contains(gameId) && sessionTotal >= 30;
        if (countExternalLaunch) CountedSessions.Add(gameId);
        try
        {
            var now = DateTimeOffset.Now;
            var todayKey = now.ToString("yyyy-MM-dd");
            var cutoffKey = now.AddDays(-29).ToString("yyyy-MM-dd");
            if (GameLibraryStore.Update(gameId, item =>
            {
                var daily = item.DailyPlaytimeSeconds is { } existing
                    ? new Dictionary<string, int>(existing, StringComparer.Ordinal)
                    : new Dictionary<string, int>(StringComparer.Ordinal);
                daily[todayKey] = daily.GetValueOrDefault(todayKey) + delta;
                foreach (var key in daily.Keys.Where(k => string.CompareOrdinal(k, cutoffKey) < 0).ToArray())
                    daily.Remove(key);
                var updated = countExternalLaunch ? item.RecordLaunch(now) : item;
                return updated with
                {
                    LocalPlaytimeSeconds = Math.Max(0, updated.LocalPlaytimeSeconds) + delta,
                    LastSessionSeconds = sessionTotal,
                    LongestSessionSeconds = Math.Max(updated.LongestSessionSeconds, sessionTotal),
                    DailyPlaytimeSeconds = daily
                };
            }))
            {
                PlaytimeUpdated?.Invoke(gameId);
            }
        }
        catch (Exception error)
        {
            DebugLog.Write($"[游戏库] 保存本地游玩时长失败：{error.GetType().Name}");
        }
    }

    private static GameLibraryEntry? Match(nint window)
    {
        var tracked = _configured.Where(game => LaunchService.MatchesLibraryGame(game, window, trackedOnly: true)).Take(2).ToArray();
        if (tracked.Length != 0) return tracked.Length == 1 ? tracked[0] : null;
        var matching = _configured.Where(game => LaunchService.MatchesLibraryGame(game, window)).Take(2).ToArray();
        return matching.Length == 1 ? matching[0] : null;
    }

    private static async Task ReleaseAsync()
    {
        if (_gamePerfSnapshot is { } snap)
        {
            _gamePerfSnapshot = null;
            await PowerProfileService.RestoreGameOverrideAsync(snap);
        }
        if (_overlay is { } overlay) PerformanceService.RestoreTemporaryOverlay(overlay);
        _overlay = null;
        _active = null;
        if (_monitorSettings is { } settings)
        {
            _monitorSettings = null;
            await MonitorService.StopSessionAsync(settings);
        }
        await GameDisplaySession.RestoreColorAsync();
    }

    internal static async Task ShutdownAsync()
    {
        _shuttingDown = true;
        _timer?.Stop();
        _playtimeTimer?.Stop();
        await CardTrainerSession.ShutdownAsync();
        GamepadRemapService.SetLibraryMappings([], []);
        _allGames = [];
        _configured = [];
        _playtimeTracked = [];
        ObservedRunningForAutoBackup.Clear();
        while (_tickBusy || _playtimeBusy) await Task.Delay(50);
        foreach (var id in PendingPlaySeconds.Keys.ToArray())
            FlushPlaytime(id);
        ActivePlaySessions.Clear();
        ActiveSessionSeconds.Clear();
        CountedSessions.Clear();
        await ReleaseAsync();
        await GameDisplaySession.ShutdownAsync();
    }
}
