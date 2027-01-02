using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

public sealed partial class XboxBigScreenPage
{
    private BigScreenTheme _bigScreenTheme = BigScreenTheme.PlayStation;
    private string _cachedXboxProfileSummary = "游戏库就绪";
    private int _xboxProfileSummarySeq;
    private CancellationTokenSource? _xboxBentoStatsCts;
    private string? _xboxBrowseCollageSignature;
    private bool _lastSwitchLightMode;
    private bool _switchDaytime = SwitchThemeClock.IsDaytimeNow();

    private bool IsXboxTheme => _bigScreenTheme == BigScreenTheme.Xbox;
    private bool IsSwitchTheme => _bigScreenTheme == BigScreenTheme.Switch;
    private bool UsesCustomHomeStage => IsXboxTheme || IsSwitchTheme;
    private bool IsCollapsedCustomHome => UsesCustomHomeStage && !_detailExpanded && _libraryDetailGame is null;

    // Nintendo Switch 2 昼夜背景主题：白天（06:00–17:59）纯净白色，晚上（18:00–05:59）深邃黑色
    private bool IsSwitchLightSurfaceActive => IsSwitchTheme && _switchDaytime;
    private bool IsSwitchDarkSurfaceActive => IsSwitchTheme && !_switchDaytime;

    // ---- 静态缓存主题画刷（杜绝每次方向键移动重复 new WinRT COM Brush 导致所有磁贴重绘） ----
    private static readonly SolidColorBrush XboxAccentBrush = new(Color.FromArgb(0xFF, 0x2E, 0xD8, 0x52));
    private static readonly SolidColorBrush SwitchAccentBrush = new(Color.FromArgb(0xFF, 0x1A, 0x90, 0xE8));
    private static readonly SolidColorBrush SwitchDarkAccentBrush = new(Color.FromArgb(0xFF, 0x32, 0xD6, 0xF5));
    private static readonly SolidColorBrush XboxFocusRingBrush = new(Color.FromArgb(0xFF, 0x2E, 0xD8, 0x52));
    private static readonly LinearGradientBrush Switch2FocusGradientBrush = new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 1),
        GradientStops =
        {
            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0x1C, 0x82, 0xE6) },
            new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xFF, 0x1C, 0xBA, 0xF0) },
            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0x26, 0xDC, 0xEE) }
        }
    };
    private static readonly SolidColorBrush XboxSoftFocusRingBrush = new(Color.FromArgb(0x88, 0x2E, 0xD8, 0x52));
    private static readonly SolidColorBrush SwitchSoftFocusRingBrush = new(Color.FromArgb(0x8A, 0x1E, 0x9E, 0xEA));
    private static readonly SolidColorBrush XboxHaloGlowBrush = new(Color.FromArgb(0x52, 0x1C, 0xC4, 0x48));
    private static readonly SolidColorBrush SwitchHaloGlowBrush = new(Color.FromArgb(0x4C, 0x20, 0xB8, 0xF0));
    private static readonly SolidColorBrush XboxTopBarFocusFill = new(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchTopBarFocusFill = new(Color.FromArgb(0x28, 0x1C, 0x96, 0xEC));
    private static readonly SolidColorBrush XboxActiveTabBg = new(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchLightActiveTabBg = new(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchDarkActiveTabBg = new(Color.FromArgb(0xFF, 0x3D, 0x42, 0x50));
    private static readonly SolidColorBrush XboxCardSurfaceBrush = new(Color.FromArgb(0xFF, 0x16, 0x1A, 0x1E));
    private static readonly SolidColorBrush SwitchCardSurfaceBrush = new(Color.FromArgb(0xFF, 0x29, 0x2C, 0x35));
    private static readonly SolidColorBrush SwitchLightTileSurfaceBrush = new(Color.FromArgb(0xFF, 0xF7, 0xF8, 0xFA));
    private static readonly SolidColorBrush SwitchDarkTileSurfaceBrush = new(Color.FromArgb(0xFF, 0x2A, 0x2D, 0x36));
    private static readonly SolidColorBrush XboxCardIdleBorderBrush = new(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchCardIdleBorderBrush = new(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush PsCardIdleBorderBrush = new(Color.FromArgb(0x6E, 0x60, 0xC8, 0xFF));
    private static readonly SolidColorBrush XboxTabIndicatorBrush = new(Color.FromArgb(0xFF, 0x2E, 0xD8, 0x52));
    private static readonly SolidColorBrush SwitchTabIndicatorBrush = new(Color.FromArgb(0xFF, 0x1C, 0x96, 0xEC));
    private static readonly SolidColorBrush PsTabIndicatorBrush = new(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchFavIndicatorBrush = new(Color.FromArgb(0xFF, 0xFF, 0x45, 0x54));
    private static readonly SolidColorBrush SwitchTabGamesActiveInk = new(Color.FromArgb(0xFF, 0x42, 0xEE, 0xFF));
    private static readonly SolidColorBrush SwitchTabFavActiveInk = new(Color.FromArgb(0xFF, 0xFF, 0x5C, 0x77));
    private static readonly SolidColorBrush SwitchLightInkBrush = new(Color.FromArgb(0xFF, 0x1E, 0x22, 0x2A));
    private static readonly SolidColorBrush SwitchLightMutedInkBrush = new(Color.FromArgb(0xFF, 0x5C, 0x65, 0x73));
    private static readonly SolidColorBrush SwitchDarkMutedInkBrush = new(Color.FromArgb(0xFF, 0xA6, 0xB0, 0xC2));
    private static readonly SolidColorBrush SwitchLightTitleBrush = new(Color.FromArgb(0xFF, 0x17, 0x80, 0xD4));
    private static readonly SolidColorBrush SwitchDarkTitleBrush = new(Color.FromArgb(0xFF, 0x42, 0xDA, 0xFF));
    private static readonly SolidColorBrush SwitchLightSubBadgeBg = new(Color.FromArgb(0xFF, 0xDD, 0xE3, 0xEC));
    private static readonly SolidColorBrush SwitchDarkSubBadgeBg = new(Color.FromArgb(0xFF, 0x30, 0x34, 0x40));
    private static readonly SolidColorBrush SwitchLightTabHostBg = new(Color.FromArgb(0xFF, 0xDD, 0xE1, 0xE7));
    private static readonly SolidColorBrush SwitchDarkTabHostBg = new(Color.FromArgb(0xFF, 0x2B, 0x2E, 0x38));
    private static readonly SolidColorBrush SwitchLightEmblemBg = new(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchDarkEmblemBg = new(Color.FromArgb(0xFF, 0x2C, 0x30, 0x3B));
    private static readonly SolidColorBrush SwitchLightSubtleBorder = new(Color.FromArgb(0x1C, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush SwitchDarkSubtleBorder = new(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchLightCardBg = new(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchDarkCardBg = new(Color.FromArgb(0xFF, 0x27, 0x2A, 0x33));
    private static readonly SolidColorBrush SwitchLightDockPillBg = new(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchLightDockPillBorder = new(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchDarkDockPillBg = new(Color.FromArgb(0xF0, 0x2A, 0x2D, 0x36));
    private static readonly SolidColorBrush SwitchDarkDockPillBorder = new(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchLightDockShadowBg = new(Color.FromArgb(0x16, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush SwitchDarkDockShadowBg = new(Color.FromArgb(0x52, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush SwitchDockFocusedWhiteBg = new(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SwitchDockFocusedDarkBg = new(Color.FromArgb(0xFF, 0x3C, 0x41, 0x50));
    private static readonly SolidColorBrush SwitchLightDockNeutralIcon = new(Color.FromArgb(0xFF, 0x4B, 0x55, 0x63));
    private static readonly SolidColorBrush SwitchDarkDockNeutralIcon = new(Color.FromArgb(0xFF, 0xD6, 0xDE, 0xEA));
    private static readonly SolidColorBrush SwitchLightDockLabelBrush = new(Color.FromArgb(0xFF, 0x28, 0x78, 0xC8));
    private static readonly SolidColorBrush SwitchDarkDockLabelBrush = new(Color.FromArgb(0xFF, 0x52, 0xDA, 0xFF));
    private static readonly SolidColorBrush SwitchBatteryGreenFill = new(Color.FromArgb(0xFF, 0x2C, 0xC9, 0x5C));
    private static readonly SolidColorBrush SwitchDockPlayBg = new(Color.FromArgb(0xFF, 0xE6, 0x00, 0x12));
    private static readonly SolidColorBrush SwitchDockRunningBg = new(Color.FromArgb(0xFF, 0x1C, 0xA6, 0x4C));
    private static readonly SolidColorBrush SwitchDockFavIdleBrush = new(Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush SwitchDockFavActiveBrush = new(Color.FromArgb(0xFF, 0xF4, 0x3F, 0x5E));
    private static readonly SolidColorBrush XboxBentoIdleBorderBrush = new(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush XboxEyebrowIconBrush = new(Color.FromArgb(0xFF, 0x4C, 0xF0, 0x80));
    private static readonly SolidColorBrush SwitchEyebrowIconBrush = new(Color.FromArgb(0xFF, 0x38, 0xC4, 0xFF));
    private static readonly SolidColorBrush PsEyebrowIconBrush = new(Color.FromArgb(0xFF, 0x8C, 0xD8, 0xFF));
    private static readonly SolidColorBrush XboxGamepadActiveBrush = new(Color.FromArgb(0xEE, 0xF4, 0xF8, 0xFA));
    private static readonly SolidColorBrush NetworkActiveBrush = new(Color.FromArgb(0xDA, 0xEE, 0xF6, 0xFF));
    private static readonly SolidColorBrush DarkHintLabelBrush = new(Color.FromArgb(0xD6, 0xE8, 0xF6, 0xFF));
    private static readonly SolidColorBrush DarkHintSubtleLabelBrush = new(Color.FromArgb(0xB4, 0xD4, 0xEC, 0xFF));
    private static readonly SolidColorBrush DarkHintDpadBg = new(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkHintDpadBorder = new(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightHintDpadBg = new(Color.FromArgb(0x14, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LightHintDpadBorder = new(Color.FromArgb(0x36, 0x00, 0x00, 0x00));
    private SolidColorBrush SwitchTileSurfaceBrush => _switchDaytime ? SwitchLightTileSurfaceBrush : SwitchDarkTileSurfaceBrush;
    private SolidColorBrush SwitchPrimaryInkBrush => _switchDaytime ? SwitchLightInkBrush : PureWhiteBrush;
    private SolidColorBrush SwitchSecondaryInkBrush => _switchDaytime ? SwitchLightMutedInkBrush : SwitchDarkMutedInkBrush;
    private SolidColorBrush SwitchCardBgBrush => _switchDaytime ? SwitchLightCardBg : SwitchDarkCardBg;
    private SolidColorBrush SwitchBorderBrush => _switchDaytime ? SwitchLightSubtleBorder : SwitchDarkSubtleBorder;
    private SolidColorBrush SwitchTitleAccentBrush => _switchDaytime ? SwitchLightTitleBrush : SwitchDarkTitleBrush;

    // ---- 主题驱动几何尺寸：PS5 顶部圆角 | Xbox 2024+ 7 封面像素级对齐下方 Bento | Switch 2 浅色圆角大方卡 ----

    private const double XboxTileArtInset = 7.0;
    private const double XboxStripCanvasPad = 8.0;
    private double _xboxTileSelectedSize = 216.0;
    private double _xboxTileUnselectedSize = 158.0;
    private double _xboxTileSpacing = 14.0;
    private double _xboxArtGap = 14.0;
    private double _xboxStripVisualWidth = 1184.0;

    private bool UpdateXboxStripMetrics(double? widthOverride = null, double? heightOverride = null)
    {
        var stageW = widthOverride is { } w && w > 200
            ? w
            : (MainStage?.ActualWidth > 200 ? MainStage.ActualWidth : 1280.0);
        var stageH = heightOverride is { } h && h > 200
            ? h
            : (MainStage?.ActualHeight > 200 ? MainStage.ActualHeight : 684.0);

        // 严格对齐下方 XboxHomeStage（Margin="48,0,48,14"，总宽 = stageW - 96），
        // 直接按封面本体（artHost）宽度与 14px 视觉间距求解，确保无论选中哪一张封面，首卡左沿=48px、末卡右沿=stageW-48px。
        var visualSpan = Math.Max(640.0, stageW - 96.0);
        const int slots = XboxMaxStripGames; // 7
        const int gaps = slots - 1;          // 6

        var artGap = 14.0;
        var artTotal = visualSpan - gaps * artGap;
        var artUnselected = artTotal / (gaps + 1.36);
        var artSelected = artTotal - gaps * artUnselected;

        var maxArtSelected = Math.Clamp(Math.Round(stageH * 0.34) - XboxTileArtInset * 2.0, 162.0, 266.0);
        if (artSelected > maxArtSelected)
        {
            artSelected = maxArtSelected;
            var maxArtUnselected = Math.Floor(artSelected * 0.80);
            artUnselected = Math.Clamp((visualSpan - artSelected - gaps * 14.0) / gaps, 96.0, maxArtUnselected);
            artGap = Math.Max(10.0, (visualSpan - artSelected - gaps * artUnselected) / gaps);
        }
        else if (artUnselected < 84.0)
        {
            artUnselected = 84.0;
            artSelected = Math.Max(118.0, artUnselected * 1.34);
            artGap = Math.Max(6.0, (visualSpan - artSelected - gaps * artUnselected) / gaps);
        }

        var selected = artSelected + XboxTileArtInset * 2.0;
        var scale = artUnselected / artSelected;
        var unselected = selected * scale;

        var changed = Math.Abs(_xboxTileSelectedSize - selected) > 0.25
            || Math.Abs(_xboxTileUnselectedSize - unselected) > 0.25
            || Math.Abs(_xboxArtGap - artGap) > 0.25
            || Math.Abs(_xboxStripVisualWidth - visualSpan) > 0.25;

        _xboxTileSelectedSize = selected;
        _xboxTileUnselectedSize = unselected;
        _xboxTileSpacing = artGap;
        _xboxArtGap = artGap;
        _xboxStripVisualWidth = visualSpan;
        return changed;
    }

    private void RelayoutXboxStripTiles()
    {
        GameStripPanel.Margin = new Thickness(48.0 - XboxStripCanvasPad, 10, 48.0 - XboxStripCanvasPad, 14);
        for (var i = 0; i < _stripSlots.Count; i++)
        {
            var btn = _stripSlots[i].Button;
            btn.Width = TileSelectedSize;
            btn.Height = TileSelectedSize;
            ApplyStripTileState(_stripSlots[i], i, selected: i == _selectedStripIndex, animate: false);
        }
        GameStripPanel.Height = TileSelectedSize + 12;
        GameStripPanel.Width = _stripSlots.Count > 0 ? _xboxStripVisualWidth + XboxStripCanvasPad * 2.0 : 0;
        UpdateThemeStageMargins();
    }

    private double TileUnselectedSize => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => _xboxTileUnselectedSize,
        BigScreenTheme.Switch => 248.0,
        _ => 100.0
    };

    private double TileSelectedSize => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => _xboxTileSelectedSize,
        BigScreenTheme.Switch => 264.0,
        _ => 140.0
    };

    private double TileUnselectedScale => TileUnselectedSize / TileSelectedSize;

    private double TileSpacing => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => _xboxTileSpacing,
        BigScreenTheme.Switch => 16.0,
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
        BigScreenTheme.Xbox => 14.0,
        BigScreenTheme.Switch => 23.0,
        _ => 27.0
    };

    private double TileFocusBorderThickness => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 3.5,
        BigScreenTheme.Switch => 4.0,
        _ => 1.6
    };

    private double ThemeCardCornerRadius => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 8.0,
        BigScreenTheme.Switch => 12.0,
        _ => 20.0
    };

    private double ThemeShelfCornerRadius => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 6.0,
        BigScreenTheme.Switch => 10.0,
        _ => 16.0
    };

    private double ThemeAllGamesCardCornerRadius => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => 6.0,
        BigScreenTheme.Switch => 12.0,
        _ => 16.0
    };

    // ---- 主题动态色板 ----

    private Color ThemeAccentColor => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => Color.FromArgb(0xFF, 0x2E, 0xD8, 0x52),
        BigScreenTheme.Switch => Color.FromArgb(0xFF, 0x1A, 0x90, 0xE8),
        _ => Color.FromArgb(0xFF, 0x60, 0xC8, 0xFF)
    };

    private SolidColorBrush ThemeAccentBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxAccentBrush,
        BigScreenTheme.Switch => SwitchAccentBrush,
        _ => AccentBrush
    };

    private Brush ThemeFocusRingBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxFocusRingBrush,
        BigScreenTheme.Switch => Switch2FocusGradientBrush,
        _ => FocusRingBrush
    };

    private SolidColorBrush ThemeSoftFocusRingBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxSoftFocusRingBrush,
        BigScreenTheme.Switch => SwitchSoftFocusRingBrush,
        _ => SoftFocusRingBrush
    };

    private SolidColorBrush ThemeHaloGlowBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxHaloGlowBrush,
        BigScreenTheme.Switch => SwitchHaloGlowBrush,
        _ => HaloGlowBrush
    };

    private SolidColorBrush ThemeTopBarFocusFill => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxTopBarFocusFill,
        BigScreenTheme.Switch => SwitchTopBarFocusFill,
        _ => TopBarFocusFill
    };

    private SolidColorBrush ThemeTopBarIdleIconBg => ClearBrush;

    private SolidColorBrush ThemeTopBarIdleIconBorder => ClearBrush;

    private SolidColorBrush ThemeCardSurfaceBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxCardSurfaceBrush,
        BigScreenTheme.Switch => SwitchCardSurfaceBrush,
        _ => CardDarkBg
    };

    private SolidColorBrush ThemeCardIdleBorderBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxCardIdleBorderBrush,
        BigScreenTheme.Switch => SwitchCardIdleBorderBrush,
        _ => PsCardIdleBorderBrush
    };

    private SolidColorBrush ThemeSecondaryIdleBorderBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxCardIdleBorderBrush,
        BigScreenTheme.Switch => SwitchCardIdleBorderBrush,
        _ => SecondaryPillIdleBorder
    };

    private SolidColorBrush ThemeTabIndicatorBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxTabIndicatorBrush,
        BigScreenTheme.Switch => SwitchTabIndicatorBrush,
        _ => PsTabIndicatorBrush
    };

    private SolidColorBrush ThemeAllGamesEyebrowIconBrush => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => XboxEyebrowIconBrush,
        BigScreenTheme.Switch => SwitchEyebrowIconBrush,
        _ => PsEyebrowIconBrush
    };

    // Switch 主题柔和透出动态游戏壁纸与色温氛围；Xbox 主页全出血通透，进入详情页适度压暗确保标题与导航栏清晰可读
    private double ThemeHeroBackdropOpacity => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => (_detailExpanded || _libraryDetailGame is not null) ? 0.54 : 0.96,
        BigScreenTheme.Switch => (_detailExpanded || _libraryDetailGame is not null) ? 0.56 : 0.46,
        _ => 0.94
    };

    private double ThemeCoverFallbackOpacity => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => (_detailExpanded || _libraryDetailGame is not null) ? 0.34 : 0.48,
        BigScreenTheme.Switch => (_detailExpanded || _libraryDetailGame is not null) ? 0.36 : 0.30,
        _ => 0.44
    };

    // ---- 三套主题完全独立的舞台纵向布局 ----

    private double GetCollapsedTopRowOffset()
    {
        // 空库引导态（0 款游戏）贴顶展示；PS5/Xbox 预览态贴顶留出下方预览区；
        // Switch 2 只要存在有效封面行（包含末尾「全部软件 / 添加软件」磁贴），封面行始终保持同一居中高度，彻底杜绝切换跳动。
        if (EmptyLibraryView?.Visibility == Visibility.Visible)
            return 0.0;
        if (!IsSwitchTheme && (SelectedGame is null || AllGamesPreviewView?.Visibility == Visibility.Visible))
            return 0.0;

        var stageH = MainStage.ActualHeight > 100 ? MainStage.ActualHeight : 684.0;
        return _bigScreenTheme switch
        {
            // Xbox Series X|S 2024+：上半屏极致通透留白展示全出血壁纸，底齐 7 封面精准贴合下方 156px 四联 Bento 卡上方
            BigScreenTheme.Xbox => Math.Max(16.0, Math.Round(stageH - (TileSelectedSize + 190.0))),
            // Nintendo Switch 2：264px/248px 巨幅圆角游戏封面居中偏上占据主视觉，下方留出清爽留白托起纯白胶囊系统栏
            BigScreenTheme.Switch => Math.Clamp(Math.Round((stageH - 468.0) * 0.42), 12.0, 140.0),
            // PlayStation 5：紧凑贴顶横排
            _ => 0.0
        };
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

    private void RefreshSwitchDayNightIfNeeded()
    {
        var day = SwitchThemeClock.IsDaytimeNow();
        if (day == _switchDaytime) return;
        _switchDaytime = day;
        if (IsSwitchTheme && IsLoaded)
        {
            ApplyBigScreenTheme(BigScreenTheme.Switch, rebuildContent: true);
            App.Main?.NotifyBigScreenThemeChanged();
        }
    }

    private DispatcherTimer? _switchModePreviewTimer;
    private bool _showingSwitchModeIcon;

    private void SyncSwitchDayNightToggleVisual()
    {
        if (SwitchEmblemIdleIcon is null || SwitchModeSunIcon is null || SwitchModeMoonIcon is null || SwitchModeAutoIcon is null) return;
        var mode = SettingsService.Current.SwitchColorMode;
        SwitchEmblemIdleIcon.Visibility = _showingSwitchModeIcon ? Visibility.Collapsed : Visibility.Visible;
        SwitchModeSunIcon.Visibility = _showingSwitchModeIcon && mode == SwitchColorMode.Day ? Visibility.Visible : Visibility.Collapsed;
        SwitchModeMoonIcon.Visibility = _showingSwitchModeIcon && mode == SwitchColorMode.Night ? Visibility.Visible : Visibility.Collapsed;
        SwitchModeAutoIcon.Visibility = _showingSwitchModeIcon && mode == SwitchColorMode.Auto ? Visibility.Visible : Visibility.Collapsed;
        if (SwitchDayNightButton is not null)
        {
            var tip = mode switch
            {
                SwitchColorMode.Day => "白天主题（点击切换为夜间主题）",
                SwitchColorMode.Night => "夜间主题（点击切换为白夜自动）",
                _ => "白夜自动切换（点击切换为白天主题）"
            };
            ToolTipService.SetToolTip(SwitchDayNightButton, tip);
        }
    }

    private void ShowSwitchModeIconTemporarily()
    {
        _showingSwitchModeIcon = true;
        SyncSwitchDayNightToggleVisual();
        if (_switchModePreviewTimer is null)
        {
            _switchModePreviewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _switchModePreviewTimer.Tick += (_, _) =>
            {
                _switchModePreviewTimer?.Stop();
                _showingSwitchModeIcon = false;
                SyncSwitchDayNightToggleVisual();
            };
        }
        _switchModePreviewTimer.Stop();
        _switchModePreviewTimer.Start();
    }

    private void OnSwitchDayNightClicked(object sender, RoutedEventArgs e)
    {
        var next = SwitchThemeClock.NextMode(SettingsService.Current.SwitchColorMode);
        SwitchThemeClock.Mode = next;
        SettingsService.Update(s => s.SwitchColorMode = next);
        PlayUiSound(UiSoundKind.Select);

        ShowSwitchModeIconTemporarily();
        ApplyBigScreenTheme(BigScreenTheme.Switch, rebuildContent: true);
        App.Main?.NotifyBigScreenThemeChanged();

        var tip = next switch
        {
            SwitchColorMode.Day => "已切换为白天主题",
            SwitchColorMode.Night => "已切换为夜间主题",
            _ => SwitchThemeClock.IsDaytimeNow()
                ? "已切换为白夜自动（当前：白天）"
                : "已切换为白夜自动（当前：夜间）"
        };
        ShowToast(tip);
    }

    private void ApplyBigScreenTheme(BigScreenTheme theme, bool rebuildContent = true)
    {
        _bigScreenTheme = theme;
        _switchDaytime = SwitchThemeClock.IsDaytimeNow();
        UiSound.WarmUp(ActiveSoundProfile);
        if (!IsLoaded && RootGrid is null) return;

        // 切换独立原生顶栏（严格互斥，且「全部游戏」覆层打开时统一隐藏，杜绝电池/时钟重叠）
        SyncThemeTopBarVisibility();
        SyncSwitchDayNightToggleVisual();

        // 同步顶栏导航列表
        RebuildActiveTopBarButtons();

        ApplyBackdropTheme();
        ApplyTopBarTheme();
        ApplyDetailChromeTheme();
        ApplyAllGamesThemeChrome();
        ApplyBottomHintBarTheme();
        ApplyToastTheme();
        LibraryDialogHost?.ApplyThemeForDialogHost();

        ResetCustomHomeActionFocusVisuals(animate: false);
        CancelXboxBentoStatsLoad();
        _renderedDetailGameId = null;

        if (IsXboxTheme)
            UpdateXboxStripMetrics();

        GameStripPanel.Height = TileSelectedSize + 12;
        GameStripScroll.HorizontalScrollMode = IsXboxTheme ? ScrollMode.Disabled : ScrollMode.Enabled;
        if (IsXboxTheme)
            GameStripScroll.ChangeView(0, null, null, disableAnimation: true);
        UpdateThemeStageMargins();
        UpdateSwitchTitleContent(SelectedGame);
        SyncCustomHomeStageVisibility(updateBackdropOpacity: true);

        if (!_detailExpanded)
        {
            TopRowTransform.TranslateY = GetCollapsedTopRowOffset();
            DetailStageTransform.TranslateY = GetCollapsedDetailOffset();
        }

        if (rebuildContent && (_stripSlots.Count > 0 || _allGames.Count > 0))
        {
            RebuildVisibleListAndStrip(preserveSelection: true);
            if (!_allGamesOpen && SelectedGame is { } cur)
            {
                if (IsCustomDetailActive)
                    EnterCustomDetailView(cur);
                else if (!IsCollapsedCustomHome)
                    RenderBottomDetailOverview(cur);
                else if (IsXboxTheme)
                    ScheduleXboxBentoStatsLoad(cur);
            }
        }

        var activeBg = _backdropUsingA ? BackdropImageA : BackdropImageB;
        if (activeBg.Source is not null && activeBg.Opacity > 0.01)
            activeBg.Opacity = SelectedGame?.HeroPath is not null ? ThemeHeroBackdropOpacity : ThemeCoverFallbackOpacity;

        RefreshSystemStatus();
        RebuildDetailActionButtonsList();
        UpdateFocusVisuals();
    }

    private void UpdateThemeStageMargins()
    {
        if (AllGamesPreviewView is not null)
        {
            var top = TileSelectedSize + 24;
            if (Math.Abs(AllGamesPreviewView.Margin.Top - top) > 0.5)
                AllGamesPreviewView.Margin = new Thickness(52, top, 52, 24);
        }
        if (EmptyLibraryView is not null)
        {
            var top = _stripSlots.Count > 0 ? TileSelectedSize + 18 : 0;
            if (Math.Abs(EmptyLibraryView.Margin.Top - top) > 0.5)
                EmptyLibraryView.Margin = new Thickness(0, top, 0, 0);
        }
    }

    private void ResetCustomHomeActionFocusVisuals(bool animate = false)
    {
        if (SwitchCircularDockRow is not null)
        {
            foreach (var btn in new[]
            {
                SwitchDockPlayBtn, SwitchDockStopBtn, SwitchDockFavoriteBtn, SwitchDockDetailsBtn,
                SwitchDockAllGamesBtn, SwitchDockModBtn, SwitchDockManageBtn, SwitchDockSearchBtn, SwitchDockSettingsBtn
            })
            {
                if (btn is null) continue;
                var isPlay = ReferenceEquals(btn, SwitchDockPlayBtn);
                if (!ReferenceEquals(btn.BorderBrush, ClearBrush))
                    btn.BorderBrush = ClearBrush;
                if (Math.Abs(btn.BorderThickness.Left) > 0.05)
                    btn.BorderThickness = new Thickness(0);
                if (!isPlay && !ReferenceEquals(btn.Background, ClearBrush))
                    btn.Background = ClearBrush;
                AnimateTileTransform(btn, 1.0, 0.0, 1.0, animate);
            }
            UpdateSwitchDockActiveLabel(null);
        }

        if (XboxHomeStage is not null)
        {
            foreach (var btn in new[]
            {
                XboxBentoPlayBtn, XboxBentoBrowseBtn, XboxBentoAchievementBtn, XboxBentoSettingsBtn, XboxBentoStopBtn
            })
            {
                if (btn is null) continue;
                var idleBorder = ReferenceEquals(btn, XboxBentoStopBtn)
                    ? CloudFailedBorderBrush
                    : XboxBentoIdleBorderBrush;
                if (!ReferenceEquals(btn.BorderBrush, idleBorder))
                    btn.BorderBrush = idleBorder;
                if (Math.Abs(btn.BorderThickness.Left - 1.0) > 0.05)
                    btn.BorderThickness = new Thickness(1.0);
                AnimateTileTransform(btn, 1.0, 0.0, 1.0, animate);
            }
        }
    }

    private void UpdateSwitchDockActiveLabel(Button? activeButton)
    {
        if (SwitchDockActiveLabel is null) return;
        if (activeButton is { Tag: string label } && !string.IsNullOrEmpty(label))
        {
            if (SwitchDockActiveLabel.Text != label)
                SwitchDockActiveLabel.Text = label;
            if (SwitchDockActiveLabel.Opacity < 0.99)
                SwitchDockActiveLabel.Opacity = 1.0;
        }
        else if (SwitchDockActiveLabel.Opacity > 0.01)
        {
            SwitchDockActiveLabel.Opacity = 0.0;
        }
    }

    private void SyncSwitchLightSurfaceVisuals(bool force = false)
    {
        var light = IsSwitchLightSurfaceActive;
        var darkSwitch = IsSwitchDarkSurfaceActive;

        if (SwitchLightBackdrop is not null)
        {
            var vis = light ? Visibility.Visible : Visibility.Collapsed;
            if (SwitchLightBackdrop.Visibility != vis)
                SwitchLightBackdrop.Visibility = vis;
        }
        if (SwitchDarkBackdrop is not null)
        {
            var vis = darkSwitch ? Visibility.Visible : Visibility.Collapsed;
            if (SwitchDarkBackdrop.Visibility != vis)
                SwitchDarkBackdrop.Visibility = vis;
        }

        if (!force && light == _lastSwitchLightMode) return;
        _lastSwitchLightMode = light;

        if (IsSwitchTheme && SwitchTopBar is not null)
        {
            var fg = light ? SwitchLightInkBrush : PureWhiteBrush;
            SwitchClockText.Foreground = fg;
            SwitchNetworkIcon.Foreground = fg;
            SwitchBatteryText.Foreground = fg;
            SwitchBatteryFrame.BorderBrush = fg;
            SwitchBatteryTip.Background = fg;
            SwitchEmblemBadge.Background = light ? SwitchLightEmblemBg : SwitchDarkEmblemBg;
            SwitchEmblemBadge.BorderBrush = light ? SwitchLightSubtleBorder : SwitchDarkSubtleBorder;
            SwitchTopTabHost.Background = light ? SwitchLightTabHostBg : SwitchDarkTabHostBg;
            SwitchTopTabHost.BorderBrush = light ? SwitchLightSubtleBorder : SwitchDarkSubtleBorder;

            if (SwitchSelectedTitleText is not null)
                SwitchSelectedTitleText.Foreground = light ? SwitchLightTitleBrush : SwitchDarkTitleBrush;
            if (SwitchSelectedSubBadge is not null)
            {
                SwitchSelectedSubBadge.Background = light ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg;
                SwitchSelectedSubBadge.BorderBrush = light ? SwitchLightSubtleBorder : SwitchDarkSubtleBorder;
            }
            if (SwitchSelectedSubText is not null)
                SwitchSelectedSubText.Foreground = light ? SwitchLightMutedInkBrush : SwitchDarkMutedInkBrush;

            if (SwitchDockPill is not null)
            {
                SwitchDockPill.Background = light ? SwitchLightDockPillBg : SwitchDarkDockPillBg;
                SwitchDockPill.BorderBrush = light ? SwitchLightDockPillBorder : SwitchDarkDockPillBorder;
            }
            if (SwitchDockShadow is not null)
                SwitchDockShadow.Background = light ? SwitchLightDockShadowBg : SwitchDarkDockShadowBg;
            if (SwitchDockSearchIcon is not null)
                SwitchDockSearchIcon.Foreground = light ? SwitchLightDockNeutralIcon : SwitchDarkDockNeutralIcon;
            if (SwitchDockSettingsIcon is not null)
                SwitchDockSettingsIcon.Foreground = light ? SwitchLightDockNeutralIcon : SwitchDarkDockNeutralIcon;
            if (SwitchDockActiveLabel is not null)
                SwitchDockActiveLabel.Foreground = light ? SwitchLightDockLabelBrush : SwitchDarkDockLabelBrush;

            RebuildTopTabsVisual();
        }

        if (EmptyLibraryView is not null)
        {
            if (light)
            {
                EmptyLibraryView.Background = SwitchLightCardBg;
                EmptyLibraryView.BorderBrush = SwitchLightSubtleBorder;
                EmptyLibraryView.BorderThickness = new Thickness(1);
                EmptyLibraryTitle.Foreground = SwitchLightInkBrush;
                EmptyLibrarySubtitle.Foreground = SwitchLightMutedInkBrush;
            }
            else if (darkSwitch)
            {
                EmptyLibraryView.Background = SwitchDarkCardBg;
                EmptyLibraryView.BorderBrush = SwitchDarkSubtleBorder;
                EmptyLibraryView.BorderThickness = new Thickness(1);
                EmptyLibraryTitle.Foreground = PureWhiteBrush;
                EmptyLibrarySubtitle.Foreground = SwitchDarkMutedInkBrush;
            }
            else
            {
                EmptyLibraryView.Background = IsXboxTheme
                    ? new SolidColorBrush(Color.FromArgb(0xE0, 0x15, 0x19, 0x1D))
                    : new SolidColorBrush(Color.FromArgb(0x99, 0x10, 0x17, 0x26));
                EmptyLibraryView.BorderBrush = IsXboxTheme ? XboxCardIdleBorderBrush : ClearBrush;
                EmptyLibraryView.BorderThickness = new Thickness(IsXboxTheme ? 1 : 0);
                EmptyLibraryTitle.Foreground = PureWhiteBrush;
                EmptyLibrarySubtitle.Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xD2, 0xE2, 0xF8));
            }
        }

        ApplyToastTheme();
        ApplyBottomHintBarTheme();
        ApplyCustomDetailThemeVisuals();
        LibraryDialogHost?.ApplyThemeForDialogHost();
    }

    private void RebuildXboxBrowseCollage()
    {
        if (XboxBentoBrowseCollage is null) return;
        var covers = _allGames
            .Select(g => g.SquareCoverPath ?? g.CoverPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToArray();

        var sig = string.Join("|", covers);
        if (string.Equals(_xboxBrowseCollageSignature, sig, StringComparison.OrdinalIgnoreCase)
            && XboxBentoBrowseCollage.Children.Count > 0)
            return;

        _xboxBrowseCollageSignature = sig;
        XboxBentoBrowseCollage.Children.Clear();

        var fallbackColors = new[]
        {
            Color.FromArgb(0xFF, 0x1B, 0x33, 0x28),
            Color.FromArgb(0xFF, 0x1B, 0x29, 0x38),
            Color.FromArgb(0xFF, 0x29, 0x1F, 0x38),
            Color.FromArgb(0xFF, 0x2A, 0x26, 0x1E)
        };

        for (var i = 0; i < 4; i++)
        {
            var cell = new Grid
            {
                Background = new SolidColorBrush(fallbackColors[i]),
                Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0)
            };
            if (covers.Length > 0)
            {
                var path = covers[i % covers.Length];
                if (GameLibraryMediaCache.GetOrCreateBitmap(path, decodePixelWidth: 240) is { } bmp)
                {
                    cell.Children.Add(new Image
                    {
                        Source = bmp,
                        Stretch = Stretch.UniformToFill,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
            }
            Grid.SetColumn(cell, i);
            XboxBentoBrowseCollage.Children.Add(cell);
        }
    }

    private void RebuildActiveTopBarButtons()
    {
        _topBarButtons.Clear();
        switch (_bigScreenTheme)
        {
            case BigScreenTheme.Xbox:
                _topBarButtons.AddRange([
                    XboxNavAllGamesBtn, XboxNavGamesBtn, XboxNavFavoritesBtn,
                    XboxNavMuteBtn, XboxNavBgModeBtn, XboxNavSearchBtn, XboxNavSettingsBtn
                ]);
                break;
            case BigScreenTheme.Switch:
                _topBarButtons.AddRange([
                    SwitchDayNightButton, SwitchNavGamesBtn, SwitchNavFavoritesBtn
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

    private void SyncCustomHomeStageVisibility(bool updateBackdropOpacity = false)
    {
        if (XboxHomeStage is null || SwitchHomeStage is null) return;
        var onCustomHome = IsCollapsedCustomHome
            && !_allGamesOpen && EmptyLibraryView.Visibility != Visibility.Visible
            && AllGamesPreviewView.Visibility != Visibility.Visible;

        var showXboxHome = onCustomHome && IsXboxTheme && SelectedGame is not null;
        var showSwitchHome = onCustomHome && IsSwitchTheme && _visibleGames.Count > 0;

        var xboxVis = showXboxHome ? Visibility.Visible : Visibility.Collapsed;
        if (XboxHomeStage.Visibility != xboxVis) XboxHomeStage.Visibility = xboxVis;
        var xboxOp = showXboxHome ? 1.0 : 0.0;
        if (Math.Abs(XboxHomeStage.Opacity - xboxOp) > 0.01) XboxHomeStage.Opacity = xboxOp;
        if (XboxHomeStage.IsHitTestVisible != showXboxHome) XboxHomeStage.IsHitTestVisible = showXboxHome;

        var switchVis = showSwitchHome ? Visibility.Visible : Visibility.Collapsed;
        if (SwitchHomeStage.Visibility != switchVis) SwitchHomeStage.Visibility = switchVis;
        var switchOp = showSwitchHome ? 1.0 : 0.0;
        if (Math.Abs(SwitchHomeStage.Opacity - switchOp) > 0.01) SwitchHomeStage.Opacity = switchOp;
        if (SwitchHomeStage.IsHitTestVisible != showSwitchHome) SwitchHomeStage.IsHitTestVisible = showSwitchHome;

        if (!_detailExpanded && TopRowTransform is not null)
        {
            var targetTopY = GetCollapsedTopRowOffset();
            if (Math.Abs(TopRowTransform.TranslateY - targetTopY) > 0.5)
                TopRowTransform.TranslateY = targetTopY;
        }

        // Xbox / Switch 主页态彻底折叠 PS5 三排详情区，跳过布局与合成开销；
        // 进入详情展开态或从「全部游戏」点进详情页时再恢复展示完整三排详情流。
        if (IsCollapsedCustomHome)
        {
            if (DetailStage.Visibility != Visibility.Collapsed)
                DetailStage.Visibility = Visibility.Collapsed;
            DetailStage.Opacity = 0;
            DetailStage.IsHitTestVisible = false;
            if (PeekBottomScrim.Visibility != Visibility.Collapsed)
                PeekBottomScrim.Visibility = Visibility.Collapsed;
        }
        else if (SelectedGame is not null && !_allGamesOpen)
        {
            if (DetailStage.Visibility != Visibility.Visible)
                DetailStage.Visibility = Visibility.Visible;
            if (DetailStage.Opacity < 0.99)
                DetailStage.Opacity = 1;
            DetailStage.IsHitTestVisible = true;
            var scrimVis = !UsesCustomHomeStage && !_detailExpanded ? Visibility.Visible : Visibility.Collapsed;
            if (PeekBottomScrim.Visibility != scrimVis)
                PeekBottomScrim.Visibility = scrimVis;
        }
        SyncThemeDetailViewVisibility();

        // 仅在主题切换或展开/收起详情态时同步 Xbox/Switch 动态壁纸透明度，避免与 UpdateBackdropForGame 的淡入淡出冲突
        if (updateBackdropOpacity && UsesCustomHomeStage && BackdropImageA is not null && BackdropImageB is not null)
        {
            var activeBg = _backdropUsingA ? BackdropImageA : BackdropImageB;
            if (activeBg.Source is not null && activeBg.Opacity > 0.01)
                activeBg.Opacity = SelectedGame?.HeroPath is not null ? ThemeHeroBackdropOpacity : ThemeCoverFallbackOpacity;
        }

        SyncSwitchLightSurfaceVisuals(force: updateBackdropOpacity);
        if (IsSwitchTheme && _backdropSource is not null)
            StopAmbientVideo();
    }

    private void RefreshXboxProfileSummaryAsync()
    {
        var games = _allGames.ToArray();
        var count = games.Length;
        var seq = Interlocked.Increment(ref _xboxProfileSummarySeq);
        if (count == 0)
        {
            _cachedXboxProfileSummary = "游戏库就绪";
            if (XboxProfileSummaryText is not null) XboxProfileSummaryText.Text = _cachedXboxProfileSummary;
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                GameLibraryPlatformDataService.WarmupLibraryPlaytime(games);
                var totalSeconds = 0L;
                for (var i = 0; i < games.Length; i++)
                    totalSeconds += GameLibraryPlatformDataService.GetPlaytime(games[i]).TotalSeconds;
                var totalHours = totalSeconds / 3600.0;
                var summary = totalHours >= 0.1
                    ? $"{count} 款游戏 · 累计 {totalHours:0.0} 小时"
                    : $"{count} 款游戏";
                if (seq != Volatile.Read(ref _xboxProfileSummarySeq)) return;
                _uiQueue.TryEnqueue(() =>
                {
                    if (seq != Volatile.Read(ref _xboxProfileSummarySeq)) return;
                    _cachedXboxProfileSummary = summary;
                    if (XboxProfileSummaryText is not null && XboxProfileSummaryText.Text != summary)
                        XboxProfileSummaryText.Text = summary;
                });
            }
            catch { }
        });
    }

    private void CancelXboxBentoStatsLoad()
    {
        _xboxBentoStatsCts?.Cancel();
        _xboxBentoStatsCts?.Dispose();
        _xboxBentoStatsCts = null;
    }

    private void ScheduleXboxBentoStatsLoad(GameLibraryEntry game)
    {
        CancelXboxBentoStatsLoad();
        if (!IsXboxTheme || !_pageActive || !IsLoaded) return;

        var needsAch = GameLibraryPlatformDataService.SupportsLocalAchievements(game)
            && !GameLibraryPlatformDataService.TryGetCachedAchievements(game.Id, out _);
        var needsSize = !GameLibraryPlatformDataService.TryGetCachedInstallSize(game.Id, out _);
        if (!needsAch && !needsSize) return;

        var cts = new CancellationTokenSource();
        _xboxBentoStatsCts = cts;
        var token = cts.Token;

        if (needsAch)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var summary = await GameLibraryPlatformDataService.GetAchievementsAsync(game, token);
                    if (token.IsCancellationRequested) return;
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || !IsLoaded || !IsXboxTheme || SelectedGame?.Id != game.Id) return;
                        if (summary is null || summary.TotalCount == 0)
                            ApplyHeaderStatsMemoryMode(game, GameLibraryPlatformDataService.BuildGameMemories(game));
                        else
                            ApplyHeaderStatsTrophyMode(game, summary);
                    });
                }
                catch { }
            }, token);
        }

        if (needsSize)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var bytes = await GameLibraryPlatformDataService.GetInstallSizeBytesAsync(game, token);
                    if (token.IsCancellationRequested || bytes is not > 0) return;
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || !IsLoaded || !IsXboxTheme || SelectedGame?.Id != game.Id) return;
                        UpdateHeaderInstallSize(game, bytes.Value);
                    });
                }
                catch { }
            }, token);
        }
    }

    private void UpdateXboxAndSwitchHomeData(GameLibraryEntry game, GamePlaytimeInfo? playtimeOverride = null)
    {
        if (!UsesCustomHomeStage) return;
        var playtime = playtimeOverride ?? GameLibraryPlatformDataService.GetPlaytime(game);
        var running = _runningGameIds.Contains(game.Id);
        var modInPack = GameLibraryCardCatalog.IsCardInPack(SettingsService.Current.GameLibraryCardPack, GameLibraryCardIds.Mod);

        if (IsXboxTheme && XboxBentoPlayLabel is not null)
        {
            var (playNum, playUnit) = GameLibraryPlatformDataService.FormatPlaytimeParts(playtime.TotalSeconds);

            if (XboxProfileSummaryText.Text != _cachedXboxProfileSummary)
                XboxProfileSummaryText.Text = _cachedXboxProfileSummary;

            XboxHeroRunningPill.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            XboxBentoPlayLabel.Text = running ? "继续游戏" : "开始游玩";
            XboxBentoPlayEyebrow.Text = running ? "正在运行" : (string.IsNullOrWhiteSpace(game.Platform) ? "本地启动" : game.Platform);
            XboxBentoPlaySub.Text = running ? $"切回 {game.DisplayName}" : game.DisplayName;

            var artPath = game.HeroPath ?? game.CoverPath;
            var artBmp = !string.IsNullOrWhiteSpace(artPath)
                ? GameLibraryMediaCache.GetOrCreateBitmap(artPath, decodePixelWidth: 640)
                : null;
            if (!ReferenceEquals(XboxBentoPlayArt.Source, artBmp))
                XboxBentoPlayArt.Source = artBmp;

            var browseCountText = $"共 {_allGames.Count} 款";
            if (XboxBentoBrowseCount.Text != browseCountText)
                XboxBentoBrowseCount.Text = browseCountText;
            RebuildXboxBrowseCollage();

            XboxBentoPlaytimeNum.Text = playNum;
            XboxBentoPlaytimeUnit.Text = playUnit;
            XboxBentoLastPlayed.Text = StatsLastPlayedValue.Text;

            SyncXboxBentoAchievementCard();

            XboxBentoFavPill.Visibility = game.Favorite ? Visibility.Visible : Visibility.Collapsed;
            XboxBentoManageSub.Text = modInPack && !running
                ? "管理游戏 · MOD · 存档与封面"
                : "安装目录 · 封面 · 存档与详情";
            XboxBentoStopBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            SyncXboxBentoCloudButton();
            return;
        }

        if (IsSwitchTheme && SwitchDockPlayBtn is not null)
        {
            var playLabel = running ? "继续游戏" : "开始游玩";
            if (SwitchDockPlayBtn.Tag as string != playLabel)
                SwitchDockPlayBtn.Tag = playLabel;
            var playBg = running ? SwitchDockRunningBg : SwitchDockPlayBg;
            if (!ReferenceEquals(SwitchDockPlayBtn.Background, playBg))
                SwitchDockPlayBtn.Background = playBg;
            if (!ReferenceEquals(SwitchDockPlayIcon.Foreground, PureWhiteBrush))
                SwitchDockPlayIcon.Foreground = PureWhiteBrush;

            var stopVis = running ? Visibility.Visible : Visibility.Collapsed;
            if (SwitchDockStopBtn.Visibility != stopVis)
                SwitchDockStopBtn.Visibility = stopVis;

            var favGlyph = game.Favorite ? "\uEB52" : "\uEB51";
            if (SwitchDockFavoriteIcon.Glyph != favGlyph)
                SwitchDockFavoriteIcon.Glyph = favGlyph;
            var favBrush = game.Favorite ? SwitchDockFavActiveBrush : SwitchDockFavIdleBrush;
            if (!ReferenceEquals(SwitchDockFavoriteIcon.Foreground, favBrush))
                SwitchDockFavoriteIcon.Foreground = favBrush;
            var favLabel = game.Favorite ? "已喜欢" : "喜欢";
            if (SwitchDockFavoriteBtn.Tag as string != favLabel)
                SwitchDockFavoriteBtn.Tag = favLabel;

            var modVis = (!running && modInPack) ? Visibility.Visible : Visibility.Collapsed;
            if (SwitchDockModBtn.Visibility != modVis)
                SwitchDockModBtn.Visibility = modVis;

            UpdateSwitchTitleContent(game, playtime);
        }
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
        if (XboxBentoCloudPill is null || CloudSaveStatusButton is null) return;
        var cloudVisible = CloudSaveStatusButton.Visibility == Visibility.Visible;
        XboxBentoCloudPill.Visibility = cloudVisible ? Visibility.Visible : Visibility.Collapsed;
        if (cloudVisible)
        {
            XboxBentoCloudIcon.Glyph = CloudSaveMainIcon.Glyph;
            var isAlert = ReferenceEquals(CloudSaveMainIcon.Foreground, CloudFailedBrush)
                || ReferenceEquals(CloudSaveMainIcon.Foreground, CloudWarnBrush)
                || ReferenceEquals(CloudSaveMainIcon.Foreground, CloudUploadingBrush);
            XboxBentoCloudIcon.Foreground = isAlert ? CloudSaveMainIcon.Foreground : PureWhiteBrush;
        }
    }

    private void UpdateSwitchDockMode(bool hasSelectedGame)
    {
        if (SwitchDockPlayBtn is null) return;
        if (!hasSelectedGame)
        {
            SwitchDockPlayBtn.Visibility = Visibility.Collapsed;
            SwitchDockStopBtn.Visibility = Visibility.Collapsed;
            SwitchDockFavoriteBtn.Visibility = Visibility.Collapsed;
            SwitchDockDetailsBtn.Visibility = Visibility.Collapsed;
            SwitchDockModBtn.Visibility = Visibility.Collapsed;
            SwitchDockManageBtn.Visibility = Visibility.Collapsed;
            SwitchDockAllGamesBtn.Visibility = Visibility.Visible;
            SwitchDockSearchBtn.Visibility = Visibility.Visible;
            SwitchDockSettingsBtn.Visibility = Visibility.Visible;
        }
        else
        {
            SwitchDockPlayBtn.Visibility = Visibility.Visible;
            SwitchDockFavoriteBtn.Visibility = Visibility.Visible;
            SwitchDockDetailsBtn.Visibility = Visibility.Visible;
            SwitchDockAllGamesBtn.Visibility = Visibility.Visible;
            SwitchDockManageBtn.Visibility = Visibility.Visible;
            SwitchDockSearchBtn.Visibility = Visibility.Visible;
            SwitchDockSettingsBtn.Visibility = Visibility.Visible;
        }
    }

    private void UpdateSwitchTitleContent(GameLibraryEntry? game, GamePlaytimeInfo? playtimeOverride = null)
    {
        if (SwitchSelectedTitleText is null) return;
        if (!IsSwitchTheme || _visibleGames.Count == 0)
        {
            if (SwitchSelectedTitleHost.Visibility != Visibility.Collapsed)
                SwitchSelectedTitleHost.Visibility = Visibility.Collapsed;
            return;
        }

        if (game is null)
        {
            var slotKind = SelectedStripSlot?.Kind;
            if (slotKind is StripTileKind.AllGames or StripTileKind.AddGame)
            {
                if (SwitchSelectedTitleHost.Visibility != Visibility.Visible)
                    SwitchSelectedTitleHost.Visibility = Visibility.Visible;
                var title = slotKind == StripTileKind.AllGames
                    ? (_topTab == TopTab.Favorites ? "喜欢的软件" : "全部软件")
                    : "添加软件";
                if (SwitchSelectedTitleText.Text != title)
                    SwitchSelectedTitleText.Text = title;
                if (slotKind == StripTileKind.AllGames)
                {
                    var badgeText = $"{_filteredGames.Count}";
                    if (SwitchSelectedSubText.Text != badgeText)
                        SwitchSelectedSubText.Text = badgeText;
                    if (SwitchSelectedSubBadge.Visibility != Visibility.Visible)
                        SwitchSelectedSubBadge.Visibility = Visibility.Visible;
                }
                else if (SwitchSelectedSubBadge.Visibility != Visibility.Collapsed)
                {
                    SwitchSelectedSubBadge.Visibility = Visibility.Collapsed;
                }
                UpdateSwitchTitlePosition();
                return;
            }

            if (SwitchSelectedTitleHost.Visibility != Visibility.Collapsed)
                SwitchSelectedTitleHost.Visibility = Visibility.Collapsed;
            return;
        }

        if (SwitchSelectedTitleHost.Visibility != Visibility.Visible)
            SwitchSelectedTitleHost.Visibility = Visibility.Visible;

        if (SwitchSelectedTitleText.Text != game.DisplayName)
            SwitchSelectedTitleText.Text = game.DisplayName;

        var playtime = playtimeOverride ?? GameLibraryPlatformDataService.GetPlaytime(game);
        var ptStr = playtime.TotalSeconds >= 60
            ? $" · {GameLibraryPlatformDataService.FormatPlaytime(playtime.TotalSeconds)}"
            : "";
        var subText = (string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : game.Platform) + ptStr;
        if (SwitchSelectedSubText.Text != subText)
            SwitchSelectedSubText.Text = subText;
        if (SwitchSelectedSubBadge.Visibility != Visibility.Visible)
            SwitchSelectedSubBadge.Visibility = Visibility.Visible;

        UpdateSwitchTitlePosition();
    }

    // 滚动回调专用轻量定位：纯坐标计算，不触发 GetPlaytime 磁盘/注册表查询，也不修改文本触发布局重排
    private void UpdateSwitchTitlePosition(double? scrollOffsetOverride = null)
    {
        if (!IsSwitchTheme || SwitchTitleTransform is null || SwitchSelectedTitleHost is null
            || SwitchSelectedTitleHost.Visibility != Visibility.Visible)
            return;

        var pitch = TileUnselectedSize + TileSpacing;
        var scrollX = scrollOffsetOverride ?? (GameStripScroll?.HorizontalOffset ?? 0.0);
        var rawX = Math.Max(0.0, _selectedStripIndex * pitch - scrollX);
        var stageW = MainStage.ActualWidth > 200 ? MainStage.ActualWidth : 1180.0;
        var titleW = SwitchSelectedTitleHost.ActualWidth > 40 ? SwitchSelectedTitleHost.ActualWidth : 420.0;
        var maxX = Math.Max(0.0, stageW - 112.0 - titleW);
        var targetX = Math.Clamp(rawX, 0.0, maxX);
        if (Math.Abs(SwitchTitleTransform.X - targetX) > 0.5)
            SwitchTitleTransform.X = targetX;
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
                RootGrid.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0C, 0x0F, 0x11));
                BackdropBaseBorder.Background = new RadialGradientBrush
                {
                    Center = new Point(0.50, 0.14),
                    GradientOrigin = new Point(0.50, 0.14),
                    RadiusX = 0.85,
                    RadiusY = 0.85,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x13, 0x32, 0x1D) },
                        new GradientStop { Offset = 0.52, Color = Color.FromArgb(0xFF, 0x0F, 0x14, 0x12) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x0A, 0x0C, 0x0E) }
                    }
                };
                // Xbox 2024+ 主页招牌：上半屏极致通透呈现全出血动态游戏壁纸，下半屏平滑加深托起底齐磁贴与四联大卡
                BackdropVerticalScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x78, 0x06, 0x09, 0x0C) },
                        new GradientStop { Offset = 0.13, Color = Color.FromArgb(0x16, 0x06, 0x09, 0x0C) },
                        new GradientStop { Offset = 0.50, Color = Color.FromArgb(0x04, 0x06, 0x09, 0x0C) },
                        new GradientStop { Offset = 0.68, Color = Color.FromArgb(0x88, 0x0A, 0x0D, 0x10) },
                        new GradientStop { Offset = 0.85, Color = Color.FromArgb(0xD8, 0x0B, 0x0E, 0x11) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF6, 0x09, 0x0C, 0x0F) }
                    }
                };
                BackdropHorizontalScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.5),
                    EndPoint = new Point(1, 0.5),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x48, 0x0B, 0x0E, 0x10) },
                        new GradientStop { Offset = 0.30, Color = Color.FromArgb(0x08, 0x0B, 0x0E, 0x10) },
                        new GradientStop { Offset = 0.76, Color = Color.FromArgb(0x08, 0x0B, 0x0E, 0x10) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x36, 0x0B, 0x0E, 0x10) }
                    }
                };
                PeekBottomScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x0C, 0x0F, 0x11) },
                        new GradientStop { Offset = 0.58, Color = Color.FromArgb(0xB4, 0x0C, 0x0F, 0x11) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF6, 0x0C, 0x0F, 0x11) }
                    }
                };
                break;

            case BigScreenTheme.Switch:
                // Nintendo Switch 磨砂暗灰氛围背景：柔和透出当前游戏壁纸与光影层次，既有 Switch 干净质感又不单调
                RootGrid.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x20, 0x23, 0x2B));
                BackdropBaseBorder.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x1E, 0x26, 0x33) },
                        new GradientStop { Offset = 0.50, Color = Color.FromArgb(0xFF, 0x23, 0x25, 0x2E) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x27, 0x22, 0x2A) }
                    }
                };
                BackdropVerticalScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xAA, 0x1B, 0x1E, 0x26) },
                        new GradientStop { Offset = 0.36, Color = Color.FromArgb(0x88, 0x20, 0x23, 0x2C) },
                        new GradientStop { Offset = 0.72, Color = Color.FromArgb(0xC6, 0x1E, 0x21, 0x29) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF0, 0x1A, 0x1D, 0x24) }
                    }
                };
                BackdropHorizontalScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.45),
                    EndPoint = new Point(1, 0.55),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x1E, 0x00, 0xD2, 0xF0) },
                        new GradientStop { Offset = 0.24, Color = Color.FromArgb(0x00, 0x20, 0x23, 0x2B) },
                        new GradientStop { Offset = 0.76, Color = Color.FromArgb(0x00, 0x20, 0x23, 0x2B) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x1A, 0xFF, 0x45, 0x54) }
                    }
                };
                PeekBottomScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x1C, 0x1F, 0x26) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xEE, 0x1A, 0x1D, 0x24) }
                    }
                };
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

        var lightSwitch = IsSwitchLightSurfaceActive;
        var searchRadius = IsXboxTheme ? new CornerRadius(6) : new CornerRadius(20);
        var searchBg = _bigScreenTheme switch
        {
            BigScreenTheme.Xbox => new SolidColorBrush(Color.FromArgb(0xF0, 0x14, 0x19, 0x1D)),
            BigScreenTheme.Switch => lightSwitch
                ? new SolidColorBrush(Color.FromArgb(0xFC, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0xF4, 0x2B, 0x2F, 0x3A)),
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
                ? (lightSwitch
                    ? new SolidColorBrush(Color.FromArgb(0x88, 0x1A, 0x90, 0xE8))
                    : new SolidColorBrush(Color.FromArgb(0x88, 0x26, 0xDC, 0xEE)))
                : new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));

        var searchInk = lightSwitch ? SwitchLightInkBrush : PureWhiteBrush;
        var searchIconInk = lightSwitch ? SwitchLightMutedInkBrush : new SolidColorBrush(Color.FromArgb(0xA8, 0xDC, 0xE8, 0xF8));

        SearchBoxHost.CornerRadius = searchRadius;
        SearchBoxHost.Background = searchBg;
        SearchBoxHost.BorderBrush = searchBorder;
        SearchBox.Foreground = searchInk;
        if (SearchBoxGlyph is not null) SearchBoxGlyph.Foreground = searchIconInk;
        if (ClearSearchIcon is not null) ClearSearchIcon.Foreground = searchIconInk;

        AllGamesSearchHost.CornerRadius = searchRadius;
        AllGamesSearchHost.Background = searchBg;
        AllGamesSearchHost.BorderBrush = searchBorder;
        AllGamesSearchBox.Foreground = searchInk;
        if (AllGamesSearchGlyph is not null) AllGamesSearchGlyph.Foreground = searchIconInk;
        if (AllGamesClearSearchIcon is not null) AllGamesClearSearchIcon.Foreground = searchIconInk;

        RebuildTopTabsVisual();
    }

    private void ApplyDetailChromeTheme()
    {
        var primaryRadius = IsXboxTheme ? new CornerRadius(6) : new CornerRadius(24);
        var secondaryRadius = IsXboxTheme ? new CornerRadius(6) : new CornerRadius(23);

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
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0x18, 0xA6, 0x3C) }
                    }
                };
                PlayPrimaryButton.Foreground = PureWhiteBrush;

                OpenAllGamesPrimaryButton.CornerRadius = primaryRadius;
                OpenAllGamesPrimaryButton.Background = PlayPrimaryButton.Background;
                OpenAllGamesPrimaryButton.Foreground = PureWhiteBrush;

                var xbSecondaryBg = new SolidColorBrush(Color.FromArgb(0xD8, 0x1B, 0x20, 0x25));
                foreach (var btn in new[] { StopGameButton, FavoriteActionButton, GameSettingsActionButton, ModActionButton, CloudSaveStatusButton, AllGamesPreviewAddButton })
                {
                    btn.CornerRadius = secondaryRadius;
                    btn.Background = xbSecondaryBg;
                }

                DetailStatsCard.CornerRadius = new CornerRadius(8);
                if (DetailStatsInnerGrid is not null) DetailStatsInnerGrid.CornerRadius = new CornerRadius(7);
                DetailStatsCard.Background = new SolidColorBrush(Color.FromArgb(0xE2, 0x17, 0x1B, 0x1F));
                DetailStatsCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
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
                StatsPlaytimeIcon.Foreground = XboxEyebrowIconBrush;
                StatsPlaytimeDot.Fill = XboxTabIndicatorBrush;
                if (Row2NewsHeaderIcon is not null) Row2NewsHeaderIcon.Foreground = XboxEyebrowIconBrush;
                if (EmptyLibraryIconBadge is not null) EmptyLibraryIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x24, 0xE0, 0x60));
                if (EmptyLibraryIcon is not null) EmptyLibraryIcon.Foreground = XboxEyebrowIconBrush;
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

                var nsSecondaryBg = new SolidColorBrush(Color.FromArgb(0xE2, 0x34, 0x38, 0x42));
                foreach (var btn in new[] { StopGameButton, FavoriteActionButton, GameSettingsActionButton, ModActionButton, CloudSaveStatusButton, AllGamesPreviewAddButton })
                {
                    btn.CornerRadius = secondaryRadius;
                    btn.Background = nsSecondaryBg;
                }

                DetailStatsCard.CornerRadius = new CornerRadius(12);
                if (DetailStatsInnerGrid is not null) DetailStatsInnerGrid.CornerRadius = new CornerRadius(11);
                DetailStatsCard.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x2D, 0x30, 0x39));
                DetailStatsCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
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
                StatsPlaytimeIcon.Foreground = SwitchEyebrowIconBrush;
                StatsPlaytimeDot.Fill = SwitchTabIndicatorBrush;
                if (Row2NewsHeaderIcon is not null) Row2NewsHeaderIcon.Foreground = SwitchEyebrowIconBrush;
                if (EmptyLibraryIconBadge is not null) EmptyLibraryIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x1C, 0xE8, 0xF5));
                if (EmptyLibraryIcon is not null) EmptyLibraryIcon.Foreground = SwitchEyebrowIconBrush;
                break;

            default:
                PlayPrimaryButton.CornerRadius = primaryRadius;
                PlayPrimaryButton.Background = new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
                PlayPrimaryButton.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x10, 0x1B));

                OpenAllGamesPrimaryButton.CornerRadius = primaryRadius;
                OpenAllGamesPrimaryButton.Background = PlayPrimaryButton.Background;
                OpenAllGamesPrimaryButton.Foreground = PlayPrimaryButton.Foreground;

                var psSecondaryBg = new SolidColorBrush(Color.FromArgb(0x34, 0x19, 0x23, 0x38));
                foreach (var btn in new[] { StopGameButton, FavoriteActionButton, GameSettingsActionButton, ModActionButton, CloudSaveStatusButton, AllGamesPreviewAddButton })
                {
                    btn.CornerRadius = secondaryRadius;
                    btn.Background = psSecondaryBg;
                }

                DetailStatsCard.CornerRadius = new CornerRadius(20);
                if (DetailStatsInnerGrid is not null) DetailStatsInnerGrid.CornerRadius = new CornerRadius(19);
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
                if (Row2NewsHeaderIcon is not null) Row2NewsHeaderIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8));
                if (EmptyLibraryIconBadge is not null) EmptyLibraryIconBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x60, 0xC8, 0xFF));
                if (EmptyLibraryIcon is not null) EmptyLibraryIcon.Foreground = AccentBrush;
                break;
        }
    }

    private void ApplyAllGamesThemeChrome()
    {
        var lightSwitch = IsSwitchLightSurfaceActive;

        // 1) AllGamesOverlay 顶部控件几何与圆角
        var iconRadius = IsXboxTheme ? new CornerRadius(6) : new CornerRadius(20);
        AllGamesBackButton.CornerRadius = iconRadius;
        AllGamesSortButton.CornerRadius = iconRadius;
        AllGamesSearchIconButton.CornerRadius = iconRadius;
        AllGamesAddIconButton.CornerRadius = iconRadius;
        AllGamesCountBadge.CornerRadius = IsXboxTheme ? new CornerRadius(4) : new CornerRadius(11);

        var tabRadius = IsXboxTheme ? new CornerRadius(6) : (IsSwitchTheme ? new CornerRadius(15) : new CornerRadius(19));
        AllGamesTabAllButton.CornerRadius = tabRadius;
        AllGamesTabFavButton.CornerRadius = tabRadius;
        AllGamesTabAllIndicator.Background = ThemeTabIndicatorBrush;
        AllGamesTabFavIndicator.Background = IsSwitchTheme ? SwitchFavIndicatorBrush : ThemeTabIndicatorBrush;

        if (AllGamesTopRule is not null)
            AllGamesTopRule.Visibility = IsXboxTheme || IsSwitchTheme ? Visibility.Visible : Visibility.Collapsed;

        // 2) Switch / Xbox / PS 各自完整的色彩与表面系统
        switch (_bigScreenTheme)
        {
            case BigScreenTheme.Xbox:
            {
                // ---- Xbox "我的游戏与应用" 展开页 ----
                AllGamesOverlay.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xF6, 0x0C, 0x10, 0x12) },
                        new GradientStop { Offset = 0.50, Color = Color.FromArgb(0xEE, 0x0E, 0x12, 0x15) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFA, 0x09, 0x0C, 0x0E) }
                    }
                };
                AllGamesCountBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x2E, 0xD8, 0x52));
                AllGamesCountBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x4E, 0x2E, 0xD8, 0x52));
                AllGamesCountText.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xB8, 0xFA, 0xC8));
                AllGamesHeaderDivider1.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
                AllGamesHeaderDivider2.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
                if (AllGamesTopRule is not null)
                    AllGamesTopRule.Background = new SolidColorBrush(Color.FromArgb(0x26, 0x2E, 0xD8, 0x52));
                AllGamesTabSegmentedHost.Background = ClearBrush;
                AllGamesTabSegmentedHost.BorderBrush = ClearBrush;
                AllGamesTabSegmentedHost.BorderThickness = new Thickness(0);
                AllGamesTabStack.Margin = new Thickness(0);
                AllGamesTabAllButton.Height = 36;
                AllGamesTabFavButton.Height = 36;

                AllGamesLbBadge.Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
                AllGamesLbBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
                AllGamesRbBadge.Background = AllGamesLbBadge.Background;
                AllGamesRbBadge.BorderBrush = AllGamesLbBadge.BorderBrush;
                AllGamesLbText.Foreground = new SolidColorBrush(Color.FromArgb(0xD8, 0xE6, 0xF4, 0xEA));
                AllGamesRbText.Foreground = AllGamesLbText.Foreground;

                AllGamesSortIcon.Foreground = XboxEyebrowIconBrush;
                AllGamesBackIcon.Foreground = PureWhiteBrush;
                AllGamesSearchIcon.Foreground = PureWhiteBrush;
                AllGamesAddIcon.Foreground = PureWhiteBrush;
                AllGamesClockText.Foreground = PureWhiteBrush;

                AllGamesFocusAccentBar.Visibility = Visibility.Visible;
                AllGamesFocusAccentBar.Background = XboxAccentBrush;
                AllGamesFocusTitle.Foreground = PureWhiteBrush;
                AllGamesFocusPlatformBadge.CornerRadius = new CornerRadius(4);
                AllGamesFocusPlatformBadge.Background = new SolidColorBrush(Color.FromArgb(0x26, 0x2E, 0xD8, 0x52));
                AllGamesFocusPlatformBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x4E, 0x2E, 0xD8, 0x52));
                AllGamesFocusPlatformText.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xB8, 0xFA, 0xC8));
                var xbFocusMetaFg = new SolidColorBrush(Color.FromArgb(0xC2, 0xC8, 0xDC, 0xCE));
                AllGamesFocusPlaytimeIcon.Foreground = XboxEyebrowIconBrush;
                AllGamesFocusPlaytimeText.Foreground = xbFocusMetaFg;
                AllGamesFocusLastIcon.Foreground = XboxEyebrowIconBrush;
                AllGamesFocusLastText.Foreground = xbFocusMetaFg;

                AllGamesEmptyView.CornerRadius = new CornerRadius(10);
                AllGamesEmptyView.Background = new SolidColorBrush(Color.FromArgb(0xE2, 0x15, 0x19, 0x1D));
                AllGamesEmptyView.BorderBrush = XboxCardIdleBorderBrush;
                AllGamesEmptyIcon.Foreground = XboxEyebrowIconBrush;
                AllGamesEmptyTitle.Foreground = PureWhiteBrush;

                // ---- Xbox 全部游戏预览页（主页最右磁贴） ----
                AllGamesBackdropWallHost.Visibility = Visibility.Visible;
                AllGamesBackdropWallHost.Opacity = 0.72;
                AllGamesBackdropBase.Background = new RadialGradientBrush
                {
                    Center = new Point(0.76, 0.36),
                    GradientOrigin = new Point(0.76, 0.36),
                    RadiusX = 0.78,
                    RadiusY = 0.78,
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x12, 0x46, 0x22) },
                        new GradientStop { Offset = 0.48, Color = Color.FromArgb(0xFF, 0x0E, 0x1A, 0x13) },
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
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x3C, 0x2E, 0xD8, 0x52) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, 0x0A, 0x0D, 0x0F) }
                    }
                };
                AllGamesBackdropLeftScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.5),
                    EndPoint = new Point(1, 0.5),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xF6, 0x0B, 0x0E, 0x11) },
                        new GradientStop { Offset = 0.32, Color = Color.FromArgb(0xE0, 0x0B, 0x0E, 0x11) },
                        new GradientStop { Offset = 0.58, Color = Color.FromArgb(0x62, 0x0B, 0x0E, 0x11) },
                        new GradientStop { Offset = 0.88, Color = Color.FromArgb(0x10, 0x0B, 0x0E, 0x11) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x28, 0x0B, 0x0E, 0x11) }
                    }
                };

                AllGamesPreviewEyebrowBadge.CornerRadius = new CornerRadius(8);
                AllGamesPreviewEyebrowBadge.Background = new SolidColorBrush(Color.FromArgb(0x2C, 0x2E, 0xD8, 0x52));
                AllGamesPreviewEyebrowBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x5A, 0x2E, 0xD8, 0x52));
                AllGamesPreviewEyebrowIcon.Foreground = XboxEyebrowIconBrush;
                AllGamesPreviewTitle.Foreground = PureWhiteBrush;

                AllGamesPreviewStatsCard.CornerRadius = new CornerRadius(8);
                AllGamesPreviewStatsCard.Background = new SolidColorBrush(Color.FromArgb(0xE4, 0x16, 0x1B, 0x1F));
                AllGamesPreviewStatsCard.BorderBrush = XboxCardIdleBorderBrush;
                AllGamesStat1Icon.Foreground = XboxEyebrowIconBrush;
                AllGamesStat2Icon.Foreground = XboxEyebrowIconBrush;
                AllGamesStat3Icon.Foreground = HeartPinkBrush;
                AllGamesStat1Value.Foreground = PureWhiteBrush;
                AllGamesStat2Value.Foreground = XboxEyebrowIconBrush;
                AllGamesStat3Value.Foreground = PureWhiteBrush;
                AllGamesPreviewStatDivider1.Background = new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
                AllGamesPreviewStatDivider2.Background = AllGamesPreviewStatDivider1.Background;

                AllGamesPreviewAddButton.Foreground = PureWhiteBrush;
                if (EmptyLibraryAddBtn is not null)
                {
                    EmptyLibraryAddBtn.CornerRadius = new CornerRadius(6);
                    EmptyLibraryAddBtn.Background = PlayPrimaryButton.Background;
                    EmptyLibraryAddBtn.Foreground = PureWhiteBrush;
                }
                break;
            }

            case BigScreenTheme.Switch:
            {
                // ---- Switch "全部软件" 展开页（完整适配白天白色 / 晚上黑色） ----
                var ink = SwitchPrimaryInkBrush;
                var muted = SwitchSecondaryInkBrush;
                var cardBg = SwitchCardBgBrush;
                var subtleBorder = SwitchBorderBrush;
                var accent = SwitchTitleAccentBrush;

                AllGamesOverlay.Background = lightSwitch
                    ? new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(0, 1),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0xF1, 0xF2, 0xF4) },
                            new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xFF, 0xEC, 0xEE, 0xF1) },
                            new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0xE6, 0xE9, 0xED) }
                        }
                    }
                    : new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(0, 1),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xFF, 0x23, 0x25, 0x2C) },
                            new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xFF, 0x1E, 0x20, 0x26) },
                            new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xFF, 0x18, 0x1A, 0x20) }
                        }
                    };

                AllGamesCountBadge.Background = lightSwitch ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg;
                AllGamesCountBadge.BorderBrush = subtleBorder;
                AllGamesCountText.Foreground = muted;
                AllGamesHeaderDivider1.Background = subtleBorder;
                AllGamesHeaderDivider2.Background = subtleBorder;
                if (AllGamesTopRule is not null)
                    AllGamesTopRule.Background = subtleBorder;

                AllGamesTabSegmentedHost.CornerRadius = new CornerRadius(19);
                AllGamesTabSegmentedHost.Background = lightSwitch ? SwitchLightTabHostBg : SwitchDarkTabHostBg;
                AllGamesTabSegmentedHost.BorderBrush = subtleBorder;
                AllGamesTabSegmentedHost.BorderThickness = new Thickness(1);
                AllGamesTabStack.Margin = new Thickness(4);
                AllGamesTabAllButton.Height = 32;
                AllGamesTabFavButton.Height = 32;

                AllGamesLbBadge.Background = lightSwitch ? LightHintDpadBg : DarkHintDpadBg;
                AllGamesLbBadge.BorderBrush = lightSwitch ? LightHintDpadBorder : DarkHintDpadBorder;
                AllGamesRbBadge.Background = AllGamesLbBadge.Background;
                AllGamesRbBadge.BorderBrush = AllGamesLbBadge.BorderBrush;
                AllGamesLbText.Foreground = ink;
                AllGamesRbText.Foreground = ink;

                AllGamesSortIcon.Foreground = accent;
                AllGamesBackIcon.Foreground = ink;
                AllGamesSearchIcon.Foreground = ink;
                AllGamesAddIcon.Foreground = ink;
                AllGamesClockText.Foreground = ink;

                AllGamesFocusAccentBar.Visibility = Visibility.Collapsed;
                AllGamesFocusAccentBar.Background = Switch2FocusGradientBrush;
                AllGamesFocusTitle.Foreground = accent;
                AllGamesFocusPlatformBadge.CornerRadius = new CornerRadius(10);
                AllGamesFocusPlatformBadge.Background = lightSwitch ? SwitchLightSubBadgeBg : SwitchDarkSubBadgeBg;
                AllGamesFocusPlatformBadge.BorderBrush = subtleBorder;
                AllGamesFocusPlatformText.Foreground = muted;
                AllGamesFocusPlaytimeIcon.Foreground = accent;
                AllGamesFocusPlaytimeText.Foreground = muted;
                AllGamesFocusLastIcon.Foreground = accent;
                AllGamesFocusLastText.Foreground = muted;

                AllGamesEmptyView.CornerRadius = new CornerRadius(18);
                AllGamesEmptyView.Background = cardBg;
                AllGamesEmptyView.BorderBrush = subtleBorder;
                AllGamesEmptyIcon.Foreground = accent;
                AllGamesEmptyTitle.Foreground = ink;

                // ---- Switch 全部软件预览页（主页最右磁贴，无缝保持 Switch 白/黑画布） ----
                AllGamesBackdropWallHost.Visibility = Visibility.Collapsed;
                AllGamesBackdropBase.Background = ClearBrush;
                AllGamesBackdropGlow.Background = ClearBrush;
                AllGamesBackdropLeftScrim.Background = ClearBrush;

                AllGamesPreviewEyebrowBadge.CornerRadius = new CornerRadius(12);
                AllGamesPreviewEyebrowBadge.Background = lightSwitch
                    ? new SolidColorBrush(Color.FromArgb(0x18, 0x1A, 0x90, 0xE8))
                    : new SolidColorBrush(Color.FromArgb(0x28, 0x32, 0xD6, 0xF5));
                AllGamesPreviewEyebrowBadge.BorderBrush = lightSwitch
                    ? new SolidColorBrush(Color.FromArgb(0x3C, 0x1A, 0x90, 0xE8))
                    : new SolidColorBrush(Color.FromArgb(0x52, 0x32, 0xD6, 0xF5));
                AllGamesPreviewEyebrowIcon.Foreground = accent;
                AllGamesPreviewTitle.Foreground = ink;

                AllGamesPreviewStatsCard.CornerRadius = new CornerRadius(16);
                AllGamesPreviewStatsCard.Background = cardBg;
                AllGamesPreviewStatsCard.BorderBrush = subtleBorder;
                AllGamesStat1Icon.Foreground = accent;
                AllGamesStat2Icon.Foreground = accent;
                AllGamesStat3Icon.Foreground = SwitchFavIndicatorBrush;
                AllGamesStat1Value.Foreground = ink;
                AllGamesStat2Value.Foreground = accent;
                AllGamesStat3Value.Foreground = ink;
                AllGamesPreviewStatDivider1.Background = subtleBorder;
                AllGamesPreviewStatDivider2.Background = subtleBorder;

                AllGamesPreviewAddButton.Background = cardBg;
                AllGamesPreviewAddButton.Foreground = ink;
                if (EmptyLibraryAddBtn is not null)
                {
                    EmptyLibraryAddBtn.CornerRadius = new CornerRadius(24);
                    EmptyLibraryAddBtn.Background = PlayPrimaryButton.Background;
                    EmptyLibraryAddBtn.Foreground = PureWhiteBrush;
                }
                break;
            }

            default:
            {
                // ---- PlayStation 5 原生风格 ----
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
                AllGamesCountBadge.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                AllGamesCountBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
                AllGamesCountText.Foreground = new SolidColorBrush(Color.FromArgb(0xDC, 0xF0, 0xFA, 0xFF));
                AllGamesHeaderDivider1.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
                AllGamesHeaderDivider2.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
                AllGamesTabSegmentedHost.Background = ClearBrush;
                AllGamesTabSegmentedHost.BorderBrush = ClearBrush;
                AllGamesTabSegmentedHost.BorderThickness = new Thickness(0);
                AllGamesTabStack.Margin = new Thickness(0);
                AllGamesTabAllButton.Height = 38;
                AllGamesTabFavButton.Height = 38;

                AllGamesLbBadge.Background = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
                AllGamesLbBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF));
                AllGamesRbBadge.Background = AllGamesLbBadge.Background;
                AllGamesRbBadge.BorderBrush = AllGamesLbBadge.BorderBrush;
                AllGamesLbText.Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xE4, 0xF2, 0xFF));
                AllGamesRbText.Foreground = AllGamesLbText.Foreground;

                AllGamesSortIcon.Foreground = PureWhiteBrush;
                AllGamesBackIcon.Foreground = PureWhiteBrush;
                AllGamesSearchIcon.Foreground = PureWhiteBrush;
                AllGamesAddIcon.Foreground = PureWhiteBrush;
                AllGamesClockText.Foreground = PureWhiteBrush;

                AllGamesEmptyView.CornerRadius = new CornerRadius(22);
                AllGamesEmptyView.Background = new SolidColorBrush(Color.FromArgb(0x99, 0x10, 0x17, 0x26));
                AllGamesEmptyView.BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                AllGamesEmptyIcon.Foreground = PsEyebrowIconBrush;
                AllGamesEmptyTitle.Foreground = PureWhiteBrush;

                AllGamesBackdropWallHost.Visibility = Visibility.Visible;
                AllGamesBackdropWallHost.Opacity = 0.82;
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
                AllGamesBackdropLeftScrim.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.5),
                    EndPoint = new Point(1, 0.5),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0xF5, 0x06, 0x0B, 0x16) },
                        new GradientStop { Offset = 0.30, Color = Color.FromArgb(0xDE, 0x06, 0x0B, 0x16) },
                        new GradientStop { Offset = 0.56, Color = Color.FromArgb(0x5C, 0x06, 0x0B, 0x16) },
                        new GradientStop { Offset = 0.86, Color = Color.FromArgb(0x08, 0x06, 0x0B, 0x16) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x24, 0x06, 0x0B, 0x16) }
                    }
                };

                AllGamesPreviewEyebrowBadge.CornerRadius = new CornerRadius(12);
                AllGamesPreviewEyebrowBadge.Background = new SolidColorBrush(Color.FromArgb(0x26, 0x38, 0xBD, 0xF8));
                AllGamesPreviewEyebrowBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0x60, 0xC8, 0xFF));
                AllGamesPreviewEyebrowIcon.Foreground = PsEyebrowIconBrush;
                AllGamesPreviewTitle.Foreground = PureWhiteBrush;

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
                AllGamesPreviewStatsCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
                AllGamesStat1Icon.Foreground = PsEyebrowIconBrush;
                AllGamesStat2Icon.Foreground = PsEyebrowIconBrush;
                AllGamesStat3Icon.Foreground = HeartPinkBrush;
                AllGamesStat1Value.Foreground = PureWhiteBrush;
                AllGamesStat2Value.Foreground = PsEyebrowIconBrush;
                AllGamesStat3Value.Foreground = PureWhiteBrush;
                AllGamesPreviewStatDivider1.Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
                AllGamesPreviewStatDivider2.Background = AllGamesPreviewStatDivider1.Background;

                AllGamesPreviewAddButton.Foreground = PureWhiteBrush;
                if (EmptyLibraryAddBtn is not null)
                {
                    EmptyLibraryAddBtn.CornerRadius = new CornerRadius(24);
                    EmptyLibraryAddBtn.Background = PlayPrimaryButton.Background;
                    EmptyLibraryAddBtn.Foreground = PlayPrimaryButton.Foreground;
                }
                break;
            }
        }

        UpdateAllGamesHeaderTabVisuals();
    }

    private void ApplyToastTheme()
    {
        if (StatusToastRow is null || StatusToastText is null) return;
        switch (_bigScreenTheme)
        {
            case BigScreenTheme.Xbox:
                StatusToastRow.CornerRadius = new CornerRadius(8);
                StatusToastRow.Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x14, 0x1A, 0x1E));
                StatusToastRow.BorderBrush = new SolidColorBrush(Color.FromArgb(0x52, 0x2E, 0xD8, 0x52));
                StatusToastText.Foreground = PureWhiteBrush;
                break;

            case BigScreenTheme.Switch:
                if (IsSwitchLightSurfaceActive)
                {
                    StatusToastRow.CornerRadius = new CornerRadius(15);
                    StatusToastRow.Background = new SolidColorBrush(Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF));
                    StatusToastRow.BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0x1A, 0x90, 0xE8));
                    StatusToastText.Foreground = SwitchLightInkBrush;
                }
                else
                {
                    StatusToastRow.CornerRadius = new CornerRadius(15);
                    StatusToastRow.Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x28, 0x2C, 0x36));
                    StatusToastRow.BorderBrush = new SolidColorBrush(Color.FromArgb(0x42, 0x32, 0xD6, 0xF5));
                    StatusToastText.Foreground = PureWhiteBrush;
                }
                break;

            default:
                StatusToastRow.CornerRadius = new CornerRadius(15);
                StatusToastRow.Background = new SolidColorBrush(Color.FromArgb(0xDC, 0x0C, 0x15, 0x28));
                StatusToastRow.BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0x60, 0xC8, 0xFF));
                StatusToastText.Foreground = PureWhiteBrush;
                break;
        }
    }

    private void ApplyBottomHintBarTheme()
    {
        if (HintABadge is null) return;
        SwitchHandheldBadge.Visibility = IsSwitchTheme ? Visibility.Visible : Visibility.Collapsed;
        var lightSwitch = IsSwitchLightSurfaceActive;

        // 同步底部提示文案及方向/肩键底色（浅色 Switch 2 主页用深炭墨色，暗色主页/详情页用洁净浅色）
        var primaryLabelFg = lightSwitch ? SwitchLightInkBrush : PureWhiteBrush;
        var secondaryLabelFg = lightSwitch ? SwitchLightInkBrush : DarkHintLabelBrush;
        var subtleLabelFg = lightSwitch ? SwitchLightMutedInkBrush : DarkHintSubtleLabelBrush;

        if (HintConfirmLabel is not null) HintConfirmLabel.Foreground = primaryLabelFg;
        if (HintMoveLabel is not null) HintMoveLabel.Foreground = secondaryLabelFg;
        if (HintShoulderLabel is not null) HintShoulderLabel.Foreground = subtleLabelFg;
        if (HintBLabel is not null) HintBLabel.Foreground = secondaryLabelFg;
        if (HintXLabel is not null) HintXLabel.Foreground = secondaryLabelFg;
        if (HintYLabel is not null) HintYLabel.Foreground = secondaryLabelFg;
        if (HintMenuLabel is not null) HintMenuLabel.Foreground = subtleLabelFg;
        if (HintDpadBadge is not null)
        {
            HintDpadBadge.Background = lightSwitch ? LightHintDpadBg : DarkHintDpadBg;
            HintDpadBadge.BorderBrush = lightSwitch ? LightHintDpadBorder : DarkHintDpadBorder;
            HintDpadH.Fill = primaryLabelFg;
            HintDpadV.Fill = primaryLabelFg;
        }
        if (HintShoulderBadge is not null)
        {
            HintShoulderBadge.Background = lightSwitch ? LightHintDpadBg : DarkHintDpadBg;
            HintShoulderBadge.BorderBrush = lightSwitch ? LightHintDpadBorder : DarkHintDpadBorder;
            HintShoulderText.Foreground = primaryLabelFg;
        }
        if (SwitchJoyConLeft is not null && SwitchJoyConRight is not null)
        {
            var joyConFg = lightSwitch ? SwitchLightInkBrush : PureWhiteBrush;
            SwitchJoyConLeft.Background = joyConFg;
            SwitchJoyConRight.Background = joyConFg;
        }

        switch (_bigScreenTheme)
        {
            case BigScreenTheme.Xbox:
                // 原生 Xbox 主页底部无硬分割线，彩色立体 ABXY 按钮直接悬在底部暗纱上
                BottomHintRule.Visibility = Visibility.Collapsed;
                BottomHintRule.Margin = new Thickness(0, 0, 0, 10);
                HintShoulderText.Text = "LB / RB";
                SetXboxDomeHintBadge(HintABadge, HintALetter, Color.FromArgb(0xFF, 0x36, 0xD8, 0x62), Color.FromArgb(0xFF, 0x0E, 0x7E, 0x28), Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
                SetXboxDomeHintBadge(HintBBadge, HintBLetter, Color.FromArgb(0xFF, 0xF5, 0x54, 0x54), Color.FromArgb(0xFF, 0xB8, 0x1E, 0x1E), Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
                SetXboxDomeHintBadge(HintXBadge, HintXLetter, Color.FromArgb(0xFF, 0x42, 0xA2, 0xF8), Color.FromArgb(0xFF, 0x16, 0x5C, 0xB8), Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
                SetXboxDomeHintBadge(HintYBadge, HintYLetter, Color.FromArgb(0xFF, 0xFF, 0xD6, 0x42), Color.FromArgb(0xFF, 0xC8, 0x90, 0x08), Color.FromArgb(0xFF, 0x12, 0x14, 0x18));
                HintMenuIcon.Glyph = "\uE700";
                HintMenuIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xEE, 0xF5, 0xFF));
                HintMenuBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
                HintMenuBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));
                HintMenuBadge.BorderThickness = new Thickness(1.2);
                break;

            case BigScreenTheme.Switch:
                // Switch 2 浅色主页无底部分割线，实心炭黑圆形按键徽章配白字；暗色详情层则切回纯白徽章配深字
                BottomHintRule.Visibility = lightSwitch ? Visibility.Collapsed : Visibility.Visible;
                BottomHintRule.Margin = new Thickness(28, 0, 28, 12);
                BottomHintRule.Background = new SolidColorBrush(Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF));
                HintShoulderText.Text = "L / R";
                var badgeBg = lightSwitch ? Color.FromArgb(0xFF, 0x1D, 0x20, 0x26) : Color.FromArgb(0xFA, 0xF6, 0xF8, 0xFA);
                var badgeFg = lightSwitch ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0x22, 0x25, 0x2D);
                SetSolidHintBadge(HintABadge, HintALetter, badgeBg, badgeFg);
                SetSolidHintBadge(HintBBadge, HintBLetter, badgeBg, badgeFg);
                SetSolidHintBadge(HintXBadge, HintXLetter, badgeBg, badgeFg);
                SetSolidHintBadge(HintYBadge, HintYLetter, badgeBg, badgeFg);
                HintMenuIcon.Glyph = "\uE710";
                HintMenuIcon.Foreground = new SolidColorBrush(badgeFg);
                HintMenuBadge.Background = new SolidColorBrush(badgeBg);
                HintMenuBadge.BorderBrush = ClearBrush;
                HintMenuBadge.BorderThickness = new Thickness(0);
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
                HintMenuIcon.Glyph = "\uE700";
                HintMenuIcon.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xEE, 0xF5, 0xFF));
                HintMenuBadge.Background = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
                HintMenuBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));
                HintMenuBadge.BorderThickness = new Thickness(1.2);
                break;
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
}
