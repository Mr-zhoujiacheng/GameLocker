using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using Windows.UI;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private static readonly SolidColorBrush VideoLiveDotBrush = new(Color.FromArgb(255, 76, 217, 154));
    private static readonly SolidColorBrush VideoLoadingDotBrush = new(Color.FromArgb(220, 255, 209, 102));

    private MediaPlayer? _spotlightPlayer;
    private IMediaPlaybackSource? _spotlightSource;
    private CancellationTokenSource? _spotlightTrailerCts;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _spotlightDebounceTimer;
    private GameLibraryEntry? _spotlightGame;
    private Guid? _spotlightGameId;
    private Guid? _playingVideoGameId;
    private bool _playingFromLocalVideoCache;
    private string? _spotlightBackdropKey;
    private bool _spotlightMuted = true;
    private bool _retriedTrailerForCurrent;
    private bool _spotlightActionHandled;

    private void InitializeSpotlight()
    {
        _spotlightDebounceTimer = DispatcherQueue.CreateTimer();
        _spotlightDebounceTimer.Interval = TimeSpan.FromMilliseconds(420);
        _spotlightDebounceTimer.IsRepeating = false;
        _spotlightDebounceTimer.Tick += (_, _) =>
        {
            if (_spotlightGame is { } game && _game is null && _dialog is null && IsLoaded)
                _ = LoadAndPlaySpotlightTrailerAsync(game, forceRefresh: false);
        };
        SizeChanged += (_, _) => ApplySpotlightThemeFade();
        ActualThemeChanged += (_, _) => ApplySpotlightThemeFade();
        ApplySpotlightThemeFade();
    }

    private void ApplySpotlightThemeFade()
    {
        if (SpotlightVideoBottomFade is null) return;
        var bg = ResolveSpotlightFadeColor();
        SpotlightVideoBottomFade.Background = BuildSpotlightBottomFadeBrush(bg);
        if (SpotlightFallbackBottomFade is not null)
            SpotlightFallbackBottomFade.Background = BuildSpotlightBottomFadeBrush(bg);
    }

    private static LinearGradientBrush BuildSpotlightBottomFadeBrush(Color bg) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(0, 1),
        GradientStops =
        {
            // 与 CreateSeamlessHeroBackdrop 的 10 段缓出羽化曲线严格镜像对齐，保证视频播放时渐变过渡同样饱满柔和
            new GradientStop { Offset = 0.00, Color = Color.FromArgb(0, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 0.24, Color = Color.FromArgb(6, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 0.36, Color = Color.FromArgb(26, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 0.48, Color = Color.FromArgb(64, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 0.58, Color = Color.FromArgb(114, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 0.68, Color = Color.FromArgb(166, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 0.77, Color = Color.FromArgb(208, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 0.85, Color = Color.FromArgb(236, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 0.92, Color = Color.FromArgb(249, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 0.97, Color = Color.FromArgb(254, bg.R, bg.G, bg.B) },
            new GradientStop { Offset = 1.00, Color = Color.FromArgb(255, bg.R, bg.G, bg.B) }
        }
    };

    private Color ResolveSpotlightFadeColor()
    {
        var settings = SettingsService.Current;
        try
        {
            var stops = LauncherPageTheme.WorkSurface.GradientStops;
            if (stops.Count >= 2)
            {
                var c0 = stops[0].Color;
                var c1 = stops[^1].Color;
                var pageHeight = ActualHeight > 240 ? ActualHeight : 760.0;
                var heroHeight = HomeHeroStage is { ActualHeight: > 0 } ? HomeHeroStage.ActualHeight : HomeHeroStage?.Height ?? 224.0;
                var t = Math.Clamp(heroHeight / pageHeight, 0.16, 0.45);
                var raw = Color.FromArgb(
                    (byte)Math.Clamp(c0.A * (1 - t) + c1.A * t, 0, 255),
                    (byte)Math.Clamp(c0.R * (1 - t) + c1.R * t, 0, 255),
                    (byte)Math.Clamp(c0.G * (1 - t) + c1.G * t, 0, 255),
                    (byte)Math.Clamp(c0.B * (1 - t) + c1.B * t, 0, 255));
                if (raw.A < 255)
                {
                    var baseColor = settings.GlassEffect || settings.TileTheme == TileTheme.NeonCyber
                        ? LauncherAppearance.GlassTint(settings)
                        : LauncherAppearance.BackgroundColor(settings);
                    return LauncherAppearance.CompositeLayer(raw, baseColor);
                }
                return Color.FromArgb(255, raw.R, raw.G, raw.B);
            }
        }
        catch { }
        var fallback = LauncherAppearance.BackgroundColor(settings);
        return Color.FromArgb(255, fallback.R, fallback.G, fallback.B);
    }

    private void GameGridSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_game is not null || _refreshingLibrary) return;
        var selected = GameGrid.SelectedItem as GameLibraryEntry;
        if (selected is not null)
        {
            _selectedId = selected.Id;
            UpdateSpotlight(selected, scheduleVideo: true);
        }
        else if (_games.Count > 0)
        {
            UpdateSpotlight(_spotlightGame ?? FindLastPlayedGame() ?? _games.FirstOrDefault(), scheduleVideo: true);
        }
        else
        {
            UpdateSpotlight(null, scheduleVideo: false);
        }
        UpdateCardSelectionMotion();
    }

    private void UpdateCardSelectionMotion()
    {
        if (GameGrid is null || GameGrid.Items is null) return;
        var selected = GameGrid.SelectedItem;
        foreach (var item in GameGrid.Items)
        {
            if (GameGrid.ContainerFromItem(item) is not GridViewItem container) continue;
            var on = ReferenceEquals(item, selected);
            Canvas.SetZIndex(container, on ? 10 : 0);
            if (container.ContentTemplateRoot is not Grid cardRoot) continue;
            if (cardRoot.RenderTransform is not CompositeTransform ct) continue;
            ct.TranslateY = on ? -5.0 : 0.0;
            ct.ScaleX = on ? 1.05 : 1.0;
            ct.ScaleY = on ? 1.05 : 1.0;
        }
    }

    private void ResumeSpotlightForCurrentSelection()
    {
        if (_game is not null || _dialog is not null) return;
        ApplySpotlightThemeFade();
        var current = GameGrid.SelectedItem as GameLibraryEntry ?? FindLastPlayedGame();
        _spotlightGameId = null;
        UpdateSpotlight(current, scheduleVideo: true);
        UpdateCardSelectionMotion();
    }

    private GameLibraryEntry? FindLastPlayedGame(IEnumerable<GameLibraryEntry>? source = null) =>
        (source ?? _games)
            .Where(g => g.LastLaunched.HasValue)
            .OrderByDescending(g => g.LastLaunched)
            .FirstOrDefault();

    private void UpdateSpotlight(GameLibraryEntry? game, bool scheduleVideo)
    {
        if (HomeHeroStage is null) return;
        var hadHero = _spotlightGame is not null;
        ApplySpotlightThemeFade();

        if (game is null)
        {
            _spotlightGame = null;
            _spotlightGameId = null;
            _spotlightBackdropKey = null;
            HomeHeroStage.Height = 64;
            HomeSpotlightContent.Visibility = Visibility.Collapsed;
            SpotlightBackdropHost.Children.Clear();
            SpotlightCoverFallback.Source = null;
            SpotlightCoverFallbackHost.Visibility = Visibility.Collapsed;
            StopSpotlightVideo();
            if (hadHero) ApplyThemeVisuals(SettingsService.Current.TileTheme);
            return;
        }

        _spotlightGame = game;
        HomeHeroStage.Height = 224;
        HomeSpotlightContent.Visibility = Visibility.Visible;
        if (!hadHero) ApplyThemeVisuals(SettingsService.Current.TileTheme);

        var latestPlayedId = FindLastPlayedGame()?.Id;
        if (game.LastLaunched is { } launched)
        {
            var isMostRecent = latestPlayedId == game.Id;
            SpotlightStatusText.Text = $"上次游玩 · {FormatRelativePlayedTime(launched)}";
            SpotlightStatusDot.Fill = isMostRecent ? LauncherPageTheme.Accent : VideoLiveDotBrush;
        }
        else
        {
            SpotlightStatusText.Text = "尚未游玩";
            SpotlightStatusDot.Fill = LauncherPageTheme.MutedInk;
        }

        SpotlightTitle.Text = game.DisplayName;
        SpotlightMeta.Text = BuildSpotlightMetaLine(game);
        UpdateSpotlightModVisibility();

        var heroPath = game.HeroPath;
        var backdropKey = heroPath ?? $"__none__:{SettingsService.Current.TileTheme}";
        if (!string.Equals(_spotlightBackdropKey, backdropKey, StringComparison.OrdinalIgnoreCase))
        {
            _spotlightBackdropKey = backdropKey;
            SpotlightBackdropHost.Children.Clear();
            SpotlightBackdropHost.Children.Add(CreateSeamlessHeroBackdrop(heroPath, minHeight: 224, compact: false));
        }

        if (heroPath is not null)
        {
            SpotlightCoverFallback.Source = null;
            SpotlightCoverFallbackHost.Visibility = Visibility.Collapsed;
        }
        else
        {
            if (game.CoverPath is { Length: > 0 } cover)
            {
                SpotlightCoverFallback.Source = GameLibraryMediaCache.GetOrCreateBitmap(cover, decodePixelWidth: 512);
                SpotlightCoverFallbackHost.Visibility = SpotlightCoverFallback.Source is not null ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                SpotlightCoverFallback.Source = null;
                SpotlightCoverFallbackHost.Visibility = Visibility.Collapsed;
            }
            EnsureSpotlightHeroWallpaper(game);
        }

        var changed = _spotlightGameId != game.Id;
        if (!changed)
        {
            // 同一游戏在切换「全部 / 喜欢」分页后若视频未处于播放或拉取中，确保继续播放
            if (scheduleVideo && _game is null && _dialog is null && IsLoaded
                && _playingVideoGameId != game.Id
                && _spotlightTrailerCts is null
                && !(_spotlightDebounceTimer?.IsRunning ?? false))
            {
                _spotlightDebounceTimer?.Start();
            }
            return;
        }

        _spotlightGameId = game.Id;
        _retriedTrailerForCurrent = false;
        StopSpotlightVideo();

        if (scheduleVideo && _game is null && _dialog is null && IsLoaded)
            _spotlightDebounceTimer?.Start();
    }

    private void EnsureSpotlightHeroWallpaper(GameLibraryEntry game)
    {
        if (game.HeroPath is not null) return;
        var targetId = game.Id;
        GameLibraryScraper.EnqueueHero(game, () => DispatcherQueue.TryEnqueue(() =>
        {
            if (App.Main?.IsCurrentPage(this) != true || _game is not null) return;
            var latest = GameLibraryStore.Load().Find(g => g.Id == targetId);
            if (latest is null) return;
            var idx = _games.FindIndex(g => g.Id == targetId);
            if (idx >= 0) _games[idx] = latest;
            if (_spotlightGameId == targetId && latest.HeroPath is not null)
                UpdateSpotlight(latest, scheduleVideo: false);
        }));
    }

    private static string BuildSpotlightMetaLine(GameLibraryEntry game)
    {
        var parts = new List<string>();
        var platform = string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : ShortPlatformLabel(game.Platform);
        if (!string.IsNullOrWhiteSpace(platform)) parts.Add(platform);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) parts.Add(game.Metadata.Genre);
        else if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) parts.Add(game.Metadata.Year);

        var totalSeconds = Math.Max(game.LocalPlaytimeSeconds, (game.PlatformPlaytimeMinutes ?? 0) * 60);
        if (totalSeconds >= 60)
            parts.Add($"已玩 {GameLibraryPlatformDataService.FormatPlaytime(totalSeconds)}");
        else if (!game.IsAvailable)
            parts.Add(game.UnavailableLabel);

        return parts.Count > 0 ? string.Join("  ·  ", parts) : "按 A 启动 · 按 Y 查看详情";
    }

    private static string FormatRelativePlayedTime(DateTimeOffset playedAt)
    {
        var diff = DateTimeOffset.Now - playedAt;
        if (diff.TotalMinutes < 2) return "刚刚";
        if (diff.TotalHours < 1) return $"{Math.Max(1, (int)diff.TotalMinutes)} 分钟前";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours} 小时前";
        if (diff.TotalDays < 2) return "昨天";
        if (diff.TotalDays < 7) return $"{(int)diff.TotalDays} 天前";
        var local = playedAt.LocalDateTime;
        return local.Year == DateTime.Now.Year ? $"{local.Month}月{local.Day}日" : $"{local:yyyy/M/d}";
    }

    private async Task LoadAndPlaySpotlightTrailerAsync(GameLibraryEntry game, bool forceRefresh)
    {
        CancelSpotlightTrailerFetch();
        var cts = new CancellationTokenSource();
        _spotlightTrailerCts = cts;
        var token = cts.Token;

        try
        {
            // 优先命中本地磁盘视频缓存：无需再查接口、无需联网缓冲，毫秒级直接播放
            if (!forceRefresh && GameLibraryVideoCache.TryGetLocalPlayback(game.Id) is { } localHit)
            {
                if (token.IsCancellationRequested || _game is not null || _dialog is not null || _spotlightGameId != game.Id)
                    return;
                await StartSpotlightStreamAsync(game, localHit.PlaybackUri.AbsoluteUri, token, isLocalCache: true);
                return;
            }

            SetSpotlightVideoPill("获取视频…", loading: true);
            var trailer = await GameLibraryScraper.FetchTrailerAsync(game, token, forceRefresh);
            if (token.IsCancellationRequested || _game is not null || _dialog is not null || _spotlightGameId != game.Id)
                return;

            if (trailer is null)
            {
                SpotlightVideoPill.Visibility = Visibility.Collapsed;
                return;
            }

            // 首次联网流播同时在后台静默缓存到本地磁盘，后续直接本地秒播
            GameLibraryVideoCache.EnqueueBackgroundCache(game.Id, trailer.Url);
            await StartSpotlightStreamAsync(game, trailer.Url, token, isLocalCache: false);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            DebugLog.Write($"[游戏库] 播放预览视频异常：{error.GetType().Name}");
            if (_spotlightGameId == game.Id)
                SpotlightVideoPill.Visibility = Visibility.Collapsed;
        }
    }

    private async Task StartSpotlightStreamAsync(GameLibraryEntry game, string url, CancellationToken token, bool isLocalCache = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;

        IMediaPlaybackSource? source = null;
        if (url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)
            || url.Contains(".mpd", StringComparison.OrdinalIgnoreCase))
        {
            var adaptive = await AdaptiveMediaSource.CreateFromUriAsync(uri);
            if (token.IsCancellationRequested || _game is not null || _dialog is not null || _spotlightGameId != game.Id)
                return;
            if (adaptive.Status == AdaptiveMediaSourceCreationStatus.Success && adaptive.MediaSource is { } ams)
            {
                var bitrates = ams.AvailableBitrates;
                if (bitrates is { Count: > 1 })
                {
                    uint preferred = bitrates[0];
                    foreach (var br in bitrates)
                    {
                        if (br >= 900_000 && br <= 3_000_000) { preferred = br; break; }
                    }
                    ams.InitialBitrate = preferred;
                }
                source = MediaSource.CreateFromAdaptiveMediaSource(ams);
            }
            else
            {
                source = MediaSource.CreateFromUri(uri);
            }
        }
        else
        {
            source = MediaSource.CreateFromUri(uri);
        }

        if (token.IsCancellationRequested || _game is not null || _dialog is not null || _spotlightGameId != game.Id)
        {
            if (source is IDisposable d) d.Dispose();
            return;
        }

        EnsureSpotlightPlayer();
        if (_spotlightPlayer is null)
        {
            if (source is IDisposable d) d.Dispose();
            return;
        }

        ReleaseSpotlightSource();
        _playingVideoGameId = game.Id;
        _playingFromLocalVideoCache = isLocalCache;
        _spotlightSource = source;
        _spotlightPlayer.IsMuted = _spotlightMuted;
        _spotlightPlayer.Source = source;
        _spotlightPlayer.Play();
    }

    private void EnsureSpotlightPlayer()
    {
        if (_spotlightPlayer is not null) return;
        var player = new MediaPlayer
        {
            IsLoopingEnabled = true,
            IsMuted = _spotlightMuted,
            AutoPlay = true,
            AudioCategory = MediaPlayerAudioCategory.Media
        };
        player.PlaybackSession.PlaybackStateChanged += OnSpotlightPlaybackStateChanged;
        player.MediaFailed += OnSpotlightMediaFailed;
        _spotlightPlayer = player;
        SpotlightVideo.SetMediaPlayer(player);
        UpdateSpotlightMuteIcon();
    }

    private void OnSpotlightPlaybackStateChanged(MediaPlaybackSession sender, object args)
    {
        var state = sender.PlaybackState;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_game is not null || _dialog is not null || _playingVideoGameId != _spotlightGameId) return;
            if (state == MediaPlaybackState.Playing)
            {
                ApplySpotlightThemeFade();
                SpotlightVideoHost.Opacity = 1;
                SpotlightMuteButton.Visibility = Visibility.Visible;
                UpdateSpotlightMuteIcon();
                SetSpotlightVideoPill("预览中", loading: false);
            }
        });
    }

    private void OnSpotlightMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var failedGame = _spotlightGame;
            var canRetry = failedGame is not null && !_retriedTrailerForCurrent
                && _playingVideoGameId == failedGame.Id && _game is null && _dialog is null;

            SpotlightVideoHost.Opacity = 0;
            SpotlightMuteButton.Visibility = Visibility.Collapsed;
            SpotlightVideoPill.Visibility = Visibility.Collapsed;
            ReleaseSpotlightSource();

            if (canRetry && failedGame is not null)
            {
                _retriedTrailerForCurrent = true;
                var wasLocal = _playingFromLocalVideoCache;
                if (wasLocal)
                {
                    // 本地视频缓存损坏或被清理时清除缓存并回退在线拉取
                    GameLibraryVideoCache.Invalidate(failedGame.Id);
                    _ = LoadAndPlaySpotlightTrailerAsync(failedGame, forceRefresh: false);
                }
                else
                {
                    GameLibraryScraper.InvalidateTrailerCache(failedGame.Id);
                    _ = LoadAndPlaySpotlightTrailerAsync(failedGame, forceRefresh: true);
                }
            }
        });
    }

    private void SetSpotlightVideoPill(string text, bool loading)
    {
        SpotlightVideoStatusText.Text = text;
        SpotlightVideoDot.Fill = loading ? VideoLoadingDotBrush : VideoLiveDotBrush;
        SpotlightVideoPill.Visibility = Visibility.Visible;
    }

    private void UpdateSpotlightMuteIcon()
    {
        if (SpotlightMuteIcon is null) return;
        SpotlightMuteIcon.Glyph = _spotlightMuted ? "\uE74F" : "\uE767";
    }

    private void SpotlightMuteClicked(object sender, RoutedEventArgs e)
    {
        _spotlightActionHandled = true;
        _spotlightMuted = !_spotlightMuted;
        if (_spotlightPlayer is not null) _spotlightPlayer.IsMuted = _spotlightMuted;
        UpdateSpotlightMuteIcon();
    }

    private async void SpotlightLaunchClicked(object sender, RoutedEventArgs e)
    {
        _spotlightActionHandled = true;
        if (_spotlightGame is not { } game) return;
        StopSpotlightVideo();
        if (game.IsAvailable) await LaunchAsync(game);
        else await RepairAsync(game);
    }

    private void UpdateSpotlightModVisibility()
    {
        if (SpotlightModButton is null) return;
        var modInPack = GameLibraryCardCatalog.IsCardInPack(SettingsService.Current.GameLibraryCardPack, GameLibraryCardIds.Mod);
        SpotlightModButton.Visibility = modInPack ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SpotlightModClicked(object sender, RoutedEventArgs e)
    {
        _spotlightActionHandled = true;
        if (_spotlightGame is not { } game) return;
        if (!GameLibraryCardCatalog.IsCardInPack(SettingsService.Current.GameLibraryCardPack, GameLibraryCardIds.Mod))
        {
            UpdateSpotlightModVisibility();
            return;
        }
        StopSpotlightVideo();
        var running = ForegroundWatcherService.AutomaticPause?.GameId == game.Id
            || await Task.Run(() => LaunchService.IsLibraryGameRunning(game));
        if (running)
        {
            SetStatus("游戏运行中，关闭游戏后再进入 MOD 专区。");
            FloatingToastService.Show("游戏运行中，关闭游戏后再进入 MOD 专区。", warning: true);
            return;
        }
        OpenGame(game, animate: true, assumedRunning: false,
            initialCardId: GameLibraryCardIds.Mod, openModBrowse: true);
    }

    private void SpotlightDetailClicked(object sender, RoutedEventArgs e)
    {
        _spotlightActionHandled = true;
        if (_spotlightGame is { } game) OpenGame(game);
    }

    private void SpotlightBannerTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_spotlightActionHandled)
        {
            _spotlightActionHandled = false;
            return;
        }
        // 点在顶部按钮/搜索栏上时不跳转详情
        if (e.OriginalSource is DependencyObject src && IsInsideElement(src, LibraryNavigation)
            || e.OriginalSource is DependencyObject src2 && IsInsideElement(src2, SearchBarHost))
            return;
        if (_spotlightGame is { } game) OpenGame(game);
    }

    private static bool IsInsideElement(DependencyObject? node, DependencyObject ancestor)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, ancestor)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void CancelSpotlightTrailerFetch()
    {
        _spotlightDebounceTimer?.Stop();
        var cts = _spotlightTrailerCts;
        _spotlightTrailerCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private void ReleaseSpotlightSource()
    {
        _playingVideoGameId = null;
        _playingFromLocalVideoCache = false;
        if (_spotlightPlayer is not null)
        {
            try
            {
                _spotlightPlayer.Pause();
                _spotlightPlayer.Source = null;
            }
            catch { }
        }
        if (_spotlightSource is IDisposable disposable)
        {
            try { disposable.Dispose(); } catch { }
        }
        _spotlightSource = null;
    }

    private void StopSpotlightVideo()
    {
        CancelSpotlightTrailerFetch();
        ReleaseSpotlightSource();
        if (SpotlightVideoHost is not null) SpotlightVideoHost.Opacity = 0;
        if (SpotlightMuteButton is not null) SpotlightMuteButton.Visibility = Visibility.Collapsed;
        if (SpotlightVideoPill is not null) SpotlightVideoPill.Visibility = Visibility.Collapsed;
    }

    private void DisposeSpotlightPlayer()
    {
        StopSpotlightVideo();
        if (_spotlightPlayer is { } player)
        {
            player.PlaybackSession.PlaybackStateChanged -= OnSpotlightPlaybackStateChanged;
            player.MediaFailed -= OnSpotlightMediaFailed;
            try { SpotlightVideo?.SetMediaPlayer(null); } catch { }
            try { player.Dispose(); } catch { }
            _spotlightPlayer = null;
        }
    }
}
