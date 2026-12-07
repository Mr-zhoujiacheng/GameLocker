using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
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

    /// <summary>
    /// 将软件当前主题完整应用到游戏卡包：顶栏与搜索条、正方形游戏卡片、主页与详情底部提示条、
    /// 扇形导航卡片、视频底部羽化以及详情内容区。整窗外框由 <see cref="GameThemeVisuals"/> 统一挂载。
    /// </summary>
    internal void ApplyThemeVisuals(TileTheme theme)
    {
        if (!IsLoaded && LibraryHintBar is null) return;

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
        var barBorder = theme is TileTheme.Cyberpunk or TileTheme.BlackGold
            ? LauncherPageTheme.AccentBorder
            : LauncherPageTheme.Border;

        // 1. 主页底部悬浮操作提示条
        if (LibraryHintBar is not null)
        {
            LibraryHintBar.Background = barFill;
            LibraryHintBar.BorderBrush = barBorder;
            LibraryHintBar.CornerRadius = new CornerRadius(barRadius);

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
        }

        // 2. 主页顶部控件（融入壁纸/视频时使用主题色调深色半透胶囊；空库浅色主题切回浅色表面）
        ApplyHomeChromeThemeVisuals(theme, palette, light, panelRadius, buttonRadius, hintFont, headingFont);

        // 3. 空状态与状态横幅圆角
        if (EmptyState is not null) EmptyState.CornerRadius = new CornerRadius(panelRadius);
        if (StatusBanner is not null) StatusBanner.CornerRadius = new CornerRadius(buttonRadius);
        if (DetailStatusBanner is not null) DetailStatusBanner.CornerRadius = new CornerRadius(buttonRadius);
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

        Brush pillBg;
        Brush pillBorder;
        Brush pillInk;
        Brush pillMutedInk;

        if (lightNoHero)
        {
            pillBg = LauncherPageTheme.Surface;
            pillBorder = LauncherPageTheme.Border;
            pillInk = LauncherPageTheme.Ink;
            pillMutedInk = LauncherPageTheme.MutedInk;
        }
        else
        {
            var tintBase = light ? Color.FromArgb(255, 16, 20, 28) : palette.Bottom;
            pillBg = new SolidColorBrush(Color.FromArgb(0xB4, tintBase.R, tintBase.G, tintBase.B));
            pillBorder = theme is TileTheme.Cyberpunk or TileTheme.BlackGold or TileTheme.PixelArcade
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

        foreach (var iconBtn in new[] { SpotlightMuteButton, AddToolbarButton, SearchButton })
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
        if (AddToolbarIcon is not null) AddToolbarIcon.Foreground = pillInk;
        if (SearchToolbarIcon is not null) SearchToolbarIcon.Foreground = pillInk;

        if (SearchBarHost is not null)
        {
            SearchBarHost.CornerRadius = new CornerRadius(panelRadius);
            SearchBarHost.Background = BuildOpaqueThemedPopupBrush(SettingsService.Current);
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
        if (SpotlightLaunchButton is not null)
        {
            SpotlightLaunchButton.CornerRadius = btnCorner;
            SpotlightLaunchButton.FontFamily = hintFont;
        }
        if (SpotlightDetailButton is not null)
        {
            SpotlightDetailButton.CornerRadius = btnCorner;
            SpotlightDetailButton.Background = pillBg;
            SpotlightDetailButton.BorderBrush = pillBorder;
            SpotlightDetailButton.Foreground = pillInk;
            SpotlightDetailButton.FontFamily = hintFont;
        }

        ApplyLibraryTabVisuals(lightNoHero);
    }

    private void ApplyLibraryTabVisuals(bool? lightNoHeroOverride = null)
    {
        if (AllTab is null || FavoritesTab is null) return;
        var lightNoHero = lightNoHeroOverride
            ?? (LauncherAppearance.UsesLightPages(SettingsService.Current.TileTheme) && _spotlightGame is null);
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
                TileTheme.Cyberpunk or TileTheme.PixelArcade => 0.0,
                TileTheme.MechaWorkshop => 2.0,
                TileTheme.NightVoyage => 3.0,
                TileTheme.BlackGold or TileTheme.WarmPaper or TileTheme.SilverMist => 11.0,
                _ => 12.0
            };
        var outerCorner = new CornerRadius(radius);
        var innerCorner = new CornerRadius(Math.Max(0, radius - 2));

        cardRoot.CornerRadius = outerCorner;
        cardRoot.Background = new SolidColorBrush(Color.FromArgb(255, palette.Bottom.R, palette.Bottom.G, palette.Bottom.B));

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
            if (theme is TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.MechaWorkshop
                or TileTheme.BlackGold or TileTheme.NightVoyage)
            {
                glassBorder.BorderBrush = LauncherPageTheme.Border;
            }
            else
            {
                glassBorder.BorderBrush = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0, Color = Color.FromArgb(0x3C, 255, 255, 255) },
                        new GradientStop { Offset = 1, Color = Color.FromArgb(0x12, 255, 255, 255) }
                    }
                };
            }
        }

        if (cardRoot.FindName("SelectedOuterBorder") is Border outerSel)
            outerSel.CornerRadius = outerCorner;
        if (cardRoot.FindName("SelectedInnerBorder") is Border innerSel)
            innerSel.CornerRadius = innerCorner;

        if (cardRoot.FindName("CardTitleText") is TextBlock titleText)
            PixelArcadeVisuals.ApplyLabel(titleText, theme == TileTheme.PixelArcade);
    }

    private static double ThemeKeycapRadius(TileTheme theme) => theme switch
    {
        TileTheme.PixelArcade => 0.0,
        TileTheme.Cyberpunk or TileTheme.MechaWorkshop or TileTheme.NightVoyage => 2.0,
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

    private static LinearGradientBrush BuildOpaqueThemedPopupBrush(AppSettings settings)
    {
        var palette = LauncherAppearance.HomeHints(settings);
        var light = LauncherAppearance.UsesLightPages(settings.TileTheme);
        var backdrop = settings.GlassEffect || settings.TileTheme == TileTheme.NeonCyber
            ? LauncherAppearance.GlassTint(settings)
            : LauncherAppearance.BackgroundColor(settings);
        var topBase = palette.Top.A < 255
            ? LauncherAppearance.CompositeLayer(palette.Top, backdrop)
            : palette.Top;
        var bottomBase = palette.Bottom.A < 255
            ? LauncherAppearance.CompositeLayer(palette.Bottom, backdrop)
            : palette.Bottom;
        var modalBottom = light
            ? LauncherAppearance.CompositeLayer(Color.FromArgb(0x82, topBase.R, topBase.G, topBase.B), bottomBase)
            : bottomBase;
        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = settings.TileTheme == TileTheme.NeonCyber ? new Point(0.65, 1) : new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = Color.FromArgb(255, topBase.R, topBase.G, topBase.B) },
                new GradientStop { Offset = 1, Color = Color.FromArgb(255, modalBottom.R, modalBottom.G, modalBottom.B) }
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
        var settings = SettingsService.Current;
        var theme = settings.TileTheme;
        var light = LauncherAppearance.UsesLightPages(theme);
        var popupRadius = LauncherPageTheme.PopupRadius(theme);
        var buttonRadius = GameThemeVisuals.PanelCornerRadius(theme, 8);
        var headingFont = GameThemeVisuals.HeadingFont(theme);
        var hintFont = GameThemeVisuals.HintFont(theme);
        var opaqueBg = BuildOpaqueThemedPopupBrush(settings);
        var borderBrush = theme is TileTheme.Cyberpunk or TileTheme.BlackGold
            ? LauncherPageTheme.AccentBorder
            : LauncherPageTheme.Border;

        dialog.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
        dialog.Background = opaqueBg;
        dialog.Foreground = LauncherPageTheme.Ink;
        dialog.BorderBrush = borderBrush;
        dialog.BorderThickness = new Thickness(1);
        dialog.CornerRadius = new CornerRadius(popupRadius);

        dialog.Resources["ContentDialogBackground"] = opaqueBg;
        dialog.Resources["ContentDialogTopOverlay"] = ClearBrush;
        dialog.Resources["ContentDialogBorderBrush"] = borderBrush;
        dialog.Resources["ContentDialogSeparatorBorderBrush"] = ClearBrush;
        dialog.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
        dialog.Resources["ContentDialogForeground"] = LauncherPageTheme.Ink;
        dialog.Resources["OverlayCornerRadius"] = new CornerRadius(popupRadius);
        dialog.Resources["ControlCornerRadius"] = new CornerRadius(buttonRadius);
        dialog.Resources["ContentDialogPadding"] = new Thickness(20, 18, 20, 0);
        dialog.Resources["ContentDialogSmokeFill"] = new SolidColorBrush(Color.FromArgb(0xB8, 6, 8, 12));

        if (dialog.Title is string titleText && !string.IsNullOrWhiteSpace(titleText))
        {
            dialog.Title = new TextBlock
            {
                Text = titleText,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                FontFamily = headingFont,
                Foreground = LauncherPageTheme.Ink,
                TextWrapping = TextWrapping.Wrap
            };
        }

        var primaryText = dialog.PrimaryButtonText?.Trim() ?? "";
        var closeText = string.IsNullOrWhiteSpace(dialog.CloseButtonText) ? "关闭" : dialog.CloseButtonText.Trim();
        _dialogHasPrimaryAction = primaryText.Length > 0;

        // 清空原生按钮文本，让 WinUI 3 ContentDialog 进入 NoneVisible 视觉状态彻底隐藏 CommandSpace，
        // 避免残留“关闭/取消”按钮栏和分隔线
        dialog.PrimaryButtonText = "";
        dialog.SecondaryButtonText = "";
        dialog.CloseButtonText = "";
        dialog.PreviewKeyDown += OnDialogPreviewKeyDown;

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
                _dialogIsPureConfirm = _dialogHasPrimaryAction && innerControls.Count == 0;

                string BuildHintSpec()
                {
                    if (_dialogHasPrimaryAction)
                    {
                        if (_dialogIsPureConfirm)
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
                    UseLauncherTheme = true,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 8, 0, theme == TileTheme.PixelArcade ? 6 : 0)
                };
                hintBar.HintTapped += key => HandleDialogHintTapped(dialog, key);

                if (_dialogHasPrimaryAction && !_dialogIsPureConfirm)
                {
                    _dialogPrimaryEnabledCallbackToken = dialog.RegisterPropertyChangedCallback(
                        ContentDialog.IsPrimaryButtonEnabledProperty,
                        (_, _) => hintBar.Hints = BuildHintSpec());
                }

                var wrapper = new Grid
                {
                    Name = DialogHintFooterName,
                    RowSpacing = 4
                };
                wrapper.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                wrapper.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow((FrameworkElement)contentElement, 0);
                wrapper.Children.Add(contentElement);

                Grid.SetRow(hintBar, 1);
                wrapper.Children.Add(hintBar);

                dialog.Content = wrapper;
                contentElement = wrapper;
            }

            GameThemeVisuals.ApplyTypography(contentElement, theme);
            GameThemeVisuals.ApplyPanelDetailsTo(contentElement, theme, popup: true);
        }

        dialog.Opened += OnThemedDialogOpened;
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

    private Border? FindDialogBackgroundElement(ContentDialog dialog)
    {
        if (FindNamedDescendant<Border>(dialog, "BackgroundElement") is { } direct)
            return direct;
        if (XamlRoot is null) return null;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot))
        {
            if (popup.Child is DependencyObject root
                && FindNamedDescendant<Border>(root, "BackgroundElement") is { } found)
                return found;
        }
        return null;
    }

    private void OnThemedDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        sender.Opened -= OnThemedDialogOpened;
        try
        {
            var settings = SettingsService.Current;
            var theme = settings.TileTheme;
            var opaqueBg = BuildOpaqueThemedPopupBrush(settings);

            var bgElement = FindDialogBackgroundElement(sender);
            if (bgElement is null) return;

            _dialogBackgroundHost = bgElement;
            bgElement.Background = opaqueBg;
            bgElement.BorderThickness = new Thickness(1);

            // 兜底隐藏 CommandSpace 与底边距清零，确保贴底胶囊紧贴弹窗下边缘
            if (FindNamedDescendant<FrameworkElement>(bgElement, "CommandSpace") is { } commandSpace)
                commandSpace.Visibility = Visibility.Collapsed;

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
                var frame = GameThemeVisuals.CreateDialogFrame(theme);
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

                _dialogGlow?.Hide();
                _dialogGlow = SelectionGlow.Attach(dialogSpace, SelectionGlow.GlowProfile.Compact,
                    themeBrush: LauncherPageTheme.Accent, adjustTargetBorder: false);
                _dialogGlow?.SetPageStyle(theme);
            }

            // 弹窗打开后自动把手柄选中光标落到首个可用内容控件
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!ReferenceEquals(_dialog, sender) || _dialogBackgroundHost is null) return;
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

        if (target is not ListView)
        {
            target.BorderBrush = LauncherPageTheme.Accent;
            if (target is HyperlinkButton)
                target.CornerRadius = new CornerRadius(6);
        }

        _dialogGlow?.SetPageStyle(SettingsService.Current.TileTheme);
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
}
