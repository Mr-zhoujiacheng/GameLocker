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
    private (Guid Game, TimeSpan Position)? _resumePoint;
    private bool CanPlayTrailer => _useVideoBackground && _pageActive && IsLoaded && !_allGamesOpen && !HasOpenDialog;

    private void AttachHostActivity()
    {
        if (HostWindow is { } host)
        {
            host.Activated += OnHostActivated;
            host.VisibilityChanged += OnHostVisibilityChanged;
            host.Closed += OnHostClosed;
        }
        SetPageActive(HostWindow is null || HostIsForeground());
    }

    private bool HostIsForeground() => HostWindow is { Visible: true } host &&
        WindowFocusService.IsWindowForeground(WindowNative.GetWindowHandle(host));

    private void OnHostActivated(object sender, WindowActivatedEventArgs args) =>
        SetPageActive(args.WindowActivationState != WindowActivationState.Deactivated && HostWindow?.Visible == true);

    private void OnHostVisibilityChanged(object sender, WindowVisibilityChangedEventArgs args) =>
        SetPageActive(args.Visible && HostIsForeground());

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
            _clockTimer?.Start();
            _runStateTimer?.Start();
            RefreshOnShow();
        }
        else
        {
            ++_prewarmGeneration;
            _clockTimer?.Stop();
            _runStateTimer?.Stop();
            _toastTimer?.Stop();
            _trailerDebounceTimer?.Stop();
            _detailRebuildTimer?.Stop();
            _allGamesBackdropTimer?.Stop();
            PauseAmbientVideo();
            StopAllTileAnimations();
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
}
