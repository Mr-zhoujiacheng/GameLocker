using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private const string DialogChromeName = "GameLibraryDialogThemeChrome";
    private const string DialogHintFooterName = "GameLibraryDialogHintFooter";

    private SelectionGlow? _dialogGlow;
    private Control? _dialogCursor;
    private Border? _dialogBackgroundHost;
    private ContentDialogResult? _dialogOverrideResult;
    private long _dialogPrimaryEnabledCallbackToken;
    private bool _dialogHasPrimaryAction;
    private bool _dialogIsPureConfirm;

    /// <summary>当页面作为全屏模式纯弹窗宿主（LibraryDialogHost）使用时，返回当前全屏主机主题色板；常规卡包模式返回 null。</summary>
    private BigScreenDialogPalette? ActiveBigScreenDialogPalette =>
        IsDialogHostOnly ? BigScreenDialogTheme.Current : null;

    private Brush DlgInk => ActiveBigScreenDialogPalette?.Ink ?? LauncherPageTheme.Ink;
    private Brush DlgMutedInk => ActiveBigScreenDialogPalette?.MutedInk ?? LauncherPageTheme.MutedInk;
    private Brush DlgAccent => ActiveBigScreenDialogPalette?.Accent ?? LauncherPageTheme.Accent;
    private Brush DlgAccentTint => ActiveBigScreenDialogPalette?.AccentTint ?? LauncherPageTheme.AccentTint;
    private Brush DlgAccentBorder => ActiveBigScreenDialogPalette?.AccentBorder ?? LauncherPageTheme.AccentBorder;
    private Brush DlgSurface => ActiveBigScreenDialogPalette?.Surface ?? LauncherPageTheme.Surface;
    private Brush DlgCard => (Brush?)ActiveBigScreenDialogPalette?.Card ?? LauncherPageTheme.Card;
    private Brush DlgBorder => ActiveBigScreenDialogPalette?.Border ?? LauncherPageTheme.Border;
    private Brush DlgSuccess => ActiveBigScreenDialogPalette?.Success ?? LauncherPageTheme.Success;
    private Brush DlgWarning => ActiveBigScreenDialogPalette?.Warning ?? LauncherPageTheme.Warning;
    private Brush DlgDanger => ActiveBigScreenDialogPalette?.Danger ?? LauncherPageTheme.Danger;
    private double DlgRadius(double baseRadius) =>
        ActiveBigScreenDialogPalette?.ScaleRadius(baseRadius)
        ?? GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, baseRadius);

    /// <summary>
    /// 将软件当前主题完整应用到游戏卡包：顶栏与搜索条、正方形游戏卡片、主页与详情底部提示条、
    /// 扇形导航卡片、视频底部羽化以及详情内容区。整窗外框由 <see cref="GameThemeVisuals"/> 统一挂载。
    /// </summary>
    private void EnsureThemeApplied(TileTheme theme)
    {
        if (_appliedTheme == theme) return;
        ApplyThemeVisuals(theme);
    }

    internal void ApplyThemeVisuals(TileTheme theme)
    {
        if (!IsLoaded && LibraryHintBar is null) return;
        _appliedTheme = theme;

        var settings = SettingsService.Current;
        var palette = LauncherAppearance.HomeHints(settings);
        var light = LauncherAppearance.UsesLightPages(theme);
        var panelRadius = GameThemeVisuals.PanelCornerRadius(theme, 10);
        var barRadius = GameThemeVisuals.PanelCornerRadius(theme, 11);
        var buttonRadius = GameThemeVisuals.PanelCornerRadius(theme, 8);
        var keycapRadius = ThemeKeycapRadius(theme);
        var hintFont = GameThemeVisuals.HintFont(theme);
        var headingFont = GameThemeVisuals.HeadingFont(theme);

        var barFill = BuildOpaqueThemedSurfaceBrush(palette, light);
        var barBorder = theme is TileTheme.Cyberpunk or TileTheme.BlackGold or TileTheme.RetroCrt or TileTheme.PopComic
            or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald
            ? LauncherPageTheme.AccentBorder
            : LauncherPageTheme.Border;
        var barBorderThickness = new Thickness(theme == TileTheme.PopComic ? 2 : 1);

        // 1. 主页底部悬浮操作提示条
        if (LibraryHintBar is not null)
        {
            LibraryHintBar.Background = barFill;
            LibraryHintBar.BorderBrush = _statusToastActive && _game is null
                ? (_statusIsWarning ? LauncherPageTheme.Warning : LauncherPageTheme.AccentBorder)
                : barBorder;
            LibraryHintBar.BorderThickness = barBorderThickness;
            LibraryHintBar.CornerRadius = new CornerRadius(barRadius);
            if (LibraryHintTopSheen is not null)
            {
                LibraryHintTopSheen.Visibility = light || theme is TileTheme.PixelArcade ? Visibility.Collapsed : Visibility.Visible;
                LibraryHintTopSheen.Background = BuildThemedTopSheenBrush(theme);
            }

            var keyRadius = new CornerRadius(keycapRadius);
            foreach (var badge in new[] { HomeHintKeyA, HomeHintKeyY, HomeHintKeyX, HomeHintKeyB })
                badge.CornerRadius = keyRadius;
            foreach (var keyText in new[] { HomeHintKeyTextA, HomeHintKeyTextY, HomeHintKeyTextX, HomeHintKeyTextB })
                keyText.FontFamily = hintFont;
            foreach (var label in new[] { HomeHintLabelA, HomeHintLabelY, HomeHintLabelX, HomeHintLabelB })
            {
                label.Foreground = LauncherPageTheme.Ink;
                label.FontFamily = hintFont;
            }
            if (LibraryHintToastText is not null)
            {
                LibraryHintToastText.Foreground = LauncherPageTheme.Ink;
                LibraryHintToastText.FontFamily = hintFont;
            }
        }

        // 2. 主页顶部控件（融入壁纸/视频时使用主题色调深色半透胶囊；空库浅色主题切回浅色表面）
        ApplyHomeChromeThemeVisuals(theme, palette, light, panelRadius, buttonRadius, hintFont, headingFont);

        // 3. 空状态圆角、描边与字体
        if (EmptyState is not null)
        {
            EmptyState.CornerRadius = new CornerRadius(panelRadius);
            EmptyState.BorderThickness = new Thickness(theme == TileTheme.PopComic ? 2 : 1);
            EmptyState.BorderBrush = theme is TileTheme.PopComic or TileTheme.BlackGold or TileTheme.Cyberpunk
                or TileTheme.RetroCrt or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald
                ? LauncherPageTheme.AccentBorder
                : LauncherPageTheme.Border;
        }
        if (EmptyTitle is not null) EmptyTitle.FontFamily = headingFont;
        if (EmptyText is not null) EmptyText.FontFamily = hintFont;
        if (AddButton is not null) AddButton.CornerRadius = new CornerRadius(buttonRadius);

        // 4. 所有已呈现的正方形游戏卡片
        if (GameGrid?.Items is not null)
        {
            foreach (var item in GameGrid.Items)
            {
                if (GameGrid.ContainerFromItem(item) is GridViewItem { ContentTemplateRoot: Grid cardRoot })
                    ApplyCardThemeVisuals(cardRoot, theme);
            }
        }

        // 5. 顶部预览视频/封面回退底部羽化
        ApplySpotlightThemeFade();

        // 6. 详情页底栏、扇形导航、选中光晕与已构建的内容卡片
        ApplyDetailBottomBarTheme();
        LayoutDetailNavigation(animate: false);
        _detailGlow?.SetPageStyle(theme);
        if (_game is not null)
        {
            foreach (var section in _detailSections)
            {
                if (section.View.Content is UIElement body)
                {
                    GameThemeVisuals.ApplyPanelDetailsTo(body, theme);
                    GameThemeVisuals.ApplyTypography(body, theme);
                }
            }
            RefreshPauseState();
        }
    }

    private void ApplyHomeChromeThemeVisuals(
        TileTheme theme,
        LauncherAppearance.HintPalette palette,
        bool light,
        double panelRadius,
        double buttonRadius,
        FontFamily hintFont,
        FontFamily headingFont)
    {
        var hasHeroVisual = _spotlightGame is not null;
        var lightNoHero = light && !hasHeroVisual;

        // 浅色主题在空库无壁纸时隐藏暗纱保护层，避免顶部出现突兀灰影
        var scrimVisibility = lightNoHero ? Visibility.Collapsed : Visibility.Visible;
        if (SpotlightReadabilityScrim is not null) SpotlightReadabilityScrim.Visibility = scrimVisibility;
        if (SpotlightRadialScrim is not null) SpotlightRadialScrim.Visibility = scrimVisibility;

        Brush pillBg;
        Brush pillBorder;
        Brush pillInk;
        Brush pillMutedInk;

        if (lightNoHero)
        {
            pillBg = LauncherPageTheme.Surface;
            pillBorder = theme == TileTheme.PopComic ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            pillInk = LauncherPageTheme.Ink;
            pillMutedInk = LauncherPageTheme.MutedInk;
        }
        else
        {
            var tintBase = light ? Color.FromArgb(255, 16, 20, 28) : palette.Bottom;
            pillBg = new SolidColorBrush(Color.FromArgb(0xB4, tintBase.R, tintBase.G, tintBase.B));
            pillBorder = theme is TileTheme.Cyberpunk or TileTheme.BlackGold or TileTheme.PixelArcade or TileTheme.RetroCrt
                or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald
                ? LauncherPageTheme.AccentBorder
                : new SolidColorBrush(Color.FromArgb(0x3A, 255, 255, 255));
            pillInk = new SolidColorBrush(Color.FromArgb(0xF5, 248, 250, 253));
            pillMutedInk = new SolidColorBrush(Color.FromArgb(0xCC, 228, 236, 248));
        }

        var innerTabRadius = new CornerRadius(Math.Max(0, panelRadius - 3));
        var btnCorner = new CornerRadius(buttonRadius);

        if (LibraryTabPill is not null)
        {
            LibraryTabPill.Background = pillBg;
            LibraryTabPill.BorderBrush = pillBorder;
            LibraryTabPill.CornerRadius = new CornerRadius(panelRadius);
        }

        foreach (var tabBtn in new[] { AllTab, FavoritesTab, PreviousLibraryTab, NextLibraryTab })
        {
            if (tabBtn is null) continue;
            tabBtn.CornerRadius = innerTabRadius;
            tabBtn.FontFamily = hintFont;
        }
        if (PreviousLibraryTab is not null) PreviousLibraryTab.Foreground = pillMutedInk;
        if (NextLibraryTab is not null) NextLibraryTab.Foreground = pillMutedInk;

        if (SpotlightVideoPill is not null)
        {
            SpotlightVideoPill.Background = pillBg;
            SpotlightVideoPill.BorderBrush = pillBorder;
            SpotlightVideoPill.CornerRadius = btnCorner;
            SpotlightVideoStatusText.Foreground = pillInk;
            SpotlightVideoStatusText.FontFamily = hintFont;
        }

        foreach (var iconBtn in new[] { SpotlightMuteButton, SpotlightBgModeButton, AddToolbarButton, SearchButton })
        {
            if (iconBtn is null) continue;
            iconBtn.CornerRadius = btnCorner;
            if (!ReferenceEquals(iconBtn, SearchButton) || SearchBarHost?.Visibility != Visibility.Visible)
            {
                iconBtn.Background = pillBg;
                iconBtn.BorderBrush = pillBorder;
            }
            iconBtn.Foreground = pillInk;
        }
        if (SpotlightMuteIcon is not null) SpotlightMuteIcon.Foreground = pillInk;
        if (SpotlightBgModeIcon is not null) SpotlightBgModeIcon.Foreground = pillInk;
        if (AddToolbarIcon is not null) AddToolbarIcon.Foreground = pillInk;
        if (SearchToolbarIcon is not null) SearchToolbarIcon.Foreground = pillInk;

        if (SearchBarHost is not null)
        {
            SearchBarHost.CornerRadius = new CornerRadius(panelRadius);
            SearchBarHost.Background = LauncherPageTheme.CreateOpaquePopupBrush(SettingsService.Current);
            SearchBarHost.BorderBrush = LauncherPageTheme.AccentBorder;
            SearchBox.Foreground = LauncherPageTheme.Ink;
            SearchBox.FontFamily = hintFont;
            ClearSearchButton.CornerRadius = new CornerRadius(Math.Max(0, buttonRadius - 2));
            ClearSearchIcon.Foreground = LauncherPageTheme.MutedInk;
            if (SearchBarHost.Visibility == Visibility.Visible)
            {
                SearchButton.Background = LauncherPageTheme.AccentTint;
                SearchButton.BorderBrush = LauncherPageTheme.AccentBorder;
            }
        }

        if (SpotlightStatusBadge is not null)
        {
            SpotlightStatusBadge.Background = pillBg;
            SpotlightStatusBadge.BorderBrush = pillBorder;
            SpotlightStatusBadge.CornerRadius = new CornerRadius(Math.Max(0, buttonRadius - 2));
            SpotlightStatusText.FontFamily = hintFont;
        }
        if (SpotlightTitle is not null) SpotlightTitle.FontFamily = headingFont;
        if (SpotlightMeta is not null) SpotlightMeta.FontFamily = hintFont;
        var pillActionCorner = new CornerRadius(theme is TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt or TileTheme.CrimsonObsidian
            ? buttonRadius : 16);
        if (SpotlightLaunchButton is not null)
        {
            SpotlightLaunchButton.CornerRadius = pillActionCorner;
            SpotlightLaunchButton.FontFamily = hintFont;
        }
        if (SpotlightModButton is not null)
        {
            SpotlightModButton.CornerRadius = pillActionCorner;
            SpotlightModButton.Background = pillBg;
            SpotlightModButton.BorderBrush = pillBorder;
            SpotlightModButton.Foreground = pillInk;
            UpdateSpotlightModVisibility();
        }
        if (SpotlightModIcon is not null) SpotlightModIcon.Foreground = pillInk;
        if (SpotlightDetailButton is not null)
        {
            SpotlightDetailButton.CornerRadius = pillActionCorner;
            SpotlightDetailButton.Background = pillBg;
            SpotlightDetailButton.BorderBrush = pillBorder;
            SpotlightDetailButton.Foreground = pillInk;
            SpotlightDetailButton.FontFamily = hintFont;
        }
        if (SpotlightCloudSaveButton is not null)
        {
            SpotlightCloudSaveButton.CornerRadius = pillActionCorner;
            SpotlightCloudSaveButton.Background = pillBg;
            SpotlightCloudSaveButton.BorderBrush = pillBorder;
            UpdateSpotlightCloudSaveIndicator(_spotlightGame);
        }

        ApplyLibraryTabVisuals(lightNoHero);
    }

    private void ApplyLibraryTabVisuals(bool? lightNoHeroOverride = null)
    {
        if (AllTab is null || FavoritesTab is null) return;
        var lightNoHero = lightNoHeroOverride
            ?? (LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme) && _spotlightGame is null);
        var selected = _favoritesOnly ? FavoritesTab : AllTab;
        var other = _favoritesOnly ? AllTab : FavoritesTab;

        selected.Background = LauncherPageTheme.AccentTint;
        selected.BorderBrush = LauncherPageTheme.AccentBorder;
        selected.Foreground = lightNoHero
            ? LauncherPageTheme.Ink
            : new SolidColorBrush(Color.FromArgb(255, 248, 250, 253));
        selected.FontWeight = FontWeights.SemiBold;

        other.Background = ClearBrush;
        other.BorderBrush = ClearBrush;
        other.Foreground = lightNoHero
            ? LauncherPageTheme.MutedInk
            : new SolidColorBrush(Color.FromArgb(204, 232, 238, 248));
        other.FontWeight = FontWeights.Normal;
    }

    private void ApplyCardThemeVisuals(Grid cardRoot, TileTheme theme)
    {
        var settings = SettingsService.Current;
        var palette = LauncherAppearance.HomeHints(settings);
        var radius = settings.TileCornerShape == TileCorner.Square
            ? 0.0
            : theme switch
            {
                TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt => 0.0,
                TileTheme.MechaWorkshop => 2.0,
                TileTheme.NightVoyage => 3.0,
                TileTheme.PopComic or TileTheme.CrimsonObsidian => 4.0,
                TileTheme.AuroraEmerald => 10.0,
                TileTheme.BlackGold or TileTheme.WarmPaper or TileTheme.SilverMist => 11.0,
                _ => 12.0
            };
        var outerCorner = new CornerRadius(radius);
        var innerCorner = new CornerRadius(Math.Max(0, radius - 2));

        cardRoot.CornerRadius = outerCorner;
        cardRoot.Background = new SolidColorBrush(Color.FromArgb(255, palette.Bottom.R, palette.Bottom.G, palette.Bottom.B));

        if (cardRoot.FindName("FavoriteBadge") is Border favBadge)
            favBadge.CornerRadius = new CornerRadius(theme is TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt ? 0
                : theme is TileTheme.MechaWorkshop or TileTheme.CrimsonObsidian ? 4 : 11);
        if (cardRoot.FindName("PlatformBadge") is Border platformBadge)
            platformBadge.CornerRadius = new CornerRadius(theme is TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt ? 0
                : theme is TileTheme.MechaWorkshop or TileTheme.CrimsonObsidian ? 3 : 6);

        if (cardRoot.FindName("FallbackPosterBg") is Border fallbackBg)
        {
            fallbackBg.Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Color.FromArgb(255, palette.Top.R, palette.Top.G, palette.Top.B) },
                    new GradientStop { Offset = 1, Color = Color.FromArgb(255, palette.Bottom.R, palette.Bottom.G, palette.Bottom.B) }
                }
            };
        }

        if (cardRoot.FindName("CardGlassBorder") is Border glassBorder)
        {
            glassBorder.CornerRadius = outerCorner;
            glassBorder.BorderThickness = new Thickness(theme == TileTheme.PopComic ? 2 : 1);
            glassBorder.BorderBrush = theme switch
            {
                TileTheme.NeonCyber => CreateDiagonalGradient(Color.FromArgb(0x86, 232, 246, 255), Color.FromArgb(0x2E, 155, 226, 255)),
                TileTheme.BlackGold => CreateDiagonalGradient(Color.FromArgb(0xC6, 245, 211, 138), Color.FromArgb(0x48, 168, 133, 71)),
                TileTheme.CrimsonObsidian => CreateDiagonalGradient(Color.FromArgb(0xB8, 255, 59, 92), Color.FromArgb(0x38, 92, 34, 48)),
                TileTheme.AuroraEmerald => CreateDiagonalGradient(Color.FromArgb(0xA8, 46, 232, 165), Color.FromArgb(0x4C, 56, 217, 245)),
                TileTheme.Cyberpunk => CreateDiagonalGradient(Color.FromArgb(0xB4, 60, 245, 255), Color.FromArgb(0x44, 46, 126, 148)),
                TileTheme.NightVoyage => CreateDiagonalGradient(Color.FromArgb(0xAE, 90, 136, 190), Color.FromArgb(0x3A, 43, 69, 104)),
                _ => LauncherPageTheme.Border
            };
        }

        if (cardRoot.FindName("SelectedOuterBorder") is Border outerSel)
        {
            outerSel.CornerRadius = outerCorner;
            outerSel.BorderThickness = new Thickness(theme == TileTheme.PopComic ? 2.6 : 2.2);
        }
        if (cardRoot.FindName("SelectedInnerBorder") is Border innerSel)
        {
            innerSel.CornerRadius = innerCorner;
            innerSel.BorderBrush = theme switch
            {
                TileTheme.PopComic => new SolidColorBrush(PopComicVisuals.PopYellow),
                TileTheme.RetroCrt => new SolidColorBrush(Color.FromArgb(0x9A, RetroCrtVisuals.AlertAmber.R, RetroCrtVisuals.AlertAmber.G, RetroCrtVisuals.AlertAmber.B)),
                TileTheme.Cyberpunk => new SolidColorBrush(Color.FromArgb(0x98, CyberInventorySlot.ActiveRail.R, CyberInventorySlot.ActiveRail.G, CyberInventorySlot.ActiveRail.B)),
                TileTheme.BlackGold => new SolidColorBrush(Color.FromArgb(0x88, 255, 242, 201)),
                TileTheme.CrimsonObsidian => new SolidColorBrush(Color.FromArgb(0x9A, 255, 166, 182)),
                TileTheme.AuroraEmerald => new SolidColorBrush(Color.FromArgb(0x98, 56, 217, 245)),
                TileTheme.NightVoyage => new SolidColorBrush(Color.FromArgb(0x8C, 255, 185, 70)),
                _ => new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255))
            };
        }

        if (cardRoot.FindName("CardTitleText") is TextBlock titleText)
            PixelArcadeVisuals.ApplyLabel(titleText, theme == TileTheme.PixelArcade);
    }

    private static LinearGradientBrush CreateDiagonalGradient(Color start, Color end) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 1),
        GradientStops =
        {
            new GradientStop { Offset = 0, Color = start },
            new GradientStop { Offset = 1, Color = end }
        }
    };

    private static LinearGradientBrush BuildThemedTopSheenBrush(TileTheme theme)
    {
        var (mid, tail) = theme switch
        {
            TileTheme.AuroraEmerald => (Color.FromArgb(0xAA, 46, 232, 165), Color.FromArgb(0x98, 56, 217, 245)),
            TileTheme.CrimsonObsidian => (Color.FromArgb(0xB8, 255, 59, 92), Color.FromArgb(0x80, 255, 138, 91)),
            TileTheme.BlackGold => (Color.FromArgb(0x94, 245, 211, 138), Color.FromArgb(0x94, 245, 211, 138)),
            TileTheme.Cyberpunk => (Color.FromArgb(0x96, 60, 245, 255), Color.FromArgb(0x80, 255, 232, 56)),
            TileTheme.RetroCrt => (Color.FromArgb(0x98, 57, 255, 122), Color.FromArgb(0x98, 57, 255, 122)),
            TileTheme.NightVoyage => (Color.FromArgb(0x88, 255, 185, 70), Color.FromArgb(0x64, 90, 136, 190)),
            TileTheme.NeonCyber => (Color.FromArgb(0x8A, 224, 244, 255), Color.FromArgb(0x74, 155, 226, 255)),
            _ => (Color.FromArgb(0x4C, 255, 255, 255), Color.FromArgb(0x4C, 255, 255, 255))
        };
        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = Color.FromArgb(0, mid.R, mid.G, mid.B) },
                new GradientStop { Offset = 0.35, Color = mid },
                new GradientStop { Offset = 0.65, Color = tail },
                new GradientStop { Offset = 1, Color = Color.FromArgb(0, tail.R, tail.G, tail.B) }
            }
        };
    }

    private static double ThemeKeycapRadius(TileTheme theme) => theme switch
    {
        TileTheme.PixelArcade or TileTheme.RetroCrt => 0.0,
        TileTheme.Cyberpunk or TileTheme.MechaWorkshop or TileTheme.NightVoyage or TileTheme.CrimsonObsidian => 2.0,
        TileTheme.PopComic => 3.0,
        _ => 8.5
    };

    private static Brush BuildOpaqueThemedSurfaceBrush(LauncherAppearance.HintPalette palette, bool light)
    {
        var top = Color.FromArgb(255, palette.Top.R, palette.Top.G, palette.Top.B);
        var bottom = Color.FromArgb(255, palette.Bottom.R, palette.Bottom.G, palette.Bottom.B);
        var c0 = light ? LauncherAppearance.CompositeLayer(Color.FromArgb(0xC8, top.R, top.G, top.B), bottom) : top;
        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = c0 },
                new GradientStop { Offset = 1, Color = bottom }
            }
        };
    }

    /// <summary>
    /// 统一为游戏卡包内的所有 ContentDialog 弹窗应用当前软件主题：
    /// 100% 实体不透明底板（玻璃模式下也完全不透底）、主题外框装饰、圆角/字体/按钮样式、
    /// 内置手柄按键提示条以及弹窗级 SelectionGlow 与二维手柄导航。
    /// </summary>
    private void ApplyThemeToDialog(ContentDialog dialog)
    {
        (_dialogHasPrimaryAction, _dialogIsPureConfirm, _dialogPrimaryEnabledCallbackToken) =
            ApplyDialogVisuals(dialog, key => HandleDialogHintTapped(dialog, key), ActiveBigScreenDialogPalette);
        dialog.PreviewKeyDown += OnDialogPreviewKeyDown;
        dialog.Opened += OnThemedDialogOpened;
    }

    // 卡包和设置页复用同一套主题与底部键帽，输入状态由各自的页面维护。
    private static (bool HasPrimary, bool PureConfirm, long CallbackToken) ApplyDialogVisuals(
        ContentDialog dialog, Action<string> onHintTapped, BigScreenDialogPalette? bigScreen = null)
    {
        var settings = SettingsService.Current;
        var theme = settings.EffectiveTileTheme;
        var light = bigScreen?.IsLight ?? LauncherAppearance.UsesLightPages(theme);

        if (bigScreen is not null)
        {
            var radius = new CornerRadius(bigScreen.DialogCornerRadius);
            var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            dialog.RequestedTheme = bigScreen.ElementTheme;
            dialog.Background = bigScreen.DialogBackground;
            dialog.Foreground = bigScreen.Ink;
            dialog.BorderBrush = bigScreen.DialogBorder;
            dialog.BorderThickness = new Thickness(1);
            dialog.CornerRadius = radius;
            dialog.Resources["ContentDialogBackground"] = bigScreen.DialogBackground;
            dialog.Resources["ContentDialogTopOverlay"] = clear;
            dialog.Resources["ContentDialogBorderBrush"] = bigScreen.DialogBorder;
            dialog.Resources["ContentDialogSeparatorBorderBrush"] = clear;
            dialog.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
            dialog.Resources["ContentDialogForeground"] = bigScreen.Ink;
            dialog.Resources["OverlayCornerRadius"] = radius;
            dialog.Resources["ControlCornerRadius"] = new CornerRadius(bigScreen.ControlCornerRadius);
            dialog.Resources["ContentDialogSmokeFill"] = bigScreen.SmokeFill;
        }
        else
        {
            LauncherPageTheme.ApplyContentDialogChrome(dialog, settings);
        }

        dialog.Resources["ContentDialogPadding"] = new Thickness(20, 18, 20, 0);

        var viewportWidth = dialog.XamlRoot?.Size.Width > 0 ? dialog.XamlRoot.Size.Width : 480.0;
        var minDialogWidth = bigScreen is not null
            ? Math.Clamp(viewportWidth - 80, 360, 480)
            : Math.Clamp(viewportWidth - 40, 300, 380);
        var maxDialogWidth = bigScreen is not null
            ? Math.Clamp(viewportWidth - 64, 420, 600)
            : Math.Clamp(viewportWidth - 28, 320, 500);
        dialog.Resources["ContentDialogMinWidth"] = minDialogWidth;
        dialog.Resources["ContentDialogMaxWidth"] = maxDialogWidth;

        // 统一弹窗内输入框、复选框、列表项的主题态资源，避免 WinUI 默认原生灰白/刺眼底色割裂
        Brush inputBg, inputHoverBg, inputFocusBg, borderBrush, accentBorderBrush, accentBrush, accentTintBrush, inkBrush, mutedInkBrush, onAccentBrush, surfaceBrush;
        if (bigScreen is not null)
        {
            inputBg = bigScreen.InputBg;
            inputHoverBg = bigScreen.InputHoverBg;
            inputFocusBg = bigScreen.InputFocusBg;
            borderBrush = bigScreen.Border;
            accentBorderBrush = bigScreen.AccentBorder;
            accentBrush = bigScreen.Accent;
            accentTintBrush = bigScreen.AccentTint;
            inkBrush = bigScreen.Ink;
            mutedInkBrush = bigScreen.MutedInk;
            onAccentBrush = bigScreen.OnAccent;
            surfaceBrush = bigScreen.Surface;
        }
        else
        {
            var palette = LauncherAppearance.HomeHints(settings);
            inputBg = LauncherPageTheme.Surface;
            inputFocusBg = light
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(LauncherAppearance.CompositeLayer(Color.FromArgb(0xE8, palette.Bottom.R, palette.Bottom.G, palette.Bottom.B), Color.FromArgb(0xFF, 0x10, 0x14, 0x1E)));
            inputHoverBg = light
                ? new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(LauncherAppearance.CompositeLayer(Color.FromArgb(0xD6, palette.Top.R, palette.Top.G, palette.Top.B), Color.FromArgb(0xFF, 0x14, 0x1A, 0x26)));
            borderBrush = LauncherPageTheme.Border;
            accentBorderBrush = LauncherPageTheme.AccentBorder;
            accentBrush = LauncherPageTheme.Accent;
            accentTintBrush = LauncherPageTheme.AccentTint;
            inkBrush = LauncherPageTheme.Ink;
            mutedInkBrush = LauncherPageTheme.MutedInk;
            onAccentBrush = LauncherPageTheme.OnAccent;
            surfaceBrush = LauncherPageTheme.Surface;
        }

        dialog.Resources["TextControlBackground"] = inputBg;
        dialog.Resources["TextControlBackgroundPointerOver"] = inputHoverBg;
        dialog.Resources["TextControlBackgroundFocused"] = inputFocusBg;
        dialog.Resources["TextControlBorderBrush"] = borderBrush;
        dialog.Resources["TextControlBorderBrushPointerOver"] = accentBorderBrush;
        dialog.Resources["TextControlBorderBrushFocused"] = accentBrush;
        dialog.Resources["TextControlForeground"] = inkBrush;
        dialog.Resources["TextControlForegroundPointerOver"] = inkBrush;
        dialog.Resources["TextControlForegroundFocused"] = inkBrush;
        dialog.Resources["TextControlPlaceholderForeground"] = mutedInkBrush;
        dialog.Resources["TextControlPlaceholderForegroundPointerOver"] = mutedInkBrush;
        dialog.Resources["TextControlPlaceholderForegroundFocused"] = mutedInkBrush;
        dialog.Resources["TextControlHeaderForeground"] = mutedInkBrush;

        dialog.Resources["CheckBoxCheckBackgroundFillChecked"] = accentBrush;
        dialog.Resources["CheckBoxCheckBackgroundFillCheckedPointerOver"] = accentBrush;
        dialog.Resources["CheckBoxCheckBackgroundFillCheckedPressed"] = accentBrush;
        dialog.Resources["CheckBoxCheckGlyphForegroundChecked"] = onAccentBrush;
        dialog.Resources["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = onAccentBrush;
        dialog.Resources["CheckBoxCheckBackgroundStrokeChecked"] = accentBrush;
        dialog.Resources["CheckBoxCheckBackgroundStrokeUnchecked"] = borderBrush;

        dialog.Resources["ListViewItemBackgroundPointerOver"] = surfaceBrush;
        dialog.Resources["ListViewItemBackgroundSelected"] = accentTintBrush;
        dialog.Resources["ListViewItemBackgroundSelectedPointerOver"] = accentTintBrush;
        dialog.Resources["ListViewItemBackgroundSelectedPressed"] = accentTintBrush;
        dialog.Resources["ListViewItemSelectionIndicatorBrush"] = accentBrush;

        if (dialog.Title is string titleText && !string.IsNullOrWhiteSpace(titleText))
            dialog.Title = CreateDialogHeaderStatic(titleText, bigScreen: bigScreen);
        else if (dialog.Title is UIElement titleElement && bigScreen is null)
            GameThemeVisuals.ApplyTypography(titleElement, theme);

        var primaryText = dialog.PrimaryButtonText?.Trim() ?? "";
        var closeText = string.IsNullOrWhiteSpace(dialog.CloseButtonText) ? "关闭" : dialog.CloseButtonText.Trim();
        var hasPrimary = primaryText.Length > 0;
        var pureConfirm = false;
        long callbackToken = 0;

        // 清空原生按钮文本，让 WinUI 3 ContentDialog 进入 NoneVisible 视觉状态彻底隐藏 CommandSpace，
        // 避免残留“关闭/取消”按钮栏和分隔线
        dialog.PrimaryButtonText = "";
        dialog.SecondaryButtonText = "";
        dialog.CloseButtonText = "";

        // 将确认/关闭操作与手柄提示条融为一体：采用与本体弹窗一致的贴底可点按触屏胶囊（TouchMode + CapsuleChips），
        // 隐藏 WinUI 原生笨重按钮栏，触屏点击胶囊与手柄按键执行完全一致的动作。
        if (dialog.Content is UIElement contentElement)
        {
            if (contentElement is not Grid existingHost || existingHost.Name != DialogHintFooterName)
            {
                var innerControls = CollectDialogInteractiveControls(contentElement, includeButtons: true);
                var hasList = innerControls.Any(c => c is ListView);
                var hasCheck = innerControls.Any(c => c is CheckBox);
                var hasText = innerControls.Any(c => c is TextBox);
                pureConfirm = hasPrimary && innerControls.Count == 0;

                string BuildHintSpec()
                {
                    if (hasPrimary)
                    {
                        if (pureConfirm)
                            return $"A:{primaryText}|B:{closeText}";
                        if (hasList)
                            return $"UD:选择|A:{primaryText}|B:{closeText}";
                        if (!dialog.IsPrimaryButtonEnabled)
                            return $"DPAD:选择|A:操作|B:{closeText}";
                        if (hasCheck)
                            return $"DPAD:选择|A:勾选|X:{primaryText}|B:{closeText}";
                        if (hasText)
                            return $"DPAD:切换|X:{primaryText}|B:{closeText}";
                        return $"DPAD:选择|A:操作|X:{primaryText}|B:{closeText}";
                    }
                    return innerControls.Count > 0
                        ? $"DPAD:选择|A:确认|B:{closeText}"
                        : $"UD:滚动|B:{closeText}";
                }

                var hintBar = new GamepadHintBar
                {
                    Hints = BuildHintSpec(),
                    TouchMode = true,
                    CapsuleChips = true,
                    UseLauncherTheme = bigScreen is null,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 8, 0, bigScreen is not null ? 6 : (theme == TileTheme.PixelArcade ? 6 : 2))
                };
                if (bigScreen is not null)
                    hintBar.ApplyBigScreenTheme(bigScreen.Theme);
                hintBar.HintTapped += onHintTapped;

                if (hasPrimary && !pureConfirm)
                {
                    callbackToken = dialog.RegisterPropertyChangedCallback(
                        ContentDialog.IsPrimaryButtonEnabledProperty,
                        (_, _) => hintBar.Hints = BuildHintSpec());
                }

                var footerHost = new StackPanel { Spacing = 0, Margin = new Thickness(0, 6, 0, 0) };
                footerHost.Children.Add(new Border
                {
                    Height = 1,
                    Background = borderBrush,
                    Opacity = bigScreen is not null ? 0.5 : 0.32,
                    Margin = new Thickness(-2, 0, -2, 2)
                });
                footerHost.Children.Add(hintBar);

                var wrapper = new Grid
                {
                    Name = DialogHintFooterName,
                    RowSpacing = 4
                };
                wrapper.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                wrapper.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow((FrameworkElement)contentElement, 0);
                wrapper.Children.Add(contentElement);

                Grid.SetRow(footerHost, 1);
                wrapper.Children.Add(footerHost);

                dialog.Content = wrapper;
                contentElement = wrapper;
            }

            if (bigScreen is null)
            {
                GameThemeVisuals.ApplyTypography(contentElement, theme);
                GameThemeVisuals.ApplyPanelDetailsTo(contentElement, theme, popup: true);
            }
        }

        return (hasPrimary, pureConfirm, callbackToken);
    }

    private void OnDialogPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled) return;
        if (e.Key == Windows.System.VirtualKey.Escape && sender is ContentDialog dialog)
        {
            if (TryCloseOpenComboBox(dialog) || Environment.TickCount64 - _lastComboClosedTickMs < 140)
            {
                e.Handled = true;
                return;
            }
            dialog.Hide();
            e.Handled = true;
        }
    }

    private void ConfirmDialogPrimary(ContentDialog dialog)
    {
        if (!_dialogHasPrimaryAction || !dialog.IsPrimaryButtonEnabled) return;
        _dialogOverrideResult = ContentDialogResult.Primary;
        dialog.Hide();
    }

    private void HandleDialogHintTapped(ContentDialog dialog, string key)
    {
        var upper = key.Trim().ToUpperInvariant();
        if (upper == "B")
        {
            dialog.Hide();
            return;
        }
        if (upper == "X")
        {
            ConfirmDialogPrimary(dialog);
            return;
        }
        if (upper == "A")
        {
            if (_dialogIsPureConfirm)
            {
                ConfirmDialogPrimary(dialog);
                return;
            }
            HandleDialogGamepad(dialog, GamepadButtons.A);
            return;
        }
        if (upper is "UD" or "DPAD" or "LR")
        {
            if (upper == "UD" && _dialogCursor is not ListView)
            {
                if (FindFirstScrollableViewer(dialog.Content as DependencyObject) is { } sv)
                {
                    var next = sv.VerticalOffset >= sv.ScrollableHeight - 2
                        ? 0.0
                        : Math.Clamp(sv.VerticalOffset + 160.0, 0, sv.ScrollableHeight);
                    sv.ChangeView(null, next, null, disableAnimation: false);
                }
                return;
            }
            HandleDialogGamepad(dialog, GamepadHintBar.ToGamepadButtons(upper));
        }
    }

    private static Border? FindDialogBackgroundElement(ContentDialog dialog)
    {
        if (FindNamedDescendant<Border>(dialog, "BackgroundElement") is { } direct)
            return direct;
        if (dialog.XamlRoot is null) return null;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(dialog.XamlRoot))
        {
            if (popup.Child is DependencyObject root
                && FindNamedDescendant<Border>(root, "BackgroundElement") is { } found)
                return found;
        }
        return null;
    }

    private static Border? ApplyDialogFrame(ContentDialog sender, BigScreenDialogPalette? bigScreen = null)
    {
        try
        {
            var settings = SettingsService.Current;
            var theme = settings.EffectiveTileTheme;
            var opaqueBg = bigScreen?.DialogBackground ?? LauncherPageTheme.CreateOpaquePopupBrush(settings);

            var bgElement = FindDialogBackgroundElement(sender);
            if (bgElement is null) return null;

            bgElement.Background = opaqueBg;
            bgElement.BorderThickness = new Thickness(0);
            if (bigScreen is not null)
                bgElement.CornerRadius = new CornerRadius(bigScreen.DialogCornerRadius);

            // 兜底隐藏 CommandSpace 与底边距清零，确保贴底胶囊紧贴弹窗下边缘
            if (FindNamedDescendant<FrameworkElement>(bgElement, "CommandSpace") is { } commandSpace)
                commandSpace.Visibility = Visibility.Collapsed;

            if (FindNamedDescendant<ContentControl>(bgElement, "Title") is { } titleControl)
            {
                titleControl.HorizontalAlignment = HorizontalAlignment.Stretch;
                titleControl.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                titleControl.Margin = new Thickness(0, 0, 0, 10);
            }

            if (FindNamedDescendant<ScrollViewer>(bgElement, "ContentScrollViewer") is { } contentScroll)
            {
                contentScroll.Padding = new Thickness(0);
                if (contentScroll.Content is Grid contentGrid)
                {
                    contentGrid.Background = ClearBrush;
                    contentGrid.BorderThickness = new Thickness(0);
                    contentGrid.Padding = new Thickness(20, 18, 20, 0);
                }
            }

            if (bgElement.Child is Grid dialogSpace)
            {
                var frame = bigScreen?.CreateDialogFrame() ?? GameThemeVisuals.CreateDialogFrame(theme);
                var existing = dialogSpace.Children.OfType<Grid>().FirstOrDefault(g => g.Name == DialogChromeName);
                if (existing is not null) dialogSpace.Children.Remove(existing);
                if (frame is not null)
                {
                    frame.Name = DialogChromeName;
                    Grid.SetRowSpan(frame, 99);
                    Grid.SetColumnSpan(frame, 99);
                    Canvas.SetZIndex(frame, 50);
                    dialogSpace.Children.Add(frame);
                }
            }
            return bgElement;
        }
        catch (Exception error)
        {
            DebugLog.Write("[卡包] 弹窗外观应用失败：" + error.Message);
            return null;
        }
    }

    private Control? _dialogPreferredInitialControl;
    private Func<GamepadButtons, bool>? _dialogExtraGamepadHandler;

    private void OnThemedDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        sender.Opened -= OnThemedDialogOpened;
        try
        {
            var bigScreen = ActiveBigScreenDialogPalette;
            _dialogBackgroundHost = ApplyDialogFrame(sender, bigScreen);
            if (_dialogBackgroundHost is null) return;
            if (_dialogBackgroundHost.Child is Grid dialogSpace)
            {
                _dialogGlow?.Hide();
                if (bigScreen is not null)
                {
                    _dialogGlow = SelectionGlow.Attach(dialogSpace, SelectionGlow.GlowProfile.Compact,
                        color: bigScreen.FocusColor, themeBrush: bigScreen.FocusBrush, adjustTargetBorder: false);
                }
                else
                {
                    _dialogGlow = SelectionGlow.Attach(dialogSpace, SelectionGlow.GlowProfile.Compact,
                        themeBrush: LauncherPageTheme.Accent, adjustTargetBorder: false);
                    _dialogGlow?.SetPageStyle(SettingsService.Current.EffectiveTileTheme);
                }
            }

            // 弹窗打开后自动把手柄选中光标落到优先控件或首个可用内容控件
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!ReferenceEquals(_dialog, sender) || _dialogBackgroundHost is null) return;
                if (_dialogPreferredInitialControl is { IsLoaded: true, IsEnabled: true, Visibility: Visibility.Visible } preferred)
                {
                    SetDialogCursor(preferred, scrollIntoView: false);
                    return;
                }
                if (FocusManager.GetFocusedElement(XamlRoot) is Control focused
                    && !ReferenceEquals(focused, sender)
                    && focused.Name is not ("CloseButton" or "SecondaryButton" or "PrimaryButton")
                    && IsDescendantOf(focused, _dialogBackgroundHost)
                    && focused is ButtonBase or CheckBox or TextBox or ListView or ComboBox)
                {
                    SetDialogCursor(focused, scrollIntoView: false);
                    return;
                }

                var initial = ResolveInitialDialogControl(sender, _dialogBackgroundHost);
                if (initial is not null) SetDialogCursor(initial, scrollIntoView: false);
            });
        }
        catch { }
    }

    private void CleanupDialogGamepad(ContentDialog? dialog = null)
    {
        if (dialog is not null)
        {
            dialog.PreviewKeyDown -= OnDialogPreviewKeyDown;
            if (_dialogPrimaryEnabledCallbackToken != 0)
            {
                dialog.UnregisterPropertyChangedCallback(ContentDialog.IsPrimaryButtonEnabledProperty, _dialogPrimaryEnabledCallbackToken);
                _dialogPrimaryEnabledCallbackToken = 0;
            }
        }
        RestoreDialogCursorVisual();
        _dialogCursor = null;
        _dialogPreferredInitialControl = null;
        _dialogExtraGamepadHandler = null;
        _dialogGlow?.Hide();
        _dialogGlow = null;
        _dialogBackgroundHost = null;
        _dialogHasPrimaryAction = false;
        _dialogIsPureConfirm = false;
    }

    private Control? ResolveInitialDialogControl(ContentDialog dialog, DependencyObject host)
    {
        if (dialog.Content is DependencyObject content)
        {
            var inner = CollectDialogInteractiveControls(content, includeButtons: true);
            if (inner.FirstOrDefault(c => c is ListView) is { } list) return list;
            if (inner.FirstOrDefault() is { } firstInner) return firstInner;
        }
        return null;
    }

    private void RestoreDialogCursorVisual()
    {
        _dialogGlow?.Hide();
        if (_dialogCursor is { } previous)
        {
            AnimateFocusScale(previous, focused: false);
            if (RestControlBorders.TryGetValue(previous, out var rest))
            {
                previous.BorderBrush = rest.BorderBrush;
                previous.BorderThickness = rest.BorderThickness;
            }
        }
    }

    private void SetDialogCursor(Control target, bool scrollIntoView)
    {
        RestoreDialogCursorVisual();
        _dialogCursor = target;

        if (!RestControlBorders.TryGetValue(target, out _))
            RestControlBorders.Add(target, new RestBorder(target.BorderBrush, target.BorderThickness));

        target.Focus(FocusState.Programmatic);
        if (target is not TextBox) FocusRing.HideCurrent(XamlRoot);

        if (scrollIntoView)
        {
            var sv = FindAncestorScrollViewer(target);
            if (sv is not null)
                SelectionGlow.ScrollIntoView(sv, target, topMargin: 12, bottomMargin: 16);
        }

        var bigScreen = ActiveBigScreenDialogPalette;
        if (target is not ListView)
        {
            target.BorderBrush = bigScreen?.FocusBrush ?? LauncherPageTheme.Accent;
            if (target is HyperlinkButton)
                target.CornerRadius = new CornerRadius(6);
        }

        if (bigScreen is null)
            _dialogGlow?.SetPageStyle(SettingsService.Current.EffectiveTileTheme);
        _dialogGlow?.Show(target);
        if (target is ButtonBase)
            AnimateFocusScale(target, focused: true);

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (ReferenceEquals(_dialogCursor, target) && _dialog is not null)
                _dialogGlow?.Refresh();
        });
    }

    private void HandleDialogGamepad(ContentDialog dialog, GamepadButtons buttons)
    {
        var host = (DependencyObject?)_dialogBackgroundHost ?? dialog;

        // 正在展开的下拉框优先拦截所有按键（方向上下切选项、A 确认收起、B 仅收起不关弹窗）
        if (FindOpenComboBox(host) is { } openCombo)
        {
            HandleOpenComboGamepad(openCombo, buttons, inDialog: true);
            return;
        }

        if (_dialogExtraGamepadHandler?.Invoke(buttons) == true)
            return;

        // X 键：在带主确认按钮的弹窗中直接快捷触发主操作（如「添加所选」「保存」「应用」「还原」）
        if (buttons.HasFlag(GamepadButtons.X))
        {
            ConfirmDialogPrimary(dialog);
            return;
        }

        // LT / RT：长内容弹窗快速翻页滚动
        var trigger = buttons & (GamepadButtons.LeftTrigger | GamepadButtons.RightTrigger);
        if (trigger is GamepadButtons.LeftTrigger or GamepadButtons.RightTrigger)
        {
            if (FindFirstScrollableViewer(dialog.Content as DependencyObject) is { } triggerSv)
            {
                var delta = trigger == GamepadButtons.RightTrigger ? 220.0 : -220.0;
                var next = Math.Clamp(triggerSv.VerticalOffset + delta, 0, triggerSv.ScrollableHeight);
                triggerSv.ChangeView(null, next, null, disableAnimation: false);
            }
            return;
        }

        var active = _dialogCursor is { IsLoaded: true, IsEnabled: true, Visibility: Visibility.Visible } cursor
            ? cursor
            : FocusManager.GetFocusedElement(XamlRoot) as Control;

        if (buttons.HasFlag(GamepadButtons.A))
        {
            if (_dialogIsPureConfirm)
            {
                ConfirmDialogPrimary(dialog);
                return;
            }
            if (active is CheckBox { IsEnabled: true } check)
            {
                check.IsChecked = check.IsChecked != true;
                return;
            }
            if (active is ToggleButton { IsEnabled: true } toggle)
            {
                toggle.IsChecked = toggle.IsChecked != true;
                return;
            }
            if (active is RadioButton { IsEnabled: true } radio)
            {
                radio.IsChecked = true;
                return;
            }
            if (active is ComboBox combo)
            {
                combo.IsDropDownOpen = !combo.IsDropDownOpen;
                return;
            }
            if (active is ListView listView)
            {
                if (listView.SelectedIndex < 0 && listView.Items.Count > 0)
                    listView.SelectedIndex = 0;
                ConfirmDialogPrimary(dialog);
                return;
            }
            if (active is ButtonBase button && Invoke(button))
                return;
            if (active is TextBox textBox)
            {
                textBox.Focus(FocusState.Keyboard);
                return;
            }
            if (_dialogHasPrimaryAction)
                ConfirmDialogPrimary(dialog);
            return;
        }

        var direction = GamepadDirection(buttons);
        if (direction == FocusNavigationDirection.None) return;

        // ListView 内部上下切选条目，越出底边后再跳到下方按钮行
        if (active is ListView lv && lv.Items.Count > 0)
        {
            if (direction == FocusNavigationDirection.Up && lv.SelectedIndex > 0)
            {
                lv.SelectedIndex--;
                lv.ScrollIntoView(lv.SelectedItem);
                return;
            }
            if (direction == FocusNavigationDirection.Down && lv.SelectedIndex + 1 < lv.Items.Count)
            {
                lv.SelectedIndex++;
                lv.ScrollIntoView(lv.SelectedItem);
                return;
            }
        }

        var rows = BuildDialogNavRows(host);
        if (rows.Count == 0)
        {
            ScrollDialogContentByDirection(dialog, direction);
            return;
        }

        var (ri, ci) = LocateDialogCursor(rows, active);
        if (ri < 0)
        {
            SetDialogCursor(rows[0][0].Control, scrollIntoView: true);
            return;
        }

        if (direction == FocusNavigationDirection.Up)
        {
            if (ri > 0)
            {
                var targetRow = rows[ri - 1];
                SetDialogCursor(NearestInRow(targetRow, rows[ri][ci].X), scrollIntoView: true);
            }
            else
            {
                ScrollDialogContentByDirection(dialog, direction);
            }
            return;
        }

        if (direction == FocusNavigationDirection.Down)
        {
            if (ri + 1 < rows.Count)
            {
                var targetRow = rows[ri + 1];
                SetDialogCursor(NearestInRow(targetRow, rows[ri][ci].X), scrollIntoView: true);
            }
            else
            {
                ScrollDialogContentByDirection(dialog, direction);
            }
            return;
        }

        if (direction == FocusNavigationDirection.Left)
        {
            if (ci > 0)
                SetDialogCursor(rows[ri][ci - 1].Control, scrollIntoView: true);
            return;
        }

        if (direction == FocusNavigationDirection.Right)
        {
            if (ci + 1 < rows[ri].Count)
                SetDialogCursor(rows[ri][ci + 1].Control, scrollIntoView: true);
        }
    }

    private static void ScrollDialogContentByDirection(ContentDialog dialog, FocusNavigationDirection direction)
    {
        if (direction is not (FocusNavigationDirection.Up or FocusNavigationDirection.Down)) return;
        if (FindFirstScrollableViewer(dialog.Content as DependencyObject) is not { } sv) return;
        var step = direction == FocusNavigationDirection.Down ? 140.0 : -140.0;
        var next = Math.Clamp(sv.VerticalOffset + step, 0, sv.ScrollableHeight);
        sv.ChangeView(null, next, null, disableAnimation: false);
    }

    private static List<List<(Control Control, double X, double Y)>> BuildDialogNavRows(DependencyObject host)
    {
        if (host is not UIElement hostElement) return [];
        var controls = CollectDialogInteractiveControls(host, includeButtons: true);
        var points = new List<(Control Control, double X, double Y)>();
        foreach (var control in controls)
        {
            if (control.ActualWidth <= 0 || control.ActualHeight <= 0) continue;
            try
            {
                var rect = control.TransformToVisual(hostElement)
                    .TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
                points.Add((control, rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
            }
            catch { }
        }
        points.Sort((a, b) => a.Y.CompareTo(b.Y));

        var rows = new List<List<(Control Control, double X, double Y)>>();
        const double tolerance = 28;
        for (var i = 0; i < points.Count;)
        {
            var rowY = points[i].Y;
            var row = new List<(Control Control, double X, double Y)>();
            while (i < points.Count && points[i].Y - rowY <= tolerance) row.Add(points[i++]);
            row.Sort((a, b) => a.X.CompareTo(b.X));
            rows.Add(row);
        }
        return rows;
    }

    private static (int Row, int Col) LocateDialogCursor(List<List<(Control Control, double X, double Y)>> rows, Control? current)
    {
        if (current is null) return (-1, -1);
        for (var r = 0; r < rows.Count; r++)
            for (var c = 0; c < rows[r].Count; c++)
                if (ReferenceEquals(rows[r][c].Control, current)) return (r, c);
        return (-1, -1);
    }

    private static List<Control> CollectDialogInteractiveControls(DependencyObject root, bool includeButtons)
    {
        var list = new List<Control>();
        Collect(root, list, includeButtons);
        return list;

        static void Collect(DependencyObject node, List<Control> output, bool includeButtons)
        {
            if (node is UIElement { Visibility: Visibility.Collapsed }) return;
            if (node is ScrollBar or GamepadHintBar) return;

            if (node is ListView lv)
            {
                if (lv.IsEnabled && lv.Visibility == Visibility.Visible) output.Add(lv);
                return;
            }
            if (node is ButtonBase or ComboBox or TextBox)
            {
                if (includeButtons && node is Control { IsEnabled: true, Visibility: Visibility.Visible } ctl)
                    output.Add(ctl);
                return;
            }

            var visualCount = VisualTreeHelper.GetChildrenCount(node);
            if (visualCount > 0)
            {
                for (var i = 0; i < visualCount; i++)
                    Collect(VisualTreeHelper.GetChild(node, i), output, includeButtons);
                return;
            }

            // 未挂载到视觉树前的逻辑子树回退（用于弹窗打开前生成提示条文案）
            switch (node)
            {
                case Panel panel:
                    foreach (var child in panel.Children) Collect(child, output, includeButtons);
                    break;
                case Border { Child: { } child }:
                    Collect(child, output, includeButtons);
                    break;
                case ScrollViewer { Content: DependencyObject svContent }:
                    Collect(svContent, output, includeButtons);
                    break;
                case ContentControl { Content: DependencyObject ccContent }:
                    Collect(ccContent, output, includeButtons);
                    break;
            }
        }
    }

    private static ScrollViewer? FindAncestorScrollViewer(DependencyObject node)
    {
        for (var parent = VisualTreeHelper.GetParent(node); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollViewer sv) return sv;
        return null;
    }

    private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        for (var cur = node; cur is not null; cur = VisualTreeHelper.GetParent(cur))
            if (ReferenceEquals(cur, ancestor)) return true;
        return false;
    }

    private static T? FindNamedDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name == name) return match;
            var nested = FindNamedDescendant<T>(child, name);
            if (nested is not null) return nested;
        }
        return null;
    }

    // =========================================================================
    // 统一现代二级 / 多级弹窗组件库（标题头、分组卡片、输入框、双行操作磁贴、确认/警示卡）
    // =========================================================================

    private enum DialogTone { Accent, Warning, Danger, Neutral }

    private double DialogContentWidth => GetDialogContentWidth(XamlRoot, IsDialogHostOnly);

    private static double GetDialogContentWidth(XamlRoot? root, bool bigScreen = false) =>
        Math.Clamp((root?.Size.Width ?? 440.0) - 84.0, 272.0, bigScreen ? 520.0 : 416.0);

    private double DialogMaxScrollHeight(double reserve = 176.0) =>
        Math.Clamp((XamlRoot?.Size.Height ?? 680.0) - reserve, 160.0, IsDialogHostOnly ? 540.0 : 456.0);

    private static (Brush IconFg, Brush BadgeBg, Brush BadgeBorder, Brush CalloutBg, Brush CalloutBorder) ResolveDialogToneBrushes(
        DialogTone tone, BigScreenDialogPalette? bigScreen = null)
    {
        var light = bigScreen?.IsLight ?? LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        return tone switch
        {
            DialogTone.Warning => (
                bigScreen?.Warning ?? LauncherPageTheme.Warning,
                new SolidColorBrush(Color.FromArgb(light ? (byte)0x26 : (byte)0x32, 0xF5, 0x9E, 0x0B)),
                new SolidColorBrush(Color.FromArgb(0xAA, 0xF5, 0x9E, 0x0B)),
                new SolidColorBrush(Color.FromArgb(light ? (byte)0x18 : (byte)0x22, 0xF5, 0x9E, 0x0B)),
                new SolidColorBrush(Color.FromArgb(0x7A, 0xF5, 0x9E, 0x0B))
            ),
            DialogTone.Danger => (
                bigScreen?.Danger ?? LauncherPageTheme.Danger,
                new SolidColorBrush(Color.FromArgb(light ? (byte)0x22 : (byte)0x32, 0xEF, 0x44, 0x44)),
                new SolidColorBrush(Color.FromArgb(0xB8, 0xEF, 0x44, 0x44)),
                new SolidColorBrush(Color.FromArgb(light ? (byte)0x16 : (byte)0x22, 0xEF, 0x44, 0x44)),
                new SolidColorBrush(Color.FromArgb(0x7A, 0xEF, 0x44, 0x44))
            ),
            DialogTone.Neutral => (
                bigScreen?.MutedInk ?? LauncherPageTheme.MutedInk,
                bigScreen?.Surface ?? LauncherPageTheme.Surface,
                bigScreen?.Border ?? LauncherPageTheme.Border,
                bigScreen?.Surface ?? LauncherPageTheme.Surface,
                bigScreen?.Border ?? LauncherPageTheme.Border
            ),
            _ => (
                bigScreen?.Accent ?? LauncherPageTheme.Accent,
                bigScreen?.AccentTint ?? LauncherPageTheme.AccentTint,
                bigScreen?.AccentBorder ?? LauncherPageTheme.AccentBorder,
                bigScreen?.AccentTint ?? LauncherPageTheme.AccentTint,
                bigScreen?.AccentBorder ?? LauncherPageTheme.AccentBorder
            )
        };
    }

    private UIElement CreateDialogHeader(string title, string? subtitle = null, string? glyph = null, DialogTone tone = DialogTone.Accent) =>
        CreateDialogHeaderStatic(title, subtitle, glyph, tone, ActiveBigScreenDialogPalette);

    private static UIElement CreateDialogHeaderStatic(
        string title, string? subtitle = null, string? glyph = null, DialogTone tone = DialogTone.Accent,
        BigScreenDialogPalette? bigScreen = null)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var headingFont = bigScreen?.HeadingFont ?? GameThemeVisuals.HeadingFont(theme);
        var (iconFg, badgeBg, badgeBorder, _, _) = ResolveDialogToneBrushes(tone, bigScreen);
        var badgeRadius = new CornerRadius(bigScreen?.BadgeCornerRadius ?? GameThemeVisuals.PanelCornerRadius(theme, 9));
        var ink = bigScreen?.Ink ?? LauncherPageTheme.Ink;
        var mutedInk = bigScreen?.MutedInk ?? LauncherPageTheme.MutedInk;
        var border = bigScreen?.Border ?? LauncherPageTheme.Border;

        var root = new StackPanel { Spacing = 10 };
        var headerRow = new Grid { ColumnSpacing = 11 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (!string.IsNullOrWhiteSpace(glyph))
        {
            var badge = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = badgeRadius,
                Background = badgeBg,
                BorderBrush = badgeBorder,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    Glyph = glyph,
                    FontSize = 15,
                    Foreground = iconFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            headerRow.Children.Add(badge);
        }
        else
        {
            var bar = new Border
            {
                Width = 3.5,
                Height = string.IsNullOrWhiteSpace(subtitle) ? 18 : 28,
                CornerRadius = new CornerRadius(2),
                Background = iconFg,
                VerticalAlignment = VerticalAlignment.Center
            };
            headerRow.Children.Add(bar);
        }

        var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 16.5,
            FontWeight = FontWeights.SemiBold,
            FontFamily = headingFont,
            Foreground = ink,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            textCol.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11.5,
                Foreground = mutedInk,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(textCol, 1);
        headerRow.Children.Add(textCol);

        root.Children.Add(headerRow);
        root.Children.Add(new Border
        {
            Height = 1,
            Background = border,
            Opacity = bigScreen is not null ? 0.55 : 0.28
        });
        return root;
    }

    private Border CreateDialogSectionCard(string? title, string? subtitle, string? glyph, UIElement content, Thickness? padding = null)
    {
        var bigScreen = ActiveBigScreenDialogPalette;
        var cardRadius = new CornerRadius(DlgRadius(10));
        var inner = new StackPanel { Spacing = 9 };

        if (!string.IsNullOrWhiteSpace(title))
        {
            var header = new Grid { ColumnSpacing = 8 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            if (!string.IsNullOrWhiteSpace(glyph))
            {
                header.Children.Add(new FontIcon
                {
                    Glyph = glyph,
                    FontSize = 13,
                    Foreground = DlgAccent,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            else
            {
                header.Children.Add(new Border
                {
                    Width = 3,
                    Height = 13,
                    CornerRadius = new CornerRadius(1.5),
                    Background = DlgAccent,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var labels = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = DlgInk
            });
            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                labels.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 11,
                    Foreground = DlgMutedInk,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            Grid.SetColumn(labels, 1);
            header.Children.Add(labels);
            inner.Children.Add(header);
        }

        inner.Children.Add(content);

        return new Border
        {
            CornerRadius = cardRadius,
            Padding = padding ?? new Thickness(12, 11, 12, 11),
            Background = DlgSurface,
            BorderBrush = DlgBorder,
            BorderThickness = new Thickness(1),
            Child = inner
        };
    }

    private StackPanel CreateDialogLabeledField(string label, Control input, string? hint = null)
    {
        var stack = new StackPanel { Spacing = 5 };
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        top.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = DlgInk,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrWhiteSpace(hint))
        {
            var hintText = new TextBlock
            {
                Text = hint,
                FontSize = 10.5,
                Foreground = DlgMutedInk,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(hintText, 1);
            top.Children.Add(hintText);
        }
        stack.Children.Add(top);
        stack.Children.Add(input);
        return stack;
    }

    private TextBox CreateDialogTextBox(string text, string placeholder, bool multiline = false, double minHeight = 0)
    {
        var radius = new CornerRadius(DlgRadius(8));
        var box = new TextBox
        {
            Text = text,
            PlaceholderText = placeholder,
            FontSize = 13,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = radius,
            BorderThickness = new Thickness(1),
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            AcceptsReturn = multiline
        };
        if (minHeight > 0) box.MinHeight = minHeight;
        return box;
    }

    private Button CreateDialogActionTile(string title, string? subtitle, string glyph, Func<Task> action, bool danger = false)
    {
        var bigScreen = ActiveBigScreenDialogPalette;
        var cardRadius = new CornerRadius(DlgRadius(9));
        var badgeRadius = new CornerRadius(DlgRadius(7));
        var (iconFg, badgeBg, badgeBorder, _, _) = ResolveDialogToneBrushes(danger ? DialogTone.Danger : DialogTone.Accent, bigScreen);

        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var badge = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = badgeRadius,
            Background = badgeBg,
            BorderBrush = badgeBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 13,
                Foreground = iconFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        row.Children.Add(badge);

        var textCol = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = danger ? DlgDanger : DlgInk,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            textCol.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 10.5,
                Foreground = DlgMutedInk,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(textCol, 1);
        row.Children.Add(textCol);

        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = string.IsNullOrWhiteSpace(subtitle) ? 42 : 50,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = cardRadius,
            Background = DlgSurface,
            BorderBrush = danger ? badgeBorder : DlgBorder,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(button, title);
        BindAsyncAction(button, action);
        return button;
    }

    private Border CreateDialogCalloutCard(
        string message,
        string? glyph = null,
        DialogTone tone = DialogTone.Neutral,
        string? badgeText = null,
        string? detailText = null) =>
        CreateDialogCalloutCardStatic(message, glyph, tone, badgeText, detailText, ActiveBigScreenDialogPalette);

    private static Border CreateDialogCalloutCardStatic(
        string message,
        string? glyph = null,
        DialogTone tone = DialogTone.Neutral,
        string? badgeText = null,
        string? detailText = null,
        BigScreenDialogPalette? bigScreen = null)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var cardRadius = new CornerRadius(bigScreen?.ScaleRadius(10) ?? GameThemeVisuals.PanelCornerRadius(theme, 10));
        var pillRadius = new CornerRadius(bigScreen?.ScaleRadius(6) ?? GameThemeVisuals.PanelCornerRadius(theme, 6));
        var detailRadius = new CornerRadius(bigScreen?.ScaleRadius(7) ?? GameThemeVisuals.PanelCornerRadius(theme, 7));
        var (iconFg, badgeBg, badgeBorder, calloutBg, calloutBorder) = ResolveDialogToneBrushes(tone, bigScreen);
        var ink = bigScreen?.Ink ?? LauncherPageTheme.Ink;
        var mutedInk = bigScreen?.MutedInk ?? LauncherPageTheme.MutedInk;
        Brush cardBg = (Brush?)bigScreen?.Card ?? LauncherPageTheme.Card;
        var border = bigScreen?.Border ?? LauncherPageTheme.Border;

        var bodyStack = new StackPanel { Spacing = 7 };

        if (!string.IsNullOrWhiteSpace(badgeText))
        {
            var pill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = pillRadius,
                Padding = new Thickness(7, 2, 7, 2),
                Background = badgeBg,
                BorderBrush = badgeBorder,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = badgeText,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = iconFg
                }
            };
            bodyStack.Children.Add(pill);
        }

        var row = new Grid { ColumnSpacing = 10 };
        if (!string.IsNullOrWhiteSpace(glyph))
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new FontIcon
            {
                Glyph = glyph,
                FontSize = 15,
                Foreground = iconFg,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0)
            });
            var textBlock = new TextBlock
            {
                Text = message,
                FontSize = 13,
                LineHeight = 20,
                Foreground = ink,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(textBlock, 1);
            row.Children.Add(textBlock);
        }
        else
        {
            row.Children.Add(new TextBlock
            {
                Text = message,
                FontSize = 13,
                LineHeight = 20,
                Foreground = ink,
                TextWrapping = TextWrapping.Wrap
            });
        }
        bodyStack.Children.Add(row);

        if (!string.IsNullOrWhiteSpace(detailText))
        {
            bodyStack.Children.Add(new Border
            {
                CornerRadius = detailRadius,
                Padding = new Thickness(10, 7, 10, 7),
                Background = cardBg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = detailText,
                    FontSize = 11.5,
                    LineHeight = 18,
                    Foreground = mutedInk,
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }

        return new Border
        {
            CornerRadius = cardRadius,
            Padding = new Thickness(13, 11, 13, 11),
            Background = calloutBg,
            BorderBrush = calloutBorder,
            BorderThickness = new Thickness(1),
            Child = bodyStack
        };
    }

    private Task<ContentDialogResult> ShowConfirmDialogAsync(
        string title,
        string message,
        string primary,
        string? subtitle = null,
        string? glyph = null,
        DialogTone tone = DialogTone.Accent,
        string? detailNote = null,
        string? badgeText = null,
        string closeText = "取消")
    {
        return ShowDialogAsync(CreateConfirmDialog(XamlRoot, title, message, primary, subtitle, glyph, tone,
            detailNote, badgeText, closeText, ActiveBigScreenDialogPalette));
    }

    internal static ContentDialog CreateWarningDialog(XamlRoot root, string title, string subtitle,
        string message, string detailNote, string badgeText, string primary, Action<GamepadButtons> onChoice)
    {
        var dialog = CreateConfirmDialog(root, title, message, primary, subtitle, null, DialogTone.Warning,
            detailNote, badgeText, "取消");
        dialog.XamlRoot = root;
        ApplyDialogVisuals(dialog, key => onChoice(GamepadHintBar.ToGamepadButtons(key)));
        dialog.Opened += static (sender, _) => ApplyDialogFrame(sender);
        return dialog;
    }

    private static ContentDialog CreateConfirmDialog(XamlRoot? root, string title, string message, string primary,
        string? subtitle, string? glyph, DialogTone tone, string? detailNote, string? badgeText, string closeText,
        BigScreenDialogPalette? bigScreen = null)
    {
        var content = new StackPanel { Spacing = 10, MinWidth = Math.Min(340, GetDialogContentWidth(root, bigScreen is not null)) };
        content.Children.Add(CreateDialogCalloutCardStatic(message, glyph: null, tone: tone, badgeText: badgeText, detailText: detailNote, bigScreen: bigScreen));
        return new ContentDialog
        {
            Title = CreateDialogHeaderStatic(title, subtitle, glyph ?? (tone switch
            {
                DialogTone.Danger => "\uE74D",
                DialogTone.Warning => "\uE7BA",
                _ => "\uE946"
            }), tone, bigScreen),
            Content = content,
            PrimaryButtonText = primary,
            CloseButtonText = closeText
        };
    }
}
