using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Media.Playback;
using WinRT.Interop;

namespace GameLocker;

public sealed partial class XboxBigScreenPage
{
    private bool _pageActive;
    private volatile int _activityGeneration;
    private int _prewarmGeneration;
    private DispatcherQueueTimer? _releasePlayerTimer;
    private DispatcherQueueTimer? _foregroundRetryTimer;
    private int _foregroundRetryCount;
    private (Guid Game, TimeSpan Position)? _resumePoint;
    private bool CanPlayTrailer => _useVideoBackground && _pageActive && IsLoaded && !_allGamesOpen && !HasOpenDialog && !IsSwitchTheme;

    private void AttachHostActivity()
    {
        if (HostWindow is { } host)
        {
            host.Activated += OnHostActivated;
            host.VisibilityChanged += OnHostVisibilityChanged;
            host.Closed += OnHostClosed;
        }
        var shouldBeActive = HostWindow is null || IsHostEffectivelyActive();
        SetPageActive(shouldBeActive);
        if (!shouldBeActive)
        {
            // 进入系统 Xbox FSE 过渡期间前台可能短暂落在 ShellHost 上：先确保首屏游戏库已渲染，再短间隔复查前台激活状态。
            EnsureInitialLibraryLoaded();
            ScheduleForegroundRecheck();
        }
    }

    internal void NotifyHostForeground()
    {
        if (!IsLoaded) return;
        if (HostWindow is null || IsHostEffectivelyActive())
            SetPageActive(true);
    }

    private bool IsHostEffectivelyActive()
    {
        if (HostWindow is not { Visible: true } host) return false;
        if (WindowFocusService.IsWindowForeground(WindowNative.GetWindowHandle(host))) return true;
        return host is XboxBigScreenHomeWindow { IsActivated: true };
    }

    private void ScheduleForegroundRecheck()
    {
        if (_pageActive || !IsLoaded || HostWindow is not { Visible: true }) return;
        _foregroundRetryCount = 0;
        if (_foregroundRetryTimer is null)
        {
            _foregroundRetryTimer = DispatcherQueue.CreateTimer();
            _foregroundRetryTimer.Interval = TimeSpan.FromMilliseconds(220);
            _foregroundRetryTimer.Tick += (_, _) =>
            {
                if (_pageActive || !IsLoaded || HostWindow is not { Visible: true } || ++_foregroundRetryCount > 15)
                {
                    _foregroundRetryTimer?.Stop();
                    return;
                }
                if (IsHostEffectivelyActive())
                {
                    _foregroundRetryTimer?.Stop();
                    SetPageActive(true);
                }
            };
        }
        _foregroundRetryTimer.Start();
    }

    private void OnHostActivated(object sender, WindowActivatedEventArgs args) =>
        SetPageActive(args.WindowActivationState != WindowActivationState.Deactivated && HostWindow?.Visible == true);

    private void OnHostVisibilityChanged(object sender, WindowVisibilityChangedEventArgs args) =>
        SetPageActive(args.Visible && IsHostEffectivelyActive());

    private void OnHostClosed(object sender, WindowEventArgs args)
    {
        DetachHostActivity();
    }

    private void DetachHostActivity()
    {
        if (HostWindow is { } host)
        {
            host.Activated -= OnHostActivated;
            host.VisibilityChanged -= OnHostVisibilityChanged;
            host.Closed -= OnHostClosed;
        }
        _pageActive = false;
        ++_activityGeneration;
        ++_prewarmGeneration;
        _releasePlayerTimer?.Stop();
        _foregroundRetryTimer?.Stop();
        _resumePoint = null;
        GameLibrarySessions.PlaytimeUpdated -= OnGamePlaytimeUpdated;
        _clockTimer?.Stop();
        _runStateTimer?.Stop();
        _toastTimer?.Stop();
        _trailerDebounceTimer?.Stop();
        _detailRebuildTimer?.Stop();
        _pendingDetailGame = null;
        _detailTransitionStoryboard?.Stop();
        _detailTransitionStoryboard = null;
        _allGamesBackdropTimer?.Stop();
        _allGamesOverlayStoryboard?.Stop();
        _allGamesOverlayStoryboard = null;
        StopAllTileAnimations();
        CancelOverviewLoads();
        CancelXboxBentoStatsLoad();
        CancelCustomDetailLoads();
        DisposeBackdropPlayer();
    }

    private void SetPageActive(bool active)
    {
        if (_pageActive == active || !IsLoaded) return;
        _pageActive = active;
        ++_activityGeneration;
        if (active)
        {
            _releasePlayerTimer?.Stop();
            _foregroundRetryTimer?.Stop();
            _clockTimer?.Start();
            _runStateTimer?.Start();
            CheckGameExitTransitionOnReturn();
            RefreshOnShow();
        }
        else
        {
            ++_prewarmGeneration;
            _clockTimer?.Stop();
            _runStateTimer?.Stop();
            _toastTimer?.Stop();
            _switchModePreviewTimer?.Stop();
            if (_showingSwitchModeIcon)
            {
                _showingSwitchModeIcon = false;
                SyncSwitchDayNightToggleVisual();
            }
            _trailerDebounceTimer?.Stop();
            _detailRebuildTimer?.Stop();
            _allGamesBackdropTimer?.Stop();
            PauseAmbientVideo();
            StopAllTileAnimations();
            CancelXboxBentoStatsLoad();
            CancelCustomDetailLoads();
            if (_overviewWork is { IsCompleted: false } || _newsImageLoads > 0) CancelOverviewLoads();
            HideToast();
        }
        DebugLog.Write($"[Xbox FSE] 大屏{(active ? "回到前台" : "转入后台，暂停视频和轮询")}");
    }

    private void PauseAmbientVideo()
    {
        if (_backdropPlayer is null || _backdropSource is null)
        {
            if (_trailerCts is not null) StopAmbientVideo();
            return;
        }
        try
        {
            _backdropPlayer.IsMuted = true;
            _backdropPlayer.Pause();
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[Xbox FSE] 视频暂停失败，释放播放器 0x{ex.HResult:X8}");
            DisposeBackdropPlayer();
            return;
        }

        // 短暂切换保留播放位置。长时间玩游戏时释放媒体源、网络缓冲和解码器。
        if (_releasePlayerTimer is null)
        {
            _releasePlayerTimer = DispatcherQueue.CreateTimer();
            _releasePlayerTimer.Interval = TimeSpan.FromSeconds(30);
            _releasePlayerTimer.IsRepeating = false;
            _releasePlayerTimer.Tick += (_, _) =>
            {
                if (_pageActive || !IsLoaded) return;
                try
                {
                    if (_playingVideoGameId is { } id && _backdropPlayer?.PlaybackSession is { CanSeek: true } session)
                        _resumePoint = (id, session.Position);
                }
                catch (Exception ex) { DebugLog.Write($"[Xbox FSE] 读取视频进度失败 0x{ex.HResult:X8}"); }
                DisposeBackdropPlayer();
            };
        }
        if (!_releasePlayerTimer.IsRunning) _releasePlayerTimer.Start();
    }

    private void ResumeAmbientVideo()
    {
        if (!CanPlayTrailer || SelectedGame is not { } game) return;
        if (_resumePoint?.Game != game.Id) _resumePoint = null;
        if (_playingVideoGameId == game.Id)
        {
            if (_backdropPlayer is null || _backdropSource is null) return;
            try
            {
                _backdropPlayer.IsMuted = _videoMuted;
                _backdropPlayer.Play();
                return;
            }
            catch (Exception ex) { DebugLog.Write($"[Xbox FSE] 视频恢复失败，重新加载 0x{ex.HResult:X8}"); }
        }
        if (_playingVideoGameId != null) StopAmbientVideo();
        if (_trailerDebounceTimer is { IsRunning: false }) _trailerDebounceTimer.Start();
    }

    private void RestoreTrailerPosition(Guid gameId)
    {
        if (_resumePoint is not { } point) return;
        _resumePoint = null;
        if (point.Game != gameId || point.Position <= TimeSpan.Zero) return;
        try
        {
            if (_backdropPlayer?.PlaybackSession is { CanSeek: true } session && point.Position < session.NaturalDuration)
                session.Position = point.Position;
        }
        catch (Exception ex) { DebugLog.Write($"[Xbox FSE] 无法恢复视频进度 0x{ex.HResult:X8}"); }
    }

    /// <summary>
    /// 从全屏游戏自然退出回到大屏主页时，检测刚游玩的游戏进程是否已结束；
    /// 若已退出则立刻播放平滑的返回游戏库遮罩过渡，消除分辨率/HDR 切换时的生硬闪屏。
    /// </summary>
    private void CheckGameExitTransitionOnReturn()
    {
        if (GameLaunchTransitionService.IsActive || App.Main?.IsShown == true) return;

        GameLibraryEntry? candidate = null;
        if (_runningGameIds.Count > 0)
        {
            foreach (var id in _runningGameIds)
            {
                candidate = _visibleGames.Find(g => g.Id == id)
                    ?? (_libraryDetailGame?.Id == id ? _libraryDetailGame : null)
                    ?? (_lastLaunchedGame?.Id == id ? _lastLaunchedGame : null)
                    ?? GameLibraryStore.Load().Find(g => g.Id == id);
                if (candidate is not null) break;
            }
        }
        if (candidate is null && _lastLaunchedGame is { } launched
            && Environment.TickCount64 - _lastLaunchedAtMs >= 2500)
        {
            candidate = launched;
        }
        if (candidate is null) return;

        var target = candidate;
        var generation = _activityGeneration;
        _ = Task.Run(() =>
        {
            var stillRunning = true;
            try { stillRunning = LaunchService.IsLibraryGameRunning(target); }
            catch { return; }
            if (stillRunning) return;

            _uiQueue.TryEnqueue(() =>
            {
                if (!IsLoaded || !_pageActive || generation != _activityGeneration || App.Main?.IsShown == true)
                    return;
                _runningGameIds.Remove(target.Id);
                ApplyCachedRunningState();
                TryPlayReturnTransition(target);
            });
        });
    }
}
