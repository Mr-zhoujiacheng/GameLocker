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
    private BigScreenTheme _bigScreenTheme = BigScreenTheme.PlayStation;

    private bool IsXboxTheme => _bigScreenTheme == BigScreenTheme.Xbox;
    private bool IsSwitchTheme => _bigScreenTheme == BigScreenTheme.Switch;
    private readonly Dictionary<DependencyObject, Brush> _switchSavedInk = new();
    private bool UsesCustomHomeStage => IsXboxTheme || IsSwitchTheme;

    // ---- 主题驱动几何尺寸：PS5 顶部小圆角 | Xbox 英雄大磁贴 | Switch 巨型方标 ----

    private double _appliedStripTileSize;

    private double ThemeUiScale
    {
        get
        {
            var h = 0.0;
            try { h = XamlRoot?.Size.Height ?? 0; } catch { /* 页面尚未挂到窗口 */ }
            if (h < 200) h = ActualHeight;
            if (h < 200) h = 1080;
            return Math.Clamp(h / 1080.0, 0.68, 1.0);
        }
    }

    private double TileUnselectedSize => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => Math.Round(148.0 * ThemeUiScale),
        BigScreenTheme.Switch => Math.Round(248.0 * ThemeUiScale),
        _ => 100.0
    };

    private double TileSelectedSize => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => Math.Round(216.0 * ThemeUiScale),
        BigScreenTheme.Switch => Math.Round(268.0 * ThemeUiScale),
        _ => 140.0
    };

    private double TileUnselectedScale => TileUnselectedSize / TileSelectedSize;

    private double TileSpacing => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => Math.Round(14.0 * ThemeUiScale),
        BigScreenTheme.Switch => Math.Round(28.0 * ThemeUiScale),
        _ => 4.0
    };

    private double TileArtCornerRadius => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 8.0,
        BigScreenTheme.Switch => 16.0,
        _ => 20.0
    };

    private double TileFocusRingCornerRadius => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 11.0,
        BigScreenTheme.Switch => 20.0,
        _ => 25.0
    };

    private double TileHaloCornerRadius => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 13.0,
        BigScreenTheme.Switch => 22.0,
        _ => 27.0
    };

    private double TileFocusBorderThickness => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 3.5,
        BigScreenTheme.Switch => 4.0,
        _ => 1.6
    };

    private double XboxHomeCardHeight => Math.Round(164.0 * ThemeUiScale);

    private double XboxHomeCardBlockHeight => XboxHomeCardHeight + Math.Round(22.0 * ThemeUiScale);

    private double ThemeCardCornerRadius => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 8.0,
        BigScreenTheme.Switch => 10.0,
        _ => 20.0
    };

    private double ThemeShelfCornerRadius => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 8.0,
        BigScreenTheme.Switch => 10.0,
        _ => 16.0
    };

    private double ThemeAllGamesCardCornerRadius => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 8.0,
        BigScreenTheme.Switch => 8.0,
        _ => 16.0
    };

    private double ThemeAllGamesCardGap => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 12.0,
        BigScreenTheme.Switch => 18.0,
        _ => 4.0
    };

    private double ThemeAllGamesTargetCardWidth => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 208.0,
        BigScreenTheme.Switch => 220.0,
        _ => 190.0
    };

    // ---- 主题动态色板 ----

    private Color ThemeAccentColor => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => Color.FromArgb(0xFF, 0x3B, 0xB8, 0x3B),
        BigScreenTheme.Switch => Color.FromArgb(0xFF, 0x2F, 0x80, 0xED),
        _ => Color.FromArgb(0xFF, 0x60, 0xC8, 0xFF)
    };

    private SolidColorBrush ThemeAccentBrush => new(ThemeAccentColor);

    private SolidColorBrush ThemeFocusRingBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => new(Color.FromArgb(0xFF, 0x3B, 0xB8, 0x3B)),
        BigScreenTheme.Switch => new(Color.FromArgb(0xFF, 0x2F, 0x80, 0xED)),
        _ => FocusRingBrush
    };

    private SolidColorBrush ThemeSoftFocusRingBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => new(Color.FromArgb(0xCC, 0x4C, 0xE0, 0x4C)),
        BigScreenTheme.Switch => new(Color.FromArgb(0xCC, 0x38, 0xC6, 0xF4)),
        _ => SoftFocusRingBrush
    };

    private SolidColorBrush ThemeHaloGlowBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => new(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)),
        BigScreenTheme.Switch => new(Color.FromArgb(0xE8, 0x38, 0xC6, 0xF4)),
        _ => HaloGlowBrush
    };

    private SolidColorBrush ThemeTopBarFocusFill => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => new(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF)),
        BigScreenTheme.Switch => new(Color.FromArgb(0x22, 0x2F, 0x80, 0xED)),
        _ => TopBarFocusFill
    };

    private SolidColorBrush ThemeTopBarIdleIconBg => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => ClearBrush,
        BigScreenTheme.Switch => ClearBrush,
        _ => ClearBrush
    };

    private SolidColorBrush ThemeTopBarIdleIconBorder => ClearBrush;

    private SolidColorBrush ThemeCardSurfaceBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => new(Color.FromArgb(0xFF, 0x1A, 0x1E, 0x24)),
        BigScreenTheme.Switch => new(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
        _ => CardDarkBg
    };

    private SolidColorBrush ThemeCardIdleBorderBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF)),
        BigScreenTheme.Switch => new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF)),
        _ => new(Color.FromArgb(0x6E, 0x60, 0xC8, 0xFF))
    };

    private SolidColorBrush ThemeSecondaryIdleBorderBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF)),
        BigScreenTheme.Switch => new(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
        _ => SecondaryPillIdleBorder
    };

    private SolidColorBrush ThemeTabIndicatorBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => new(Color.FromArgb(0xFF, 0x3B, 0xB8, 0x3B)),
        BigScreenTheme.Switch => new(Color.FromArgb(0xFF, 0x2F, 0x80, 0xED)),
        _ => new(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF))
    };

    // Switch 主页只留极淡壁纸色晕；详情页再抬高。图片与预告视频共用同一透明度。
    private double ThemeHeroBackdropOpacity => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 1.0,
        BigScreenTheme.Switch => (_detailExpanded || _libraryDetailGame is not null || _allGamesOpen) ? 0.22 : 0.0,
        _ => 0.94
    };

    private double ThemeCoverFallbackOpacity => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 0.72,
        BigScreenTheme.Switch => (_detailExpanded || _libraryDetailGame is not null || _allGamesOpen) ? 0.16 : 0.0,
        _ => 0.44
    };

    private double ThemeTrailerVideoOpacity => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 0.96,
        BigScreenTheme.Switch => ThemeHeroBackdropOpacity,
        _ => 0.78
    };

    // ---- 三套主题完全独立的舞台纵向布局 ----

    private double GetCollapsedTopRowOffset()
    {
        // 当处于「全部游戏预览」或「空库/添加游戏引导」态时，封面行必须贴顶（Y=0），彻底杜绝与下方预览文案重叠
        if (SelectedGame is null
            || AllGamesPreviewView?.Visibility == Visibility.Visible
            || EmptyLibraryView?.Visibility == Visibility.Visible)
            return 0.0;

        var stageH = MainStage.ActualHeight > 100 ? MainStage.ActualHeight : 684.0;
        return _bigScreenTheme switch
        {
            // Xbox：磁贴行底对齐，紧贴下方四张大海报卡，上半屏留给全出血壁纸
            BigScreenTheme.Xbox => Math.Max(
                8.0,
                Math.Round(stageH - XboxHomeCardBlockHeight - (TileSelectedSize + 18.0) - 6.0)),
            // Switch 2：标题、大方标和白色胶囊坞作为一组，在顶栏与底栏之间垂直居中
            BigScreenTheme.Switch => GetSwitchHomeCenteredOffset(),
            // PlayStation 5：紧凑贴顶横排
            _ => 0.0
        };
    }

    private double GetSwitchHomeCenteredOffset()
    {
        var stageH = MainStage?.ActualHeight > 100 ? MainStage.ActualHeight : 684.0;
        var titleAndTiles = TopRowStage?.ActualHeight > TileSelectedSize
            ? TopRowStage.ActualHeight
            : 46.0 + TileSelectedSize + 24.0;
        var gap = Math.Round(22.0 * ThemeUiScale);
        var dockH = SwitchHomeStage?.ActualHeight > 40
            ? SwitchHomeStage.ActualHeight
            : Math.Round(112.0 * ThemeUiScale);
        var groupH = titleAndTiles + gap + dockH;
        var free = Math.Max(0.0, stageH - groupH);
        // 整组居中，略向上收一点，让胶囊落在下三分之一，底部不再空出一大块
        var offset = Math.Round(free * 0.46);
        var maxOffset = Math.Max(12.0, stageH - groupH - 10.0);
        return Math.Clamp(offset, 12.0, maxOffset);
    }

    private double GetStripTileRestY(bool selected) => _bigScreenTheme switch
    {
        // Xbox：底边精准齐平，选中主磁贴向上高高拔起
        BigScreenTheme.Xbox => selected ? 0.0 : Math.Round((TileSelectedSize - 7.0) * (1.0 - TileUnselectedScale)),
        // Switch：垂直居中对齐，选中大图标均匀向外舒展
        BigScreenTheme.Switch => selected ? 0.0 : Math.Round((TileSelectedSize - TileUnselectedSize) * 0.5),
        // PS5：顶边精准齐平
        _ => selected ? 0.0 : 2.0
    };

    private void SyncThemeTopBarVisibility()
    {
        if (TopBar is null || XboxTopBar is null || SwitchTopBar is null) return;
        var hideAll = _allGamesOpen;
        TopBar.Visibility = !hideAll && !IsXboxTheme && !IsSwitchTheme ? Visibility.Visible : Visibility.Collapsed;
        XboxTopBar.Visibility = !hideAll && IsXboxTheme ? Visibility.Visible : Visibility.Collapsed;
        SwitchTopBar.Visibility = !hideAll && IsSwitchTheme ? Visibility.Visible : Visibility.Collapsed;
        if (XboxCenterDock is not null)
            XboxCenterDock.Visibility = SearchBoxHost?.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- 完整主题应用入口 ----

    private void ApplyBigScreenTheme(BigScreenTheme theme, bool rebuildContent = true)
    {
        _bigScreenTheme = theme;
        if (!IsLoaded && RootGrid is null) return;

        // 切换独立原生顶栏（严格互斥，且「全部游戏」覆层打开时统一隐藏，杜绝电池/时钟重叠）
        SyncThemeTopBarVisibility();

        // 同步顶栏导航列表
        RebuildActiveTopBarButtons();

        ApplyBackdropTheme();
        ApplyTopBarTheme();
        ApplyDetailChromeTheme();
        ApplyAllGamesThemeChrome();
        ApplyBottomHintBarTheme();
        ApplySwitchLightChrome();
        if (XboxHomeCardRow is not null)
        {
            XboxHomeCardRow.Height = XboxHomeCardHeight;
            foreach (var card in new[] { XboxBentoPlayBtn, XboxHomeBrowseBtn, XboxBentoPlaytimeBtn, XboxBentoSettingsBtn })
            {
                card.Height = XboxHomeCardHeight;
                card.MinHeight = 0;
            }
        }

        GameStripPanel.Height = TileSelectedSize + 12;
        ApplyXboxTileRowDock();
        _appliedStripTileSize = TileSelectedSize;
        SwitchSelectedTitleHost.Visibility = IsSwitchTheme ? Visibility.Visible : Visibility.Collapsed;
        UpdateSwitchTitleBanner();
        SyncCustomHomeStageVisibility();

        if (!_detailExpanded)
        {
            TopRowTransform.TranslateY = IsXboxTheme ? 0 : GetCollapsedTopRowOffset();
            DetailStageTransform.TranslateY = GetCollapsedDetailOffset();
        }

        if (rebuildContent && _stripSlots.Count > 0)
        {
            BuildGameStrip();
            for (var i = 0; i < _stripSlots.Count; i++)
                ApplyStripTileState(_stripSlots[i], i, selected: i == _selectedStripIndex, animate: false);
            ApplySwitchDockPlacement();
            if (_allGamesOpen)
            {
                RebuildAllGamesGrid(preserveSelection: true);
            }
            else if (SelectedGame is { } cur)
            {
                UpdateGameDetailHeader(cur);
                RenderBottomDetailOverview(cur);
            }
            else if (SelectedStripSlot?.Kind == StripTileKind.AllGames)
            {
                UpdateAllGamesPreviewView();
            }
        }

        var activeBg = _backdropUsingA ? BackdropImageA : BackdropImageB;
        if (activeBg.Source is not null && activeBg.Opacity > 0.01)
            activeBg.Opacity = SelectedGame?.HeroPath is not null ? ThemeHeroBackdropOpacity : ThemeCoverFallbackOpacity;

        RefreshSystemStatus();
        RebuildDetailActionButtonsList();
        UpdateFocusVisuals();
    }

    private void RebuildActiveTopBarButtons()
    {
        _topBarButtons.Clear();
        switch (_bigScreenTheme)
        {
            case BigScreenTheme.Xbox:
                _topBarButtons.AddRange([
                    XboxNavAllGamesBtn, XboxNavGamesBtn, XboxNavFavoritesBtn, XboxNavAddBtn,
                    XboxNavMuteBtn, XboxNavBgModeBtn, XboxNavSearchBtn, XboxNavSettingsBtn
                ]);
                break;
            case BigScreenTheme.Switch:
                _topBarButtons.AddRange([
                    SwitchNavGamesBtn, SwitchNavFavoritesBtn
                ]);
                break;
            default:
                _topBarButtons.AddRange([
                    GamesTabButton, FavoritesTabButton,
                    MuteVideoButton, BackgroundModeButton, SearchIconButton, SettingsIconButton
                ]);
                break;
        }
        _topBarFocusIndex = Math.Clamp(_topBarFocusIndex, 0, Math.Max(0, _topBarButtons.Count - 1));
    }

    private void SyncCustomHomeStageVisibility()
    {
        if (XboxHomeStage is null || SwitchHomeStage is null) return;
        var onCustomHome = UsesCustomHomeStage && !_detailExpanded && _libraryDetailGame is null
            && !_allGamesOpen && EmptyLibraryView.Visibility != Visibility.Visible
            && AllGamesPreviewView.Visibility != Visibility.Visible;

        var showXboxHome = onCustomHome && IsXboxTheme && SelectedGame is not null;
        var showSwitchHome = onCustomHome && IsSwitchTheme && SelectedGame is not null;

        XboxHomeStage.Visibility = showXboxHome ? Visibility.Visible : Visibility.Collapsed;
        XboxHomeStage.Opacity = showXboxHome ? 1.0 : 0.0;
        XboxHomeStage.IsHitTestVisible = showXboxHome;

        SwitchHomeStage.Visibility = showSwitchHome ? Visibility.Visible : Visibility.Collapsed;
        SwitchHomeStage.Opacity = showSwitchHome ? 1.0 : 0.0;
        SwitchHomeStage.IsHitTestVisible = showSwitchHome;

        // 防止「全部游戏预览」/「空库引导」与上方磁贴行重叠：按磁贴行真实底边留白，并同步封面行位置
        ApplyXboxTileRowDock();
        if (!_detailExpanded && TopRowTransform is not null)
            TopRowTransform.TranslateY = IsXboxTheme ? 0 : GetCollapsedTopRowOffset();
        var rowBottom = (TopRowTransform?.TranslateY ?? 0)
            + (TopRowStage?.ActualHeight > 40 ? TopRowStage.ActualHeight : TileSelectedSize + 48.0);
        var stripClearance = Math.Max(TileSelectedSize + 64.0, rowBottom + 32.0);
        if (AllGamesPreviewView is not null)
            AllGamesPreviewView.Margin = new Thickness(52, stripClearance, 52, 24);
        if (EmptyLibraryView is not null)
            EmptyLibraryView.Margin = _stripSlots.Count > 0 ? new Thickness(0, stripClearance, 0, 0) : new Thickness(0);
        if (SwitchSelectedTitleHost is not null && IsSwitchTheme
            && (AllGamesPreviewView?.Visibility == Visibility.Visible || EmptyLibraryView?.Visibility == Visibility.Visible))
            SwitchSelectedTitleHost.Visibility = Visibility.Collapsed;

        ApplySwitchDockPlacement();

        // Xbox / Switch 主页态彻底隐藏 PS5 半截详情区与底部半遮盖暗纱，保持纯粹主机主页构图；
        // 进入详情展开态或从「全部游戏」点进详情页时再展示完整三排详情流。
        if (UsesCustomHomeStage && !_detailExpanded && _libraryDetailGame is null)
        {
            DetailStage.Opacity = 0;
            DetailStage.Visibility = Visibility.Collapsed;
            DetailStage.IsHitTestVisible = false;
            PeekBottomScrim.Visibility = Visibility.Collapsed;
        }
        else if (SelectedGame is not null && !_allGamesOpen)
        {
            DetailStage.Visibility = Visibility.Visible;
            DetailStage.Opacity = 1;
            DetailStage.IsHitTestVisible = true;
            PeekBottomScrim.Visibility = !UsesCustomHomeStage && !_detailExpanded ? Visibility.Visible : Visibility.Collapsed;
        }

        ApplySwitchDockPlacement();
        ApplySwitchDetailScrim();

        // Switch 主题同步动态氛围壁纸透明度
        if (IsSwitchTheme && BackdropImageA is not null && BackdropImageB is not null)
        {
            var activeBg = _backdropUsingA ? BackdropImageA : BackdropImageB;
            if (activeBg.Source is not null)
                activeBg.Opacity = SelectedGame?.HeroPath is not null ? ThemeHeroBackdropOpacity : ThemeCoverFallbackOpacity;
        }
    }

    private void ApplyXboxTileRowDock()
    {
        if (TopRowStage is null) return;
        var previewOpen = AllGamesPreviewView?.Visibility == Visibility.Visible
            || EmptyLibraryView?.Visibility == Visibility.Visible;
        if (IsXboxTheme && !_detailExpanded && _libraryDetailGame is null && !_allGamesOpen && !previewOpen)
        {
            TopRowStage.VerticalAlignment = VerticalAlignment.Bottom;
            TopRowStage.Margin = new Thickness(0, 0, 0, XboxHomeCardBlockHeight + 4);
            if (TopRowTransform is not null) TopRowTransform.TranslateY = 0;
        }
        else
        {
            TopRowStage.VerticalAlignment = VerticalAlignment.Top;
            TopRowStage.Margin = new Thickness(0);
        }
    }

    private void ApplySwitchDockPlacement()
    {
        if (SwitchHomeStage is null) return;
        if (!IsSwitchTheme)
        {
            SwitchHomeStage.VerticalAlignment = VerticalAlignment.Bottom;
            SwitchHomeStage.Margin = new Thickness(48, 0, 48, 28);
            return;
        }

        // 用磁贴行的真实高度定位，避免圆钮压到巨型方标上
        var rowBottom = (TopRowTransform?.TranslateY ?? GetCollapsedTopRowOffset())
            + (TopRowStage?.ActualHeight > 40 ? TopRowStage.ActualHeight : TileSelectedSize + 64.0);
        var stageH = MainStage?.ActualHeight > 100 ? MainStage.ActualHeight : 684.0;
        // 白色胶囊坞跟在大方标下方，整组位置由居中偏移决定
        var gap = Math.Round(22.0 * ThemeUiScale);
        var top = rowBottom + gap;
        var dockH = SwitchHomeStage.ActualHeight > 40 ? SwitchHomeStage.ActualHeight : 112.0;
        var maxTop = Math.Max(120.0, stageH - dockH - 10.0);
        SwitchHomeStage.VerticalAlignment = VerticalAlignment.Top;
        SwitchHomeStage.HorizontalAlignment = HorizontalAlignment.Center;
        SwitchHomeStage.Margin = new Thickness(48, Math.Min(top, maxTop), 48, 0);

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsSwitchTheme || SwitchHomeStage is null || TopRowStage is null || _detailExpanded) return;
            // 预览/空库态必须保持磁贴贴顶，避免延迟回调把封面行重新居中后压住「全部游戏」文案
            var previewOpen = AllGamesPreviewView?.Visibility == Visibility.Visible
                || EmptyLibraryView?.Visibility == Visibility.Visible
                || _allGamesOpen;
            if (previewOpen)
            {
                if (TopRowTransform is not null)
                    TopRowTransform.TranslateY = 0;
                return;
            }
            if (TopRowTransform is not null)
                TopRowTransform.TranslateY = GetSwitchHomeCenteredOffset();
            var settledRow = (TopRowTransform?.TranslateY ?? 0) + TopRowStage.ActualHeight;
            var settled = settledRow + Math.Round(22.0 * ThemeUiScale);
            var measuredDock = SwitchHomeStage.ActualHeight > 40 ? SwitchHomeStage.ActualHeight : 112.0;
            var limit = Math.Max(120.0, (MainStage?.ActualHeight ?? 684.0) - measuredDock - 10.0);
            SwitchHomeStage.Margin = new Thickness(48, Math.Min(settled, limit), 48, 0);
        });
    }

    private void ApplySwitchDetailScrim()
    {
        if (!IsSwitchTheme || BackdropVerticalScrim is null) return;
        var detail = _detailExpanded || _libraryDetailGame is not null;
        BackdropVerticalScrim.Background = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0.00, Color = Color.FromArgb(detail ? (byte)0xC8 : (byte)0x00, 0xEC, 0xEC, 0xEF) },
                new GradientStop { Offset = 0.45, Color = Color.FromArgb(detail ? (byte)0xB0 : (byte)0x00, 0xF0, 0xF0, 0xF3) },
                new GradientStop { Offset = 1.00, Color = Color.FromArgb(detail ? (byte)0xE0 : (byte)0x00, 0xEC, 0xEC, 0xEF) }
            }
        };
    }

    private void UpdateXboxAndSwitchHomeData(GameLibraryEntry game)
    {
        if (XboxHeroGameTitle is null) return;
        var playtime = GameLibraryPlatformDataService.GetPlaytime(game);
        var (playNum, playUnit) = GameLibraryPlatformDataService.FormatPlaytimeParts(playtime.TotalSeconds);
        var running = _runningGameIds.Contains(game.Id);
        var modInPack = GameLibraryCardCatalog.IsCardInPack(SettingsService.Current.GameLibraryCardPack, GameLibraryCardIds.Mod);

        // ---- Xbox 顶栏玩家摘要 & Bento 瓷砖数据 ----
        var totalHours = _allGames.Sum(g => GameLibraryPlatformDataService.GetPlaytime(g).TotalSeconds) / 3600.0;
        XboxProfileSummaryText.Text = totalHours >= 0.1
            ? $"{_allGames.Count} 款游戏 · {totalHours:0.0}h"
            : $"{_allGames.Count} 款游戏";

        XboxHeroGameTitle.Text = game.DisplayName;
        RefreshXboxHomeCards(game);
        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(game.Platform)) metaParts.Add(game.Platform);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) metaParts.Add(game.Metadata.Genre);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) metaParts.Add(game.Metadata.Year);
        XboxHeroMetaLine.Text = string.Join("  ·  ", metaParts);
        XboxHeroRunningPill.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

        XboxBentoPlayLabel.Text = running ? "继续游戏" : "开始游玩";
        XboxBentoPlayEyebrow.Text = running ? "正在运行" : (string.IsNullOrWhiteSpace(game.Platform) ? "本地启动" : game.Platform);
        XboxBentoPlaySub.Text = running ? "按 A 切回游戏画面" : "按 A 或点击立即启动";

        XboxBentoPlaytimeNum.Text = playNum;
        XboxBentoPlaytimeUnit.Text = playUnit;
        XboxBentoLastPlayed.Text = StatsLastPlayedValue.Text;

        SyncXboxBentoAchievementCard();

        XboxBentoFavoriteIcon.Glyph = game.Favorite ? "\uEB52" : "\uEB51";
        XboxBentoFavoriteIcon.Foreground = game.Favorite ? HeartPinkBrush : PureWhiteBrush;
        XboxBentoFavoriteLabel.Text = game.Favorite ? "已喜欢" : "喜欢";
        XboxBentoStopBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        XboxBentoModBtn.Visibility = (!running && modInPack) ? Visibility.Visible : Visibility.Collapsed;
        SyncXboxBentoCloudButton();

        // ---- Switch 居中圆形系统图标栏数据 ----
        SwitchDockPlayLabel.Text = running ? "继续游戏" : "开始游玩";
        SwitchDockPlayBtn.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xE6, 0x00, 0x12));
        SwitchDockPlayIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        if (SwitchDockFocusLabel is not null && _focusZone != FocusZone.DetailActions)
            SwitchDockFocusLabel.Text = running ? "继续游戏" : "开始游玩";
        SwitchDockStopWrap.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        SwitchDockFavoriteIcon.Glyph = game.Favorite ? "\uEB52" : "\uEB51";
        SwitchDockFavoriteLabel.Text = game.Favorite ? "已喜欢" : "喜欢";
        SwitchDockModWrap.Visibility = (!running && modInPack) ? Visibility.Visible : Visibility.Collapsed;

        UpdateSwitchTitleBanner();
    }

    private void SyncXboxBentoAchievementCard()
    {
        if (XboxBentoAchTitle is null || StatsRightLabel is null) return;
        XboxBentoAchTitle.Text = StatsRightLabel.Text;
        XboxBentoAchValue.Text = string.IsNullOrEmpty(StatsRightPrimaryUnit.Text)
            ? StatsAchievementValue.Text
            : $"{StatsAchievementValue.Text}{StatsRightPrimaryUnit.Text}";
        XboxBentoAchCount.Text = StatsRightBadge.Visibility == Visibility.Visible
            ? StatsRightBadgeText.Text
            : StatsInstallSizeValue.Text;
        XboxBentoAchFillCol.Width = StatsTrophyProgressTrack.Visibility == Visibility.Visible
            ? StatsTrophyProgressFillCol.Width
            : new GridLength(0.01, GridUnitType.Star);
        XboxBentoAchRestCol.Width = StatsTrophyProgressTrack.Visibility == Visibility.Visible
            ? StatsTrophyProgressRestCol.Width
            : new GridLength(100, GridUnitType.Star);
    }

    private void SyncXboxBentoCloudButton()
    {
        if (XboxBentoCloudBtn is null || CloudSaveStatusButton is null) return;
        var cloudVisible = CloudSaveStatusButton.Visibility == Visibility.Visible;
        XboxBentoCloudBtn.Visibility = cloudVisible ? Visibility.Visible : Visibility.Collapsed;
        if (cloudVisible)
        {
            XboxBentoCloudIcon.Glyph = CloudSaveMainIcon.Glyph;
            var isAlert = ReferenceEquals(CloudSaveMainIcon.Foreground, CloudFailedBrush)
                || ReferenceEquals(CloudSaveMainIcon.Foreground, CloudWarnBrush)
                || ReferenceEquals(CloudSaveMainIcon.Foreground, CloudUploadingBrush);
            XboxBentoCloudIcon.Foreground = isAlert ? CloudSaveMainIcon.Foreground : PureWhiteBrush;
            var tip = ToolTipService.GetToolTip(CloudSaveStatusButton);
            ToolTipService.SetToolTip(XboxBentoCloudBtn, tip);
        }
    }

    private void UpdateSwitchTitleBanner()
    {
        if (SwitchSelectedTitleText is null) return;
        if (!IsSwitchTheme)
        {
            SwitchSelectedTitleHost.Visibility = Visibility.Collapsed;
            return;
        }

        // 选中「全部游戏」时预览区自己有标题，浮层标题会压在磁贴上
        if (AllGamesPreviewView?.Visibility == Visibility.Visible
            || EmptyLibraryView?.Visibility == Visibility.Visible)
        {
            SwitchSelectedTitleHost.Visibility = Visibility.Collapsed;
            return;
        }

        // 选中「全部游戏 / 添加游戏」时也保留标题，避免标题行突然消失造成磁贴行跳动
        if (SelectedGame is { } game)
        {
            SwitchSelectedTitleHost.Visibility = Visibility.Visible;
            SwitchSelectedTitleText.Text = game.DisplayName;
            var playtime = GameLibraryPlatformDataService.GetPlaytime(game);
            var ptStr = playtime.TotalSeconds >= 60
                ? $" · {GameLibraryPlatformDataService.FormatPlaytime(playtime.TotalSeconds)}"
                : "";
            SwitchSelectedSubText.Text = (string.IsNullOrWhiteSpace(game.Platform) ? "本地软件" : game.Platform) + ptStr;
            SwitchSelectedSubBadge.Visibility = Visibility.Visible;
        }
        else if (SelectedStripSlot?.Kind == StripTileKind.AllGames)
        {
            SwitchSelectedTitleHost.Visibility = Visibility.Visible;
            SwitchSelectedTitleText.Text = "全部游戏";
            SwitchSelectedSubText.Text = $"共 {_filteredGames.Count} 款";
            SwitchSelectedSubBadge.Visibility = Visibility.Visible;
        }
        else if (SelectedStripSlot?.Kind == StripTileKind.AddGame)
        {
            SwitchSelectedTitleHost.Visibility = Visibility.Visible;
            SwitchSelectedTitleText.Text = "添加游戏";
            SwitchSelectedSubText.Text = "扫描或导入";
            SwitchSelectedSubBadge.Visibility = Visibility.Visible;
        }
        else
        {
            SwitchSelectedTitleHost.Visibility = Visibility.Collapsed;
            return;
        }

        // 跟随当前选中软件图标水平定位标题（还原 Switch Home 标题始终悬浮在当前选中磁贴正上方的特色）
        if (SwitchTitleTransform is not null)
        {
            var pitch = TileUnselectedSize + TileSpacing;
            var scrollX = GameStripScroll?.HorizontalOffset ?? 0;
            var rawX = Math.Max(0, _selectedStripIndex * pitch - scrollX);
            var stageW = MainStage.ActualWidth > 200 ? MainStage.ActualWidth : 1180.0;
            var maxX = Math.Max(0, stageW - 440.0);
            SwitchTitleTransform.X = Math.Clamp(rawX, 0, maxX);
        }
    }

    private void OnXboxExpandDetailsClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is null) return;
        PlayUiSound(UiSoundKind.Confirm);
        _focusZone = FocusZone.DetailRow1;
        _row1FocusIndex = 0;
        SetDetailExpanded(true, animate: true);
        UpdateFocusVisuals();
    }

    private void ApplyBackdropTheme()
    {
        switch (_bigScreenTheme)
        {
            case BigScreenTheme.Xbox:
                RootGrid.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x0D, 0x10));
                BackdropBaseBorder.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x0D, 0x10));
                // Xbox：上半屏壁纸完全打开，只给顶栏一点暗角，底部再托住大海报卡
                BackdropVerticalScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x66, 0x08, 0x0A, 0x0C) },
                        new GradientStop { Offset = 0.16, Color = Color.FromArgb(0x00, 0x08, 0x0A, 0x0C) },
                        new GradientStop { Offset = 0.52, Color = Color.FromArgb(0x00, 0x08, 0x0A, 0x0C) },
                        new GradientStop { Offset = 0.74, Color = Color.FromArgb(0x72, 0x08, 0x0A, 0x0C) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF2, 0x08, 0x0A, 0x0C) }
                    }
                };
                BackdropHorizontalScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.5),
                    EndPoint = new Point(1, 0.5),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x22, 0x0E, 0x11, 0x16) },
                        new GradientStop { Offset = 0.22, Color = Color.FromArgb(0x00, 0x0E, 0x11, 0x16) },
                        new GradientStop { Offset = 0.78, Color = Color.FromArgb(0x00, 0x0E, 0x11, 0x16) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x18, 0x0E, 0x11, 0x16) }
                    }
                };
                PeekBottomScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x0E, 0x11, 0x16) },
                        new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xC0, 0x0E, 0x11, 0x16) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x0E, 0x11, 0x16) }
                    }
                };
                break;

            case BigScreenTheme.Switch:
                // Switch 2 浅色 HOME：主页纯浅灰画布，详情页才透出淡壁纸
                RootGrid.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xEC, 0xEC, 0xEF));
                BackdropBaseBorder.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xEC, 0xEC, 0xEF));
                BackdropVerticalScrim.Background = new SolidColorBrush(Color.FromArgb(0x00, 0xEC, 0xEC, 0xEF));
                BackdropHorizontalScrim.Background = new SolidColorBrush(Color.FromArgb(0x00, 0xEC, 0xEC, 0xEF));
                PeekBottomScrim.Background = new SolidColorBrush(Color.FromArgb(0x00, 0xEC, 0xEC, 0xEF));
                break;

            default:
                RootGrid.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x06, 0x09, 0x11));
                BackdropBaseBorder.Background = new RadialGradientBrush
                {
                    Center = new Point(0.72, 0.22),
                    GradientOrigin = new Point(0.72, 0.22),
                    RadiusX = 0.85,
                    RadiusY = 0.85,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x14, 0x28, 0x4B) },
                        new GradientStop { Offset = 0.52, Color = Color.FromArgb(0xFF, 0x0A, 0x12, 0x24) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x05, 0x08, 0x10) }
                    }
                };
                BackdropVerticalScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xBA, 0x04, 0x07, 0x0F) },
                        new GradientStop { Offset = 0.16, Color = Color.FromArgb(0x4C, 0x05, 0x08, 0x10) },
                        new GradientStop { Offset = 0.34, Color = Color.FromArgb(0x16, 0x05, 0x08, 0x10) },
                        new GradientStop { Offset = 0.56, Color = Color.FromArgb(0x42, 0x06, 0x0A, 0x14) },
                        new GradientStop { Offset = 0.78, Color = Color.FromArgb(0xBC, 0x06, 0x0A, 0x14) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF5, 0x05, 0x08, 0x10) }
                    }
                };
                BackdropHorizontalScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.4),
                    EndPoint = new Point(1, 0.4),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x9C, 0x05, 0x08, 0x10) },
                        new GradientStop { Offset = 0.38, Color = Color.FromArgb(0x3A, 0x05, 0x08, 0x10) },
                        new GradientStop { Offset = 0.78, Color = Color.FromArgb(0x0E, 0x05, 0x08, 0x10) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x26, 0x05, 0x08, 0x10) }
                    }
                };
                PeekBottomScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x05, 0x08, 0x10) },
                        new GradientStop { Offset = 0.58, Color = Color.FromArgb(0xA8, 0x05, 0x08, 0x10) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF4, 0x05, 0x08, 0x10) }
                    }
                };
                break;
        }
    }

    private void ApplyTopBarTheme()
    {
        if (AllGamesLbText is not null && AllGamesRbText is not null)
        {
            AllGamesLbText.Text = IsSwitchTheme ? "L" : "LB";
            AllGamesRbText.Text = IsSwitchTheme ? "R" : "RB";
        }

        var searchRadius = IsXboxTheme ? new CornerRadius(12) : new CornerRadius(20);
        var searchBg = _bigScreenTheme switch
        {
            BigScreenTheme.Xbox => new SolidColorBrush(Color.FromArgb(0xF0, 0x1A, 0x1E, 0x24)),
            BigScreenTheme.Switch => new SolidColorBrush(Color.FromArgb(0xF8, 0xFF, 0xFF, 0xFF)),
            _ => (Brush)new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Color.FromArgb(0xC8, 0x12, 0x1B, 0x2D) },
                    new GradientStop { Offset = 1, Color = Color.FromArgb(0xD8, 0x09, 0x0F, 0x1C) }
                }
            }
        };
        var searchBorder = IsXboxTheme
            ? new SolidColorBrush(Color.FromArgb(0x88, 0x24, 0xE0, 0x60))
            : IsSwitchTheme
                ? new SolidColorBrush(Color.FromArgb(0xAA, 0x2F, 0x80, 0xED))
                : new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));
        SearchBox.Foreground = IsSwitchTheme
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x20, 0x24))
            : PureWhiteBrush;
        AllGamesSearchBox.Foreground = SearchBox.Foreground;
        ApplySearchChrome();

        SearchBoxHost.CornerRadius = searchRadius;
        SearchBoxHost.Background = searchBg;
        SearchBoxHost.BorderBrush = searchBorder;
        AllGamesSearchHost.CornerRadius = searchRadius;
        AllGamesSearchHost.Background = searchBg;
        AllGamesSearchHost.BorderBrush = searchBorder;

        RebuildTopTabsVisual();
    }

    private void ApplyDetailChromeTheme()
    {
        var primaryRadius = IsXboxTheme ? new CornerRadius(12) : new CornerRadius(24);
        var secondaryRadius = IsXboxTheme ? new CornerRadius(12) : new CornerRadius(23);

        switch (_bigScreenTheme)
        {
            case BigScreenTheme.Xbox:
                PlayPrimaryButton.CornerRadius = primaryRadius;
                PlayPrimaryButton.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0x10, 0x7C, 0x10) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0x1B, 0x9E, 0x1B) }
                    }
                };
                PlayPrimaryButton.Foreground = PureWhiteBrush;

                OpenAllGamesPrimaryButton.CornerRadius = primaryRadius;
                OpenAllGamesPrimaryButton.Background = PlayPrimaryButton.Background;
                OpenAllGamesPrimaryButton.Foreground = PureWhiteBrush;

                var xbSecondaryBg = new SolidColorBrush(Color.FromArgb(0xF0, 0x25, 0x29, 0x32));
                foreach (var btn in new[] { StopGameButton, FavoriteActionButton, GameSettingsActionButton, ModActionButton, CloudSaveStatusButton, AllGamesPreviewAddButton, BackToAllGamesButton })
                {
                    btn.CornerRadius = secondaryRadius;
                    btn.Background = xbSecondaryBg;
                }

                DetailStatsCard.CornerRadius = new CornerRadius(8);
                DetailStatsCard.Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x25, 0x29, 0x32));
                DetailStatsCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                DetailStatsLeftGlow.Background = new RadialGradientBrush
                {
                    Center = new Point(0.14, 0.14),
                    GradientOrigin = new Point(0.14, 0.14),
                    RadiusX = 0.65,
                    RadiusY = 0.95,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x28, 0x24, 0xE0, 0x60) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x24, 0xE0, 0x60) }
                    }
                };
                DetailPlatformBadge.CornerRadius = new CornerRadius(4);
                DetailPlatformBadge.Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x1B, 0x20, 0x26));
                DetailPlatformBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x24, 0xE0, 0x60));
                StatsPlaytimeIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x24, 0xE0, 0x60));
                StatsPlaytimeIconBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x46, 0x24, 0xE0, 0x60));
                StatsPlaytimeIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x4C, 0xF0, 0x80));
                StatsPlaytimeDot.Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0x24, 0xE0, 0x60));
                break;

            case BigScreenTheme.Switch:
                PlayPrimaryButton.CornerRadius = primaryRadius;
                PlayPrimaryButton.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0xE6, 0x1C, 0x34) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0xFF, 0x42, 0x56) }
                    }
                };
                PlayPrimaryButton.Foreground = PureWhiteBrush;

                OpenAllGamesPrimaryButton.CornerRadius = primaryRadius;
                OpenAllGamesPrimaryButton.Background = PlayPrimaryButton.Background;
                OpenAllGamesPrimaryButton.Foreground = PureWhiteBrush;

                var nsSecondaryBg = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
                foreach (var btn in new[] { StopGameButton, FavoriteActionButton, GameSettingsActionButton, ModActionButton, CloudSaveStatusButton, AllGamesPreviewAddButton, BackToAllGamesButton })
                {
                    btn.CornerRadius = secondaryRadius;
                    btn.Background = nsSecondaryBg;
                    btn.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x20, 0x24));
                }

                DetailStatsCard.CornerRadius = new CornerRadius(16);
                DetailStatsCard.Background = new SolidColorBrush(Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF));
                DetailStatsCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0x2F, 0x80, 0xED));
                DetailStatsLeftGlow.Background = new RadialGradientBrush
                {
                    Center = new Point(0.14, 0.14),
                    GradientOrigin = new Point(0.14, 0.14),
                    RadiusX = 0.65,
                    RadiusY = 0.95,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x26, 0x1C, 0xE8, 0xF5) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x1C, 0xE8, 0xF5) }
                    }
                };
                DetailPlatformBadge.CornerRadius = new CornerRadius(10);
                DetailPlatformBadge.Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x33, 0x37, 0x42));
                DetailPlatformBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x36, 0x1C, 0xE8, 0xF5));
                StatsPlaytimeIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x26, 0x1C, 0xE8, 0xF5));
                StatsPlaytimeIconBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0x1C, 0xE8, 0xF5));
                StatsPlaytimeIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x42, 0xEE, 0xFF));
                StatsPlaytimeDot.Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0x1C, 0xE8, 0xF5));
                break;

            default:
                PlayPrimaryButton.CornerRadius = primaryRadius;
                PlayPrimaryButton.Background = new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
                PlayPrimaryButton.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x10, 0x1B));

                OpenAllGamesPrimaryButton.CornerRadius = primaryRadius;
                OpenAllGamesPrimaryButton.Background = PlayPrimaryButton.Background;
                OpenAllGamesPrimaryButton.Foreground = PlayPrimaryButton.Foreground;

                var psSecondaryBg = new SolidColorBrush(Color.FromArgb(0x34, 0x19, 0x23, 0x38));
                foreach (var btn in new[] { StopGameButton, FavoriteActionButton, GameSettingsActionButton, ModActionButton, CloudSaveStatusButton, AllGamesPreviewAddButton, BackToAllGamesButton })
                {
                    btn.CornerRadius = secondaryRadius;
                    btn.Background = psSecondaryBg;
                }

                DetailStatsCard.CornerRadius = new CornerRadius(20);
                DetailStatsCard.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x92, 0x0D, 0x15, 0x28) },
                        new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xA0, 0x09, 0x10, 0x20) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xB4, 0x06, 0x0B, 0x16) }
                    }
                };
                DetailStatsCard.BorderBrush = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 0.45, Color = Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF) }
                    }
                };
                DetailStatsLeftGlow.Background = new RadialGradientBrush
                {
                    Center = new Point(0.16, 0.12),
                    GradientOrigin = new Point(0.16, 0.12),
                    RadiusX = 0.62,
                    RadiusY = 0.95,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x22, 0x60, 0xC8, 0xFF) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0x60, 0xC8, 0xFF) }
                    }
                };
                DetailPlatformBadge.CornerRadius = new CornerRadius(8);
                DetailPlatformBadge.Background = new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
                DetailPlatformBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
                StatsPlaytimeIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x24, 0x60, 0xC8, 0xFF));
                StatsPlaytimeIconBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x3C, 0x70, 0xD2, 0xFF));
                StatsPlaytimeIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x7A, 0xD4, 0xFF));
                StatsPlaytimeDot.Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0x60, 0xC8, 0xFF));
                break;
        }
    }

    private void ApplyAllGamesThemeChrome()
    {
        var tabRadius = IsXboxTheme ? new CornerRadius(10) : new CornerRadius(19);
        AllGamesTabAllButton.CornerRadius = tabRadius;
        AllGamesTabFavButton.CornerRadius = tabRadius;
        AllGamesTabAllIndicator.Background = ThemeTabIndicatorBrush;
        AllGamesTabFavIndicator.Background = IsSwitchTheme
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x45, 0x54))
            : ThemeTabIndicatorBrush;
        AllGamesSortButton.CornerRadius = IsXboxTheme ? new CornerRadius(10) : new CornerRadius(19);
        AllGamesSortButton.Background = _bigScreenTheme switch
        {
            BigScreenTheme.Xbox => new SolidColorBrush(Color.FromArgb(0xD8, 0x1B, 0x20, 0x25)),
            BigScreenTheme.Switch => new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            _ => new SolidColorBrush(Color.FromArgb(0x34, 0x19, 0x23, 0x38))
        };

        switch (_bigScreenTheme)
        {
            case BigScreenTheme.Xbox:
                AllGamesOverlay.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xF4, 0x0D, 0x11, 0x13) },
                        new GradientStop { Offset = 0.50, Color = Color.FromArgb(0xEC, 0x0E, 0x12, 0x14) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF8, 0x0A, 0x0C, 0x0E) }
                    }
                };
                AllGamesBackdropBase.Background = new RadialGradientBrush
                {
                    Center = new Point(0.76, 0.36),
                    GradientOrigin = new Point(0.76, 0.36),
                    RadiusX = 0.78,
                    RadiusY = 0.78,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x14, 0x52, 0x26) },
                        new GradientStop { Offset = 0.46, Color = Color.FromArgb(0xFF, 0x0E, 0x20, 0x14) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x0A, 0x0D, 0x0F) }
                    }
                };
                AllGamesBackdropGlow.Background = new RadialGradientBrush
                {
                    Center = new Point(0.58, 0.22),
                    GradientOrigin = new Point(0.58, 0.22),
                    RadiusX = 0.52,
                    RadiusY = 0.52,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x3C, 0x24, 0xE0, 0x60) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, 0x0A, 0x0D, 0x0F) }
                    }
                };
                AllGamesPreviewStatsCard.CornerRadius = new CornerRadius(8);
                AllGamesPreviewStatsCard.Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x25, 0x29, 0x32));
                AllGamesPreviewEyebrowBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x24, 0xE0, 0x60));
                AllGamesPreviewEyebrowBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x52, 0x24, 0xE0, 0x60));
                AllGamesPreviewEyebrowIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x4C, 0xF0, 0x80));
                break;

            case BigScreenTheme.Switch:
                AllGamesOverlay.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xEC, 0xEC, 0xEF));
                AllGamesBackdropBase.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xEC, 0xEC, 0xEF));
                AllGamesBackdropGlow.Background = new SolidColorBrush(Color.FromArgb(0x00, 0xEC, 0xEC, 0xEF));
                AllGamesPreviewStatsCard.CornerRadius = new CornerRadius(16);
                AllGamesPreviewStatsCard.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
                AllGamesPreviewEyebrowBadge.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x2F, 0x80, 0xED));
                AllGamesPreviewEyebrowBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x2F, 0x80, 0xED));
                AllGamesPreviewEyebrowIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x2F, 0x80, 0xED));
                break;

            default:
                AllGamesOverlay.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xEB, 0x06, 0x0A, 0x14) },
                        new GradientStop { Offset = 0.45, Color = Color.FromArgb(0xD4, 0x07, 0x0B, 0x16) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF2, 0x05, 0x08, 0x10) }
                    }
                };
                AllGamesBackdropBase.Background = new RadialGradientBrush
                {
                    Center = new Point(0.76, 0.36),
                    GradientOrigin = new Point(0.76, 0.36),
                    RadiusX = 0.78,
                    RadiusY = 0.78,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x1E, 0x46, 0x88) },
                        new GradientStop { Offset = 0.46, Color = Color.FromArgb(0xFF, 0x10, 0x22, 0x47) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x06, 0x0B, 0x16) }
                    }
                };
                AllGamesBackdropGlow.Background = new RadialGradientBrush
                {
                    Center = new Point(0.58, 0.22),
                    GradientOrigin = new Point(0.58, 0.22),
                    RadiusX = 0.52,
                    RadiusY = 0.52,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x3E, 0x38, 0xBD, 0xF8) },
                        new GradientStop { Offset = 0.55, Color = Color.FromArgb(0x14, 0x2B, 0x6C, 0xB0) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, 0x06, 0x0B, 0x16) }
                    }
                };
                AllGamesPreviewStatsCard.CornerRadius = new CornerRadius(16);
                AllGamesPreviewStatsCard.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x96, 0x11, 0x1D, 0x34) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xA6, 0x07, 0x0D, 0x1A) }
                    }
                };
                AllGamesPreviewEyebrowBadge.Background = new SolidColorBrush(Color.FromArgb(0x26, 0x38, 0xBD, 0xF8));
                AllGamesPreviewEyebrowBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0x60, 0xC8, 0xFF));
                AllGamesPreviewEyebrowIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x8C, 0xD8, 0xFF));
                break;
        }
    }

    private void ApplyBottomHintBarTheme()
    {
        if (HintABadge is null) return;
        SwitchHandheldBadge.Visibility = IsSwitchTheme ? Visibility.Visible : Visibility.Collapsed;

        switch (_bigScreenTheme)
        {
            case BigScreenTheme.Xbox:
                // 原生 Xbox 主页底部无硬分割线，彩色立体 ABXY 按钮直接悬在底部暗纱上
                BottomHintRule.Visibility = Visibility.Collapsed;
                BottomHintRule.Margin = new Thickness(0, 0, 0, 10);
                HintShoulderText.Text = "LB / RB";
                SetXboxDomeHintBadge(HintABadge, HintALetter, Color.FromArgb(0xFF, 0x52, 0xB0, 0x43), Color.FromArgb(0xFF, 0x10, 0x7C, 0x10), Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
                SetXboxDomeHintBadge(HintBBadge, HintBLetter, Color.FromArgb(0xFF, 0xF5, 0x54, 0x54), Color.FromArgb(0xFF, 0xB8, 0x1E, 0x1E), Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
                SetXboxDomeHintBadge(HintXBadge, HintXLetter, Color.FromArgb(0xFF, 0x42, 0xA2, 0xF8), Color.FromArgb(0xFF, 0x16, 0x5C, 0xB8), Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
                SetXboxDomeHintBadge(HintYBadge, HintYLetter, Color.FromArgb(0xFF, 0xFF, 0xD6, 0x42), Color.FromArgb(0xFF, 0xC8, 0x90, 0x08), Color.FromArgb(0xFF, 0x12, 0x14, 0x18));
                HintMenuIcon.Text = "\uE700";
                HintMenuIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xEE, 0xF5, 0xFF));
                HintMenuBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
                HintMenuBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));
                HintMenuBadge.BorderThickness = new Thickness(1.2);
                ApplyHintLabelInk(darkInk: false);
                RestoreDarkHintGlyphs();
                break;

            case BigScreenTheme.Switch:
                // Switch 2 浅色底栏：无分割线，黑色圆钮 + 深色文字
                BottomHintRule.Visibility = Visibility.Collapsed;
                HintShoulderText.Text = "L / R";
                var nsBlack = Color.FromArgb(0xFF, 0x1A, 0x1C, 0x20);
                var nsWhite = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
                SetSolidHintBadge(HintABadge, HintALetter, nsBlack, nsWhite);
                SetSolidHintBadge(HintBBadge, HintBLetter, nsBlack, nsWhite);
                SetSolidHintBadge(HintXBadge, HintXLetter, nsBlack, nsWhite);
                SetSolidHintBadge(HintYBadge, HintYLetter, nsBlack, nsWhite);
                HintMenuIcon.Text = "\uE710";
                HintMenuIcon.Foreground = new SolidColorBrush(nsWhite);
                HintMenuIcon.FontSize = 13;
                HintMenuBadge.Background = new SolidColorBrush(nsBlack);
                HintMenuBadge.BorderBrush = ClearBrush;
                HintMenuBadge.BorderThickness = new Thickness(0);
                ApplyHintLabelInk(darkInk: true);
                ApplySwitchHintGlyphs();
                break;

            default:
                BottomHintRule.Visibility = Visibility.Visible;
                BottomHintRule.Margin = new Thickness(0, 0, 0, 10);
                BottomHintRule.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 0.10, Color = Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 0.90, Color = Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF) }
                    }
                };
                HintShoulderText.Text = "LB / RB";
                SetSolidHintBadge(HintABadge, HintALetter, Color.FromArgb(0xF4, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xFF, 0x0A, 0x10, 0x1C));
                SetOutlinedHintBadge(HintBBadge, HintBLetter, Color.FromArgb(0x72, 0xFF, 0x75, 0x75), Color.FromArgb(0xFF, 0xFF, 0x82, 0x82));
                SetOutlinedHintBadge(HintXBadge, HintXLetter, Color.FromArgb(0x72, 0x5C, 0xC0, 0xFF), Color.FromArgb(0xFF, 0x74, 0xCA, 0xFF));
                SetOutlinedHintBadge(HintYBadge, HintYLetter, Color.FromArgb(0x72, 0xFF, 0xD2, 0x5E), Color.FromArgb(0xFF, 0xFF, 0xD8, 0x70));
                HintMenuIcon.Text = "\uE700";
                HintMenuIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xEE, 0xF5, 0xFF));
                HintMenuBadge.Background = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
                HintMenuBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));
                HintMenuBadge.BorderThickness = new Thickness(1.2);
                ApplyHintLabelInk(darkInk: false);
                RestoreDarkHintGlyphs();
                break;
        }
    }

    private void ApplySwitchHintGlyphs()
    {
        var ink = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x20, 0x24));
        var white = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        if (HintDpadH is not null) HintDpadH.Fill = ink;
        if (HintDpadV is not null) HintDpadV.Fill = ink;
        if (HintDpadBadge is not null)
        {
            HintDpadBadge.Background = new SolidColorBrush(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));
            HintDpadBadge.BorderBrush = ink;
        }
        if (HintShoulderBadge is not null)
        {
            HintShoulderBadge.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
            HintShoulderBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x1E, 0x20, 0x24));
        }
        if (HintShoulderText is not null) HintShoulderText.Foreground = ink;
        HintALetter.Foreground = white;
        HintBLetter.Foreground = white;
        HintXLetter.Foreground = white;
        HintYLetter.Foreground = white;
        HintMenuIcon.Text = "\uE710";
        HintMenuIcon.FontSize = 13;
        HintMenuIcon.Foreground = white;
        if (AllGamesLbBadge is not null)
        {
            AllGamesLbBadge.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
            AllGamesLbBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x1E, 0x20, 0x24));
        }
        if (AllGamesRbBadge is not null)
        {
            AllGamesRbBadge.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
            AllGamesRbBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x1E, 0x20, 0x24));
        }
        if (AllGamesLbText is not null) AllGamesLbText.Foreground = ink;
        if (AllGamesRbText is not null) AllGamesRbText.Foreground = ink;
    }

    private void RestoreDarkHintGlyphs()
    {
        var white = new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF));
        if (HintDpadH is not null) HintDpadH.Fill = white;
        if (HintDpadV is not null) HintDpadV.Fill = white;
        if (HintDpadBadge is not null)
        {
            HintDpadBadge.Background = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
            HintDpadBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));
        }
        if (HintShoulderBadge is not null)
        {
            HintShoulderBadge.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            HintShoulderBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));
        }
        if (HintShoulderText is not null)
            HintShoulderText.Foreground = new SolidColorBrush(Color.FromArgb(0xEB, 0xF4, 0xFF, 0xFF));
        if (AllGamesLbText is not null)
            AllGamesLbText.Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xE4, 0xF2, 0xFF));
        if (AllGamesRbText is not null)
            AllGamesRbText.Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xE4, 0xF2, 0xFF));
        if (AllGamesLbBadge is not null)
        {
            AllGamesLbBadge.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            AllGamesLbBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));
        }
        if (AllGamesRbBadge is not null)
        {
            AllGamesRbBadge.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            AllGamesRbBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));
        }
        if (HintMenuIcon is not null)
        {
            HintMenuIcon.Text = "\uE700";
            HintMenuIcon.FontSize = 11;
            HintMenuIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        }
    }

    private void ApplySearchChrome()
    {
        var light = IsSwitchTheme;
        ApplySearchHostInk(SearchBoxHost, light);
        ApplySearchHostInk(AllGamesSearchHost, light);
        // 搜索框展开并获得焦点后，TextBox 模板会再套一层主题画刷，延后重刷一次以免浅色主题里留下深色输入底。
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplySearchHostInk(SearchBoxHost, IsSwitchTheme);
            ApplySearchHostInk(AllGamesSearchHost, IsSwitchTheme);
        });
    }

    private static void ApplySearchHostInk(DependencyObject? host, bool light)
    {
        if (host is null) return;
        if (host is FrameworkElement root)
            root.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;

        var ink = light
            ? Color.FromArgb(0xFF, 0x1E, 0x20, 0x24)
            : Color.FromArgb(0xFF, 0xF6, 0xF9, 0xFF);
        var placeholder = light
            ? Color.FromArgb(0xFF, 0x55, 0x5C, 0x68)
            : Color.FromArgb(0xC8, 0xDC, 0xE6, 0xF5);
        var iconInk = light
            ? Color.FromArgb(0xFF, 0x1E, 0x20, 0x24)
            : Color.FromArgb(0xC8, 0xDC, 0xE6, 0xF5);
        PaintSearchNode(host, light, ink, placeholder, iconInk);
    }

    private static void PaintSearchNode(DependencyObject node, bool light, Color ink, Color placeholder, Color iconInk)
    {
        if (node is FrameworkElement element)
            element.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;

        if (node is FontIcon icon)
            icon.Foreground = new SolidColorBrush(iconInk);
        else if (node is TextBox box)
        {
            var inkBrush = new SolidColorBrush(ink);
            var placeholderBrush = new SolidColorBrush(placeholder);
            var clear = new SolidColorBrush(Color.FromArgb(0x00, 0x00, 0x00, 0x00));
            box.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
            box.Foreground = inkBrush;
            box.PlaceholderForeground = placeholderBrush;
            box.Background = clear;
            box.BorderThickness = new Thickness(0);
            box.Resources["TextControlForeground"] = inkBrush;
            box.Resources["TextControlForegroundPointerOver"] = inkBrush;
            box.Resources["TextControlForegroundFocused"] = inkBrush;
            box.Resources["TextControlPlaceholderForeground"] = placeholderBrush;
            box.Resources["TextControlPlaceholderForegroundPointerOver"] = placeholderBrush;
            box.Resources["TextControlPlaceholderForegroundFocused"] = placeholderBrush;
            box.Resources["TextControlBackground"] = clear;
            box.Resources["TextControlBackgroundPointerOver"] = clear;
            box.Resources["TextControlBackgroundFocused"] = clear;
            box.Resources["TextControlBorderBrush"] = clear;
            box.Resources["TextControlBorderBrushPointerOver"] = clear;
            box.Resources["TextControlBorderBrushFocused"] = clear;
        }
        else if (node is TextBlock tb && tb.Name is "PlaceholderText" or "PlaceholderTextContentPresenter")
            tb.Foreground = new SolidColorBrush(placeholder);
        else if (node is Border border && border.Name is "BorderElement" or "BackgroundElement")
            border.Background = new SolidColorBrush(Color.FromArgb(0x00, 0x00, 0x00, 0x00));

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            PaintSearchNode(VisualTreeHelper.GetChild(node, i), light, ink, placeholder, iconInk);
    }

    private void ApplyHintLabelInk(bool darkInk)
    {
        if (BottomHintBarHost is null) return;
        var ink = darkInk
            ? Color.FromArgb(0xFF, 0x22, 0x24, 0x28)
            : Color.FromArgb(0xF0, 0xF4, 0xF8, 0xFF);
        RecolorHintLabels(BottomHintBarHost, ink);
    }

    private static void RecolorHintLabels(DependencyObject node, Color ink)
    {
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is TextBlock tb && tb.Name is not ("HintALetter" or "HintBLetter" or "HintXLetter" or "HintYLetter"))
                tb.Foreground = new SolidColorBrush(ink);
            RecolorHintLabels(child, ink);
        }
    }

    private static void SetXboxDomeHintBadge(Border badge, TextBlock letter, Color topGlow, Color baseColor, Color fg)
    {
        badge.Background = new RadialGradientBrush
        {
            Center = new Point(0.36, 0.28),
            GradientOrigin = new Point(0.36, 0.28),
            RadiusX = 0.78,
            RadiusY = 0.78,
            GradientStops =
            {
                new GradientStop { Offset = 0.0, Color = topGlow },
                new GradientStop { Offset = 1.0, Color = baseColor }
            }
        };
        badge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
        badge.BorderThickness = new Thickness(0.8);
        letter.Foreground = new SolidColorBrush(fg);
    }

    private static void SetSolidHintBadge(Border badge, TextBlock letter, Color bg, Color fg)
    {
        badge.Background = new SolidColorBrush(bg);
        badge.BorderBrush = ClearBrush;
        badge.BorderThickness = new Thickness(0);
        letter.Foreground = new SolidColorBrush(fg);
    }

    private static void SetOutlinedHintBadge(Border badge, TextBlock letter, Color border, Color fg)
    {
        badge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x10, 0x18, 0x28));
        badge.BorderBrush = new SolidColorBrush(border);
        badge.BorderThickness = new Thickness(1.4);
        letter.Foreground = new SolidColorBrush(fg);
    }

    private void RefreshXboxHomeCards(GameLibraryEntry game)
    {
        if (XboxLaunchCardArt is null) return;
        var artPath = game.HeroPath ?? game.CoverPath ?? game.SquareCoverPath;
        XboxLaunchCardArt.Source = TryLoadHomeBitmap(artPath);
        XboxLaunchCardTitle.Text = _runningGameIds.Contains(game.Id)
            ? $"继续游戏 · {game.DisplayName}"
            : $"开始游玩 · {game.DisplayName}";
        XboxLaunchPlatformText.Text = string.IsNullOrWhiteSpace(game.Platform) ? "本地" : game.Platform;

        var covers = _allGames
            .Select(g => g.SquareCoverPath ?? g.CoverPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Take(3)
            .ToList();
        XboxBrowseCoverA.Source = covers.Count > 0 ? TryLoadHomeBitmap(covers[0]) : null;
        XboxBrowseCoverB.Source = covers.Count > 1 ? TryLoadHomeBitmap(covers[1]) : null;
        XboxBrowseCoverC.Source = covers.Count > 2 ? TryLoadHomeBitmap(covers[2]) : null;
        XboxBrowseCountText.Text = $"{_allGames.Count} 款游戏";
        var recordArt = _allGames
            .Where(g => g.Id != game.Id)
            .Select(g => g.HeroPath ?? g.CoverPath ?? g.SquareCoverPath)
            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p))
            ?? game.HeroPath ?? game.CoverPath ?? game.SquareCoverPath;
        if (XboxRecordCardArt is not null)
            XboxRecordCardArt.Source = TryLoadHomeBitmap(recordArt);

        var playtime = GameLibraryPlatformDataService.GetPlaytime(game);
        var (playNum, playUnit) = GameLibraryPlatformDataService.FormatPlaytimeParts(playtime.TotalSeconds);
        XboxRecordBigNum.Text = playNum;
        XboxRecordStatsText.Text = $"{playUnit} · {XboxBentoAchValue.Text}";
        XboxManageFavoriteText.Text = game.Favorite ? "已喜欢" : "未收藏";
    }

    private static ImageSource? TryLoadHomeBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return GameLibraryMediaCache.GetOrCreateBitmap(path, decodePixelWidth: 720);
        }
        catch
        {
            return null;
        }
    }

    private void ApplySwitchLightChrome()
    {
        var light = IsSwitchTheme;
        var ink = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x20, 0x24));
        var muted = new SolidColorBrush(Color.FromArgb(0xFF, 0x5C, 0x60, 0x68));
        if (DetailGameTitle is not null)
        {
            DetailGameTitle.Foreground = light ? ink : PureWhiteBrush;
            DetailMetaLine.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0xD4, 0xDC, 0xE8, 0xF8));
            DetailPlatformText.Foreground = light ? ink : new SolidColorBrush(Color.FromArgb(0xF2, 0xF7, 0xFF, 0xFF));
            StatsPlaytimeNumber.Foreground = light ? ink : PureWhiteBrush;
            StatsPlaytimeUnit.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0xB2, 0xD2, 0xEA, 0xFF));
            StatsLastPlayedValue.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0xA4, 0xC4, 0xDA, 0xF2));
            StatsInstallSizeValue.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0xA4, 0xC4, 0xDA, 0xF2));
            AllGamesOverlayTitle.Foreground = light ? ink : PureWhiteBrush;
            AllGamesCountText.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0xDC, 0xF0, 0xFA, 0xFF));
            AllGamesClockText.Foreground = light ? ink : PureWhiteBrush;
            AllGamesPreviewTitle.Foreground = light ? ink : PureWhiteBrush;
            AllGamesPreviewSubtitle.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0xB4, 0xCF, 0xE6, 0xFF));
            AllGamesPreviewMetaLine.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0xB8, 0xD4, 0xF0, 0xFF));
            EmptyLibraryTitle.Foreground = light ? ink : PureWhiteBrush;
            EmptyLibrarySubtitle.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0xB8, 0xD2, 0xE2, 0xF8));
            NewsSectionTitle.Foreground = light ? ink : new SolidColorBrush(Color.FromArgb(0xF0, 0xF6, 0xFF, 0xFF));
            MediaSectionTitle.Foreground = light ? ink : new SolidColorBrush(Color.FromArgb(0xF0, 0xF6, 0xFF, 0xFF));
            NewsSectionSubText.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0x88, 0xC8, 0xD8, 0xF0));
            MediaSectionSubText.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0x88, 0xC8, 0xD8, 0xF0));
            FavoriteActionLabel.Foreground = light ? ink : PureWhiteBrush;
            if (!light || SelectedGame?.Favorite != true)
                FavoriteActionIcon.Foreground = light ? ink : PureWhiteBrush;
        }

        if (EmptyLibraryView is not null)
        {
            EmptyLibraryView.Background = light
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0x99, 0x10, 0x17, 0x26));
        }
        if (AllGamesPreviewStatsCard is not null && light)
        {
            AllGamesPreviewStatsCard.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
            AllGamesPreviewStatsCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xE0, 0xE3, 0xE8));
        }
        if (AllGamesEmptyView is not null)
        {
            AllGamesEmptyView.Background = light
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0x99, 0x10, 0x17, 0x26));
            AllGamesEmptyView.BorderBrush = light
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0xE0, 0xE3, 0xE8))
                : new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        }
        if (AllGamesEmptyTitle is not null)
            AllGamesEmptyTitle.Foreground = light ? ink : new SolidColorBrush(Color.FromArgb(0xFF, 0xF6, 0xF9, 0xFF));
        if (AllGamesEmptySubtitle is not null)
            AllGamesEmptySubtitle.Foreground = light ? muted : new SolidColorBrush(Color.FromArgb(0xB8, 0xD2, 0xE2, 0xF8));

        if (!light)
        {
            RestoreSwitchLightInk();
            return;
        }
        RecolorSwitchLightTree(DetailStage, ink, muted);
        RecolorSwitchLightTree(AllGamesOverlay, ink, muted);
        RecolorSwitchLightTree(AllGamesPreviewView, ink, muted);
        RecolorSwitchLightTree(EmptyLibraryView, ink, muted);
        RecolorSwitchLightTree(SearchBoxHost, ink, muted);
        RecolorSwitchLightTree(AllGamesSearchHost, ink, muted);
        ApplySwitchDetailButtonInk();
        ApplySwitchHintGlyphs();
    }

    private void ApplySwitchDetailButtonInk()
    {
        var ink = new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1C, 0x20));
        foreach (var btn in new[] { StopGameButton, FavoriteActionButton, GameSettingsActionButton, ModActionButton, CloudSaveStatusButton, BackToAllGamesButton })
        {
            if (btn is null) continue;
            btn.Foreground = ink;
            RecolorSwitchLightTree(btn, ink, new SolidColorBrush(Color.FromArgb(0xFF, 0x55, 0x5C, 0x68)));
        }
        if (FavoriteActionIcon is not null && SelectedGame?.Favorite != true)
            FavoriteActionIcon.Foreground = ink;
    }

    private void RecolorSwitchLightTree(DependencyObject? node, SolidColorBrush ink, SolidColorBrush muted)
    {
        if (node is null) return;
        if (node is FrameworkElement tagged && tagged.Tag as string == "keep-light")
            return;
        if (node is Button card && (_row2NewsCards.Any(c => ReferenceEquals(c.Button, card))
            || _row3MediaCards.Any(c => ReferenceEquals(c.Button, card))))
            return;

        if (node is TextBlock tb && tb.Foreground is SolidColorBrush brush && IsLightInk(brush.Color))
        {
            RememberSwitchInk(tb, tb.Foreground);
            tb.Foreground = brush.Color.A < 0xC0 ? muted : ink;
        }
        else if (node is FontIcon icon && (icon.Foreground is not SolidColorBrush iconBrush || IsLightInk(iconBrush.Color)))
        {
            RememberSwitchInk(icon, icon.Foreground);
            icon.Foreground = ink;
        }
        else if (node is TextBox box && (box.Foreground is not SolidColorBrush boxBrush || IsLightInk(boxBrush.Color)))
        {
            RememberSwitchInk(box, box.Foreground);
            box.Foreground = ink;
        }

        if (node is Panel panel)
        {
            foreach (var child in panel.Children)
                RecolorSwitchLightTree(child, ink, muted);
        }
        else if (node is Border border)
            RecolorSwitchLightTree(border.Child, ink, muted);
        else if (node is ContentControl content)
            RecolorSwitchLightTree(content.Content as DependencyObject, ink, muted);
        else if (node is UserControl user)
            RecolorSwitchLightTree(user.Content as DependencyObject, ink, muted);

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            RecolorSwitchLightTree(VisualTreeHelper.GetChild(node, i), ink, muted);
    }

    private static bool IsLightInk(Color color)
    {
        if (color.A < 0x40) return false;
        var lum = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
        return lum > 0.72;
    }

    private void RememberSwitchInk(DependencyObject node, Brush? original)
    {
        if (original is null || _switchSavedInk.ContainsKey(node)) return;
        _switchSavedInk[node] = original;
    }

    private void RestoreSwitchLightInk()
    {
        foreach (var pair in _switchSavedInk)
        {
            switch (pair.Key)
            {
                case TextBlock tb:
                    tb.Foreground = pair.Value;
                    break;
                case FontIcon icon:
                    icon.Foreground = pair.Value;
                    break;
                case TextBox box:
                    box.Foreground = pair.Value;
                    break;
            }
        }
        _switchSavedInk.Clear();
    }
}
