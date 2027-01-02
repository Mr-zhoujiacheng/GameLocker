using System.Net.Http;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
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
    private static readonly SolidColorBrush SpotlightCloudUploadingBrush = new(Color.FromArgb(255, 96, 200, 255));
    private static readonly SolidColorBrush SpotlightCloudSyncedBrush = new(Color.FromArgb(255, 76, 217, 154));
    private static readonly SolidColorBrush SpotlightCloudFailedBrush = new(Color.FromArgb(255, 255, 118, 118));
    private static readonly SolidColorBrush SpotlightCloudWarnBrush = new(Color.FromArgb(255, 255, 209, 102));
    private static readonly SolidColorBrush SpotlightCloudIdleBrush = new(Color.FromArgb(214, 224, 238, 255));
    private static readonly SolidColorBrush SpotlightPureWhiteBrush = new(Color.FromArgb(255, 248, 250, 255));

    private static readonly HttpClient SidebarNewsImageClient = new(new HttpClientHandler { MaxConnectionsPerServer = 6 })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 8 * 1024 * 1024
    };
    private readonly Dictionary<Uri, BitmapImage> _sidebarNewsImages = [];

    private MediaPlayer? _spotlightPlayer;
    private IMediaPlaybackSource? _spotlightSource;
    private CancellationTokenSource? _spotlightTrailerCts;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _spotlightDebounceTimer;
    private Storyboard? _spotlightCloudPulse;
    private GameLibraryEntry? _spotlightGame;
    private Guid? _spotlightGameId;
    private Guid? _playingVideoGameId;
    private bool _playingFromLocalVideoCache;
    private bool _spotlightUseVideo = true;
    private bool _spotlightCloudManualBusy;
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
            if (_spotlightUseVideo && _spotlightGame is { } game && _game is null && _dialog is null && IsLoaded)
                _ = LoadAndPlaySpotlightTrailerAsync(game, forceRefresh: false);
        };
        ApplySpotlightBackgroundMode(XboxBackgroundPreference.Load());
        SizeChanged += (_, _) => ApplySpotlightThemeFade();
        ActualThemeChanged += (_, _) => ApplySpotlightThemeFade();
        ApplySpotlightThemeFade();
    }

    private void ApplySpotlightBackgroundMode(bool useVideo)
    {
        _spotlightUseVideo = useVideo;
        if (SpotlightBgModeIcon is not null)
            SpotlightBgModeIcon.Glyph = useVideo ? "\uE714" : "\uE8B9";
        if (SpotlightBgModeButton is not null)
        {
            var label = useVideo ? "当前为视频背景，切换到图片" : "当前为图片背景，切换到视频";
            AutomationProperties.SetName(SpotlightBgModeButton, label);
            ToolTipService.SetToolTip(SpotlightBgModeButton, label);
        }
        if (!useVideo)
            DisposeSpotlightPlayer();
    }

    private void SpotlightBgModeClicked(object sender, RoutedEventArgs e)
    {
        _spotlightActionHandled = true;
        ApplySpotlightBackgroundMode(!_spotlightUseVideo);
        if (_spotlightUseVideo && _spotlightGame is { } game && _game is null && _dialog is null && IsLoaded)
            _ = LoadAndPlaySpotlightTrailerAsync(game, forceRefresh: false);
        if (!XboxBackgroundPreference.Save(_spotlightUseVideo))
        {
            SetStatus("背景已切换，未能保存偏好");
            return;
        }
        SetStatus(_spotlightUseVideo ? "已切换视频背景 · 无视频时显示图片" : "已切换图片背景");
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
                    var baseColor = settings.GlassEffect || settings.EffectiveTileTheme == TileTheme.NeonCyber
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
            UpdateSpotlightCloudSaveIndicator(null);
            StopSpotlightVideo();
            if (hadHero) ApplyThemeVisuals(SettingsService.Current.EffectiveTileTheme);
            return;
        }

        _spotlightGame = game;
        HomeHeroStage.Height = 228;
        HomeSpotlightContent.Visibility = Visibility.Visible;
        if (!hadHero) ApplyThemeVisuals(SettingsService.Current.EffectiveTileTheme);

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
        UpdateSpotlightCloudSaveIndicator(game);

        var heroPath = game.HeroPath;
        var backdropKey = heroPath ?? $"__none__:{SettingsService.Current.EffectiveTileTheme}";
        if (!string.Equals(_spotlightBackdropKey, backdropKey, StringComparison.OrdinalIgnoreCase))
        {
            _spotlightBackdropKey = backdropKey;
            SpotlightBackdropHost.Children.Clear();
            SpotlightBackdropHost.Children.Add(CreateSeamlessHeroBackdrop(heroPath, minHeight: 228, compact: false));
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
            if (scheduleVideo && _spotlightUseVideo && _game is null && _dialog is null && IsLoaded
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

        if (scheduleVideo && _spotlightUseVideo && _game is null && _dialog is null && IsLoaded)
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
        // 顶栏已提供壁纸/视频切换与静音图标，不再额外展开文字胶囊，保持顶部左右留白舒展。
        if (SpotlightVideoPill is not null)
            SpotlightVideoPill.Visibility = Visibility.Collapsed;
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

    private void OnSpotlightSaveSyncStateChanged(Guid gameId)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsLoaded || _spotlightGame is not { } game || game.Id != gameId) return;
            UpdateSpotlightCloudSaveIndicator(game);
        });
    }

    private void OnSpotlightSettingsChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsLoaded) return;
            UpdateSpotlightModVisibility();
            UpdateSpotlightCloudSaveIndicator(_spotlightGame);
        });
    }

    private static bool IsOnlineGameForSpotlightCloud(GameLibraryEntry game) =>
        GameLibrarySessions.IsObservedOnline(game.Id)
        || OnlineGameDetector.DetectForCardPack(
            0,
            game.GameExecutable ?? game.Executable ?? game.Target,
            game.DisplayName,
            game.MatchName,
            game.InstallDirectory,
            game.Metadata?.Genre).IsOnline;

    private void UpdateSpotlightCloudSaveIndicator(GameLibraryEntry? game)
    {
        if (SpotlightCloudSaveButton is null) return;
        if (game is null || !SettingsService.Current.GameLibraryAutoBackup || IsOnlineGameForSpotlightCloud(game))
        {
            SpotlightCloudSaveButton.Visibility = Visibility.Collapsed;
            StopSpotlightCloudPulse();
            return;
        }

        SpotlightCloudSaveButton.Visibility = Visibility.Visible;
        var info = GameSaveSyncTracker.GetState(game);
        if (info.State == GameSaveSyncState.Idle)
            GameSaveSyncTracker.EnqueueProbeIfIdle(game);

        SpotlightCloudMainIcon.Glyph = info.IsCloud ? "\uE753" : "\uE74E";
        var targetLabel = info.IsCloud ? $"云存档（{info.ProviderName ?? CloudBackupProvider.DisplayName}）" : "本地自动存档";
        var timeSuffix = info.UpdatedAtUtc is { } utc ? $" · {FormatSpotlightCloudTime(utc)}" : "";

        string tooltip;
        switch (info.State)
        {
            case GameSaveSyncState.Pending:
            case GameSaveSyncState.Uploading:
                SpotlightCloudMainIcon.Foreground = SpotlightCloudUploadingBrush;
                SpotlightCloudBadgeHost.Visibility = Visibility.Visible;
                SpotlightCloudBadgeIcon.Glyph = "\uE74A";
                SpotlightCloudBadgeIcon.Foreground = SpotlightCloudUploadingBrush;
                tooltip = $"{targetLabel} · {info.Detail ?? (info.IsCloud ? "上传中…" : "备份中…")}";
                StartSpotlightCloudPulse();
                break;

            case GameSaveSyncState.Synced:
                StopSpotlightCloudPulse();
                SpotlightCloudMainIcon.Foreground = SpotlightPureWhiteBrush;
                SpotlightCloudBadgeHost.Visibility = Visibility.Visible;
                SpotlightCloudBadgeIcon.Glyph = "\uE73E";
                SpotlightCloudBadgeIcon.Foreground = SpotlightCloudSyncedBrush;
                tooltip = $"{targetLabel} · {(info.IsCloud ? "已上传" : "已备份")}{timeSuffix}";
                break;

            case GameSaveSyncState.Failed:
                StopSpotlightCloudPulse();
                SpotlightCloudMainIcon.Foreground = SpotlightCloudFailedBrush;
                SpotlightCloudBadgeHost.Visibility = Visibility.Visible;
                SpotlightCloudBadgeIcon.Glyph = "\uE711";
                SpotlightCloudBadgeIcon.Foreground = SpotlightCloudFailedBrush;
                tooltip = $"{targetLabel} · {(info.IsCloud ? "上传失败" : "备份失败")}：{info.Detail ?? "请重试"}（点击重试）";
                break;

            case GameSaveSyncState.NotSignedIn:
                StopSpotlightCloudPulse();
                SpotlightCloudMainIcon.Foreground = SpotlightCloudWarnBrush;
                SpotlightCloudBadgeHost.Visibility = Visibility.Visible;
                SpotlightCloudBadgeIcon.Glyph = "\uE7BA";
                SpotlightCloudBadgeIcon.Foreground = SpotlightCloudWarnBrush;
                tooltip = $"{targetLabel} · 网盘未登录，请在「存档」卡片中扫码登录";
                break;

            default:
                StopSpotlightCloudPulse();
                SpotlightCloudMainIcon.Foreground = SpotlightCloudIdleBrush;
                SpotlightCloudBadgeHost.Visibility = Visibility.Collapsed;
                tooltip = $"{targetLabel} · 自动存档已开启，尚未{(info.IsCloud ? "上传" : "备份")}（点击立即备份）";
                break;
        }

        AutomationProperties.SetName(SpotlightCloudSaveButton, tooltip);
        ToolTipService.SetToolTip(SpotlightCloudSaveButton, tooltip);
    }

    private void StartSpotlightCloudPulse()
    {
        if (SpotlightCloudMainIcon is null || _spotlightCloudPulse is not null) return;
        var pulse = new DoubleAnimation
        {
            From = 1.0,
            To = 0.42,
            Duration = new Duration(TimeSpan.FromMilliseconds(750)),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(pulse, SpotlightCloudMainIcon);
        Storyboard.SetTargetProperty(pulse, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(pulse);
        _spotlightCloudPulse = sb;
        sb.Begin();
    }

    private void StopSpotlightCloudPulse()
    {
        if (_spotlightCloudPulse is not null)
        {
            _spotlightCloudPulse.Stop();
            _spotlightCloudPulse = null;
        }
        if (SpotlightCloudMainIcon is not null)
            SpotlightCloudMainIcon.Opacity = 1.0;
    }

    private static string FormatSpotlightCloudTime(DateTimeOffset utc)
    {
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Now.Date
            ? local.ToString("HH:mm")
            : local.ToString("MM/dd HH:mm");
    }

    private void SpotlightCloudSaveClicked(object sender, RoutedEventArgs e)
    {
        _spotlightActionHandled = true;
        if (_spotlightGame is not { } game) return;
        var info = GameSaveSyncTracker.GetState(game);
        switch (info.State)
        {
            case GameSaveSyncState.Pending:
            case GameSaveSyncState.Uploading:
                SetStatus($"{(info.IsCloud ? "云存档上传中" : "自动存档备份中")} · {info.Detail ?? "请稍候…"}");
                return;
            case GameSaveSyncState.NotSignedIn:
                SetStatus($"请先在「存档」卡片中登录{info.ProviderName ?? CloudBackupProvider.DisplayName}");
                return;
            case GameSaveSyncState.Synced:
            {
                var time = info.UpdatedAtUtc is { } utc ? $" · {FormatSpotlightCloudTime(utc)}" : "";
                SetStatus($"{(info.IsCloud ? "云存档已上传" : "自动存档已备份")} · {info.ProviderName ?? "本地"}{time}");
                return;
            }
            case GameSaveSyncState.Failed:
            case GameSaveSyncState.Idle:
                _ = TriggerSpotlightManualCloudSaveAsync(game);
                return;
        }
    }

    private async Task TriggerSpotlightManualCloudSaveAsync(GameLibraryEntry game)
    {
        if (_spotlightCloudManualBusy) return;
        _spotlightCloudManualBusy = true;
        try
        {
            var isCloud = SettingsService.Current.GameLibraryBackupMode == BackupMode.Cloud;
            SetStatus(isCloud ? $"正在上传「{game.DisplayName}」云存档…" : $"正在备份「{game.DisplayName}」存档…");
            var result = await SaveBackupService.BackupLibraryGameAsync(game, isAuto: false);
            SetStatus($"「{game.DisplayName}」{result.Summary}");
        }
        catch (Exception ex)
        {
            SetStatus($"存档同步失败：{ex.Message}");
        }
        finally
        {
            _spotlightCloudManualBusy = false;
            UpdateSpotlightCloudSaveIndicator(_spotlightGame);
        }
    }

    private async Task<BitmapImage?> LoadSidebarNewsImageAsync(Uri uri, CancellationToken token, int decodeWidth = 540)
    {
        if (_sidebarNewsImages.TryGetValue(uri, out var cached)) return cached;
        foreach (var source in SteamNewsImages.Sources(uri))
        {
            if (token.IsCancellationRequested) return null;
            try
            {
                var bytes = await SidebarNewsImageClient.GetByteArrayAsync(source, token);
                if (token.IsCancellationRequested) return null;
                using var stream = new MemoryStream(bytes).AsRandomAccessStream();
                var image = new BitmapImage { DecodePixelWidth = decodeWidth };
                await image.SetSourceAsync(stream);
                if (token.IsCancellationRequested) return null;
                if (image.PixelWidth <= 0 || image.PixelHeight <= 0) continue;

                if (_sidebarNewsImages.Count >= 28) _sidebarNewsImages.Remove(_sidebarNewsImages.Keys.First());
                _sidebarNewsImages[uri] = image;
                return image;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
            catch { }
        }
        return null;
    }

    private static async Task ShowSidebarNewsImageAsync(Image target, Task<BitmapImage?> loading)
    {
        if (await loading is { } image)
        {
            target.Source = image;
            target.Visibility = Visibility.Visible;
        }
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
        // 点在顶部按钮/搜索栏/快捷操作栏上时不误跳转详情
        if (e.OriginalSource is DependencyObject src && (IsInsideElement(src, LibraryNavigation)
            || IsInsideElement(src, SearchBarHost)
            || IsInsideElement(src, HomeSpotlightContent)))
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
