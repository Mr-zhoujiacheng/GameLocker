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

            SwitchDetailBackBtn.Background = actionBg;
            SwitchDetailBackBtn.BorderBrush = border;
            SwitchDetailBackIcon.Foreground = primaryInk;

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
            ? (IsSwitchTheme ? "本地软件" : "本地游戏")
            : game.Platform;
        var platformSvg = TryGetPlatformIconSource(game.Platform);
        var backLabel = _libraryDetailGame is not null
            ? (IsSwitchTheme ? "返回全部软件" : "返回我的游戏")
            : "返回主页";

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
            ToolTipService.SetToolTip(XboxDetailBackBtn, $"{backLabel} (B)");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(XboxDetailBackBtn, backLabel);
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
            ToolTipService.SetToolTip(SwitchDetailBackBtn, $"{backLabel} (B)");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SwitchDetailBackBtn, backLabel);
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
        var btn = new Button
        {
            Style = (Style)Resources["PsCardButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(cornerRadius),
            Background = idleBg,
            BorderBrush = idleBorder,
            BorderThickness = new Thickness(1),
            Content = visual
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

        // [0] 左上：关于游戏与规格 Fluent 卡
        var aboutCard = BuildXboxAboutCard(game);
        Grid.SetRow(aboutCard, 0);
        Grid.SetColumn(aboutCard, 0);
        root.Children.Add(aboutCard);

        // [1] 右上：成就进度 / 游玩回忆速览卡
        var progressCard = BuildXboxProgressSummaryCard(game);
        Grid.SetRow(progressCard, 0);
        Grid.SetColumn(progressCard, 1);
        root.Children.Add(progressCard);

        // [2] 左下：最新官方动态速览卡
        var newsPreviewCard = BuildXboxNewsPreviewCard(game);
        Grid.SetRow(newsPreviewCard, 1);
        Grid.SetColumn(newsPreviewCard, 0);
        root.Children.Add(newsPreviewCard);

        // [3] 右下：壁纸与媒体精选卡
        var mediaPreviewCard = BuildXboxMediaPreviewCard(game);
        Grid.SetRow(mediaPreviewCard, 1);
        Grid.SetColumn(mediaPreviewCard, 1);
        root.Children.Add(mediaPreviewCard);

        return root;
    }

    private Button BuildXboxAboutCard(GameLibraryEntry game)
    {
        var panel = new StackPanel { Spacing = 11, Padding = new Thickness(20, 16, 20, 16) };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new Border { Width = 3.5, Height = 15, CornerRadius = new CornerRadius(1.75), Background = XboxAccentBrush });
        titleRow.Children.Add(new TextBlock { Text = "关于此游戏", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
        header.Children.Add(titleRow);
        var hint = new TextBlock { Text = "按 A 查看完整资料 ›", FontSize = 12, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Center };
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
            MaxLines = 4,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var devInfo = !string.IsNullOrWhiteSpace(game.Metadata?.Developer)
            ? $"开发商：{game.Metadata.Developer}"
            : $"来源：{(string.IsNullOrWhiteSpace(game.Platform) ? "本地电脑" : game.Platform)}";
        var sizeStr = _customDetailInstallSizeBytes is > 0
            ? $" · 占用 {GameLibraryPlatformDataService.FormatFileSize(_customDetailInstallSizeBytes.Value)}"
            : "";
        panel.Children.Add(new TextBlock
        {
            Text = devInfo + sizeStr,
            FontSize = 12,
            Foreground = XboxDetailMutedText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });

        return RegisterCustomDetailCard(panel, () => ShowGameAboutDialog(game, _customDetailCoverBmp), 8, XboxDetailCardBg, XboxDetailIdleBorder);
    }

    private Button BuildXboxProgressSummaryCard(GameLibraryEntry game)
    {
        var panel = new StackPanel { Spacing = 11, Padding = new Thickness(20, 16, 20, 16) };
        var hasAch = _customDetailAchievements is { TotalCount: > 0 };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new Border { Width = 3.5, Height = 15, CornerRadius = new CornerRadius(1.75), Background = XboxAccentBrush });
        titleRow.Children.Add(new TextBlock
        {
            Text = hasAch ? "成就与进度" : "游玩回忆统计",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = PureWhiteBrush
        });
        header.Children.Add(titleRow);
        var hint = new TextBlock { Text = "全部成就 ›", FontSize = 12, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(hint, 1);
        header.Children.Add(hint);
        panel.Children.Add(header);

        Action activate;
        if (hasAch && _customDetailAchievements is { } ach)
        {
            var statsLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
            statsLine.Children.Add(new TextBlock { Text = $"{ach.UnlockedCount}/{ach.TotalCount}", FontSize = 26, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
            statsLine.Children.Add(new TextBlock { Text = $"已解锁 · {Math.Round(ach.ProgressPercent):0}%", FontSize = 13, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
            panel.Children.Add(statsLine);
            panel.Children.Add(BuildXboxGreenProgressBar(ach.ProgressPercent));

            var latest = ach.Items.Where(i => i.Unlocked).OrderByDescending(i => i.UnlockedAt ?? DateTimeOffset.MinValue).Take(2).ToList();
            if (latest.Count == 0) latest = ach.Items.Take(2).ToList();
            foreach (var item in latest)
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(CreateAchievementIconTile(item, size: 30, cornerRadius: 6, isSwitch: false));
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
            var mem = _customDetailMemory ?? GameLibraryPlatformDataService.BuildGameMemories(game);
            var statsLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
            statsLine.Children.Add(new TextBlock { Text = mem.MilestoneTitle, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
            statsLine.Children.Add(new TextBlock { Text = $"累计 {mem.PlayCount} 次启动 · {mem.ActiveDays} 天活跃", FontSize = 12.5, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
            panel.Children.Add(statsLine);
            panel.Children.Add(BuildMini7DayActivityStrip(mem.Recent7Days));
            activate = () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem);
        }

        return RegisterCustomDetailCard(panel, activate, 8, XboxDetailCardBg, XboxDetailGreenBorder);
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
            panel.Children.Add(new TextBlock { Text = "正在同步官方公告与中文游戏资讯…", FontSize = 13, Foreground = XboxDetailMutedText });
            activate = () => SelectCustomDetailTab(2, playSound: true);
        }
        else if (_customDetailNews is { Count: > 0 } newsList)
        {
            var top = newsList[0];
            var dateStr = GameLibraryNewsService.FormatRelativeDate(top.PublishedAt);
            panel.Children.Add(new TextBlock
            {
                Text = $"{top.Source}  ·  {dateStr}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = XboxDetailGreenText
            });
            panel.Children.Add(new TextBlock
            {
                Text = top.Title,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PureWhiteBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(top.Summary))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = top.Summary,
                    FontSize = 12.5,
                    Foreground = XboxDetailMutedText,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            var token = _customDetailCts?.Token ?? CancellationToken.None;
            activate = () => _ = OpenNewsItemAsync(top, top.ImageUri is { } u ? LoadNewsImageAsync(u, token) : null, token);
        }
        else
        {
            panel.Children.Add(new TextBlock { Text = "暂未检索到近期公告，点击切换至「官方动态」标签刷新。", FontSize = 13, Foreground = XboxDetailMutedText, TextWrapping = TextWrapping.Wrap });
            activate = () => SelectCustomDetailTab(2, playSound: true);
        }

        return RegisterCustomDetailCard(panel, activate, 8, XboxDetailCardBg, XboxDetailIdleBorder);
    }

    private Button BuildXboxMediaPreviewCard(GameLibraryEntry game)
    {
        var root = new Grid { Height = 166, CornerRadius = new CornerRadius(7) };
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
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x22, 0x0A, 0x0E, 0x12) },
                    new GradientStop { Offset = 0.55, Color = Color.FromArgb(0x64, 0x0A, 0x0E, 0x12) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xE8, 0x0A, 0x0E, 0x12) }
                }
            }
        });

        var shotCount = _customDetailScreenshots?.Count ?? 0;
        var caption = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 12, 16, 14), Spacing = 3 };
        caption.Children.Add(new TextBlock { Text = "官方壁纸与本地截图", FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
        caption.Children.Add(new TextBlock
        {
            Text = shotCount > 0 ? $"已收录 {shotCount} 份本地截图/录屏 · 按 A 预览高清壁纸" : "按 A 查看官方高清壁纸预览",
            FontSize = 12,
            Foreground = XboxDetailSoftText
        });
        root.Children.Add(caption);

        return RegisterCustomDetailCard(root, () => PreviewImagePath(game.HeroPath ?? game.CoverPath, game.DisplayName), 8, XboxDetailCardBg, XboxDetailIdleBorder);
    }

    private UIElement BuildXboxAchievementsTab(GameLibraryEntry game)
    {
        var stack = new StackPanel { Spacing = 12 };

        if (_customDetailAchievements is { TotalCount: > 0 } ach)
        {
            _customDetailContentColumns = 2;
            // 顶部成就进度总览卡
            var banner = new StackPanel { Spacing = 10, Padding = new Thickness(20, 16, 20, 16) };
            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var leftInfo = new StackPanel { Spacing = 4 };
            leftInfo.Children.Add(new TextBlock { Text = $"{ach.PlatformName} 成就总览", FontSize = 16, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
            leftInfo.Children.Add(new TextBlock { Text = $"已解锁 {ach.UnlockedCount} / {ach.TotalCount} 项成就（完成度 {Math.Round(ach.ProgressPercent):0}%）", FontSize = 13, Foreground = XboxDetailGreenText });
            topRow.Children.Add(leftInfo);
            var openAll = new TextBlock { Text = "打开完整成就面板 ›", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = XboxDetailGreenText, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(openAll, 1);
            topRow.Children.Add(openAll);
            banner.Children.Add(topRow);
            banner.Children.Add(BuildXboxGreenProgressBar(ach.ProgressPercent));
            stack.Children.Add(RegisterCustomDetailCard(banner, () => ShowTrophySummaryDialog(game, ach), 8, XboxDetailCardBg, XboxDetailGreenBorder));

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
            _customDetailContentColumns = 1;
            var mem = _customDetailMemory ?? GameLibraryPlatformDataService.BuildGameMemories(game);
            var panel = new StackPanel { Spacing = 14, Padding = new Thickness(22, 18, 22, 18) };
            panel.Children.Add(new TextBlock { Text = $"游玩历程与回忆 · {mem.MilestoneTitle}", FontSize = 17, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush });
            panel.Children.Add(BuildKpiSummaryStrip(mem, isSwitch: false));
            panel.Children.Add(BuildMini7DayActivityStrip(mem.Recent7Days));
            panel.Children.Add(new TextBlock { Text = "按 A 打开完整游玩回忆与里程碑面板", FontSize = 12, Foreground = XboxDetailGreenText });
            stack.Children.Add(RegisterCustomDetailCard(panel, () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem), 8, XboxDetailCardBg, XboxDetailGreenBorder));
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
            var card = new Grid { RowDefinitions = { new RowDefinition { Height = new GridLength(136) }, new RowDefinition { Height = GridLength.Auto } } };

            var imgHost = new Grid { Background = XboxDetailSubCardBg };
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

    // ==================== SWITCH SOFTWARE INFO TABS ====================

    private UIElement BuildSwitchOverviewTab(GameLibraryEntry game)
    {
        _customDetailContentColumns = 1;
        var light = IsSwitchLightSurfaceActive;
        var innerBg = light ? SwitchLightInnerCardBg : SwitchDarkInnerCardBg;
        var border = SwitchBorderBrush;
        var stack = new StackPanel { Spacing = 14 };

        // [0] 16:9 横幅视觉壁纸卡
        var heroCard = new Grid { Height = 196, CornerRadius = new CornerRadius(13) };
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
                StartPoint = new Point(0, 0.35),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x00, 0x0A, 0x0E, 0x16) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xCC, 0x0A, 0x0E, 0x16) }
                }
            }
        });
        var heroLabel = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 16, 12), Spacing = 2 };
        heroLabel.Children.Add(new TextBlock { Text = game.DisplayName, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = PureWhiteBrush, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
        heroLabel.Children.Add(new TextBlock { Text = "官方宣传图 · 按 A 查看高清预览", FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromArgb(0xD8, 0xEC, 0xF4, 0xFF)) });
        heroCard.Children.Add(heroLabel);
        stack.Children.Add(RegisterCustomDetailCard(heroCard, () => PreviewImagePath(game.HeroPath ?? game.CoverPath, game.DisplayName), 14, innerBg, border));

        // Switch 简洁三联规格卡（纯信息展示）
        var playtime = GameLibraryPlatformDataService.GetPlaytime(game);
        var specGrid = new Grid { ColumnSpacing = 10 };
        specGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        specGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        specGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var ptText = playtime.TotalSeconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(playtime.TotalSeconds) : "0 分钟";
        var lastText = game.LastLaunched is { } dt ? FormatRelativeTime(dt) : "尚未开启";
        var thirdLabel = _customDetailAchievements is { TotalCount: > 0 } ? "成就完成度" : "软件容量";
        var thirdVal = _customDetailAchievements is { TotalCount: > 0 } ach
            ? $"{ach.UnlockedCount}/{ach.TotalCount} ({Math.Round(ach.ProgressPercent):0}%)"
            : (_customDetailInstallSizeBytes is > 0 ? GameLibraryPlatformDataService.FormatFileSize(_customDetailInstallSizeBytes.Value) : "读取中");

        var c0 = CreateSwitchSpecCell("游玩时间", ptText, innerBg, border);
        var c1 = CreateSwitchSpecCell("上次游玩", lastText, innerBg, border);
        var c2 = CreateSwitchSpecCell(thirdLabel, thirdVal, innerBg, border);
        Grid.SetColumn(c0, 0); Grid.SetColumn(c1, 1); Grid.SetColumn(c2, 2);
        specGrid.Children.Add(c0); specGrid.Children.Add(c1); specGrid.Children.Add(c2);
        stack.Children.Add(specGrid);

        // [1] Switch 软件介绍卡片
        var about = new StackPanel { Spacing = 10, Padding = new Thickness(18, 15, 18, 15) };
        var hdr = new Grid();
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hdr.Children.Add(new TextBlock { Text = "软件介绍", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
        var more = new TextBlock { Text = "查看完整资料 ›", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(more, 1);
        hdr.Children.Add(more);
        about.Children.Add(hdr);

        var tagRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) tagRow.Children.Add(CreateSwitchTagPill(game.Metadata.Genre, tinted: true));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) tagRow.Children.Add(CreateSwitchTagPill(game.Metadata.Year, tinted: false));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Developer)) tagRow.Children.Add(CreateSwitchTagPill(game.Metadata.Developer, tinted: false));
        if (tagRow.Children.Count > 0) about.Children.Add(tagRow);

        about.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(game.Description)
                ? game.Description.Trim()
                : "暂未收录软件简介，点击查看完整信息或在左侧「软件管理」中匹配官方资料。",
            FontSize = 13.5,
            LineHeight = 21,
            Foreground = SwitchPrimaryInkBrush,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 5,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(RegisterCustomDetailCard(about, () => ShowGameAboutDialog(game, _customDetailCoverBmp), 14, innerBg, border));

        return stack;
    }

    private UIElement BuildSwitchProgressTab(GameLibraryEntry game)
    {
        _customDetailContentColumns = 1;
        var light = IsSwitchLightSurfaceActive;
        var innerBg = light ? SwitchLightInnerCardBg : SwitchDarkInnerCardBg;
        var border = SwitchBorderBrush;
        var stack = new StackPanel { Spacing = 14 };

        var mem = _customDetailMemory ?? GameLibraryPlatformDataService.BuildGameMemories(game);
        var actCard = new StackPanel { Spacing = 12, Padding = new Thickness(18, 16, 18, 16) };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new TextBlock { Text = $"游玩记录 · {mem.MilestoneTitle}", FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
        var more = new TextBlock { Text = "回忆详情 ›", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(more, 1);
        top.Children.Add(more);
        actCard.Children.Add(top);
        actCard.Children.Add(BuildKpiSummaryStrip(mem, isSwitch: true));
        actCard.Children.Add(BuildMini7DayActivityStrip(mem.Recent7Days));
        stack.Children.Add(RegisterCustomDetailCard(actCard, () => ShowGameMemoryDialog(game, _customDetailCoverBmp, mem), 14, innerBg, border));

        if (_customDetailAchievements is { TotalCount: > 0 } ach)
        {
            var achCard = new StackPanel { Spacing = 10, Padding = new Thickness(18, 16, 18, 16) };
            var ah = new Grid();
            ah.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ah.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ah.Children.Add(new TextBlock { Text = $"{ach.PlatformName} 成就 ({ach.UnlockedCount}/{ach.TotalCount})", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush });
            var am = new TextBlock { Text = $"{Math.Round(ach.ProgressPercent):0}% · 全部 ›", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = SwitchTitleAccentBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(am, 1);
            ah.Children.Add(am);
            achCard.Children.Add(ah);

            // Switch 蓝色进度条
            var bar = new Grid { Height = 6, CornerRadius = new CornerRadius(3), Background = border };
            var fill = Math.Clamp(ach.ProgressPercent, 0.5, 100.0);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fill, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100.0 - fill), GridUnitType.Star) });
            var fillRect = new Border { CornerRadius = new CornerRadius(3), Background = Switch2FocusGradientBrush };
            Grid.SetColumn(fillRect, 0);
            bar.Children.Add(fillRect);
            achCard.Children.Add(bar);

            foreach (var item in ach.Items.OrderByDescending(i => i.Unlocked).ThenByDescending(i => i.UnlockedAt ?? DateTimeOffset.MinValue).Take(6))
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(CreateAchievementIconTile(item, size: 34, cornerRadius: 8, isSwitch: true));
                var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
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
                if (!string.IsNullOrWhiteSpace(sub))
                {
                    textStack.Children.Add(new TextBlock
                    {
                        Text = sub,
                        FontSize = 11,
                        Foreground = SwitchSecondaryInkBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 1
                    });
                }
                Grid.SetColumn(textStack, 1);
                row.Children.Add(textStack);
                achCard.Children.Add(row);
            }
            stack.Children.Add(RegisterCustomDetailCard(achCard, () => ShowTrophySummaryDialog(game, ach), 14, innerBg, border));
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
            loading.Children.Add(new TextBlock { Text = "正在接收最新软件资讯…", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = SwitchPrimaryInkBrush });
            loading.Children.Add(new TextBlock { Text = "完成后将自动显示官方更新与新闻。", FontSize = 12.5, Foreground = SwitchSecondaryInkBrush });
            return RegisterCustomDetailCard(loading, () => ShowToast("正在接收最新资讯，请稍候…"), 14, innerBg, border);
        }

        if (_customDetailNews is not { Count: > 0 } items)
        {
            _customDetailContentColumns = 1;
            var empty = new StackPanel { Spacing = 6, Padding = new Thickness(18, 18, 18, 18) };
            empty.Children.Add(new TextBlock { Text = "暂未找到相关资讯", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = SwitchPrimaryInkBrush });
            empty.Children.Add(new TextBlock { Text = "按 A 重新获取该软件的最新消息。", FontSize = 12.5, Foreground = SwitchTitleAccentBrush });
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
            var card = new Grid { RowDefinitions = { new RowDefinition { Height = new GridLength(122) }, new RowDefinition { Height = GridLength.Auto } } };

            var imgHost = new Grid { Background = light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg };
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

    private Border CreateSwitchSpecCell(string label, string value, Brush bg, Brush border)
    {
        var sp = new StackPanel { Spacing = 3 };
        sp.Children.Add(new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = SwitchSecondaryInkBrush });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = SwitchPrimaryInkBrush, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 11, 14, 11),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Child = sp
        };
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

    private void OnCustomDetailBackClicked(object sender, RoutedEventArgs e)
    {
        ExitCustomDetailView();
    }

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
                    => IsSwitchTheme ? "软件管理" : "管理游戏",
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
