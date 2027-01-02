using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

public sealed partial class XboxBigScreenPage
{
    private enum CustomDetailFocusArea { Actions, Tabs, Content }

    private bool IsCustomDetailActive =>
        UsesCustomHomeStage && (_detailExpanded || _libraryDetailGame is not null) && !_allGamesOpen && SelectedGame is not null;

    private int _customDetailTabIndex;
    private CustomDetailFocusArea _customDetailFocusArea = CustomDetailFocusArea.Actions;
    private int _customDetailActionIndex;
    private int _customDetailContentIndex;
    private int _customDetailContentColumns = 1;

    private readonly List<Button> _customDetailActionButtons = [];
    private readonly List<DetailShelfEntry> _customDetailContentCards = [];

    private Guid? _customDetailGameId;
    private CancellationTokenSource? _customDetailCts;
    private GameAchievementSummary? _customDetailAchievements;
    private bool _customDetailAchievementsLoaded;
    private GameMemorySummary? _customDetailMemory;
    private IReadOnlyList<GameNewsItem>? _customDetailNews;
    private bool _customDetailNewsLoaded;
    private IReadOnlyList<GameScreenshotItem>? _customDetailScreenshots;
    private bool _customDetailMediaLoaded;
    private long? _customDetailInstallSizeBytes;
    private BitmapImage? _customDetailCoverBmp;
    private BitmapImage? _customDetailHeroBmp;

    // ---- 静态画刷：Xbox Game Hub 与 Switch 昼夜详情卡片 ----
    private static readonly SolidColorBrush XboxDetailCardBg = new(Color.FromArgb(0xE6, 0x15, 0x1A, 0x1F));
    private static readonly SolidColorBrush XboxDetailSubCardBg = new(Color.FromArgb(0xD8, 0x1B, 0x22, 0x28));
    private static readonly SolidColorBrush XboxDetailIdleBorder = new(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush XboxDetailMutedText = new(Color.FromArgb(0xD8, 0xCC, 0xDC, 0xD4));
    private static readonly SolidColorBrush XboxDetailSoftText = new(Color.FromArgb(0xE6, 0xE6, 0xF2, 0xEC));
    private static readonly SolidColorBrush XboxDetailGreenSoftBg = new(Color.FromArgb(0x28, 0x2E, 0xD8, 0x52));
    private static readonly SolidColorBrush XboxDetailGreenBorder = new(Color.FromArgb(0x56, 0x2E, 0xD8, 0x52));
    private static readonly SolidColorBrush XboxDetailGreenText = new(Color.FromArgb(0xFF, 0x5C, 0xF2, 0x8E));
    private static readonly SolidColorBrush XboxDetailActionIdleBg = new(Color.FromArgb(0xE0, 0x1A, 0x1F, 0x24));

    private static readonly SolidColorBrush SwitchLightSheetBg = new(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchDarkSheetBg = new(Color.FromArgb(0xF2, 0x23, 0x26, 0x2F));
    private static readonly SolidColorBrush SwitchLightInnerCardBg = new(Color.FromArgb(0xFF, 0xF4, 0xF6, 0xFA));
    private static readonly SolidColorBrush SwitchDarkInnerCardBg = new(Color.FromArgb(0xFF, 0x2D, 0x31, 0x3D));
    private static readonly SolidColorBrush SwitchLightActionBg = new(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchDarkActionBg = new(Color.FromArgb(0xFF, 0x2C, 0x30, 0x3B));
    private static readonly SolidColorBrush SwitchLightPillTintBg = new(Color.FromArgb(0x16, 0x1A, 0x90, 0xE8));
    private static readonly SolidColorBrush SwitchDarkPillTintBg = new(Color.FromArgb(0x26, 0x32, 0xD6, 0xF5));
    private static readonly SolidColorBrush SwitchRedAccentBrush = new(Color.FromArgb(0xFF, 0xE6, 0x00, 0x12));

    // ---- 详情页容器可见性与主题切换 ----

    private void SyncThemeDetailViewVisibility()
    {
        if (GameDetailView is null || XboxGameDetailView is null || SwitchGameDetailView is null) return;
        var showDetail = SelectedGame is not null && !_allGamesOpen && (!UsesCustomHomeStage || _detailExpanded || _libraryDetailGame is not null);
        var showPs = showDetail && !IsXboxTheme && !IsSwitchTheme;
        var showXbox = showDetail && IsXboxTheme;
        var showSwitch = showDetail && IsSwitchTheme;

        var psVis = showPs ? Visibility.Visible : Visibility.Collapsed;
        var xboxVis = showXbox ? Visibility.Visible : Visibility.Collapsed;
        var switchVis = showSwitch ? Visibility.Visible : Visibility.Collapsed;

        if (GameDetailView.Visibility != psVis) GameDetailView.Visibility = psVis;
        if (XboxGameDetailView.Visibility != xboxVis) XboxGameDetailView.Visibility = xboxVis;
        if (SwitchGameDetailView.Visibility != switchVis) SwitchGameDetailView.Visibility = switchVis;
    }

    private void CancelCustomDetailLoads()
    {
        _customDetailCts?.Cancel();
        _customDetailCts?.Dispose();
        _customDetailCts = null;
    }

    private void ApplyCustomDetailThemeVisuals()
    {
        if (HintShoulderLabel is not null && !_allGamesOpen)
            HintShoulderLabel.Text = IsCustomDetailActive ? "切换标签" : "切换分类";

        if (SwitchGameDetailView is not null && IsSwitchTheme)
        {
            var light = IsSwitchLightSurfaceActive;
            var primaryInk = SwitchPrimaryInkBrush;
            var secondaryInk = SwitchSecondaryInkBrush;
            var actionBg = light ? SwitchLightActionBg : SwitchDarkActionBg;
            var border = SwitchBorderBrush;

            SwitchDetailTopTitle.Foreground = primaryInk;
            SwitchDetailTopPlatformBadge.Background = light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg;
            SwitchDetailTopPlatformBadge.BorderBrush = border;
            SwitchDetailTopPlatformText.Foreground = secondaryInk;
            SwitchDetailTopRule.Background = border;

            SwitchDetailIconShadow.Background = light ? SwitchLightDockShadowBg : SwitchDarkDockShadowBg;
            SwitchDetailIconHost.Background = SwitchTileSurfaceBrush;
            SwitchDetailIconRim.BorderBrush = border;

            SwitchDetailTitle.Foreground = primaryInk;
            SwitchDetailSubtitle.Foreground = secondaryInk;
            SwitchDetailPlaytimeBadge.Background = light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg;
            SwitchDetailPlaytimeBadge.BorderBrush = border;
            SwitchDetailPlaytimeIcon.Foreground = SwitchTitleAccentBrush;
            SwitchDetailPlaytimeText.Foreground = primaryInk;

            foreach (var btn in new[] { SwitchDetailStopBtn, SwitchDetailFavoriteBtn, SwitchDetailManageBtn, SwitchDetailModBtn, SwitchDetailCloudBtn })
            {
                if (btn is null) continue;
                btn.Background = actionBg;
                btn.BorderBrush = border;
            }
            SwitchDetailFavoriteLabel.Foreground = primaryInk;
            SwitchDetailManageLabel.Foreground = primaryInk;
            SwitchDetailModLabel.Foreground = primaryInk;
            SwitchDetailCloudLabel.Foreground = primaryInk;

            SwitchDetailLBadge.Background = light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg;
            SwitchDetailLBadge.BorderBrush = border;
            SwitchDetailLText.Foreground = secondaryInk;
            SwitchDetailRBadge.Background = light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg;
            SwitchDetailRBadge.BorderBrush = border;
            SwitchDetailRText.Foreground = secondaryInk;
            SwitchDetailTabsHost.Background = light ? SwitchLightTabHostBg : SwitchDarkTabHostBg;
            SwitchDetailTabsHost.BorderBrush = border;

            SwitchDetailSheetCard.Background = light ? SwitchLightSheetBg : SwitchDarkSheetBg;
            SwitchDetailSheetCard.BorderBrush = border;
        }

        UpdateCustomDetailTabVisuals();
        if (IsCustomDetailActive && SelectedGame is { } cur)
        {
            UpdateCustomDetailHeader(cur);
            RenderCustomDetailTabContent(cur);
            UpdateCustomDetailFocusVisuals(scrollIntoView: false);
        }
    }

    // ---- 进入独立详情页 & 异步数据装载 ----

    private void EnterCustomDetailView(GameLibraryEntry? game)
    {
        SyncThemeDetailViewVisibility();
        if (game is null) return;

        _customDetailTabIndex = 0;
        _customDetailFocusArea = CustomDetailFocusArea.Actions;
        _customDetailActionIndex = 0;
        _customDetailContentIndex = 0;

        if (XboxDetailContentScroll is not null)
            XboxDetailContentScroll.ChangeView(null, 0, null, disableAnimation: true);
        if (SwitchDetailContentScroll is not null)
            SwitchDetailContentScroll.ChangeView(null, 0, null, disableAnimation: true);

        ApplyCustomDetailThemeVisuals();
        UpdateCustomDetailHeader(game);
        RenderCustomDetailForGame(game);
        UpdateCustomDetailFocusVisuals(scrollIntoView: false);
    }

    private void UpdateCustomDetailHeader(GameLibraryEntry game)
    {
        if (!UsesCustomHomeStage) return;

        var playtime = GameLibraryPlatformDataService.GetPlaytime(game);
        var (playNum, playUnit) = GameLibraryPlatformDataService.FormatPlaytimeParts(playtime.TotalSeconds);
        var running = _runningGameIds.Contains(game.Id);
        var modInPack = GameLibraryCardCatalog.IsCardInPack(SettingsService.Current.GameLibraryCardPack, GameLibraryCardIds.Mod);
        var cloudVisible = CloudSaveStatusButton?.Visibility == Visibility.Visible;
        var platformLabel = string.IsNullOrWhiteSpace(game.Platform)
            ? "本地游戏"
            : game.Platform;
        var platformSvg = TryGetPlatformIconSource(game.Platform);

        var metaParts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) metaParts.Add(game.Metadata.Genre);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) metaParts.Add(game.Metadata.Year);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Developer)) metaParts.Add(game.Metadata.Developer);
        var metaLine = string.Join("  ·  ", metaParts);

        var lastPlayedStr = game.LastLaunched is { } dt
            ? $"上次游玩 · {FormatRelativeTime(dt)}"
            : (playtime.RecentTwoWeeksSeconds >= 60
                ? $"近两周 · {GameLibraryPlatformDataService.FormatPlaytime(playtime.RecentTwoWeeksSeconds)}"
                : "尚未游玩");

        var squarePath = game.SquareCoverPath ?? game.CoverPath ?? game.HeroPath;
        var squareBmp = !string.IsNullOrWhiteSpace(squarePath)
            ? GameLibraryMediaCache.GetOrCreateBitmap(squarePath, decodePixelWidth: 360)
            : null;

        if (IsXboxTheme && XboxGameDetailView is not null)
        {
            if (!ReferenceEquals(XboxDetailCoverImg.Source, squareBmp))
                XboxDetailCoverImg.Source = squareBmp;
            XboxDetailRunningBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            XboxDetailPlatformText.Text = platformLabel;
            if (platformSvg is not null)
            {
                if (!ReferenceEquals(XboxDetailPlatformIcon.Source, platformSvg))
                    XboxDetailPlatformIcon.Source = platformSvg;
                XboxDetailPlatformIcon.Visibility = Visibility.Visible;
            }
            else
            {
                XboxDetailPlatformIcon.Source = null;
                XboxDetailPlatformIcon.Visibility = Visibility.Collapsed;
            }
            XboxDetailMetaLine.Text = metaLine;
            if (XboxDetailMetaPill is not null)
                XboxDetailMetaPill.Visibility = string.IsNullOrWhiteSpace(metaLine) ? Visibility.Collapsed : Visibility.Visible;
            XboxDetailTitle.Text = game.DisplayName;

            XboxDetailPlayLabel.Text = running ? "继续游戏" : "开始游玩";
            XboxDetailStopBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            XboxDetailFavoriteIcon.Glyph = game.Favorite ? "\uEB52" : "\uEB51";
            XboxDetailFavoriteIcon.Foreground = game.Favorite ? HeartPinkBrush : PureWhiteBrush;
            var favTip = game.Favorite ? "取消喜欢" : "加入喜欢";
            ToolTipService.SetToolTip(XboxDetailFavoriteBtn, favTip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(XboxDetailFavoriteBtn, favTip);
            XboxDetailModBtn.Visibility = (!running && modInPack) ? Visibility.Visible : Visibility.Collapsed;
            XboxDetailCloudBtn.Visibility = cloudVisible ? Visibility.Visible : Visibility.Collapsed;
            if (cloudVisible && CloudSaveMainIcon is not null)
            {
                XboxDetailCloudIcon.Glyph = CloudSaveMainIcon.Glyph;
                XboxDetailCloudIcon.Foreground = CloudSaveMainIcon.Foreground;
                if (XboxDetailCloudBadgeHost is not null && CloudSaveBadgeHost is not null)
                {
                    XboxDetailCloudBadgeHost.Visibility = CloudSaveBadgeHost.Visibility;
                    if (XboxDetailCloudBadgeIcon is not null && CloudSaveBadgeIcon is not null)
                    {
                        XboxDetailCloudBadgeIcon.Glyph = CloudSaveBadgeIcon.Glyph;
                        XboxDetailCloudBadgeIcon.Foreground = CloudSaveBadgeIcon.Foreground;
                    }
                }
                var cloudTip = ToolTipService.GetToolTip(CloudSaveStatusButton) as string;
                if (string.IsNullOrWhiteSpace(cloudTip))
                {
                    var syncInfo = GameSaveSyncTracker.GetState(game);
                    cloudTip = syncInfo.State switch
                    {
                        GameSaveSyncState.Uploading or GameSaveSyncState.Pending => "云存档同步中…",
                        GameSaveSyncState.Synced => "云存档已同步",
                        GameSaveSyncState.Failed => "云存档同步失败",
                        GameSaveSyncState.NotSignedIn => "云存档未登录",
                        _ => "云存档"
                    };
                }
                ToolTipService.SetToolTip(XboxDetailCloudBtn, cloudTip);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(XboxDetailCloudBtn, cloudTip);
            }

            XboxDetailPlaytimeVal.Text = playNum;
            XboxDetailPlaytimeUnit.Text = playUnit;
            XboxDetailLastPlayedText.Text = lastPlayedStr;

            // 成就 / 回忆 KPI 卡
            if (_customDetailAchievements is { TotalCount: > 0 } ach)
            {
                XboxDetailAchTitle.Text = $"{ach.PlatformName} 成就";
                XboxDetailAchVal.Text = $"{Math.Round(ach.ProgressPercent):0}%";
                XboxDetailAchSub.Text = $"{ach.UnlockedCount}/{ach.TotalCount}";
                var fill = Math.Clamp(ach.ProgressPercent, 0.5, 100.0);
                XboxDetailAchFillCol.Width = new GridLength(fill, GridUnitType.Star);
                XboxDetailAchRestCol.Width = new GridLength(Math.Max(0.01, 100.0 - fill), GridUnitType.Star);
            }
            else if (GameLibraryPlatformDataService.SupportsLocalAchievements(game) && !_customDetailAchievementsLoaded)
            {
                XboxDetailAchTitle.Text = "成就进度";
                XboxDetailAchVal.Text = "…";
                XboxDetailAchSub.Text = "读取中";
                XboxDetailAchFillCol.Width = new GridLength(0.01, GridUnitType.Star);
                XboxDetailAchRestCol.Width = new GridLength(100, GridUnitType.Star);
            }
            else
            {
                var mem = _customDetailMemory ?? GameLibraryPlatformDataService.BuildGameMemories(game, playtime);
                XboxDetailAchTitle.Text = "游玩回忆";
                XboxDetailAchVal.Text = $"{mem.PlayCount} 次";
                XboxDetailAchSub.Text = mem.MilestoneTitle;
                var fill = Math.Clamp(mem.ActiveDays * 10.0, 6.0, 100.0);
                XboxDetailAchFillCol.Width = new GridLength(fill, GridUnitType.Star);
                XboxDetailAchRestCol.Width = new GridLength(Math.Max(0.01, 100.0 - fill), GridUnitType.Star);
            }

            // 安装体积 KPI 卡
            var sizeBytes = _customDetailInstallSizeBytes;
            if (sizeBytes is null && GameLibraryPlatformDataService.TryGetCachedInstallSize(game.Id, out var cachedBytes))
                sizeBytes = cachedBytes;
            XboxDetailSizeVal.Text = sizeBytes is > 0
                ? GameLibraryPlatformDataService.FormatFileSize(sizeBytes.Value)
                : "--";
            XboxDetailSizeSub.Text = !string.IsNullOrWhiteSpace(game.Metadata?.Developer)
                ? game.Metadata.Developer
                : platformLabel;
        }
        else if (IsSwitchTheme && SwitchGameDetailView is not null)
        {
            SwitchDetailTopTitle.Text = game.DisplayName;
            SwitchDetailTopPlatformText.Text = platformLabel;
            if (platformSvg is not null)
            {
                if (!ReferenceEquals(SwitchDetailTopPlatformIcon.Source, platformSvg))
                    SwitchDetailTopPlatformIcon.Source = platformSvg;
                SwitchDetailTopPlatformIcon.Visibility = Visibility.Visible;
            }
            else
            {
                SwitchDetailTopPlatformIcon.Source = null;
                SwitchDetailTopPlatformIcon.Visibility = Visibility.Collapsed;
            }

            if (!ReferenceEquals(SwitchDetailIconImg.Source, squareBmp))
                SwitchDetailIconImg.Source = squareBmp;
            SwitchDetailIconFallback.Visibility = squareBmp is null ? Visibility.Visible : Visibility.Collapsed;
            SwitchDetailRunningPill.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

            SwitchDetailTitle.Text = game.DisplayName;
            SwitchDetailSubtitle.Text = string.IsNullOrWhiteSpace(metaLine) ? platformLabel : metaLine;
            SwitchDetailPlaytimeText.Text = playtime.TotalSeconds >= 60
                ? $"已游玩 {GameLibraryPlatformDataService.FormatPlaytime(playtime.TotalSeconds)}"
                : "尚未游玩";

            SwitchDetailPlayBtn.Background = running ? SwitchDockRunningBg : SwitchRedAccentBrush;
            SwitchDetailPlayLabel.Text = running ? "继续游玩" : "开始游玩";
            SwitchDetailStopBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            SwitchDetailFavoriteIcon.Glyph = game.Favorite ? "\uEB52" : "\uEB51";
            SwitchDetailFavoriteIcon.Foreground = game.Favorite ? SwitchDockFavActiveBrush : SwitchDockFavIdleBrush;
            SwitchDetailFavoriteLabel.Text = game.Favorite ? "已加入喜欢" : "加入喜欢";
            SwitchDetailModBtn.Visibility = (!running && modInPack) ? Visibility.Visible : Visibility.Collapsed;
            SwitchDetailCloudBtn.Visibility = cloudVisible ? Visibility.Visible : Visibility.Collapsed;
            if (cloudVisible && CloudSaveMainIcon is not null)
            {
                SwitchDetailCloudIcon.Glyph = CloudSaveMainIcon.Glyph;
                var isAlert = ReferenceEquals(CloudSaveMainIcon.Foreground, CloudFailedBrush)
                    || ReferenceEquals(CloudSaveMainIcon.Foreground, CloudWarnBrush)
                    || ReferenceEquals(CloudSaveMainIcon.Foreground, CloudUploadingBrush);
                SwitchDetailCloudIcon.Foreground = isAlert ? CloudSaveMainIcon.Foreground : SwitchTitleAccentBrush;
                var syncInfo = GameSaveSyncTracker.GetState(game);
                SwitchDetailCloudLabel.Text = syncInfo.State switch
                {
                    GameSaveSyncState.Uploading or GameSaveSyncState.Pending => "云存档同步中…",
                    GameSaveSyncState.Synced => "云存档已同步",
                    GameSaveSyncState.Failed => "云存档同步失败",
                    GameSaveSyncState.NotSignedIn => "云存档未登录",
                    _ => "云存档状态"
                };
            }
        }

        RebuildCustomDetailActionButtons();
    }

    private void RebuildCustomDetailActionButtons()
    {
        _customDetailActionButtons.Clear();
        if (IsXboxTheme && XboxDetailPlayBtn is not null)
        {
            _customDetailActionButtons.Add(XboxDetailPlayBtn);
            if (XboxDetailStopBtn.Visibility == Visibility.Visible) _customDetailActionButtons.Add(XboxDetailStopBtn);
            _customDetailActionButtons.Add(XboxDetailFavoriteBtn);
            _customDetailActionButtons.Add(XboxDetailManageBtn);
            if (XboxDetailModBtn.Visibility == Visibility.Visible) _customDetailActionButtons.Add(XboxDetailModBtn);
            if (XboxDetailCloudBtn.Visibility == Visibility.Visible) _customDetailActionButtons.Add(XboxDetailCloudBtn);
        }
        else if (IsSwitchTheme && SwitchDetailPlayBtn is not null)
        {
            _customDetailActionButtons.Add(SwitchDetailPlayBtn);
            if (SwitchDetailStopBtn.Visibility == Visibility.Visible) _customDetailActionButtons.Add(SwitchDetailStopBtn);
            _customDetailActionButtons.Add(SwitchDetailFavoriteBtn);
            _customDetailActionButtons.Add(SwitchDetailManageBtn);
            if (SwitchDetailModBtn.Visibility == Visibility.Visible) _customDetailActionButtons.Add(SwitchDetailModBtn);
            if (SwitchDetailCloudBtn.Visibility == Visibility.Visible) _customDetailActionButtons.Add(SwitchDetailCloudBtn);
        }
        _customDetailActionIndex = Math.Clamp(_customDetailActionIndex, 0, Math.Max(0, _customDetailActionButtons.Count - 1));
    }

    private void RenderCustomDetailForGame(GameLibraryEntry game, bool forceReload = false)
    {
        if (!UsesCustomHomeStage) return;

        var sameGame = _customDetailGameId == game.Id && !forceReload;
        if (!sameGame)
        {
            CancelCustomDetailLoads();
            _customDetailGameId = game.Id;
            _customDetailAchievements = null;
            _customDetailAchievementsLoaded = false;
            _customDetailMemory = GameLibraryPlatformDataService.BuildGameMemories(game);
            _customDetailNews = null;
            _customDetailNewsLoaded = false;
            _customDetailScreenshots = null;
            _customDetailMediaLoaded = false;
            _customDetailInstallSizeBytes = GameLibraryPlatformDataService.TryGetCachedInstallSize(game.Id, out var cachedSz)
                ? cachedSz
                : null;
            if (GameLibraryPlatformDataService.SupportsLocalAchievements(game)
                && GameLibraryPlatformDataService.TryGetCachedAchievements(game.Id, out var cachedAch))
            {
                _customDetailAchievements = cachedAch;
                _customDetailAchievementsLoaded = true;
            }
            else if (!GameLibraryPlatformDataService.SupportsLocalAchievements(game))
            {
                _customDetailAchievementsLoaded = true;
            }
        }

        _customDetailCoverBmp = !string.IsNullOrWhiteSpace(game.CoverPath)
            ? GameLibraryMediaCache.GetOrCreateBitmap(game.CoverPath, decodePixelWidth: 360)
            : null;
        _customDetailHeroBmp = !string.IsNullOrWhiteSpace(game.HeroPath)
            ? GameLibraryMediaCache.GetOrCreateBitmap(game.HeroPath, decodePixelWidth: 720)
            : null;

        UpdateCustomDetailHeader(game);
        RenderCustomDetailTabContent(game);
        UpdateCustomDetailFocusVisuals(scrollIntoView: false);

        if (sameGame && _customDetailAchievementsLoaded && _customDetailNewsLoaded && _customDetailMediaLoaded)
            return;

        CancelCustomDetailLoads();
        var cts = new CancellationTokenSource();
        _customDetailCts = cts;
        var token = cts.Token;

        // 1. 安装体积
        if (_customDetailInstallSizeBytes is null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var bytes = await GameLibraryPlatformDataService.GetInstallSizeBytesAsync(game, token);
                    if (token.IsCancellationRequested || bytes is not > 0) return;
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || _customDetailGameId != game.Id) return;
                        _customDetailInstallSizeBytes = bytes;
                        UpdateCustomDetailHeader(game);
                        if (IsCustomDetailActive && _customDetailTabIndex == 0)
                            RenderCustomDetailTabContent(game);
                    });
                }
                catch { }
            }, token);
        }

        // 2. 平台成就
        if (!_customDetailAchievementsLoaded && GameLibraryPlatformDataService.SupportsLocalAchievements(game))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var ach = await GameLibraryPlatformDataService.GetAchievementsAsync(game, token);
                    if (token.IsCancellationRequested) return;
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || _customDetailGameId != game.Id) return;
                        _customDetailAchievements = ach;
                        _customDetailAchievementsLoaded = true;
                        UpdateCustomDetailHeader(game);
                        if (IsCustomDetailActive && _customDetailTabIndex is 0 or 1)
                            RenderCustomDetailTabContent(game);
                    });
                }
                catch
                {
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || _customDetailGameId != game.Id) return;
                        _customDetailAchievementsLoaded = true;
                        UpdateCustomDetailHeader(game);
                        if (IsCustomDetailActive && _customDetailTabIndex is 0 or 1)
                            RenderCustomDetailTabContent(game);
                    });
                }
            }, token);
        }

        // 3. 官方动态 / 新闻资讯
        if (!_customDetailNewsLoaded)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var items = await GameLibraryNewsService.FetchAsync(game, token);
                    if (token.IsCancellationRequested) return;
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || _customDetailGameId != game.Id) return;
                        _customDetailNews = items;
                        _customDetailNewsLoaded = true;
                        if (IsCustomDetailActive && _customDetailTabIndex is 0 or 2)
                            RenderCustomDetailTabContent(game);
                    });
                }
                catch
                {
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || _customDetailGameId != game.Id) return;
                        _customDetailNews = [];
                        _customDetailNewsLoaded = true;
                        if (IsCustomDetailActive && _customDetailTabIndex is 0 or 2)
                            RenderCustomDetailTabContent(game);
                    });
                }
            }, token);
        }

        // 4. 本地截图与相册
        if (!_customDetailMediaLoaded)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var shots = await GameLibraryPlatformDataService.GetScreenshotsAsync(game, token);
                    if (token.IsCancellationRequested) return;
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || _customDetailGameId != game.Id) return;
                        _customDetailScreenshots = shots;
                        _customDetailMediaLoaded = true;
                        if (IsCustomDetailActive && _customDetailTabIndex is 0 or 3)
                            RenderCustomDetailTabContent(game);
                    });
                }
                catch
                {
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || _customDetailGameId != game.Id) return;
                        _customDetailScreenshots = [];
                        _customDetailMediaLoaded = true;
                        if (IsCustomDetailActive && _customDetailTabIndex is 0 or 3)
                            RenderCustomDetailTabContent(game);
                    });
                }
            }, token);
        }
    }

    // ---- 标签栏视觉与切换 ----

    private void SelectCustomDetailTab(int index, bool playSound)
    {
        var clamped = Math.Clamp(index, 0, 3);
        if (_customDetailTabIndex == clamped && _customDetailContentCards.Count > 0) return;
        _customDetailTabIndex = clamped;
        _customDetailContentIndex = 0;

        if (XboxDetailContentScroll is not null)
            XboxDetailContentScroll.ChangeView(null, 0, null, disableAnimation: true);
        if (SwitchDetailContentScroll is not null)
            SwitchDetailContentScroll.ChangeView(null, 0, null, disableAnimation: true);

        UpdateCustomDetailTabVisuals();
        if (SelectedGame is { } game)
            RenderCustomDetailTabContent(game);
        UpdateCustomDetailFocusVisuals(scrollIntoView: false);
        if (playSound) PlayUiSound(UiSoundKind.Select);
    }

    private void UpdateCustomDetailTabVisuals()
    {
        if (IsXboxTheme && XboxDetailTabOverview is not null)
        {
            var tabs = new[]
            {
                (XboxDetailTabOverview, XboxDetailTabOverviewText, XboxDetailTabOverviewInd),
                (XboxDetailTabAchievements, XboxDetailTabAchievementsText, XboxDetailTabAchievementsInd),
                (XboxDetailTabNews, XboxDetailTabNewsText, XboxDetailTabNewsInd),
                (XboxDetailTabMedia, XboxDetailTabMediaText, XboxDetailTabMediaInd)
            };
            for (var i = 0; i < tabs.Length; i++)
            {
                var (btn, lbl, ind) = tabs[i];
                var active = i == _customDetailTabIndex;
                var focused = _customDetailFocusArea == CustomDetailFocusArea.Tabs && active;
                lbl.Foreground = active ? PureWhiteBrush : XboxDetailMutedText;
                lbl.FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold;
                ind.Opacity = active ? 1.0 : 0.0;
                btn.Background = active ? XboxActiveTabBg : ClearBrush;
                btn.BorderBrush = focused ? XboxFocusRingBrush : ClearBrush;
                btn.BorderThickness = new Thickness(focused ? 2.0 : 0.0);
            }
        }
        else if (IsSwitchTheme && SwitchDetailTabOverview is not null)
        {
            var light = IsSwitchLightSurfaceActive;
            var tabs = new[]
            {
                (SwitchDetailTabOverview, SwitchDetailTabOverviewText),
                (SwitchDetailTabProgress, SwitchDetailTabProgressText),
                (SwitchDetailTabNews, SwitchDetailTabNewsText),
                (SwitchDetailTabAlbum, SwitchDetailTabAlbumText)
            };
            for (var i = 0; i < tabs.Length; i++)
            {
                var (btn, lbl) = tabs[i];
                var active = i == _customDetailTabIndex;
                var focused = _customDetailFocusArea == CustomDetailFocusArea.Tabs && active;
                lbl.Foreground = active
                    ? (light ? SwitchLightInkBrush : SwitchDarkTitleBrush)
                    : SwitchSecondaryInkBrush;
                lbl.FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold;
                btn.Background = active
                    ? (light ? SwitchLightActiveTabBg : SwitchDarkActiveTabBg)
                    : ClearBrush;
                btn.BorderBrush = focused ? Switch2FocusGradientBrush : ClearBrush;
                btn.BorderThickness = new Thickness(focused ? 2.5 : 0.0);
            }
        }
    }

    // ---- 动态标签页内容渲染 ----

    private void RenderCustomDetailTabContent(GameLibraryEntry game)
    {
        _customDetailContentCards.Clear();
        _customDetailContentColumns = 1;

        if (IsXboxTheme && XboxDetailContentHost is not null)
        {
            XboxDetailContentHost.Children.Clear();
            UIElement content = _customDetailTabIndex switch
            {
                1 => BuildXboxAchievementsTab(game),
                2 => BuildXboxNewsTab(game),
                3 => BuildXboxMediaTab(game),
                _ => BuildXboxOverviewTab(game)
            };
            XboxDetailContentHost.Children.Add(content);
        }
        else if (IsSwitchTheme && SwitchDetailContentHost is not null)
        {
            SwitchDetailContentHost.Children.Clear();
            UIElement content = _customDetailTabIndex switch
            {
                1 => BuildSwitchProgressTab(game),
                2 => BuildSwitchNewsTab(game),
                3 => BuildSwitchAlbumTab(game),
                _ => BuildSwitchOverviewTab(game)
            };
            SwitchDetailContentHost.Children.Add(content);
        }

        _customDetailContentIndex = Math.Clamp(_customDetailContentIndex, 0, Math.Max(0, _customDetailContentCards.Count - 1));
    }

    private Button RegisterCustomDetailCard(UIElement visual, Action activate, double cornerRadius, Brush idleBg, Brush idleBorder)
    {
        var clipRadius = Math.Max(0, cornerRadius - 0.5);
        var clippedHost = new Grid
        {
            CornerRadius = new CornerRadius(clipRadius),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Children = { visual }
        };
        var btn = new Button
        {
            Style = (Style)Resources["PsCardButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(cornerRadius),
            Background = idleBg,
            BorderBrush = idleBorder,
            BorderThickness = new Thickness(1),
            Content = clippedHost
        };
        var idx = _customDetailContentCards.Count;
        btn.Click += (_, _) =>
        {
            _customDetailFocusArea = CustomDetailFocusArea.Content;
            _customDetailContentIndex = idx;
            UpdateCustomDetailFocusVisuals(scrollIntoView: false);
            PlayUiSound(UiSoundKind.Confirm);
            activate();
        };
        _customDetailContentCards.Add(new DetailShelfEntry(btn, activate));
        return btn;
    }

    // ==================== XBOX GAME HUB TABS ====================

    private UIElement BuildXboxOverviewTab(GameLibraryEntry game)
    {
        _customDetailContentColumns = 2;
        var root = new Grid { ColumnSpacing = 14, RowSpacing = 14 };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.22, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // [0] 左上：游戏介绍与档案 Fluent 卡
        var aboutCard = BuildXboxAboutCard(game);
        Grid.SetRow(aboutCard, 0);
        Grid.SetColumn(aboutCard, 0);
        root.Children.Add(aboutCard);

        // [1] 右上：成就进度 / 游玩回忆速览卡
        var progressCard = BuildXboxProgressSummaryCard(game);
        Grid.SetRow(progressCard, 0);
        Grid.SetColumn(progressCard, 1);
        root.Children.Add(progressCard);

        // [2] 左中：最新官方动态速览卡（带缩略图与次条预告）
        var newsPreviewCard = BuildXboxNewsPreviewCard(game);
        Grid.SetRow(newsPreviewCard, 1);
        Grid.SetColumn(newsPreviewCard, 0);
        root.Children.Add(newsPreviewCard);

        // [3] 右中：壁纸与本地截图回忆墙卡
        var mediaPreviewCard = BuildXboxMediaPreviewCard(game);
        Grid.SetRow(mediaPreviewCard, 1);
        Grid.SetColumn(mediaPreviewCard, 1);
        root.Children.Add(mediaPreviewCard);

        // [4] 底部全宽：游戏回忆与游玩足迹展示卡
        var memoryCard = BuildXboxMemoryShowcaseCard(game);
        Grid.SetRow(memoryCard, 2);
        Grid.SetColumn(memoryCard, 0);
        Grid.SetColumnSpan(memoryCard, 2);
        root.Children.Add(memoryCard);

        return root;
    }

    private Button BuildXboxAboutCard(GameLibraryEntry game)
    {
        var outer = new Grid();
        outer.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new Point(0.08, 0.08),
                GradientOrigin = new Point(0.08, 0.08),
                RadiusX = 0.65,
                RadiusY = 0.75,
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x20, 0x2E, 0xD8, 0x52) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x15, 0x1A, 0x1F) }
                }
            }
        });

        var panel = new StackPanel { Spacing = 11, Padding = new Thickness(20, 16, 20, 16) };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new Border { Width = 3.5, Height = 15, CornerRadius = new CornerRadius(1.75), Background = XboxAccentBrush });
        titleRow.Children.Add(new TextBlock { Text = "游戏介绍", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
        header.Children.Add(titleRow);
        var hint = new TextBlock { Text = "完整资料 ›", FontSize = 12, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(hint, 1);
        header.Children.Add(hint);
        panel.Children.Add(header);

        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) tags.Children.Add(CreateXboxMetaPill(game.Metadata.Genre, accent: true));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) tags.Children.Add(CreateXboxMetaPill(game.Metadata.Year, accent: false));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.ControllerSupport)) tags.Children.Add(CreateXboxMetaPill(game.Metadata.ControllerSupport, accent: false));
        if (tags.Children.Count == 0)
            tags.Children.Add(CreateXboxMetaPill(string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : game.Platform, accent: true));
        panel.Children.Add(tags);

        var descText = !string.IsNullOrWhiteSpace(game.Description)
            ? game.Description.Trim()
            : "暂未收录游戏简介，点击打开完整资料或在「管理游戏」中匹配官方信息。";
        panel.Children.Add(new TextBlock
        {
            Text = descText,
            FontSize = 13.5,
            LineHeight = 21,
            Foreground = XboxDetailSoftText,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        // 底部三联档案卡条，让介绍页信息饱满有层次
        var metaStrip = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        metaStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var devVal = !string.IsNullOrWhiteSpace(game.Metadata?.Developer) ? game.Metadata.Developer : "本地收录";
        var platVal = string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : game.Platform;
        var sizeVal = _customDetailInstallSizeBytes is > 0
            ? GameLibraryPlatformDataService.FormatFileSize(_customDetailInstallSizeBytes.Value)
            : (string.IsNullOrWhiteSpace(game.Metadata?.Year) ? "--" : game.Metadata.Year);
        var sizeLbl = _customDetailInstallSizeBytes is > 0 ? "安装体积" : "发行年份";

        var m0 = CreateDetailMiniCell("\uE716", "开发商", devVal, isSwitch: false);
        var m1 = CreateDetailMiniCell("\uE7FC", "所属平台", platVal, isSwitch: false);
        var m2 = CreateDetailMiniCell("\uEDA2", sizeLbl, sizeVal, isSwitch: false);
        Grid.SetColumn(m0, 0); Grid.SetColumn(m1, 1); Grid.SetColumn(m2, 2);
        metaStrip.Children.Add(m0); metaStrip.Children.Add(m1); metaStrip.Children.Add(m2);
        panel.Children.Add(metaStrip);

        outer.Children.Add(panel);
        return RegisterCustomDetailCard(outer, () => ShowGameAboutDialog(game, _customDetailCoverBmp), 8, XboxDetailCardBg, XboxDetailIdleBorder);
    }

    private Button BuildXboxProgressSummaryCard(GameLibraryEntry game)
    {
        var outer = new Grid();
        outer.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new RadialGradientBrush
            {
                Center = new Point(0.92, 0.10),
                GradientOrigin = new Point(0.92, 0.10),
                RadiusX = 0.65,
                RadiusY = 0.78,
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x28, 0x2E, 0xD8, 0x52) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x15, 0x1A, 0x1F) }
                }
            }
        });

        var panel = new StackPanel { Spacing = 10, Padding = new Thickness(20, 16, 20, 16) };
        var hasAch = _customDetailAchievements is { TotalCount: > 0 };
        var mem = _customDetailMemory ?? GameLibraryPlatformDataService.BuildGameMemories(game);

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new Border { Width = 3.5, Height = 15, CornerRadius = new CornerRadius(1.75), Background = XboxAccentBrush });
        titleRow.Children.Add(new TextBlock
        {
            Text = hasAch ? "成就与进度" : "游玩回忆与里程碑",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = PureWhiteBrush
        });
        header.Children.Add(titleRow);
        var hint = new TextBlock { Text = hasAch ? "全部成就 ›" : "查看回忆 ›", FontSize = 12, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(hint, 1);
        header.Children.Add(hint);
        panel.Children.Add(header);

        Action activate;
        if (hasAch && _customDetailAchievements is { } ach)
        {
            var statsLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
            statsLine.Children.Add(new TextBlock { Text = $"{ach.UnlockedCount}/{ach.TotalCount}", FontSize = 25, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
            statsLine.Children.Add(new TextBlock { Text = $"已解锁 · {Math.Round(ach.ProgressPercent):0}%", FontSize = 12.5, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
            panel.Children.Add(statsLine);
            panel.Children.Add(BuildXboxGreenProgressBar(ach.ProgressPercent));

            var latest = ach.Items.Where(i => i.Unlocked).OrderByDescending(i => i.UnlockedAt ?? DateTimeOffset.MinValue).Take(2).ToList();
            if (latest.Count == 0) latest = ach.Items.Take(2).ToList();
            foreach (var item in latest)
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(CreateAchievementIconTile(item, size: 32, cornerRadius: 6, isSwitch: false));
                var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = item.Unlocked ? PureWhiteBrush : XboxDetailMutedText,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                });
                var subLine = item.Unlocked
                    ? (item.UnlockedAt is { } at ? $"已于 {FormatShortCalendarDate(at)} 解锁" : (string.IsNullOrWhiteSpace(item.Description) ? "已解锁" : item.Description))
                    : (item.Hidden && string.IsNullOrWhiteSpace(item.Description) ? "隐藏成就" : item.Description);
                if (!string.IsNullOrWhiteSpace(subLine))
                {
                    textStack.Children.Add(new TextBlock
                    {
                        Text = subLine,
                        FontSize = 10.5,
                        Foreground = XboxDetailMutedText,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 1
                    });
                }
                Grid.SetColumn(textStack, 1);
                row.Children.Add(textStack);
                panel.Children.Add(row);
            }
            activate = () => ShowTrophySummaryDialog(game, ach);
        }
        else
        {
            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            badgeRow.Children.Add(CreateXboxMetaPill(mem.MilestoneTitle, accent: true));
            badgeRow.Children.Add(new TextBlock
            {
                Text = $"累计 {mem.PlayCount} 次启动 · {mem.ActiveDays} 天活跃",
                FontSize = 12,
                Foreground = XboxDetailMutedText,
                VerticalAlignment = VerticalAlignment.Center
            });
            panel.Children.Add(badgeRow);
            panel.Children.Add(BuildMini7DayActivityStrip(mem.Recent7Days));

            var timelineText = mem.FirstPlayedAt is { } first
                ? $"初遇于 {FormatShortCalendarDate(first)} · 相伴 {Math.Max(1, mem.CompanionDays)} 天"
                : "开始第一场冒险，点亮你的游戏回忆足迹";
            panel.Children.Add(new TextBlock
            {
                Text = timelineText,
                FontSize = 11.5,
                Foreground = XboxDetailSoftText,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            });
            activate = () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem);
        }

        outer.Children.Add(panel);
        return RegisterCustomDetailCard(outer, activate, 8, XboxDetailCardBg, XboxDetailGreenBorder);
    }

    private Button BuildXboxNewsPreviewCard(GameLibraryEntry game)
    {
        var panel = new StackPanel { Spacing = 10, Padding = new Thickness(20, 16, 20, 16) };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new FontIcon { Glyph = "\uE8A1", FontSize = 14, Foreground = XboxDetailGreenText });
        titleRow.Children.Add(new TextBlock { Text = "官方动态与资讯", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
        header.Children.Add(titleRow);
        var hint = new TextBlock { Text = "更多动态 ›", FontSize = 12, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(hint, 1);
        header.Children.Add(hint);
        panel.Children.Add(header);

        Action activate;
        if (!_customDetailNewsLoaded)
        {
            var loadingRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) };
            loadingRow.Children.Add(new Border
            {
                Width = 38, Height = 38, CornerRadius = new CornerRadius(8),
                Background = XboxDetailGreenSoftBg, BorderBrush = XboxDetailGreenBorder, BorderThickness = new Thickness(1),
                Child = new FontIcon { Glyph = "\uE895", FontSize = 16, Foreground = XboxDetailGreenText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            });
            var txt = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(new TextBlock { Text = "正在同步官方公告与资讯", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = PureWhiteBrush });
            txt.Children.Add(new TextBlock { Text = "获取最新更新日志、活动与社区精选内容…", FontSize = 11.5, Foreground = XboxDetailMutedText });
            loadingRow.Children.Add(txt);
            panel.Children.Add(loadingRow);
            activate = () => SelectCustomDetailTab(2, playSound: true);
        }
        else if (_customDetailNews is { Count: > 0 } newsList)
        {
            var top = newsList[0];
            var dateStr = GameLibraryNewsService.FormatRelativeDate(top.PublishedAt);
            var token = _customDetailCts?.Token ?? CancellationToken.None;
            Task<BitmapImage?>? loading = top.ImageUri is { } u ? LoadNewsImageAsync(u, token) : null;

            var itemGrid = new Grid { ColumnSpacing = 12 };
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var thumbBox = new Grid
            {
                Width = 96, Height = 72,
                CornerRadius = new CornerRadius(6),
                Background = XboxDetailSubCardBg,
                VerticalAlignment = VerticalAlignment.Top
            };
            if (_customDetailHeroBmp is not null)
                thumbBox.Children.Add(new Image { Source = _customDetailHeroBmp, Stretch = Stretch.UniformToFill, Opacity = 0.35 });
            var thumbImg = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            thumbBox.Children.Add(thumbImg);
            if (loading is not null) _ = ShowNewsImageAsync(thumbImg, loading);
            itemGrid.Children.Add(thumbBox);

            var textCol = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            textCol.Children.Add(new TextBlock
            {
                Text = $"{top.Source}  ·  {dateStr}",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = XboxDetailGreenText
            });
            textCol.Children.Add(new TextBlock
            {
                Text = top.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PureWhiteBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(top.Summary))
            {
                textCol.Children.Add(new TextBlock
                {
                    Text = top.Summary,
                    FontSize = 11.5,
                    Foreground = XboxDetailMutedText,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetColumn(textCol, 1);
            itemGrid.Children.Add(textCol);
            panel.Children.Add(itemGrid);

            if (newsList.Count > 1)
            {
                var second = newsList[1];
                panel.Children.Add(new Border { Height = 1, Background = XboxDetailIdleBorder, Margin = new Thickness(0, 2, 0, 0) });
                var subRow = new Grid { ColumnSpacing = 8 };
                subRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                subRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                subRow.Children.Add(new TextBlock
                {
                    Text = second.Title,
                    FontSize = 12,
                    Foreground = XboxDetailSoftText,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                });
                var subDate = new TextBlock
                {
                    Text = GameLibraryNewsService.FormatRelativeDate(second.PublishedAt),
                    FontSize = 11,
                    Foreground = XboxDetailMutedText
                };
                Grid.SetColumn(subDate, 1);
                subRow.Children.Add(subDate);
                panel.Children.Add(subRow);
            }

            activate = () => _ = OpenNewsItemAsync(top, loading, token);
        }
        else
        {
            var emptyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) };
            emptyRow.Children.Add(new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(8),
                Background = XboxDetailSubCardBg, BorderBrush = XboxDetailIdleBorder, BorderThickness = new Thickness(1),
                Child = new FontIcon { Glyph = "\uE8A1", FontSize = 18, Foreground = XboxDetailMutedText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            });
            var txt = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(new TextBlock { Text = "暂未检索到近期官方公告", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = PureWhiteBrush });
            txt.Children.Add(new TextBlock { Text = "按 A 切换至「官方动态」标签并尝试刷新资讯", FontSize = 11.5, Foreground = XboxDetailGreenText });
            emptyRow.Children.Add(txt);
            panel.Children.Add(emptyRow);
            activate = () => SelectCustomDetailTab(2, playSound: true);
        }

        return RegisterCustomDetailCard(panel, activate, 8, XboxDetailCardBg, XboxDetailIdleBorder);
    }

    private Button BuildXboxMediaPreviewCard(GameLibraryEntry game)
    {
        var root = new Grid { Height = 176, CornerRadius = new CornerRadius(7) };
        var art = _customDetailHeroBmp ?? _customDetailCoverBmp;
        if (art is not null)
        {
            root.Children.Add(new Image { Source = art, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        else
        {
            root.Children.Add(new FontIcon { Glyph = "\uEB9F", FontSize = 36, Foreground = XboxDetailMutedText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        root.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x28, 0x0A, 0x0E, 0x12) },
                    new GradientStop { Offset = 0.50, Color = Color.FromArgb(0x64, 0x0A, 0x0E, 0x12) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xEC, 0x0A, 0x0E, 0x12) }
                }
            }
        });

        var shotCount = _customDetailScreenshots?.Count ?? 0;
        // 右上角媒体统计徽标
        var badgeHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 12, 0),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 3, 9, 3),
            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x0C, 0x11, 0x16)),
            BorderBrush = XboxDetailGreenBorder,
            BorderThickness = new Thickness(0.9),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uEB9F", FontSize = 11, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock
                    {
                        Text = shotCount > 0 ? $"{shotCount} 张截图" : "高清壁纸",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = PureWhiteBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        root.Children.Add(badgeHost);

        var bottomGrid = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 12, 14, 14), ColumnSpacing = 10 };
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var caption = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Bottom };
        caption.Children.Add(new TextBlock { Text = "壁纸与精彩截图", FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
        caption.Children.Add(new TextBlock
        {
            Text = shotCount > 0 ? $"已收录 {shotCount} 份精彩瞬间 · 按 A 浏览画廊" : "按 A 查看官方高清壁纸预览",
            FontSize = 11.5,
            Foreground = XboxDetailSoftText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });
        bottomGrid.Children.Add(caption);

        if (_customDetailScreenshots is { Count: > 0 } shots)
        {
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Bottom };
            foreach (var s in shots.Take(3))
            {
                var mini = new Grid
                {
                    Width = 44, Height = 30,
                    CornerRadius = new CornerRadius(4),
                    Background = XboxDetailSubCardBg
                };
                if (!s.IsVideo && !string.IsNullOrWhiteSpace(s.ThumbnailPath))
                {
                    var bmp = GameLibraryMediaCache.GetOrCreateBitmap(s.ThumbnailPath, decodePixelWidth: 160);
                    if (bmp is not null)
                        mini.Children.Add(new Image { Source = bmp, Stretch = Stretch.UniformToFill });
                }
                else
                {
                    mini.Children.Add(new FontIcon { Glyph = s.IsVideo ? "\uE714" : "\uEB9F", FontSize = 12, Foreground = XboxDetailSoftText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                }
                mini.Children.Add(new Border { CornerRadius = new CornerRadius(4), BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(0.8), IsHitTestVisible = false });
                strip.Children.Add(mini);
            }
            Grid.SetColumn(strip, 1);
            bottomGrid.Children.Add(strip);
        }

        root.Children.Add(bottomGrid);

        return RegisterCustomDetailCard(root,
            () => { if (shotCount > 0) SelectCustomDetailTab(3, playSound: true); else PreviewImagePath(game.HeroPath ?? game.CoverPath, game.DisplayName); },
            8, XboxDetailCardBg, XboxDetailIdleBorder);
    }

    private Button BuildXboxMemoryShowcaseCard(GameLibraryEntry game)
    {
        var mem = _customDetailMemory ?? GameLibraryPlatformDataService.BuildGameMemories(game);
        var outer = new Grid();
        outer.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0.4),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x28, 0x2E, 0xD8, 0x52) },
                    new GradientStop { Offset = 0.45, Color = Color.FromArgb(0x0E, 0x16, 0x38, 0x48) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x15, 0x1A, 0x1F) }
                }
            }
        });

        var content = new Grid { Padding = new Thickness(20, 15, 20, 15), ColumnSpacing = 18 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });

        // 左列：里程碑勋章 + 首次/最近游玩回忆
        var leftStack = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(7),
            Background = XboxDetailGreenSoftBg, BorderBrush = XboxDetailGreenBorder, BorderThickness = new Thickness(1),
            Child = new FontIcon { Glyph = "\uE734", FontSize = 13, Foreground = XboxDetailGreenText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        titleRow.Children.Add(new TextBlock { Text = "游戏回忆与足迹", FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush, VerticalAlignment = VerticalAlignment.Center });
        leftStack.Children.Add(titleRow);
        leftStack.Children.Add(new TextBlock { Text = mem.MilestoneTitle, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = XboxDetailGreenText });
        var dateNote = mem.FirstPlayedAt is { } first
            ? $"初遇 {FormatShortCalendarDate(first)} · 活跃 {mem.ActiveDays} 天"
            : "开启游戏即可记录你的专属足迹";
        leftStack.Children.Add(new TextBlock { Text = dateNote, FontSize = 11.5, Foreground = XboxDetailMutedText, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        content.Children.Add(leftStack);

        // 中列：4 项核心回忆指标
        var kpiHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
        kpiHost.Children.Add(BuildKpiSummaryStrip(mem, isSwitch: false));
        Grid.SetColumn(kpiHost, 1);
        content.Children.Add(kpiHost);

        // 右列：近 7 天活跃柱状图
        var chartStack = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        var chartHdr = new Grid();
        chartHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chartHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chartHdr.Children.Add(new TextBlock { Text = "近 7 天游玩节律", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = XboxDetailMutedText });
        var chartMore = new TextBlock { Text = "完整回忆 ›", FontSize = 11.5, Foreground = XboxDetailGreenText };
        Grid.SetColumn(chartMore, 1);
        chartHdr.Children.Add(chartMore);
        chartStack.Children.Add(chartHdr);
        chartStack.Children.Add(BuildMini7DayActivityStrip(mem.Recent7Days));
        Grid.SetColumn(chartStack, 2);
        content.Children.Add(chartStack);

        outer.Children.Add(content);
        return RegisterCustomDetailCard(outer, () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem), 8, XboxDetailCardBg, XboxDetailGreenBorder);
    }

    private UIElement BuildXboxAchievementsTab(GameLibraryEntry game)
    {
        _customDetailContentColumns = 2;
        var stack = new StackPanel { Spacing = 14 };
        var mem = _customDetailMemory ?? GameLibraryPlatformDataService.BuildGameMemories(game);
        var hasAch = _customDetailAchievements is { TotalCount: > 0 };

        // 顶部双联总览卡：[0] 游戏回忆足迹 + [1] 成就进度 / 游玩里程碑总览
        var topGrid = new Grid { ColumnSpacing = 14 };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var memPanel = new StackPanel { Spacing = 10, Padding = new Thickness(18, 15, 18, 15) };
        var memHdr = new Grid();
        memHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        memHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        memHdr.Children.Add(new TextBlock { Text = $"游戏回忆 · {mem.MilestoneTitle}", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
        var memHint = new TextBlock { Text = "完整回忆 ›", FontSize = 12, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(memHint, 1);
        memHdr.Children.Add(memHint);
        memPanel.Children.Add(memHdr);
        memPanel.Children.Add(BuildKpiSummaryStrip(mem, isSwitch: false));
        memPanel.Children.Add(BuildMini7DayActivityStrip(mem.Recent7Days));
        var memBtn = RegisterCustomDetailCard(memPanel, () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem), 8, XboxDetailCardBg, XboxDetailGreenBorder);
        Grid.SetColumn(memBtn, 0);
        topGrid.Children.Add(memBtn);

        if (hasAch && _customDetailAchievements is { } ach)
        {
            var banner = new StackPanel { Spacing = 10, Padding = new Thickness(18, 15, 18, 15) };
            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.Children.Add(new TextBlock { Text = $"{ach.PlatformName} 成就总览", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
            var openAll = new TextBlock { Text = "完整成就 ›", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(openAll, 1);
            topRow.Children.Add(openAll);
            banner.Children.Add(topRow);

            var pctRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
            pctRow.Children.Add(new TextBlock { Text = $"{Math.Round(ach.ProgressPercent):0}%", FontSize = 28, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
            pctRow.Children.Add(new TextBlock { Text = $"已解锁 {ach.UnlockedCount} / {ach.TotalCount} 项成就", FontSize = 13, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) });
            banner.Children.Add(pctRow);
            banner.Children.Add(BuildXboxGreenProgressBar(ach.ProgressPercent));
            var remain = Math.Max(0, ach.TotalCount - ach.UnlockedCount);
            banner.Children.Add(new TextBlock
            {
                Text = remain == 0 ? "恭喜！已达成全成就完美通关！" : $"距离全成就还差 {remain} 项，继续探索吧！",
                FontSize = 12,
                Foreground = XboxDetailMutedText
            });
            var achBtn = RegisterCustomDetailCard(banner, () => ShowTrophySummaryDialog(game, ach), 8, XboxDetailCardBg, XboxDetailGreenBorder);
            Grid.SetColumn(achBtn, 1);
            topGrid.Children.Add(achBtn);
            stack.Children.Add(topGrid);

            // 成就双列卡片网格
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var displayItems = ach.Items.OrderByDescending(i => i.Unlocked).ThenByDescending(i => i.UnlockedAt ?? DateTimeOffset.MinValue).Take(16).ToList();
            for (var i = 0; i < displayItems.Count; i++)
            {
                var rowIdx = i / 2;
                if (grid.RowDefinitions.Count <= rowIdx)
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var item = displayItems[i];
                var itemGrid = new Grid { Padding = new Thickness(14, 12, 14, 12), ColumnSpacing = 12 };
                itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var iconBox = CreateAchievementIconTile(item, size: 42, cornerRadius: 7, isSwitch: false);
                itemGrid.Children.Add(iconBox);

                var meta = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                meta.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = item.Unlocked ? PureWhiteBrush : XboxDetailSoftText,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                });
                var sub = item.Unlocked
                    ? (item.UnlockedAt is { } at ? $"已于 {FormatShortCalendarDate(at)} 解锁" : (string.IsNullOrWhiteSpace(item.Description) ? "已解锁" : item.Description))
                    : (item.Hidden && string.IsNullOrWhiteSpace(item.Description) ? "隐藏成就" : item.Description);
                meta.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(sub) ? (item.Unlocked ? "已解锁" : "未解锁") : sub,
                    FontSize = 11.5,
                    Foreground = XboxDetailMutedText,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                });
                Grid.SetColumn(meta, 1);
                itemGrid.Children.Add(meta);

                var btn = RegisterCustomDetailCard(itemGrid, () => ShowTrophySummaryDialog(game, ach), 6, XboxDetailCardBg, item.Unlocked ? XboxDetailGreenBorder : XboxDetailIdleBorder);
                Grid.SetRow(btn, rowIdx);
                Grid.SetColumn(btn, i % 2);
                grid.Children.Add(btn);
            }
            stack.Children.Add(grid);
        }
        else
        {
            var milestones = BuildLocalPlayMilestones(game, mem);
            var unlockedMilestones = milestones.Count(m => m.Unlocked);
            var pct = milestones.Count > 0 ? unlockedMilestones * 100.0 / milestones.Count : 0;

            var summaryPanel = new StackPanel { Spacing = 10, Padding = new Thickness(18, 15, 18, 15) };
            summaryPanel.Children.Add(new TextBlock { Text = "游玩里程碑勋章", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
            var pctRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
            pctRow.Children.Add(new TextBlock { Text = $"{unlockedMilestones}/{milestones.Count}", FontSize = 28, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
            pctRow.Children.Add(new TextBlock { Text = $"已点亮 · {Math.Round(pct):0}%", FontSize = 13, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) });
            summaryPanel.Children.Add(pctRow);
            summaryPanel.Children.Add(BuildXboxGreenProgressBar(pct));
            var timeline = mem.FirstPlayedAt is { } first
                ? $"初遇时间：{FormatShortCalendarDate(first)}  ·  近两周游玩 {GameLibraryPlatformDataService.FormatPlaytime(mem.RecentTwoWeeksSeconds)}"
                : "游玩本地游戏也会自动记录时长、里程碑与精彩截图";
            summaryPanel.Children.Add(new TextBlock { Text = timeline, FontSize = 12, Foreground = XboxDetailMutedText, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
            var summaryBtn = RegisterCustomDetailCard(summaryPanel, () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem), 8, XboxDetailCardBg, XboxDetailGreenBorder);
            Grid.SetColumn(summaryBtn, 1);
            topGrid.Children.Add(summaryBtn);
            stack.Children.Add(topGrid);

            stack.Children.Add(BuildMilestoneCardsGrid(game, mem, milestones, isSwitch: false));
        }

        return stack;
    }

    private UIElement BuildXboxNewsTab(GameLibraryEntry game)
    {
        if (!_customDetailNewsLoaded)
        {
            _customDetailContentColumns = 1;
            var loading = new StackPanel { Spacing = 8, Padding = new Thickness(22, 20, 22, 20) };
            loading.Children.Add(new TextBlock { Text = "正在获取官方公告与中文游戏新闻…", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = PureWhiteBrush });
            loading.Children.Add(new TextBlock { Text = "同步完成后会自动刷新展示。", FontSize = 12.5, Foreground = XboxDetailMutedText });
            return RegisterCustomDetailCard(loading, () => ShowToast("正在同步官方动态，请稍候…"), 8, XboxDetailCardBg, XboxDetailIdleBorder);
        }

        if (_customDetailNews is not { Count: > 0 } items)
        {
            _customDetailContentColumns = 1;
            var empty = new StackPanel { Spacing = 8, Padding = new Thickness(22, 20, 22, 20) };
            empty.Children.Add(new TextBlock { Text = "暂未找到相关官方动态", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = PureWhiteBrush });
            empty.Children.Add(new TextBlock { Text = "按 A 立即重新检索该游戏的最新资讯。", FontSize = 12.5, Foreground = XboxDetailGreenText });
            return RegisterCustomDetailCard(empty, () =>
            {
                GameLibraryNewsService.Invalidate(game.Id);
                _customDetailNewsLoaded = false;
                RenderCustomDetailForGame(game, forceReload: true);
            }, 8, XboxDetailCardBg, XboxDetailIdleBorder);
        }

        _customDetailContentColumns = 2;
        var grid = new Grid { ColumnSpacing = 14, RowSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var token = _customDetailCts?.Token ?? CancellationToken.None;
        for (var i = 0; i < items.Count; i++)
        {
            var rowIdx = i / 2;
            if (grid.RowDefinitions.Count <= rowIdx)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var news = items[i];
            var card = new Grid
            {
                CornerRadius = new CornerRadius(7),
                RowDefinitions = { new RowDefinition { Height = new GridLength(136) }, new RowDefinition { Height = GridLength.Auto } }
            };

            var imgHost = new Grid { CornerRadius = new CornerRadius(7, 7, 0, 0), Background = XboxDetailSubCardBg };
            var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (_customDetailHeroBmp is not null)
                imgHost.Children.Add(new Image { Source = _customDetailHeroBmp, Stretch = Stretch.UniformToFill, Opacity = 0.28 });
            imgHost.Children.Add(img);
            Task<BitmapImage?>? loading = news.ImageUri is { } uri ? LoadNewsImageAsync(uri, token) : null;
            if (loading is not null) _ = ShowNewsImageAsync(img, loading);
            card.Children.Add(imgHost);

            var body = new StackPanel { Spacing = 6, Padding = new Thickness(16, 12, 16, 14) };
            body.Children.Add(new TextBlock
            {
                Text = $"{news.Source}  ·  {GameLibraryNewsService.FormatRelativeDate(news.PublishedAt)}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = XboxDetailGreenText
            });
            body.Children.Add(new TextBlock
            {
                Text = news.Title,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = PureWhiteBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(news.Summary))
            {
                body.Children.Add(new TextBlock
                {
                    Text = news.Summary,
                    FontSize = 12,
                    Foreground = XboxDetailMutedText,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetRow(body, 1);
            card.Children.Add(body);

            var capturedNews = news;
            var capturedLoading = loading;
            var btn = RegisterCustomDetailCard(card, () => _ = OpenNewsItemAsync(capturedNews, capturedLoading, token), 8, XboxDetailCardBg, XboxDetailIdleBorder);
            Grid.SetRow(btn, rowIdx);
            Grid.SetColumn(btn, i % 2);
            grid.Children.Add(btn);
        }

        return grid;
    }

    private UIElement BuildXboxMediaTab(GameLibraryEntry game) => BuildMediaGrid(game, isSwitch: false);

    // ==================== SWITCH GAME INFO TABS ====================

    private UIElement BuildSwitchOverviewTab(GameLibraryEntry game)
    {
        _customDetailContentColumns = 2;
        var light = IsSwitchLightSurfaceActive;
        var innerBg = light ? SwitchLightInnerCardBg : SwitchDarkInnerCardBg;
        var border = SwitchBorderBrush;
        var playtime = GameLibraryPlatformDataService.GetPlaytime(game);
        var mem = _customDetailMemory ?? GameLibraryPlatformDataService.BuildGameMemories(game);
        var hasAch = _customDetailAchievements is { TotalCount: > 0 };
        var shotCount = _customDetailScreenshots?.Count ?? 0;

        var stack = new StackPanel { Spacing = 14 };

        // 第一排双列：[0] 16:9 宣传图卡 + [1] 成就与游玩回忆速览卡
        var topRow = new Grid { ColumnSpacing = 12 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.18, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

        var heroCard = new Grid { MinHeight = 196, CornerRadius = new CornerRadius(13) };
        var art = _customDetailHeroBmp ?? _customDetailCoverBmp;
        if (art is not null)
            heroCard.Children.Add(new Image { Source = art, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        else
            heroCard.Children.Add(new FontIcon { Glyph = "\uEB9F", FontSize = 36, Foreground = SwitchSecondaryInkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });

        heroCard.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.25),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x18, 0x0A, 0x0E, 0x16) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xD8, 0x0A, 0x0E, 0x16) }
                }
            }
        });
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre))
        {
            heroCard.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12, 12, 0, 0),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 3, 9, 3),
                Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x0E, 0x14, 0x20)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0.8),
                Child = new TextBlock { Text = game.Metadata.Genre, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = PureWhiteBrush }
            });
        }
        var heroLabel = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(15, 0, 15, 12), Spacing = 2 };
        heroLabel.Children.Add(new TextBlock { Text = game.DisplayName, FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
        heroLabel.Children.Add(new TextBlock
        {
            Text = shotCount > 0 ? $"官方宣传图 · 相册已收录 {shotCount} 份瞬间" : "官方宣传图 · 按 A 查看高清预览",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromArgb(0xD8, 0xEC, 0xF4, 0xFF))
        });
        heroCard.Children.Add(heroLabel);
        var heroBtn = RegisterCustomDetailCard(heroCard, () => PreviewImagePath(game.HeroPath ?? game.CoverPath, game.DisplayName), 14, innerBg, border);
        Grid.SetColumn(heroBtn, 0);
        topRow.Children.Add(heroBtn);

        // [1] 成就 / 游戏回忆速览卡
        var summaryPanel = new StackPanel { Spacing = 9, Padding = new Thickness(16, 14, 16, 14) };
        var sumHdr = new Grid();
        sumHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sumHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sumTitleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        sumTitleRow.Children.Add(new Border { Width = 3.5, Height = 14, CornerRadius = new CornerRadius(1.75), Background = SwitchTitleAccentBrush });
        sumTitleRow.Children.Add(new TextBlock { Text = hasAch ? "成就进度" : "游戏回忆", FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
        sumHdr.Children.Add(sumTitleRow);
        var sumMore = new TextBlock { Text = hasAch ? "全部 ›" : "记录 ›", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sumMore, 1);
        sumHdr.Children.Add(sumMore);
        summaryPanel.Children.Add(sumHdr);

        Action sumActivate;
        if (hasAch && _customDetailAchievements is { } achSum)
        {
            var statRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom };
            statRow.Children.Add(new TextBlock { Text = $"{achSum.UnlockedCount}/{achSum.TotalCount}", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
            statRow.Children.Add(new TextBlock { Text = $"{Math.Round(achSum.ProgressPercent):0}% 已解锁", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
            summaryPanel.Children.Add(statRow);
            summaryPanel.Children.Add(BuildSwitchProgressBar(achSum.ProgressPercent, border));

            var topItems = achSum.Items.OrderByDescending(i => i.Unlocked).ThenByDescending(i => i.UnlockedAt ?? DateTimeOffset.MinValue).Take(2);
            foreach (var item in topItems)
            {
                var r = new Grid { ColumnSpacing = 9 };
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                r.Children.Add(CreateAchievementIconTile(item, size: 30, cornerRadius: 7, isSwitch: true));
                var ts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                ts.Children.Add(new TextBlock { Text = item.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = item.Unlocked ? SwitchPrimaryInkBrush : SwitchSecondaryInkBrush, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
                ts.Children.Add(new TextBlock
                {
                    Text = item.Unlocked ? (item.UnlockedAt is { } at ? $"解锁于 {FormatShortCalendarDate(at)}" : "已解锁") : "待解锁",
                    FontSize = 10.5,
                    Foreground = SwitchSecondaryInkBrush,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(ts, 1);
                r.Children.Add(ts);
                summaryPanel.Children.Add(r);
            }
            sumActivate = () => ShowTrophySummaryDialog(game, achSum);
        }
        else
        {
            var mileRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
            mileRow.Children.Add(CreateSwitchTagPill(mem.MilestoneTitle, tinted: true));
            mileRow.Children.Add(new TextBlock { Text = $"{mem.ActiveDays} 天活跃", FontSize = 11.5, Foreground = SwitchSecondaryInkBrush, VerticalAlignment = VerticalAlignment.Center });
            summaryPanel.Children.Add(mileRow);
            summaryPanel.Children.Add(BuildMini7DayActivityStrip(mem.Recent7Days));
            summaryPanel.Children.Add(new TextBlock
            {
                Text = mem.FirstPlayedAt is { } f ? $"初遇 {FormatShortCalendarDate(f)} · 相伴 {Math.Max(1, mem.CompanionDays)} 天" : "开启游戏记录你的专属回忆",
                FontSize = 11.5,
                Foreground = SwitchSecondaryInkBrush,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            sumActivate = () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem);
        }
        var sumBtn = RegisterCustomDetailCard(summaryPanel, sumActivate, 14, innerBg, border);
        Grid.SetColumn(sumBtn, 1);
        topRow.Children.Add(sumBtn);
        stack.Children.Add(topRow);

        // 中部四联带图标规格条（纯展示）
        var specGrid = new Grid { ColumnSpacing = 10 };
        for (var c = 0; c < 4; c++)
            specGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var ptText = playtime.TotalSeconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(playtime.TotalSeconds) : "0 分钟";
        var lastText = game.LastLaunched is { } dt ? FormatRelativeTime(dt) : "尚未开启";
        var launchText = $"{mem.PlayCount} 次";
        var fourthLabel = hasAch ? "成就完成度" : "安装容量";
        var fourthGlyph = hasAch ? "\uE734" : "\uEDA2";
        var fourthVal = hasAch && _customDetailAchievements is { } achSpec
            ? $"{achSpec.UnlockedCount}/{achSpec.TotalCount} ({Math.Round(achSpec.ProgressPercent):0}%)"
            : (_customDetailInstallSizeBytes is > 0 ? GameLibraryPlatformDataService.FormatFileSize(_customDetailInstallSizeBytes.Value) : "--");

        var c0 = CreateSwitchSpecCell("\uE823", "游玩时间", ptText, innerBg, border);
        var c1 = CreateSwitchSpecCell("\uE81C", "上次游玩", lastText, innerBg, border);
        var c2 = CreateSwitchSpecCell("\uE768", "启动次数", launchText, innerBg, border);
        var c3 = CreateSwitchSpecCell(fourthGlyph, fourthLabel, fourthVal, innerBg, border);
        Grid.SetColumn(c0, 0); Grid.SetColumn(c1, 1); Grid.SetColumn(c2, 2); Grid.SetColumn(c3, 3);
        specGrid.Children.Add(c0); specGrid.Children.Add(c1); specGrid.Children.Add(c2); specGrid.Children.Add(c3);
        stack.Children.Add(specGrid);

        // 第二排双列：[2] 游戏介绍与详情卡 + [3] 游戏回忆与动态/相册速览卡
        var bottomRow = new Grid { ColumnSpacing = 12 };
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.18, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

        var about = new StackPanel { Spacing = 10, Padding = new Thickness(18, 15, 18, 15) };
        var hdr = new Grid();
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var aboutTitle = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        aboutTitle.Children.Add(new Border { Width = 3.5, Height = 14, CornerRadius = new CornerRadius(1.75), Background = SwitchRedAccentBrush });
        aboutTitle.Children.Add(new TextBlock { Text = "游戏介绍", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
        hdr.Children.Add(aboutTitle);
        var more = new TextBlock { Text = "完整资料 ›", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(more, 1);
        hdr.Children.Add(more);
        about.Children.Add(hdr);

        var tagRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) tagRow.Children.Add(CreateSwitchTagPill(game.Metadata.Genre, tinted: true));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) tagRow.Children.Add(CreateSwitchTagPill(game.Metadata.Year, tinted: false));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.ControllerSupport)) tagRow.Children.Add(CreateSwitchTagPill(game.Metadata.ControllerSupport, tinted: false));
        if (tagRow.Children.Count > 0) about.Children.Add(tagRow);

        about.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(game.Description)
                ? game.Description.Trim()
                : "暂未收录游戏简介，点击查看完整信息或在左侧「游戏管理」中匹配官方资料。",
            FontSize = 13,
            LineHeight = 20,
            Foreground = SwitchPrimaryInkBrush,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 4,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var swMetaStrip = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        swMetaStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        swMetaStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var swDev = CreateDetailMiniCell("\uE716", "开发商", !string.IsNullOrWhiteSpace(game.Metadata?.Developer) ? game.Metadata.Developer : "本地收录", isSwitch: true);
        var swPlat = CreateDetailMiniCell("\uE7FC", "所属平台", string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : game.Platform, isSwitch: true);
        Grid.SetColumn(swDev, 0); Grid.SetColumn(swPlat, 1);
        swMetaStrip.Children.Add(swDev); swMetaStrip.Children.Add(swPlat);
        about.Children.Add(swMetaStrip);

        var aboutBtn = RegisterCustomDetailCard(about, () => ShowGameAboutDialog(game, _customDetailCoverBmp), 14, innerBg, border);
        Grid.SetColumn(aboutBtn, 0);
        bottomRow.Children.Add(aboutBtn);

        // [3] 游戏回忆与最新动态 / 精彩瞬间卡
        var rightCard = new StackPanel { Spacing = 10, Padding = new Thickness(16, 15, 16, 15) };
        var rHdr = new Grid();
        rHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rTitleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        rTitleRow.Children.Add(new Border { Width = 3.5, Height = 14, CornerRadius = new CornerRadius(1.75), Background = SwitchTitleAccentBrush });
        rTitleRow.Children.Add(new TextBlock { Text = hasAch ? "游戏回忆与足迹" : "最新资讯与相册", FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
        rHdr.Children.Add(rTitleRow);
        var rMore = new TextBlock { Text = hasAch ? "详细记录 ›" : "查看更多 ›", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(rMore, 1);
        rHdr.Children.Add(rMore);
        rightCard.Children.Add(rHdr);

        Action rightActivate;
        if (hasAch)
        {
            var mileLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            mileLine.Children.Add(CreateSwitchTagPill(mem.MilestoneTitle, tinted: true));
            mileLine.Children.Add(new TextBlock
            {
                Text = mem.LongestSessionSeconds >= 60 ? $"最长单次 {GameLibraryPlatformDataService.FormatPlaytime(mem.LongestSessionSeconds)}" : $"活跃 {mem.ActiveDays} 天",
                FontSize = 11.5,
                Foreground = SwitchSecondaryInkBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            rightCard.Children.Add(mileLine);
            rightCard.Children.Add(BuildMini7DayActivityStrip(mem.Recent7Days));
            rightCard.Children.Add(new TextBlock
            {
                Text = mem.FirstPlayedAt is { } first ? $"初次游玩 {FormatShortCalendarDate(first)} · 相伴 {Math.Max(1, mem.CompanionDays)} 天" : "开启冒险，记录每一次精彩游玩",
                FontSize = 11.5,
                Foreground = SwitchSecondaryInkBrush,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            rightActivate = () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem);
        }
        else if (_customDetailNews is { Count: > 0 } swNews)
        {
            var top = swNews[0];
            rightCard.Children.Add(new TextBlock
            {
                Text = $"{top.Source}  ·  {GameLibraryNewsService.FormatRelativeDate(top.PublishedAt)}",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = SwitchTitleAccentBrush
            });
            rightCard.Children.Add(new TextBlock
            {
                Text = top.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                Foreground = SwitchPrimaryInkBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(top.Summary))
            {
                rightCard.Children.Add(new TextBlock
                {
                    Text = top.Summary,
                    FontSize = 11.5,
                    Foreground = SwitchSecondaryInkBrush,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            rightActivate = () => SelectCustomDetailTab(2, playSound: true);
        }
        else
        {
            var milestones = BuildLocalPlayMilestones(game, mem);
            var unlockedCnt = milestones.Count(m => m.Unlocked);
            rightCard.Children.Add(new TextBlock
            {
                Text = $"已点亮 {unlockedCnt} / {milestones.Count} 枚游玩里程碑",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = SwitchPrimaryInkBrush
            });
            rightCard.Children.Add(BuildSwitchProgressBar(milestones.Count > 0 ? unlockedCnt * 100.0 / milestones.Count : 0, border));
            rightCard.Children.Add(new TextBlock
            {
                Text = shotCount > 0 ? $"相册已收录 {shotCount} 份截图与录屏，按 A 浏览记录与里程碑" : "按 A 查看完整游戏记录、里程碑勋章与相册",
                FontSize = 11.5,
                Foreground = SwitchSecondaryInkBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2
            });
            rightActivate = () => SelectCustomDetailTab(1, playSound: true);
        }

        var rightBtn = RegisterCustomDetailCard(rightCard, rightActivate, 14, innerBg, border);
        Grid.SetColumn(rightBtn, 1);
        bottomRow.Children.Add(rightBtn);
        stack.Children.Add(bottomRow);

        return stack;
    }

    private UIElement BuildSwitchProgressTab(GameLibraryEntry game)
    {
        _customDetailContentColumns = 2;
        var light = IsSwitchLightSurfaceActive;
        var innerBg = light ? SwitchLightInnerCardBg : SwitchDarkInnerCardBg;
        var border = SwitchBorderBrush;
        var stack = new StackPanel { Spacing = 14 };
        var mem = _customDetailMemory ?? GameLibraryPlatformDataService.BuildGameMemories(game);
        var hasAch = _customDetailAchievements is { TotalCount: > 0 };

        // 顶部双列：[0] 游玩记录与回忆 + [1] 成就进度 / 里程碑总览
        var topRow = new Grid { ColumnSpacing = 12 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var actCard = new StackPanel { Spacing = 11, Padding = new Thickness(16, 15, 16, 15) };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new TextBlock { Text = $"游戏回忆 · {mem.MilestoneTitle}", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
        var more = new TextBlock { Text = "回忆详情 ›", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(more, 1);
        top.Children.Add(more);
        actCard.Children.Add(top);
        actCard.Children.Add(BuildKpiSummaryStrip(mem, isSwitch: true));
        actCard.Children.Add(BuildMini7DayActivityStrip(mem.Recent7Days));
        var actBtn = RegisterCustomDetailCard(actCard, () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem), 14, innerBg, border);
        Grid.SetColumn(actBtn, 0);
        topRow.Children.Add(actBtn);

        if (hasAch && _customDetailAchievements is { } ach)
        {
            var achSummary = new StackPanel { Spacing = 10, Padding = new Thickness(16, 15, 16, 15) };
            var ah = new Grid();
            ah.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ah.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ah.Children.Add(new TextBlock { Text = $"{ach.PlatformName} 成就总览", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
            var am = new TextBlock { Text = "全部成就 ›", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(am, 1);
            ah.Children.Add(am);
            achSummary.Children.Add(ah);

            var pctRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
            pctRow.Children.Add(new TextBlock { Text = $"{Math.Round(ach.ProgressPercent):0}%", FontSize = 26, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
            pctRow.Children.Add(new TextBlock { Text = $"已解锁 {ach.UnlockedCount} / {ach.TotalCount}", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
            achSummary.Children.Add(pctRow);
            achSummary.Children.Add(BuildSwitchProgressBar(ach.ProgressPercent, border));
            var remain = Math.Max(0, ach.TotalCount - ach.UnlockedCount);
            achSummary.Children.Add(new TextBlock
            {
                Text = remain == 0 ? "太棒了！全部成就均已达成！" : $"还有 {remain} 项成就等待解锁",
                FontSize = 12,
                Foreground = SwitchSecondaryInkBrush
            });
            var achSumBtn = RegisterCustomDetailCard(achSummary, () => ShowTrophySummaryDialog(game, ach), 14, innerBg, border);
            Grid.SetColumn(achSumBtn, 1);
            topRow.Children.Add(achSumBtn);
            stack.Children.Add(topRow);

            // Switch 双列真实图标成就网格
            var achGrid = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
            achGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            achGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var displayItems = ach.Items.OrderByDescending(i => i.Unlocked).ThenByDescending(i => i.UnlockedAt ?? DateTimeOffset.MinValue).Take(12).ToList();
            for (var i = 0; i < displayItems.Count; i++)
            {
                var rowIdx = i / 2;
                if (achGrid.RowDefinitions.Count <= rowIdx)
                    achGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var item = displayItems[i];
                var row = new Grid { Padding = new Thickness(14, 11, 14, 11), ColumnSpacing = 11 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(CreateAchievementIconTile(item, size: 38, cornerRadius: 9, isSwitch: true));
                var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    FontSize = 13,
                    FontWeight = item.Unlocked ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = item.Unlocked ? SwitchPrimaryInkBrush : SwitchSecondaryInkBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                });
                var sub = item.Unlocked
                    ? (item.UnlockedAt is { } at ? $"已于 {FormatShortCalendarDate(at)} 解锁" : (string.IsNullOrWhiteSpace(item.Description) ? "已解锁" : item.Description))
                    : (item.Hidden && string.IsNullOrWhiteSpace(item.Description) ? "隐藏成就" : item.Description);
                textStack.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(sub) ? (item.Unlocked ? "已解锁" : "未解锁") : sub,
                    FontSize = 11,
                    Foreground = SwitchSecondaryInkBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                });
                Grid.SetColumn(textStack, 1);
                row.Children.Add(textStack);
                var btn = RegisterCustomDetailCard(row, () => ShowTrophySummaryDialog(game, ach), 13, innerBg, border);
                Grid.SetRow(btn, rowIdx);
                Grid.SetColumn(btn, i % 2);
                achGrid.Children.Add(btn);
            }
            stack.Children.Add(achGrid);
        }
        else
        {
            var milestones = BuildLocalPlayMilestones(game, mem);
            var unlockedMilestones = milestones.Count(m => m.Unlocked);
            var pct = milestones.Count > 0 ? unlockedMilestones * 100.0 / milestones.Count : 0;

            var mileSummary = new StackPanel { Spacing = 10, Padding = new Thickness(16, 15, 16, 15) };
            mileSummary.Children.Add(new TextBlock { Text = "游玩里程碑勋章", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
            var pctRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
            pctRow.Children.Add(new TextBlock { Text = $"{unlockedMilestones}/{milestones.Count}", FontSize = 26, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
            pctRow.Children.Add(new TextBlock { Text = $"已点亮 · {Math.Round(pct):0}%", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
            mileSummary.Children.Add(pctRow);
            mileSummary.Children.Add(BuildSwitchProgressBar(pct, border));
            var timeline = mem.FirstPlayedAt is { } first
                ? $"初遇 {FormatShortCalendarDate(first)}  ·  近两周 {GameLibraryPlatformDataService.FormatPlaytime(mem.RecentTwoWeeksSeconds)}"
                : "每次启动、收藏与截图都将点亮你的专属里程碑";
            mileSummary.Children.Add(new TextBlock { Text = timeline, FontSize = 11.5, Foreground = SwitchSecondaryInkBrush, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
            var mileSumBtn = RegisterCustomDetailCard(mileSummary, () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem), 14, innerBg, border);
            Grid.SetColumn(mileSumBtn, 1);
            topRow.Children.Add(mileSumBtn);
            stack.Children.Add(topRow);

            stack.Children.Add(BuildMilestoneCardsGrid(game, mem, milestones, isSwitch: true));
        }

        return stack;
    }

    private UIElement BuildSwitchNewsTab(GameLibraryEntry game)
    {
        var light = IsSwitchLightSurfaceActive;
        var innerBg = light ? SwitchLightInnerCardBg : SwitchDarkInnerCardBg;
        var border = SwitchBorderBrush;

        if (!_customDetailNewsLoaded)
        {
            _customDetailContentColumns = 1;
            var loading = new StackPanel { Spacing = 6, Padding = new Thickness(18, 18, 18, 18) };
            loading.Children.Add(new TextBlock { Text = "正在接收最新游戏资讯…", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = SwitchPrimaryInkBrush });
            loading.Children.Add(new TextBlock { Text = "完成后将自动显示官方更新与新闻。", FontSize = 12.5, Foreground = SwitchSecondaryInkBrush });
            return RegisterCustomDetailCard(loading, () => ShowToast("正在接收最新资讯，请稍候…"), 14, innerBg, border);
        }

        if (_customDetailNews is not { Count: > 0 } items)
        {
            _customDetailContentColumns = 1;
            var empty = new StackPanel { Spacing = 6, Padding = new Thickness(18, 18, 18, 18) };
            empty.Children.Add(new TextBlock { Text = "暂未找到相关资讯", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = SwitchPrimaryInkBrush });
            empty.Children.Add(new TextBlock { Text = "按 A 重新获取该游戏的最新消息。", FontSize = 12.5, Foreground = SwitchTitleAccentBrush });
            return RegisterCustomDetailCard(empty, () =>
            {
                GameLibraryNewsService.Invalidate(game.Id);
                _customDetailNewsLoaded = false;
                RenderCustomDetailForGame(game, forceReload: true);
            }, 14, innerBg, border);
        }

        _customDetailContentColumns = 2;
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var token = _customDetailCts?.Token ?? CancellationToken.None;
        for (var i = 0; i < items.Count; i++)
        {
            var rowIdx = i / 2;
            if (grid.RowDefinitions.Count <= rowIdx)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var news = items[i];
            var card = new Grid
            {
                CornerRadius = new CornerRadius(13),
                RowDefinitions = { new RowDefinition { Height = new GridLength(122) }, new RowDefinition { Height = GridLength.Auto } }
            };

            var imgHost = new Grid
            {
                CornerRadius = new CornerRadius(13, 13, 0, 0),
                Background = light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg
            };
            var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (_customDetailHeroBmp is not null)
                imgHost.Children.Add(new Image { Source = _customDetailHeroBmp, Stretch = Stretch.UniformToFill, Opacity = 0.25 });
            imgHost.Children.Add(img);
            Task<BitmapImage?>? loading = news.ImageUri is { } uri ? LoadNewsImageAsync(uri, token) : null;
            if (loading is not null) _ = ShowNewsImageAsync(img, loading);
            card.Children.Add(imgHost);

            var body = new StackPanel { Spacing = 5, Padding = new Thickness(14, 11, 14, 13) };
            body.Children.Add(new TextBlock
            {
                Text = $"{news.Source}  ·  {GameLibraryNewsService.FormatRelativeDate(news.PublishedAt)}",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = SwitchTitleAccentBrush
            });
            body.Children.Add(new TextBlock
            {
                Text = news.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                Foreground = SwitchPrimaryInkBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(news.Summary))
            {
                body.Children.Add(new TextBlock
                {
                    Text = news.Summary,
                    FontSize = 11.5,
                    Foreground = SwitchSecondaryInkBrush,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetRow(body, 1);
            card.Children.Add(body);

            var capturedNews = news;
            var capturedLoading = loading;
            var btn = RegisterCustomDetailCard(card, () => _ = OpenNewsItemAsync(capturedNews, capturedLoading, token), 14, innerBg, border);
            Grid.SetRow(btn, rowIdx);
            Grid.SetColumn(btn, i % 2);
            grid.Children.Add(btn);
        }

        return grid;
    }

    private UIElement BuildSwitchAlbumTab(GameLibraryEntry game) => BuildMediaGrid(game, isSwitch: true);

    // ---- 共享媒体画廊网格（Xbox Captures / Switch 相册） ----

    private UIElement BuildMediaGrid(GameLibraryEntry game, bool isSwitch)
    {
        _customDetailContentColumns = 3;
        var light = isSwitch && IsSwitchLightSurfaceActive;
        var cardBg = isSwitch ? (light ? SwitchLightInnerCardBg : SwitchDarkInnerCardBg) : XboxDetailCardBg;
        var border = isSwitch ? SwitchBorderBrush : XboxDetailIdleBorder;
        var radius = isSwitch ? 14.0 : 8.0;

        var entries = new List<(ImageSource? Thumb, string Title, string Sub, bool IsVideo, Action Activate)>();
        if (!string.IsNullOrWhiteSpace(game.HeroPath))
        {
            entries.Add((_customDetailHeroBmp, "官方高清壁纸", game.DisplayName, false,
                () => PreviewImagePath(game.HeroPath, game.DisplayName, "官方高清壁纸")));
        }
        if (!string.IsNullOrWhiteSpace(game.CoverPath)
            && !string.Equals(game.CoverPath, game.HeroPath, StringComparison.OrdinalIgnoreCase))
        {
            entries.Add((_customDetailCoverBmp, "游戏封面海报", game.DisplayName, false,
                () => PreviewImagePath(game.CoverPath, game.DisplayName, "游戏封面海报")));
        }
        if (_customDetailScreenshots is { Count: > 0 } shots)
        {
            foreach (var shot in shots.Take(12))
            {
                var captured = shot;
                var bmp = !captured.IsVideo && !string.IsNullOrWhiteSpace(captured.ThumbnailPath)
                    ? GameLibraryMediaCache.GetOrCreateBitmap(captured.ThumbnailPath, decodePixelWidth: 420)
                    : null;
                entries.Add((bmp,
                    captured.IsVideo ? "游戏录屏" : "游戏截图",
                    $"{captured.Source} · {FormatShortCalendarDate(captured.CapturedAt)}",
                    captured.IsVideo,
                    () =>
                    {
                        if (captured.IsVideo) OpenLocalMediaFile(captured.FilePath);
                        else PreviewImagePath(captured.FilePath, game.DisplayName, $"{captured.Source} · {FormatShortCalendarDate(captured.CapturedAt)}");
                    }));
            }
        }

        if (entries.Count == 0)
        {
            _customDetailContentColumns = 1;
            var empty = new StackPanel { Spacing = 6, Padding = new Thickness(20, 18, 20, 18) };
            empty.Children.Add(new TextBlock
            {
                Text = isSwitch ? "相册中暂无截图或宣传图" : "暂无壁纸与本地截图",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = isSwitch ? SwitchPrimaryInkBrush : PureWhiteBrush
            });
            empty.Children.Add(new TextBlock
            {
                Text = "在游戏内截图后，此处将自动收录 Steam / Windows 截图与录屏。",
                FontSize = 12.5,
                Foreground = isSwitch ? SwitchSecondaryInkBrush : XboxDetailMutedText
            });
            return RegisterCustomDetailCard(empty, () => ShowToast("暂无可预览的壁纸或截图"), radius, cardBg, border);
        }

        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        for (var c = 0; c < 3; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < entries.Count; i++)
        {
            var rowIdx = i / 3;
            if (grid.RowDefinitions.Count <= rowIdx)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var item = entries[i];
            var tile = new Grid { Height = 152, CornerRadius = new CornerRadius(Math.Max(4, radius - 1)) };
            if (item.Thumb is not null)
            {
                tile.Children.Add(new Image { Source = item.Thumb, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            }
            else
            {
                tile.Children.Add(new FontIcon
                {
                    Glyph = item.IsVideo ? "\uE714" : "\uEB9F",
                    FontSize = 32,
                    Foreground = isSwitch ? SwitchSecondaryInkBrush : XboxDetailMutedText,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            tile.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.42),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x00, 0x06, 0x09, 0x10) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xDC, 0x06, 0x09, 0x10) }
                    }
                }
            });

            var cap = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 10), Spacing = 1 };
            cap.Children.Add(new TextBlock { Text = item.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = PureWhiteBrush, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
            cap.Children.Add(new TextBlock { Text = item.Sub, FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromArgb(0xC8, 0xDC, 0xE8, 0xF8)), MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
            tile.Children.Add(cap);

            var btn = RegisterCustomDetailCard(tile, item.Activate, radius, cardBg, border);
            Grid.SetRow(btn, rowIdx);
            Grid.SetColumn(btn, i % 3);
            grid.Children.Add(btn);
        }

        return grid;
    }

    // ---- 辅助小组件 ----

    private Grid CreateAchievementIconTile(GameAchievementItem item, double size, double cornerRadius, bool isSwitch)
    {
        var lightSwitch = isSwitch && IsSwitchLightSurfaceActive;
        Brush bg = isSwitch
            ? (item.Unlocked
                ? (lightSwitch ? SwitchLightPillTintBg : SwitchDarkPillTintBg)
                : (lightSwitch ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg))
            : (item.Unlocked ? XboxDetailGreenSoftBg : XboxDetailSubCardBg);

        Brush border = isSwitch
            ? (item.Unlocked ? SwitchTitleAccentBrush : SwitchBorderBrush)
            : (item.Unlocked ? XboxDetailGreenBorder : XboxDetailIdleBorder);

        var tile = new Grid
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(cornerRadius),
            Background = bg,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (item.IconUri is not null)
        {
            tile.Children.Add(new Image
            {
                Source = new BitmapImage(item.IconUri),
                Stretch = Stretch.UniformToFill,
                Opacity = item.Unlocked ? 1.0 : 0.40
            });
        }
        else
        {
            tile.Children.Add(new FontIcon
            {
                Glyph = item.Unlocked ? "\uE734" : "\uE72E",
                FontSize = Math.Max(13, Math.Round(size * 0.42)),
                Foreground = item.Unlocked
                    ? (isSwitch ? SwitchTitleAccentBrush : XboxDetailGreenText)
                    : (isSwitch ? SwitchSecondaryInkBrush : XboxDetailMutedText),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        tile.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(cornerRadius),
            BorderBrush = border,
            BorderThickness = new Thickness(item.Unlocked ? 1.3 : 0.9),
            IsHitTestVisible = false
        });

        if (!item.Unlocked && item.IconUri is not null && size >= 34)
        {
            tile.Children.Add(new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 2, 2),
                Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x0C, 0x10, 0x16)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0.7),
                IsHitTestVisible = false,
                Child = new FontIcon
                {
                    Glyph = "\uE72E",
                    FontSize = 7.5,
                    Foreground = PureWhiteBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        return tile;
    }

    private static Border CreateXboxMetaPill(string text, bool accent) => new()
    {
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(9, 3, 9, 3),
        Background = accent ? XboxDetailGreenSoftBg : XboxDetailSubCardBg,
        BorderBrush = accent ? XboxDetailGreenBorder : XboxDetailIdleBorder,
        BorderThickness = new Thickness(1),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = accent ? XboxDetailGreenText : XboxDetailSoftText
        }
    };

    private Border CreateSwitchTagPill(string text, bool tinted)
    {
        var light = IsSwitchLightSurfaceActive;
        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 3, 10, 3),
            Background = tinted
                ? (light ? SwitchLightPillTintBg : SwitchDarkPillTintBg)
                : (light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg),
            BorderBrush = SwitchBorderBrush,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = tinted ? SwitchTitleAccentBrush : SwitchSecondaryInkBrush
            }
        };
    }

    private Border CreateSwitchSpecCell(string glyph, string label, string value, Brush bg, Brush border)
    {
        var light = IsSwitchLightSurfaceActive;
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Background = light ? SwitchLightPillTintBg : SwitchDarkPillTintBg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 13,
                Foreground = SwitchTitleAccentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        var sp = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = label, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = SwitchSecondaryInkBrush });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(sp, 1);
        row.Children.Add(sp);
        return new Border
        {
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(12, 10, 12, 10),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Child = row
        };
    }

    private Border CreateDetailMiniCell(string glyph, string label, string value, bool isSwitch)
    {
        var light = isSwitch && IsSwitchLightSurfaceActive;
        var bg = isSwitch
            ? (light ? SwitchLightCardBg : SwitchDarkCardBg)
            : XboxDetailSubCardBg;
        var border = isSwitch ? SwitchBorderBrush : XboxDetailIdleBorder;
        var accent = isSwitch ? SwitchTitleAccentBrush : XboxDetailGreenText;
        var lblFg = isSwitch ? SwitchSecondaryInkBrush : XboxDetailMutedText;
        var valFg = isSwitch ? SwitchPrimaryInkBrush : PureWhiteBrush;

        var sp = new StackPanel { Spacing = 3 };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        top.Children.Add(new FontIcon { Glyph = glyph, FontSize = 10, Foreground = accent, VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = lblFg, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(top);
        sp.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = valFg,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        return new Border
        {
            CornerRadius = new CornerRadius(isSwitch ? 10 : 6),
            Padding = new Thickness(10, 7, 10, 7),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Child = sp
        };
    }

    private static Grid BuildSwitchProgressBar(double percent, Brush trackBrush)
    {
        var fill = Math.Clamp(percent, 0.5, 100.0);
        var bar = new Grid { Height = 6, CornerRadius = new CornerRadius(3), Background = trackBrush };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fill, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100.0 - fill), GridUnitType.Star) });
        var fillRect = new Border { CornerRadius = new CornerRadius(3), Background = Switch2FocusGradientBrush };
        Grid.SetColumn(fillRect, 0);
        bar.Children.Add(fillRect);
        return bar;
    }

    private sealed record LocalPlayMilestone(string Glyph, string Title, string Description, bool Unlocked, string StatusText);

    private List<LocalPlayMilestone> BuildLocalPlayMilestones(GameLibraryEntry game, GameMemorySummary mem)
    {
        var hours = mem.TotalPlaytimeSeconds / 3600.0;
        var shots = _customDetailScreenshots?.Count ?? 0;
        return
        [
            new("\uE768", "初次启程", "首次进入游戏世界，开启专属旅程",
                mem.PlayCount >= 1 || mem.TotalPlaytimeSeconds >= 60,
                mem.PlayCount >= 1 ? $"已启动 {mem.PlayCount} 次" : "待开启"),
            new("\uE823", "热身探索", "累计游玩时长达到 1 小时",
                hours >= 1.0,
                hours >= 1.0 ? $"已累计 {hours:0.0}h" : $"{Math.Min(59, mem.TotalPlaytimeSeconds / 60)}/60 分钟"),
            new("\uE945", "沉浸冒险", "累计游玩时长达到 10 小时",
                hours >= 10.0,
                hours >= 10.0 ? "深度沉浸达成" : $"{hours:0.0}/10 小时"),
            new("\uE734", "资深玩家", "单次游玩超过 2 小时或活跃达到 5 天",
                mem.LongestSessionSeconds >= 7200 || mem.ActiveDays >= 5,
                mem.ActiveDays >= 5 ? $"活跃 {mem.ActiveDays} 天" : (mem.LongestSessionSeconds >= 7200 ? "单次破 2h" : $"活跃 {mem.ActiveDays}/5 天")),
            new("\uEB52", "心动收藏", "将本游戏加入你的「喜欢」清单",
                game.Favorite,
                game.Favorite ? "已收藏挚爱" : "未加入喜欢"),
            new("\uEB9F", "精彩留念", "在游戏中留下截图或录屏回忆",
                shots > 0,
                shots > 0 ? $"已收录 {shots} 份" : "暂无截图")
        ];
    }

    private Grid BuildMilestoneCardsGrid(GameLibraryEntry game, GameMemorySummary mem, List<LocalPlayMilestone> milestones, bool isSwitch)
    {
        var light = isSwitch && IsSwitchLightSurfaceActive;
        var cardBg = isSwitch ? (light ? SwitchLightInnerCardBg : SwitchDarkInnerCardBg) : XboxDetailCardBg;
        var idleBorder = isSwitch ? SwitchBorderBrush : XboxDetailIdleBorder;
        var accentBorder = isSwitch ? SwitchTitleAccentBrush : XboxDetailGreenBorder;
        var accentFg = isSwitch ? SwitchTitleAccentBrush : XboxDetailGreenText;
        var titleFg = isSwitch ? SwitchPrimaryInkBrush : PureWhiteBrush;
        var subFg = isSwitch ? SwitchSecondaryInkBrush : XboxDetailMutedText;
        var radius = isSwitch ? 13.0 : 6.0;

        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < milestones.Count; i++)
        {
            var rowIdx = i / 2;
            if (grid.RowDefinitions.Count <= rowIdx)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var m = milestones[i];
            var itemGrid = new Grid { Padding = new Thickness(14, 12, 14, 12), ColumnSpacing = 12 };
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBox = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(isSwitch ? 10 : 7),
                Background = m.Unlocked
                    ? (isSwitch ? (light ? SwitchLightPillTintBg : SwitchDarkPillTintBg) : XboxDetailGreenSoftBg)
                    : (isSwitch ? (light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg) : XboxDetailSubCardBg),
                BorderBrush = m.Unlocked ? accentBorder : idleBorder,
                BorderThickness = new Thickness(m.Unlocked ? 1.2 : 0.9),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    Glyph = m.Glyph,
                    FontSize = 17,
                    Foreground = m.Unlocked ? accentFg : subFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            itemGrid.Children.Add(iconBox);

            var meta = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            meta.Children.Add(new TextBlock
            {
                Text = m.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = m.Unlocked ? titleFg : subFg,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            meta.Children.Add(new TextBlock
            {
                Text = m.Description,
                FontSize = 11,
                Foreground = subFg,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(meta, 1);
            itemGrid.Children.Add(meta);

            var statusPill = new Border
            {
                CornerRadius = new CornerRadius(isSwitch ? 9 : 4),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Background = m.Unlocked
                    ? (isSwitch ? (light ? SwitchLightPillTintBg : SwitchDarkPillTintBg) : XboxDetailGreenSoftBg)
                    : (isSwitch ? (light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg) : XboxDetailSubCardBg),
                BorderBrush = m.Unlocked ? accentBorder : idleBorder,
                BorderThickness = new Thickness(0.9),
                Child = new TextBlock
                {
                    Text = m.StatusText,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = m.Unlocked ? accentFg : subFg
                }
            };
            Grid.SetColumn(statusPill, 2);
            itemGrid.Children.Add(statusPill);

            var btn = RegisterCustomDetailCard(itemGrid, () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem), radius, cardBg, m.Unlocked ? accentBorder : idleBorder);
            Grid.SetRow(btn, rowIdx);
            Grid.SetColumn(btn, i % 2);
            grid.Children.Add(btn);
        }

        return grid;
    }

    private static Grid BuildXboxGreenProgressBar(double percent)
    {
        var fill = Math.Clamp(percent, 0.5, 100.0);
        var bar = new Grid { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fill, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100.0 - fill), GridUnitType.Star) });
        var rect = new Border { CornerRadius = new CornerRadius(3), Background = XboxAccentBrush };
        Grid.SetColumn(rect, 0);
        bar.Children.Add(rect);
        return bar;
    }

    private Grid BuildKpiSummaryStrip(GameMemorySummary mem, bool isSwitch)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        for (var i = 0; i < 4; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bg = isSwitch
            ? (IsSwitchLightSurfaceActive ? SwitchLightCardBg : SwitchDarkCardBg)
            : XboxDetailSubCardBg;
        var border = isSwitch ? SwitchBorderBrush : XboxDetailIdleBorder;
        var titleFg = isSwitch ? SwitchSecondaryInkBrush : XboxDetailMutedText;
        var valFg = isSwitch ? SwitchPrimaryInkBrush : PureWhiteBrush;

        var items = new (string Label, string Val)[]
        {
            ("累计时长", mem.TotalPlaytimeSeconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(mem.TotalPlaytimeSeconds) : "0 分钟"),
            ("启动次数", $"{mem.PlayCount} 次"),
            ("最长单次", mem.LongestSessionSeconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(mem.LongestSessionSeconds) : "--"),
            ("相伴天数", mem.CompanionDays > 0 ? $"{mem.CompanionDays} 天" : "新启程")
        };

        for (var i = 0; i < items.Length; i++)
        {
            var sp = new StackPanel { Spacing = 3 };
            sp.Children.Add(new TextBlock { Text = items[i].Label, FontSize = 11, Foreground = titleFg });
            sp.Children.Add(new TextBlock { Text = items[i].Val, FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = valFg, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
            var cell = new Border
            {
                CornerRadius = new CornerRadius(isSwitch ? 10 : 6),
                Padding = new Thickness(12, 9, 12, 9),
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Child = sp
            };
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        return grid;
    }

    // ---- 事件处理 & 手柄/键盘导航 ----

    private void OnCustomDetailTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && int.TryParse(tag, out var idx))
            SelectCustomDetailTab(idx, playSound: true);
    }

    private void ExitCustomDetailView()
    {
        PlayUiSound(UiSoundKind.Back);
        if (_libraryDetailGame is not null)
        {
            ReturnFromLibraryDetailToAllGames();
            return;
        }
        _focusZone = FocusZone.GameRow;
        SetDetailExpanded(false, animate: true);
        UpdateFocusVisuals();
    }

    private void HandleCustomDetailGamepad(GamepadButtons buttons)
    {
        // LB / RB 切换四个主题详情标签页
        if (buttons.HasFlag(GamepadButtons.LeftShoulder))
        {
            SelectCustomDetailTab((_customDetailTabIndex + 3) % 4, playSound: true);
            return;
        }
        if (buttons.HasFlag(GamepadButtons.RightShoulder))
        {
            SelectCustomDetailTab((_customDetailTabIndex + 1) % 4, playSound: true);
            return;
        }
        if (buttons.HasFlag(GamepadButtons.Menu)) { PlayUiSound(UiSoundKind.Confirm); OnSettingsClicked(this, new RoutedEventArgs()); return; }
        if (buttons.HasFlag(GamepadButtons.X)) { PlayUiSound(UiSoundKind.Confirm); _ = OpenAddGameMenuAsync(); return; }

        if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
        {
            if (_customDetailFocusArea != CustomDetailFocusArea.Actions)
            {
                _customDetailFocusArea = CustomDetailFocusArea.Actions;
                UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                PlayUiSound(UiSoundKind.Back);
            }
            else
            {
                ExitCustomDetailView();
            }
            return;
        }

        if (IsSwitchTheme)
            HandleSwitchDetailNavigation(buttons);
        else
            HandleXboxDetailNavigation(buttons);
    }

    private void HandleXboxDetailNavigation(GamepadButtons buttons)
    {
        switch (_customDetailFocusArea)
        {
            case CustomDetailFocusArea.Actions:
                if (buttons.HasFlag(GamepadButtons.DPadLeft) && _customDetailActionButtons.Count > 0)
                {
                    _customDetailActionIndex = (_customDetailActionIndex - 1 + _customDetailActionButtons.Count) % _customDetailActionButtons.Count;
                    UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadRight) && _customDetailActionButtons.Count > 0)
                {
                    _customDetailActionIndex = (_customDetailActionIndex + 1) % _customDetailActionButtons.Count;
                    UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadDown))
                {
                    _customDetailFocusArea = CustomDetailFocusArea.Tabs;
                    UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadUp) && _libraryDetailGame is null)
                {
                    ExitCustomDetailView();
                }
                else if (buttons.HasFlag(GamepadButtons.A))
                {
                    ActivateFocusedCustomDetailAction();
                }
                break;

            case CustomDetailFocusArea.Tabs:
                if (buttons.HasFlag(GamepadButtons.DPadLeft))
                {
                    SelectCustomDetailTab((_customDetailTabIndex + 3) % 4, playSound: true);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadRight))
                {
                    SelectCustomDetailTab((_customDetailTabIndex + 1) % 4, playSound: true);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadUp))
                {
                    _customDetailFocusArea = CustomDetailFocusArea.Actions;
                    UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                    PlayUiSound(UiSoundKind.Move);
                }
                else if ((buttons.HasFlag(GamepadButtons.DPadDown) || buttons.HasFlag(GamepadButtons.A)) && _customDetailContentCards.Count > 0)
                {
                    _customDetailFocusArea = CustomDetailFocusArea.Content;
                    _customDetailContentIndex = Math.Clamp(_customDetailContentIndex, 0, _customDetailContentCards.Count - 1);
                    UpdateCustomDetailFocusVisuals(scrollIntoView: true);
                    PlayUiSound(UiSoundKind.Move);
                }
                break;

            case CustomDetailFocusArea.Content:
                HandleCustomDetailContentGridNavigation(buttons, switchLayout: false);
                break;
        }
    }

    private void HandleSwitchDetailNavigation(GamepadButtons buttons)
    {
        switch (_customDetailFocusArea)
        {
            case CustomDetailFocusArea.Actions:
                if (buttons.HasFlag(GamepadButtons.DPadUp) && _customDetailActionButtons.Count > 0)
                {
                    _customDetailActionIndex = (_customDetailActionIndex - 1 + _customDetailActionButtons.Count) % _customDetailActionButtons.Count;
                    UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadDown) && _customDetailActionButtons.Count > 0)
                {
                    _customDetailActionIndex = (_customDetailActionIndex + 1) % _customDetailActionButtons.Count;
                    UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadRight))
                {
                    _customDetailFocusArea = _customDetailContentCards.Count > 0
                        ? CustomDetailFocusArea.Content
                        : CustomDetailFocusArea.Tabs;
                    _customDetailContentIndex = Math.Clamp(_customDetailContentIndex, 0, Math.Max(0, _customDetailContentCards.Count - 1));
                    UpdateCustomDetailFocusVisuals(scrollIntoView: true);
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.A))
                {
                    ActivateFocusedCustomDetailAction();
                }
                break;

            case CustomDetailFocusArea.Tabs:
                if (buttons.HasFlag(GamepadButtons.DPadLeft))
                {
                    if (_customDetailTabIndex > 0)
                    {
                        SelectCustomDetailTab(_customDetailTabIndex - 1, playSound: true);
                    }
                    else
                    {
                        _customDetailFocusArea = CustomDetailFocusArea.Actions;
                        UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                        PlayUiSound(UiSoundKind.Move);
                    }
                }
                else if (buttons.HasFlag(GamepadButtons.DPadRight))
                {
                    SelectCustomDetailTab((_customDetailTabIndex + 1) % 4, playSound: true);
                }
                else if ((buttons.HasFlag(GamepadButtons.DPadDown) || buttons.HasFlag(GamepadButtons.A)) && _customDetailContentCards.Count > 0)
                {
                    _customDetailFocusArea = CustomDetailFocusArea.Content;
                    _customDetailContentIndex = Math.Clamp(_customDetailContentIndex, 0, _customDetailContentCards.Count - 1);
                    UpdateCustomDetailFocusVisuals(scrollIntoView: true);
                    PlayUiSound(UiSoundKind.Move);
                }
                break;

            case CustomDetailFocusArea.Content:
                HandleCustomDetailContentGridNavigation(buttons, switchLayout: true);
                break;
        }
    }

    private void HandleCustomDetailContentGridNavigation(GamepadButtons buttons, bool switchLayout)
    {
        if (_customDetailContentCards.Count == 0)
        {
            _customDetailFocusArea = CustomDetailFocusArea.Tabs;
            UpdateCustomDetailFocusVisuals(scrollIntoView: false);
            return;
        }

        var cols = Math.Max(1, _customDetailContentColumns);
        var prev = _customDetailContentIndex;

        if (buttons.HasFlag(GamepadButtons.A))
        {
            PlayUiSound(UiSoundKind.Confirm);
            _customDetailContentCards[_customDetailContentIndex].Activate();
            return;
        }

        if (buttons.HasFlag(GamepadButtons.DPadLeft))
        {
            if (switchLayout && (_customDetailContentIndex % cols == 0))
            {
                _customDetailFocusArea = CustomDetailFocusArea.Actions;
                UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                PlayUiSound(UiSoundKind.Move);
                return;
            }
            if (_customDetailContentIndex > 0) _customDetailContentIndex--;
        }
        else if (buttons.HasFlag(GamepadButtons.DPadRight))
        {
            if (_customDetailContentIndex < _customDetailContentCards.Count - 1) _customDetailContentIndex++;
        }
        else if (buttons.HasFlag(GamepadButtons.DPadUp))
        {
            if (_customDetailContentIndex >= cols)
            {
                _customDetailContentIndex -= cols;
            }
            else
            {
                _customDetailFocusArea = CustomDetailFocusArea.Tabs;
                UpdateCustomDetailFocusVisuals(scrollIntoView: false);
                PlayUiSound(UiSoundKind.Move);
                return;
            }
        }
        else if (buttons.HasFlag(GamepadButtons.DPadDown))
        {
            var next = _customDetailContentIndex + cols;
            if (next < _customDetailContentCards.Count)
                _customDetailContentIndex = next;
            else if (_customDetailContentIndex / cols < (_customDetailContentCards.Count - 1) / cols)
                _customDetailContentIndex = _customDetailContentCards.Count - 1;
        }

        if (_customDetailContentIndex != prev)
        {
            UpdateCustomDetailFocusVisuals(scrollIntoView: true);
            PlayUiSound(UiSoundKind.Move);
        }
    }

    private void ActivateFocusedCustomDetailAction()
    {
        if (_customDetailActionIndex < 0 || _customDetailActionIndex >= _customDetailActionButtons.Count) return;
        var btn = _customDetailActionButtons[_customDetailActionIndex];
        if (ReferenceEquals(btn, XboxDetailPlayBtn) || ReferenceEquals(btn, SwitchDetailPlayBtn))
        {
            _ = LaunchSelectedGameAsync();
        }
        else if (ReferenceEquals(btn, XboxDetailStopBtn) || ReferenceEquals(btn, SwitchDetailStopBtn))
        {
            PlayUiSound(UiSoundKind.Back);
            _ = StopSelectedGameAsync();
        }
        else if (ReferenceEquals(btn, XboxDetailFavoriteBtn) || ReferenceEquals(btn, SwitchDetailFavoriteBtn))
        {
            OnToggleFavoriteClicked(btn, new RoutedEventArgs());
        }
        else if (ReferenceEquals(btn, XboxDetailManageBtn) || ReferenceEquals(btn, SwitchDetailManageBtn))
        {
            PlayUiSound(UiSoundKind.Confirm);
            OnGameSettingsActionClicked(btn, new RoutedEventArgs());
        }
        else if (ReferenceEquals(btn, XboxDetailModBtn) || ReferenceEquals(btn, SwitchDetailModBtn))
        {
            PlayUiSound(UiSoundKind.Confirm);
            OnModActionClicked(btn, new RoutedEventArgs());
        }
        else if (ReferenceEquals(btn, XboxDetailCloudBtn) || ReferenceEquals(btn, SwitchDetailCloudBtn))
        {
            PlayUiSound(UiSoundKind.Confirm);
            OnCloudSaveStatusClicked(btn, new RoutedEventArgs());
        }
    }

    private void UpdateCustomDetailFocusVisuals(bool scrollIntoView)
    {
        if (!IsCustomDetailActive) return;

        UpdateCustomDetailTabVisuals();

        var focusRing = ThemeFocusRingBrush;
        for (var i = 0; i < _customDetailActionButtons.Count; i++)
        {
            var btn = _customDetailActionButtons[i];
            var focused = _customDetailFocusArea == CustomDetailFocusArea.Actions && i == _customDetailActionIndex;
            var isPlay = ReferenceEquals(btn, XboxDetailPlayBtn) || ReferenceEquals(btn, SwitchDetailPlayBtn);
            var isStop = ReferenceEquals(btn, XboxDetailStopBtn) || ReferenceEquals(btn, SwitchDetailStopBtn);

            if (IsXboxTheme)
            {
                var idleBorder = isPlay ? ClearBrush : (isStop ? CloudFailedBorderBrush : XboxDetailIdleBorder);
                btn.BorderBrush = focused ? (isPlay ? PureWhiteBrush : XboxFocusRingBrush) : idleBorder;
                btn.BorderThickness = new Thickness(focused ? 2.5 : (isPlay ? 0.0 : 1.0));
                if (!isPlay && !isStop)
                    btn.Background = focused ? XboxTopBarFocusFill : XboxDetailActionIdleBg;
            }
            else if (IsSwitchTheme)
            {
                var idleBorder = isPlay ? ClearBrush : SwitchBorderBrush;
                btn.BorderBrush = focused ? Switch2FocusGradientBrush : idleBorder;
                btn.BorderThickness = new Thickness(focused ? 3.0 : (isPlay ? 0.0 : 1.0));
            }
            Canvas.SetZIndex(btn, focused ? 10 : 1);
            AnimateTileTransform(btn, focused ? 1.015 : 1.0, focused ? -1.0 : 0.0, 1.0, animate: true);

            if (focused && IsSwitchTheme && SwitchDetailLeftScroll is not null)
                ScrollSwitchDetailActionIntoView(btn);
        }

        for (var i = 0; i < _customDetailContentCards.Count; i++)
        {
            var btn = _customDetailContentCards[i].Button;
            var focused = _customDetailFocusArea == CustomDetailFocusArea.Content && i == _customDetailContentIndex;
            var idleBorder = IsSwitchTheme ? SwitchBorderBrush : XboxDetailIdleBorder;
            Canvas.SetZIndex(btn, focused ? 10 : 1);
            btn.BorderBrush = focused ? focusRing : idleBorder;
            btn.BorderThickness = new Thickness(focused ? (IsSwitchTheme ? 3.0 : 2.5) : 1.0);
            AnimateTileTransform(btn, focused ? 1.012 : 1.0, focused ? -2.0 : 0.0, 1.0, animate: true);

            if (focused && scrollIntoView)
                ScrollCustomDetailCardIntoView(btn);
        }

        if (HintConfirmLabel is not null)
        {
            var focusedBtn = _customDetailFocusArea == CustomDetailFocusArea.Actions
                && _customDetailActionIndex >= 0 && _customDetailActionIndex < _customDetailActionButtons.Count
                ? _customDetailActionButtons[_customDetailActionIndex]
                : null;
            HintConfirmLabel.Text = _customDetailFocusArea switch
            {
                CustomDetailFocusArea.Actions when ReferenceEquals(focusedBtn, XboxDetailPlayBtn) || ReferenceEquals(focusedBtn, SwitchDetailPlayBtn)
                    => _currentGameRunning ? "继续游玩" : "开始游玩",
                CustomDetailFocusArea.Actions when ReferenceEquals(focusedBtn, XboxDetailStopBtn) || ReferenceEquals(focusedBtn, SwitchDetailStopBtn)
                    => "关闭游戏",
                CustomDetailFocusArea.Actions when ReferenceEquals(focusedBtn, XboxDetailFavoriteBtn) || ReferenceEquals(focusedBtn, SwitchDetailFavoriteBtn)
                    => SelectedGame?.Favorite == true ? "取消喜欢" : "加入喜欢",
                CustomDetailFocusArea.Actions when ReferenceEquals(focusedBtn, XboxDetailManageBtn) || ReferenceEquals(focusedBtn, SwitchDetailManageBtn)
                    => IsSwitchTheme ? "游戏管理" : "管理游戏",
                CustomDetailFocusArea.Actions when ReferenceEquals(focusedBtn, XboxDetailModBtn) || ReferenceEquals(focusedBtn, SwitchDetailModBtn)
                    => "MOD 专区",
                CustomDetailFocusArea.Actions when ReferenceEquals(focusedBtn, XboxDetailCloudBtn) || ReferenceEquals(focusedBtn, SwitchDetailCloudBtn)
                    => "云存档",
                CustomDetailFocusArea.Actions => "选择操作",
                CustomDetailFocusArea.Tabs => "进入内容",
                _ => "查看详情"
            };
        }
        if (HintShoulderLabel is not null)
            HintShoulderLabel.Text = "切换标签";
    }

    private void ScrollSwitchDetailActionIntoView(FrameworkElement target)
    {
        var sv = SwitchDetailLeftScroll;
        if (sv is null || sv.ViewportHeight <= 20 || sv.Content is not UIElement content) return;
        try
        {
            var pt = target.TransformToVisual(content).TransformPoint(new Point(0, 0));
            var top = pt.Y;
            var bottom = top + target.ActualHeight;
            var cur = sv.VerticalOffset;
            var vp = sv.ViewportHeight;
            if (top < cur + 10)
                sv.ChangeView(null, Math.Max(0, top - 12), null, disableAnimation: false);
            else if (bottom > cur + vp - 10)
                sv.ChangeView(null, Math.Max(0, bottom - vp + 16), null, disableAnimation: false);
        }
        catch { }
    }

    private void ScrollCustomDetailCardIntoView(FrameworkElement target)
    {
        var sv = IsSwitchTheme ? SwitchDetailContentScroll : XboxDetailContentScroll;
        var host = IsSwitchTheme ? SwitchDetailContentHost : XboxDetailContentHost;
        if (sv is null || host is null || sv.ViewportHeight <= 20) return;
        try
        {
            var pt = target.TransformToVisual(host).TransformPoint(new Point(0, 0));
            var top = pt.Y;
            var bottom = top + target.ActualHeight;
            var cur = sv.VerticalOffset;
            var vp = sv.ViewportHeight;
            if (top < cur + 12)
                sv.ChangeView(null, Math.Max(0, top - 16), null, disableAnimation: false);
            else if (bottom > cur + vp - 12)
                sv.ChangeView(null, Math.Max(0, bottom - vp + 24), null, disableAnimation: false);
        }
        catch { }
    }
}
