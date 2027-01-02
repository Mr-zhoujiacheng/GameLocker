using System.Diagnostics;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using WinRT.Interop;
using Path = System.IO.Path;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private enum ModSubView
    {
        Manage,
        Browse,
        ModDetail,
        Settings
    }

    private sealed class BrowseCardTranslationBinding(
        NexusModSummary mod,
        TextBlock titleBlock,
        TextBlock originalTitleBlock,
        TextBlock? summaryBlock,
        TextBlock? categoryBlock)
    {
        public NexusModSummary Mod { get; } = mod;
        public TextBlock TitleBlock { get; } = titleBlock;
        public TextBlock OriginalTitleBlock { get; } = originalTitleBlock;
        public TextBlock? SummaryBlock { get; } = summaryBlock;
        public TextBlock? CategoryBlock { get; } = categoryBlock;
    }

    private const int ModBrowsePageSize = 12;

    private ModSubView _modSubView = ModSubView.Manage;
    private bool _modBusy;
    private long _modOpSeq;
    private int _modBrowseSeq;
    private int _modDetailSeq;
    private CancellationTokenSource? _modCts;
    private CancellationTokenSource? _modTranslateCts;
    private GameModConfig? _currentModConfig;
    private NexusUserInfo? _nexusUserInfo;
    private bool _modTranslateToChinese = true;
    private Action? _refreshModAccountBadge;

    // 主页状态栏引用
    private Border? _modStatusBanner;
    private TextBlock? _modStatusText;
    private ProgressBar? _modProgressBar;

    // N网浏览态
    private string _modSearchQuery = "";
    private string? _modTranslatedSearchTerm;
    private NexusModSort _modBrowseSort = NexusModSort.Endorsements;
    private string? _modBrowseCategory;
    private List<NexusModCategoryFacet> _modBrowseCategories = [];
    private string? _modBrowseCategoriesKey;
    private MenuFlyout? _modCategoryFlyout;
    private Button? _modCategoryFlyoutAnchor;
    private bool _modCategoryFlyoutOpen;
    private bool _modCategoryFlyoutSelected;
    private readonly List<(ToggleMenuFlyoutItem Item, Action Select)> _modCategoryFlyoutEntries = [];
    private int _modCategoryFlyoutFocusIndex = -1;
    private int _modBrowsePage;
    private int _modBrowseTotalCount;
    private bool _modBrowseLoading;
    private string? _modBrowseError;
    private List<NexusModSummary> _modBrowseItems = [];
    private string? _modBrowseLoadedForDomain;
    private bool _modAutoMatchAttempted;
    private double _modBrowseSavedScrollOffset;
    private int? _modBrowseLastClickedModId;
    private readonly List<BrowseCardTranslationBinding> _modBrowseTranslationBindings = [];
    private TextBlock? _modTranslateStateLabel;

    // N网 MOD 详情态
    private NexusModSummary? _selectedNexusMod;
    private NexusModDetail? _selectedNexusModDetail;
    private List<NexusModFile> _selectedNexusModFiles = [];
    private bool _modDetailLoading;
    private string? _modDetailError;
    private bool _modDetailReturnToManage;
    private bool _modBrowseReturnToBigScreen;
    private string? _selectedModTranslatedDescription;

    private bool IsModInSubView => _modSubView != ModSubView.Manage;

    private long BeginModOp(Guid gameId)
    {
        if (_modBusy || _game?.Id != gameId) return 0;
        _modBusy = true;
        return ++_modOpSeq;
    }

    private bool IsCurrentModOp(long opSeq, Guid gameId) =>
        opSeq != 0 && _modOpSeq == opSeq && _game?.Id == gameId;

    private void EndModOp(long opSeq, Guid gameId)
    {
        if (opSeq == 0 || _modOpSeq != opSeq) return;
        _modBusy = false;
        if (_game?.Id == gameId)
            HideModBanner();
    }

    private void ResetModViewState()
    {
        TryCloseModCategoryFlyout();
        CloseModWebModal(cancelled: true);
        CancelModOperations();
        CancelModTranslations();
        _modOpSeq++;
        _modBrowseSeq++;
        _modDetailSeq++;
        _modSubView = ModSubView.Manage;
        _modBusy = false;
        _currentModConfig = null;
        _refreshModAccountBadge = null;
        _modStatusBanner = null;
        _modStatusText = null;
        _modProgressBar = null;
        _modSearchQuery = "";
        _modTranslatedSearchTerm = null;
        _modBrowseSort = NexusModSort.Endorsements;
        _modBrowseCategory = null;
        _modBrowseCategories = [];
        _modBrowseCategoriesKey = null;
        _modCategoryFlyout = null;
        _modCategoryFlyoutAnchor = null;
        _modCategoryFlyoutOpen = false;
        _modCategoryFlyoutSelected = false;
        _modCategoryFlyoutEntries.Clear();
        _modCategoryFlyoutFocusIndex = -1;
        _modBrowsePage = 0;
        _modBrowseTotalCount = 0;
        _modBrowseLoading = false;
        _modBrowseError = null;
        _modBrowseItems = [];
        _modBrowseLoadedForDomain = null;
        _modAutoMatchAttempted = false;
        _modBrowseSavedScrollOffset = 0;
        _modBrowseLastClickedModId = null;
        _modBrowseTranslationBindings.Clear();
        _modTranslateStateLabel = null;
        _selectedNexusMod = null;
        _selectedNexusModDetail = null;
        _selectedNexusModFiles = [];
        _modDetailLoading = false;
        _modDetailError = null;
        _modDetailReturnToManage = false;
        _modBrowseReturnToBigScreen = false;
        _selectedModTranslatedDescription = null;
    }

    private void CancelModOperations()
    {
        var prev = Interlocked.Exchange(ref _modCts, null);
        if (prev is null) return;
        try { prev.Cancel(); }
        catch { }
        finally { prev.Dispose(); }
    }

    private void CancelModTranslations()
    {
        var prev = Interlocked.Exchange(ref _modTranslateCts, null);
        if (prev is null) return;
        try { prev.Cancel(); }
        catch { }
        finally { prev.Dispose(); }
    }

    private CancellationToken ResetModTranslateCts()
    {
        CancelModTranslations();
        _modTranslateCts = new CancellationTokenSource();
        return _modTranslateCts.Token;
    }

    private CancellationToken ResetModCts()
    {
        CancelModOperations();
        _modCts = new CancellationTokenSource();
        return _modCts.Token;
    }

    private void OnModSectionActivated()
    {
        if (_game is not { } game) return;
        // 静默刷新已保存 API Key 的用户身份（仅在有 Key 且无缓存时触发一次，原地更新胶囊避免重建）
        if (NexusModsClient.HasApiKey && _nexusUserInfo is null)
        {
            var gameId = game.Id;
            _ = Task.Run(async () =>
            {
                var user = await NexusModsClient.EnsureCurrentUserInfoAsync();
                if (user is null) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    _nexusUserInfo = user;
                    if (_game?.Id == gameId && CurrentDetailCardId == GameLibraryCardIds.Mod && _modSubView == ModSubView.Manage)
                        _refreshModAccountBadge?.Invoke();
                });
            });
        }
    }

    private void CloseModSubView(bool controllerBack = false)
    {
        TryCloseModCategoryFlyout();
        if (_modSubView == ModSubView.Manage) return;
        CancelModTranslations();
        if (_modSubView == ModSubView.ModDetail)
        {
            CancelModOperations();
            _modDetailSeq++;
            _modDetailLoading = false;
            var returnToBrowse = !_modDetailReturnToManage;
            _modSubView = _modDetailReturnToManage ? ModSubView.Manage : ModSubView.Browse;
            _modDetailReturnToManage = false;
            RebuildModSectionOnly(
                focusContent: true,
                restoreScrollOffset: returnToBrowse ? _modBrowseSavedScrollOffset : null);
            return;
        }
        CancelModOperations();
        _modBrowseSeq++;
        _modBrowseLoading = false;
        if (_modSubView == ModSubView.Browse && _modBrowseReturnToBigScreen && IsBigScreenMode)
        {
            _modBrowseReturnToBigScreen = false;
            _modSubView = ModSubView.Manage;
            App.Main?.DismissGameLibrary(this, controllerBack);
            return;
        }
        _modBrowseReturnToBigScreen = false;
        _modSubView = ModSubView.Manage;
        RebuildModSectionOnly(focusContent: true);
    }

    private Control BuildModSection(StackPanel body, GameLibraryEntry game)
    {
        _currentModConfig = GameLibraryModService.LoadConfig(game.Id);
        _nexusUserInfo ??= NexusModsClient.GetCachedUserInfo();
        _refreshModAccountBadge = null;

        if (_modSubView == ModSubView.ModDetail && _selectedNexusMod is null)
        {
            _modSubView = _modDetailReturnToManage ? ModSubView.Manage : ModSubView.Browse;
            _modDetailReturnToManage = false;
        }

        if (_modSubView == ModSubView.Browse)
        {
            var browseContent = CreateDetailContentStack(subView: true);
            var browsePrimary = BuildModBrowsePage(browseContent, game, _currentModConfig);
            body.Children.Add(browseContent);
            return browsePrimary;
        }
        if (_modSubView == ModSubView.ModDetail)
        {
            var detailContent = CreateDetailContentStack(subView: true);
            var detailPrimary = BuildModDetailPage(detailContent, game, _currentModConfig);
            body.Children.Add(detailContent);
            return detailPrimary;
        }
        if (_modSubView == ModSubView.Settings)
        {
            var settingsContent = CreateDetailContentStack(subView: true);
            var settingsPrimary = BuildModSettingsPage(settingsContent, game, _currentModConfig);
            body.Children.Add(settingsContent);
            return settingsPrimary;
        }

        body.Children.Add(BuildCompactHeroStrip(game));
        var content = CreateDetailContentStack();
        var primary = BuildModManageCard(content, game, _currentModConfig);
        body.Children.Add(content);
        return primary;
    }

    private void RebuildModSectionOnly(bool focusContent = true, bool preserveScroll = false, double? restoreScrollOffset = null)
    {
        var modIndex = FindDetailSectionIndex(GameLibraryCardIds.Mod);
        if (_game is not { } game || modIndex < 0) return;
        var section = _detailSections[modIndex];
        if (!section.IsBuilt && _detailSection != modIndex) return;
        var keepScroll = restoreScrollOffset ?? (preserveScroll ? section.View.VerticalOffset : 0);
        var wasOnModContent = _detailSection == modIndex && !_detailCursorOnNavBar;
        if (_detailSection == modIndex)
        {
            RestoreDetailCursorVisual();
            _detailCursor = null;
            _detailCursorOnNavBar = false;
        }

        var body = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(0, 0, 0, DetailNavigation.Height + 24)
        };
        section.PrimaryFocusTarget = BuildModSection(body, game);
        section.IsBuilt = true;
        section.CachedNavRows = null;
        section.View.Content = body;
        var currentTheme = SettingsService.Current.EffectiveTileTheme;
        GameThemeVisuals.ApplyPanelDetailsTo(body, currentTheme);
        GameThemeVisuals.ApplyTypography(body, currentTheme);
        if (keepScroll > 0)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (ReferenceEquals(section.View.Content, body))
                    section.View.ChangeView(null, keepScroll, null, disableAnimation: true);
            });
        }
        else
        {
            section.View.ChangeView(null, 0, null, disableAnimation: true);
        }
        UpdateDetailBackHint();
        if ((focusContent || wasOnModContent) && _detailSection == modIndex) FocusDetailContent();
    }

    private void ShowModBanner(string message, double? progress = null, bool indeterminate = false)
    {
        if (IsModWebModalOpen) return;
        if (_modStatusBanner is null || _modStatusText is null || _modProgressBar is null) return;
        _modStatusText.Text = message;
        _modStatusBanner.Visibility = Visibility.Visible;
        if (indeterminate)
        {
            _modProgressBar.IsIndeterminate = true;
            _modProgressBar.Visibility = Visibility.Visible;
        }
        else if (progress.HasValue)
        {
            _modProgressBar.IsIndeterminate = false;
            _modProgressBar.Value = Math.Clamp(progress.Value, 0, 1);
            _modProgressBar.Visibility = Visibility.Visible;
        }
        else
        {
            _modProgressBar.IsIndeterminate = false;
            _modProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void HideModBanner()
    {
        if (_modStatusBanner is not null) _modStatusBanner.Visibility = Visibility.Collapsed;
        if (_modProgressBar is not null)
        {
            _modProgressBar.IsIndeterminate = false;
            _modProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private Border CreateModStatusBanner()
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var statusText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Height = 4,
            Foreground = LauncherPageTheme.Accent,
            Visibility = Visibility.Collapsed
        };
        var banner = new Border
        {
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8)),
            Padding = new Thickness(11, 8, 11, 8),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Spacing = 6, Children = { statusText, progressBar } }
        };
        _modStatusBanner = banner;
        _modStatusText = statusText;
        _modProgressBar = progressBar;
        return banner;
    }

    private FolderPicker CreateFolderPicker()
    {
        var picker = new FolderPicker();
        var owner = _externalHostWindow ?? App.Main;
        if (owner is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        picker.FileTypeFilter.Add("*");
        return picker;
    }

    private static void OpenUrlExternal(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    private static void OpenFolderExternal(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folderPath}\"") { UseShellExecute = true }); }
        catch { }
    }

    private static CornerRadius GetModBadgeRadius()
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        return theme switch
        {
            TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt => new CornerRadius(0),
            TileTheme.MechaWorkshop => new CornerRadius(2),
            TileTheme.CrimsonObsidian => new CornerRadius(3),
            _ => new CornerRadius(4)
        };
    }

    private static Border CreateModTagBadge(string text, Color accent, double maxTextWidth = double.PositiveInfinity, string? toolTip = null)
    {
        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        var fg = LauncherPageTheme.ReadableColor(accent);
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(fg),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        };
        if (!double.IsPositiveInfinity(maxTextWidth))
            tb.MaxWidth = maxTextWidth;

        var border = new Border
        {
            Padding = new Thickness(6, 1.5, 6, 1.5),
            CornerRadius = GetModBadgeRadius(),
            Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x20 : (byte)0x28, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(light ? (byte)0x7A : (byte)0x80, fg.R, fg.G, fg.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb
        };
        if (!string.IsNullOrWhiteSpace(toolTip))
            ToolTipService.SetToolTip(border, toolTip);
        return border;
    }

    /// <summary>
    /// 定制 Nexus Mods（N 网）矢量徽标：六边形能量框 + 几何 N + 顶部节点光点。
    /// branded=true 时使用 N 网标志性橙金渐变；branded=false 时适配纯色主按钮前景。
    /// </summary>
    private static UIElement CreateNexusModsLogo(double size = 16, bool branded = true, Brush? monoBrush = null)
    {
        Brush strokeBrush;
        Brush letterBrush;
        Brush fillBrush;
        Brush nodeBrush;

        if (branded)
        {
            strokeBrush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24), Offset = 0.0 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0xF9, 0x73, 0x16), Offset = 0.55 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0xEA, 0x58, 0x0C), Offset = 1.0 }
                }
            };
            letterBrush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xFF, 0xFE, 0xF0, 0x8A), Offset = 0.0 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0xFB, 0x92, 0x3C), Offset = 1.0 }
                }
            };
            fillBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xF9, 0x73, 0x16));
            nodeBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xFD, 0xE0, 0x47));
        }
        else
        {
            var ink = monoBrush ?? LauncherPageTheme.OnAccent;
            strokeBrush = ink;
            letterBrush = ink;
            fillBrush = new SolidColorBrush(Color.FromArgb(0x00, 0x00, 0x00, 0x00));
            nodeBrush = ink;
        }

        var canvas = new Canvas { Width = 24, Height = 24 };

        var hex = new Polygon
        {
            Points = new PointCollection
            {
                new Windows.Foundation.Point(12.0, 1.8),
                new Windows.Foundation.Point(20.8, 6.9),
                new Windows.Foundation.Point(20.8, 17.1),
                new Windows.Foundation.Point(12.0, 22.2),
                new Windows.Foundation.Point(3.2, 17.1),
                new Windows.Foundation.Point(3.2, 6.9)
            },
            Fill = fillBrush,
            Stroke = strokeBrush,
            StrokeThickness = 1.9,
            StrokeLineJoin = PenLineJoin.Round
        };
        canvas.Children.Add(hex);

        var nGlyph = new Polyline
        {
            Points = new PointCollection
            {
                new Windows.Foundation.Point(8.1, 16.4),
                new Windows.Foundation.Point(8.1, 7.6),
                new Windows.Foundation.Point(15.9, 16.4),
                new Windows.Foundation.Point(15.9, 7.6)
            },
            Stroke = letterBrush,
            StrokeThickness = 2.35,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        canvas.Children.Add(nGlyph);

        var topNode = new Ellipse
        {
            Width = 2.8,
            Height = 2.8,
            Fill = nodeBrush
        };
        Canvas.SetLeft(topNode, 10.6);
        Canvas.SetTop(topNode, 0.5);
        canvas.Children.Add(topNode);

        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = canvas
        };
    }

    /// <summary>封面右下角赞赏与下载量毛玻璃胶囊（原生 Fluent 图标替代彩色 Emoji，适配所有主题）。</summary>
    private static Border CreateModStatsPill(int endorsements, int downloads)
    {
        var whiteBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFC));
        return new Border
        {
            Padding = new Thickness(8, 3.5, 8, 3.5),
            CornerRadius = GetModBadgeRadius(),
            Background = new SolidColorBrush(Color.FromArgb(0xC6, 0x09, 0x0E, 0x1A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 4,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon
                            {
                                Glyph = "\uE8E1",
                                FontSize = 10.5,
                                Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24)),
                                VerticalAlignment = VerticalAlignment.Center
                            },
                            new TextBlock
                            {
                                Text = GameLibraryModService.FormatCount(endorsements),
                                FontSize = 10.8,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = whiteBrush,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        }
                    },
                    new Border
                    {
                        Width = 1,
                        Height = 10,
                        Background = new SolidColorBrush(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF)),
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 4,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon
                            {
                                Glyph = "\uE896",
                                FontSize = 10.5,
                                Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)),
                                VerticalAlignment = VerticalAlignment.Center
                            },
                            new TextBlock
                            {
                                Text = GameLibraryModService.FormatCount(downloads),
                                FontSize = 10.8,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = whiteBrush,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        }
                    }
                }
            }
        };
    }

    private static Border CreateModThumbnail(string? url, double width, double height)
    {
        var radius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 7));
        var container = new Grid { Width = width, Height = height };
        container.Children.Add(new FontIcon
        {
            Glyph = "\uEA86",
            FontSize = Math.Min(width, height) * 0.42,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.55,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });

        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            try
            {
                var img = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var bmp = new BitmapImage
                {
                    DecodePixelWidth = (int)Math.Ceiling(width * 2),
                    UriSource = uri
                };
                img.Source = bmp;
                container.Children.Add(img);
            }
            catch { }
        }

        return new Border
        {
            Width = width,
            Height = height,
            CornerRadius = radius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = container
        };
    }

    // =========================================================================
    //  1. 主视图：MOD 管理（对齐修改器 / OptiScaler 卡片视觉规范与操作范式）
    // =========================================================================

    private static Border CreateModStatTile(string label, string value, Brush valueBrush)
    {
        var radius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 7));
        return new Border
        {
            Padding = new Thickness(9, 7, 9, 7),
            CornerRadius = radius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock
                    {
                        Text = label,
                        FontSize = 10.2,
                        Foreground = LauncherPageTheme.MutedInk,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    },
                    new TextBlock
                    {
                        Text = value,
                        FontSize = 13.2,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = valueBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            }
        };
    }

    private static Grid CreateModGuideFeatureRow(UIElement icon, Color iconAccent, string title, string subtitle)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconBox = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = GetModBadgeRadius(),
            Background = new SolidColorBrush(Color.FromArgb(0x22, iconAccent.R, iconAccent.G, iconAccent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, iconAccent.R, iconAccent.G, iconAccent.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon
        };
        row.Children.Add(iconBox);

        var textCol = new StackPanel
        {
            Spacing = 1.5,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 12.2,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink
                },
                new TextBlock
                {
                    Text = subtitle,
                    FontSize = 11,
                    Foreground = LauncherPageTheme.MutedInk,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        Grid.SetColumn(textCol, 1);
        row.Children.Add(textCol);
        return row;
    }

    private Control BuildModManageCard(StackPanel host, GameLibraryEntry game, GameModConfig config)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var actionRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var deployDir = GameLibraryModService.ResolveDeployDirectory(game, config);
        var conflicts = GameLibraryModService.DetectConflicts(game.Id, config);
        var enabledCount = config.Mods.Count(m => m.Enabled);
        var updateCount = config.Mods.Count(m => m.HasUpdate);
        var totalSizeBytes = config.Mods.Sum(m => m.SizeBytes);

        // 1. 顶部主操作栏（对齐 OptiScaler 46px 高度、PanelOptionTag 主题切角与底边立体描边）
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var browseSubtext = !string.IsNullOrWhiteSpace(config.NexusGameName)
            ? $"Nexus Mods · {config.NexusGameName}"
            : "自动匹配 N 网专区 · 中文浏览与下载";

        var primaryBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Height = 46,
            Padding = new Thickness(12, 4, 12, 4),
            CornerRadius = actionRadius,
            Background = LauncherPageTheme.Accent,
            Foreground = LauncherPageTheme.OnAccent,
            BorderBrush = LauncherPageTheme.Accent,
            BorderThickness = new Thickness(1, 1, 1, 2),
            Content = new StackPanel
            {
                Spacing = 1,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 7,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children =
                        {
                            CreateNexusModsLogo(16, branded: false),
                            new TextBlock { Text = "浏览 N 网 MOD", FontSize = 13.8, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.OnAccent, VerticalAlignment = VerticalAlignment.Center }
                        }
                    },
                    new TextBlock
                    {
                        Text = browseSubtext,
                        FontSize = 10.4,
                        Foreground = LauncherPageTheme.OnAccent,
                        Opacity = 0.86,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                }
            }
        };
        AutomationProperties.SetName(primaryBtn, "浏览 N 网 MOD");
        primaryBtn.Click += (_, _) =>
        {
            if (_modBusy) return;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            OpenModBrowseView(game);
        };
        topRow.Children.Add(primaryBtn);

        var importBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 46,
            MinWidth = 74,
            Padding = new Thickness(11, 0, 11, 0),
            CornerRadius = actionRadius,
            Background = LauncherPageTheme.Card,
            Foreground = LauncherPageTheme.Ink,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE8E5", FontSize = 13, Foreground = LauncherPageTheme.Ink },
                    new TextBlock { Text = "导入", FontSize = 12.8, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink }
                }
            }
        };
        AutomationProperties.SetName(importBtn, "导入本地 MOD");
        ToolTipService.SetToolTip(importBtn, "导入本地压缩包 / 文件夹 / 扫描下载目录");
        importBtn.Click += async (_, _) => await OpenModImportChooserAsync(game);
        Grid.SetColumn(importBtn, 1);
        topRow.Children.Add(importBtn);

        var settingsBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Width = 46,
            Height = 46,
            Padding = new Thickness(0),
            CornerRadius = actionRadius,
            Background = LauncherPageTheme.Card,
            Foreground = LauncherPageTheme.Ink,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2),
            Content = new FontIcon { Glyph = "\uE713", FontSize = 15, Foreground = LauncherPageTheme.Ink }
        };
        AutomationProperties.SetName(settingsBtn, "MOD 设置");
        ToolTipService.SetToolTip(settingsBtn, "配置 Nexus 账号、游戏专区与部署目录");
        settingsBtn.Click += (_, _) =>
        {
            if (_modBusy) return;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            _modSubView = ModSubView.Settings;
            RebuildModSectionOnly(focusContent: true);
        };
        Grid.SetColumn(settingsBtn, 2);
        topRow.Children.Add(settingsBtn);
        host.Children.Add(topRow);

        // 2. 动态进度 / 状态提示条
        host.Children.Add(CreateModStatusBanner());

        // 3. 状态总览仪表盘卡片（N网账号状态 + 指标概览 + 一键打开部署目录 + 快捷操作）
        var summaryStack = new StackPanel { Spacing = 10 };

        // 3a) 顶行：N 网专区标题 + 右侧账号状态 / 一键登录胶囊
        var dashHeader = new Grid { ColumnSpacing = 8 };
        dashHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dashHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dashLeft = new Grid { ColumnSpacing = 7, VerticalAlignment = VerticalAlignment.Center };
        dashLeft.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dashLeft.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dashLeft.Children.Add(CreateNexusModsLogo(16, branded: true));
        var dashTitle = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(config.NexusGameName) ? config.NexusGameName : "MOD 管理总览",
            FontSize = 12.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(dashTitle, 1);
        dashLeft.Children.Add(dashTitle);
        dashHeader.Children.Add(dashLeft);

        var accountBadgeHost = new Border { VerticalAlignment = VerticalAlignment.Center };
        void RefreshAccountBadge()
        {
            var webSession = NexusWebSessionService.Load();
            var isLoggedInAny = _nexusUserInfo?.IsPremium == true || webSession.IsLoggedIn;
            if (isLoggedInAny)
            {
                var accountText = _nexusUserInfo?.IsPremium == true
                    ? $"Premium · {_nexusUserInfo.Name}"
                    : (!string.IsNullOrWhiteSpace(webSession.Username) ? $"已登录 · {webSession.Username}" : "已登录 N网");
                accountBadgeHost.Child = CreateModTagBadge($"● {accountText}", Color.FromArgb(0xFF, 0x34, 0xD3, 0x99), maxTextWidth: 150, toolTip: accountText);
            }
            else
            {
                var nexusOrange = LauncherPageTheme.ReadableColor(Color.FromArgb(0xFF, 0xFB, 0x92, 0x3C));
                var quickLoginBtn = new Button
                {
                    MinHeight = 26,
                    Padding = new Thickness(9, 3, 9, 3),
                    CornerRadius = GetModBadgeRadius(),
                    Background = new SolidColorBrush(Color.FromArgb(0x22, 0xF9, 0x73, 0x16)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, nexusOrange.R, nexusOrange.G, nexusOrange.B)),
                    BorderThickness = new Thickness(1),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 5,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon { Glyph = "\uE77B", FontSize = 10.5, Foreground = new SolidColorBrush(nexusOrange) },
                            new TextBlock { Text = "登录 N网", FontSize = 10.8, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(nexusOrange) }
                        }
                    }
                };
                AutomationProperties.SetName(quickLoginBtn, "登录 Nexus Mods 账号");
                ToolTipService.SetToolTip(quickLoginBtn, "软件内弹窗登录一次永久记住，下载 MOD 自动接管并安装");
                quickLoginBtn.Click += async (_, _) => await OpenNexusPopupLoginAsync();
                accountBadgeHost.Child = quickLoginBtn;
            }
        }
        RefreshAccountBadge();
        _refreshModAccountBadge = RefreshAccountBadge;
        Grid.SetColumn(accountBadgeHost, 1);
        dashHeader.Children.Add(accountBadgeHost);
        summaryStack.Children.Add(dashHeader);

        // 3b) 3 格紧凑统计指标条（已装 MOD 时展示，直观醒目）
        if (config.Mods.Count > 0)
        {
            var statsGrid = new Grid { ColumnSpacing = 7 };
            statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var enabledTile = CreateModStatTile(
                "已启用",
                $"{enabledCount} / {config.Mods.Count}",
                enabledCount > 0 ? LauncherPageTheme.Success : LauncherPageTheme.MutedInk);
            statsGrid.Children.Add(enabledTile);

            var sizeTile = CreateModStatTile(
                "占用空间",
                GameLibraryModService.FormatFileSize(totalSizeBytes),
                LauncherPageTheme.Ink);
            Grid.SetColumn(sizeTile, 1);
            statsGrid.Children.Add(sizeTile);

            var (healthValue, healthBrush) = conflicts.Count > 0
                ? ($"{conflicts.Count} 处冲突", LauncherPageTheme.ReadableStatus(LauncherPageTheme.Warning))
                : (updateCount > 0
                    ? ($"{updateCount} 可更新", new SolidColorBrush(LauncherPageTheme.ReadableColor(Color.FromArgb(0xFF, 0xFB, 0x92, 0x3C))))
                    : ("正常无冲突", LauncherPageTheme.Success));
            var healthTile = CreateModStatTile("运行状态", healthValue, healthBrush);
            Grid.SetColumn(healthTile, 2);
            statsGrid.Children.Add(healthTile);

            summaryStack.Children.Add(statsGrid);
        }

        // 3c) 可点击的部署目录条（点击直接打开资源管理器，无需单独占一个按钮位）
        var deployRowGrid = new Grid { ColumnSpacing = 8 };
        deployRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        deployRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        deployRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        deployRowGrid.Children.Add(new FontIcon
        {
            Glyph = "\uE8B7",
            FontSize = 12.5,
            Foreground = !string.IsNullOrWhiteSpace(deployDir) ? LauncherPageTheme.Accent : LauncherPageTheme.Warning,
            VerticalAlignment = VerticalAlignment.Center
        });
        var deployPathBlock = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(deployDir)
                ? deployDir
                : "未识别到游戏目录，点击前往设置指定部署目录",
            FontSize = 11.2,
            Foreground = !string.IsNullOrWhiteSpace(deployDir) ? LauncherPageTheme.MutedInk : LauncherPageTheme.Warning,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(deployPathBlock, 1);
        deployRowGrid.Children.Add(deployPathBlock);

        var openGlyph = new FontIcon
        {
            Glyph = !string.IsNullOrWhiteSpace(deployDir) ? "\uE8A7" : "\uE713",
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(openGlyph, 2);
        deployRowGrid.Children.Add(openGlyph);

        var deployDirBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 32,
            Padding = new Thickness(9, 5, 9, 5),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 7)),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = deployRowGrid
        };
        AutomationProperties.SetName(deployDirBtn, !string.IsNullOrWhiteSpace(deployDir) ? "打开 MOD 部署目录" : "设置 MOD 部署目录");
        ToolTipService.SetToolTip(deployDirBtn, !string.IsNullOrWhiteSpace(deployDir) ? $"点击打开目录：{deployDir}" : "前往 MOD 设置指定游戏目录");
        deployDirBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(deployDir) && Directory.Exists(deployDir))
            {
                OpenFolderExternal(deployDir);
            }
            else
            {
                _modSubView = ModSubView.Settings;
                RebuildModSectionOnly(focusContent: true);
            }
        };
        summaryStack.Children.Add(deployDirBtn);

        // 3d) 底部 2 栏宽敞快捷操作行（有已装 MOD 时展示 检查更新 + 全部启用/禁用）
        if (config.Mods.Count > 0)
        {
            var quickRow = new Grid { ColumnSpacing = 8 };
            quickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            quickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var checkUpdateBtn = SecondaryIconButton("检查更新", "\uE72C", () => CheckModUpdatesAsync(game));
            checkUpdateBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            quickRow.Children.Add(checkUpdateBtn);

            var allEnabled = enabledCount == config.Mods.Count;
            var toggleAllBtn = SecondaryIconButton(
                allEnabled ? "全部禁用" : "全部启用",
                allEnabled ? "\uE711" : "\uE73E",
                () => ToggleAllModsAsync(game, enable: !allEnabled));
            toggleAllBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(toggleAllBtn, 1);
            quickRow.Children.Add(toggleAllBtn);

            summaryStack.Children.Add(quickRow);
        }

        host.Children.Add(CreateDetailCard(summaryStack));

        // 4. 空态精致引导卡 / 已安装 MOD 列表
        if (config.Mods.Count == 0)
        {
            var guide = new StackPanel { Spacing = 10 };
            guide.Children.Add(CreateModGuideFeatureRow(
                CreateNexusModsLogo(15, branded: true),
                Color.FromArgb(0xFF, 0xF9, 0x73, 0x16),
                "N 网直连浏览与中文翻译",
                "点击上方「浏览 N 网 MOD」自动匹配游戏专区，标题、简介与说明实时中文化。"));
            guide.Children.Add(CreateModGuideFeatureRow(
                new FontIcon { Glyph = "\uE896", FontSize = 13.5, Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)) },
                Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8),
                "软件内自动下载与智能路径",
                "登录一次永久记住，下载后自动解析 MOD 说明与游戏引擎目录并解压部署。"));
            guide.Children.Add(CreateModGuideFeatureRow(
                new FontIcon { Glyph = "\uE72E", FontSize = 13.5, Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x34, 0xD3, 0x99)) },
                Color.FromArgb(0xFF, 0x34, 0xD3, 0x99),
                "原文件备份与一键还原",
                "覆盖游戏原文件前自动备份，随时禁用或卸载即可干净恢复原版文件。"));
            host.Children.Add(CreateDetailCard(guide));
            return primaryBtn;
        }

        var listHeader = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        listHeader.Children.Add(CreateSectionHeader($"已安装 MOD（{config.Mods.Count}）", "\uEA86"));
        if (config.Mods.Count > 1)
        {
            var orderTip = new TextBlock
            {
                Text = "越靠下优先级越高",
                FontSize = 10.8,
                Foreground = LauncherPageTheme.MutedInk,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(orderTip, 1);
            listHeader.Children.Add(orderTip);
        }
        host.Children.Add(listHeader);

        for (var i = 0; i < config.Mods.Count; i++)
        {
            var mod = config.Mods[i];
            conflicts.TryGetValue(mod.Id, out var conflict);
            host.Children.Add(BuildInstalledModItemCard(game, mod, i, config.Mods.Count, conflict));
        }

        return primaryBtn;
    }

    private Border BuildInstalledModItemCard(
        GameLibraryEntry game,
        InstalledModRecord mod,
        int index,
        int totalCount,
        ModConflictInfo? conflict)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var smallBtnRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 7));
        var root = new StackPanel { Spacing = 9 };

        // 顶部信息 + 开关
        var top = new Grid { ColumnSpacing = 11 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 缩略图 + 左下角序号角标
        var thumbWrap = new Grid { Width = 56, Height = 56 };
        var thumb = CreateModThumbnail(mod.ThumbnailUrl, 56, 56);
        if (!mod.Enabled) thumb.Opacity = 0.56;
        thumbWrap.Children.Add(thumb);

        if (totalCount > 1)
        {
            thumbWrap.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(3),
                Padding = new Thickness(4, 0.5, 4, 0.5),
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x09, 0x0E, 0x1A)),
                Child = new TextBlock
                {
                    Text = $"#{index + 1}",
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xF1, 0xF5, 0xF9))
                }
            });
        }
        top.Children.Add(thumbWrap);

        var infoStack = new StackPanel { Spacing = 3.5, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(new TextBlock
        {
            Text = mod.Name,
            FontSize = 13.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            Opacity = mod.Enabled ? 1.0 : 0.68,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(mod.Version)) metaParts.Add($"v{mod.Version}");
        if (!string.IsNullOrWhiteSpace(mod.Author)) metaParts.Add(mod.Author);
        metaParts.Add($"{mod.FileCount} 文件");
        metaParts.Add(GameLibraryModService.FormatFileSize(mod.SizeBytes));

        infoStack.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", metaParts),
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        // 徽章行（自动换行，防窄屏下多徽章溢出裁切）
        var badges = new Controls.GameLibraryWrapPanel { Margin = new Thickness(0, 0, 0, -4) };
        void AddBadge(Border b)
        {
            b.Margin = new Thickness(0, 0, 5, 4);
            badges.Children.Add(b);
        }
        if (mod.HasUpdate)
            AddBadge(CreateModTagBadge($"有新版 v{mod.LatestVersion}", Color.FromArgb(0xFF, 0xFB, 0x92, 0x3C)));
        if (conflict is not null)
            AddBadge(CreateModTagBadge($"冲突 {conflict.ConflictFileCount} 文件", Color.FromArgb(0xFF, 0xF8, 0x71, 0x71)));
        if (!string.IsNullOrWhiteSpace(mod.TargetSubPath))
            AddBadge(CreateModTagBadge($"→ {mod.TargetSubPath}", Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8), maxTextWidth: 168, toolTip: $"部署子路径：{mod.TargetSubPath}"));
        if (mod.NexusModId is > 0 && badges.Children.Count == 0)
            AddBadge(CreateModTagBadge($"Nexus #{mod.NexusModId}", Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8)));
        if (badges.Children.Count > 0)
            infoStack.Children.Add(badges);

        Grid.SetColumn(infoStack, 1);
        top.Children.Add(infoStack);

        var toggle = new ToggleSwitch
        {
            IsOn = mod.Enabled,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(toggle, $"启用或禁用 MOD {mod.Name}");
        var suppressToggle = false;
        toggle.Toggled += async (_, _) =>
        {
            if (suppressToggle) return;
            var opSeq = BeginModOp(game.Id);
            if (opSeq == 0)
            {
                suppressToggle = true;
                toggle.IsOn = mod.Enabled;
                suppressToggle = false;
                return;
            }
            var targetState = toggle.IsOn;
            try
            {
                ShowModBanner(targetState ? $"正在部署「{mod.Name}」…" : $"正在禁用并还原「{mod.Name}」…", indeterminate: true);
                var (ok, msg) = await Task.Run(() => GameLibraryModService.SetModEnabled(game, mod.Id, targetState));
                if (!IsCurrentModOp(opSeq, game.Id)) return;
                if (SettingsService.Current.UiSoundEnabled)
                    UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
                SetStatus(msg);
                RebuildModSectionOnly(focusContent: false, preserveScroll: true);
            }
            finally
            {
                EndModOp(opSeq, game.Id);
            }
        };
        Grid.SetColumn(toggle, 2);
        top.Children.Add(toggle);
        root.Children.Add(top);

        // 底部紧凑操作栏（带细分割线，视觉层次更清爽）
        var actions = new Grid { ColumnSpacing = 6 };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var manageBtn = SecondaryIconButton(
            mod.HasUpdate ? "更新与管理" : "管理",
            mod.HasUpdate ? "\uE896" : "\uE712",
            () => OpenInstalledModManageDialogAsync(game, mod, index, totalCount, conflict));
        manageBtn.MinHeight = 32;
        manageBtn.Padding = new Thickness(10, 4, 10, 4);
        manageBtn.CornerRadius = smallBtnRadius;
        manageBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        actions.Children.Add(manageBtn);

        if (mod.NexusModId is > 0 && mod.NexusGameId is > 0 && !string.IsNullOrWhiteSpace(mod.NexusGameDomain))
        {
            var viewNexusBtn = new Button
            {
                MinHeight = 32,
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = smallBtnRadius,
                Background = LauncherPageTheme.Surface,
                Foreground = LauncherPageTheme.Ink,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        CreateNexusModsLogo(13.5, branded: true),
                        new TextBlock
                        {
                            Text = "N网",
                            FontSize = 11.8,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = LauncherPageTheme.Ink,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            AutomationProperties.SetName(viewNexusBtn, $"在 N 网查看 {mod.Name}");
            ToolTipService.SetToolTip(viewNexusBtn, "查看该 MOD 的 Nexus Mods 详情与文件");
            viewNexusBtn.Click += (_, _) =>
            {
                var stub = new NexusModSummary(
                    mod.NexusModId.Value, mod.NexusGameId.Value, mod.NexusGameDomain!,
                    mod.Name, mod.Summary, mod.Author, mod.Version, mod.Category,
                    0, 0, mod.ThumbnailUrl, mod.ThumbnailUrl, mod.UpdatedAt, false);
                OpenNexusModDetailView(game, stub, returnToManage: true);
            };
            Grid.SetColumn(viewNexusBtn, 1);
            actions.Children.Add(viewNexusBtn);
        }
        else
        {
            var folderBtn = SecondaryIconButton("文件", "\uE8B7", () =>
            {
                OpenFolderExternal(GameLibraryModService.GetModStagingDir(game.Id, mod));
                return Task.CompletedTask;
            });
            folderBtn.MinHeight = 32;
            folderBtn.Padding = new Thickness(10, 4, 10, 4);
            folderBtn.CornerRadius = smallBtnRadius;
            Grid.SetColumn(folderBtn, 1);
            actions.Children.Add(folderBtn);
        }

        var delBtn = DangerActionButton("卸载", "\uE74D", () => ConfirmUninstallModAsync(game, mod));
        delBtn.MinHeight = 32;
        delBtn.Padding = new Thickness(10, 4, 10, 4);
        delBtn.CornerRadius = smallBtnRadius;
        Grid.SetColumn(delBtn, 2);
        actions.Children.Add(delBtn);

        root.Children.Add(new Border
        {
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Child = actions
        });

        var card = CreateDetailCard(root);
        if (conflict is not null)
            card.BorderBrush = LauncherPageTheme.Warning;
        else if (mod.Enabled)
            card.BorderBrush = LauncherPageTheme.AccentBorder;
        return card;
    }

    // =========================================================================
    //  2. 子视图：N 网浏览与搜索
    // =========================================================================

    private void OpenModBrowseView(GameLibraryEntry game, bool returnToBigScreen = false)
    {
        _modSubView = ModSubView.Browse;
        _modBrowseReturnToBigScreen = returnToBigScreen;
        var config = GameLibraryModService.LoadConfig(game.Id);
        _currentModConfig = config;
        var needAutoMatch = string.IsNullOrWhiteSpace(config.NexusGameDomain) && !_modAutoMatchAttempted;
        var needLoadPage = !string.IsNullOrWhiteSpace(config.NexusGameDomain)
            && (!string.Equals(_modBrowseLoadedForDomain, config.NexusGameDomain, StringComparison.OrdinalIgnoreCase)
                || _modBrowseItems.Count == 0);
        if (needAutoMatch || needLoadPage)
        {
            _modBrowseLoading = true;
            _modBrowseError = null;
        }
        RebuildModSectionOnly(focusContent: true);
        if (needAutoMatch)
            _ = AutoMatchAndLoadBrowseAsync(game, skipInitialRebuild: true);
        else if (needLoadPage)
            _ = LoadNexusBrowsePageAsync(game, page: 0, skipInitialRebuild: true);
    }

    private void EnsureModBrowseLoaded(GameLibraryEntry game, GameModConfig? config = null)
    {
        config ??= GameLibraryModService.LoadConfig(game.Id);
        _currentModConfig = config;
        if (string.IsNullOrWhiteSpace(config.NexusGameDomain))
        {
            if (!_modAutoMatchAttempted)
                _ = AutoMatchAndLoadBrowseAsync(game);
        }
        else if (!string.Equals(_modBrowseLoadedForDomain, config.NexusGameDomain, StringComparison.OrdinalIgnoreCase)
                 || _modBrowseItems.Count == 0)
        {
            _ = LoadNexusBrowsePageAsync(game, page: 0);
        }
    }

    private Control BuildModBrowsePage(StackPanel host, GameLibraryEntry game, GameModConfig config)
    {
        CancelModTranslations();
        _modBrowseTranslationBindings.Clear();
        _modTranslateStateLabel = null;

        var theme = SettingsService.Current.EffectiveTileTheme;
        var controlRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));

        // 1. 顶部精简导航条：返回 + 游戏标题 + 切换游戏 / 网页版图标按钮
        var headerRow = new Grid { ColumnSpacing = 8 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (!string.IsNullOrWhiteSpace(config.NexusGameDomain))
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var backBtn = new Button
        {
            MinWidth = 38,
            MinHeight = 36,
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = controlRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new FontIcon { Glyph = "\uE72B", FontSize = 14, Foreground = LauncherPageTheme.Ink }
        };
        var backLabel = _modBrowseReturnToBigScreen && IsBigScreenMode ? "返回全屏游戏库" : "返回 MOD 管理";
        AutomationProperties.SetName(backBtn, backLabel);
        ToolTipService.SetToolTip(backBtn, backLabel);
        backBtn.Click += (_, _) => CloseModSubView();
        headerRow.Children.Add(backBtn);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        titleStack.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(config.NexusGameName) ? config.NexusGameName : "Nexus Mods",
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var browseSubtitleRow = new Grid { ColumnSpacing = 5, VerticalAlignment = VerticalAlignment.Center };
        browseSubtitleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        browseSubtitleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        browseSubtitleRow.Children.Add(CreateNexusModsLogo(13, branded: true));
        var browseSubtitleText = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(config.NexusGameDomain)
                ? $"Nexus Mods · {config.NexusGameDomain}"
                : "正在匹配 N 网游戏专区",
            FontSize = 10.8,
            Foreground = LauncherPageTheme.MutedInk,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(browseSubtitleText, 1);
        browseSubtitleRow.Children.Add(browseSubtitleText);
        titleStack.Children.Add(browseSubtitleRow);
        Grid.SetColumn(titleStack, 1);
        headerRow.Children.Add(titleStack);

        var switchGameBtn = new Button
        {
            MinWidth = 38,
            MinHeight = 36,
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = controlRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new FontIcon { Glyph = "\uE8AB", FontSize = 14, Foreground = LauncherPageTheme.Ink }
        };
        AutomationProperties.SetName(switchGameBtn, "切换绑定的 N 网游戏");
        ToolTipService.SetToolTip(switchGameBtn, "切换绑定的 N 网游戏");
        switchGameBtn.Click += async (_, _) => await OpenSelectNexusGameDialogAsync(game);
        Grid.SetColumn(switchGameBtn, 2);
        headerRow.Children.Add(switchGameBtn);

        if (!string.IsNullOrWhiteSpace(config.NexusGameDomain))
        {
            var openSiteBtn = new Button
            {
                MinWidth = 38,
                MinHeight = 36,
                Padding = new Thickness(10, 6, 10, 6),
                CornerRadius = controlRadius,
                Background = LauncherPageTheme.Card,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Content = new FontIcon { Glyph = "\uE8A7", FontSize = 14, Foreground = LauncherPageTheme.Ink }
            };
            AutomationProperties.SetName(openSiteBtn, "在浏览器打开 N 网专区");
            ToolTipService.SetToolTip(openSiteBtn, "在浏览器打开 N 网游戏专区");
            openSiteBtn.Click += (_, _) => OpenUrlExternal(NexusModsClient.GetGamePageUrl(config.NexusGameDomain!));
            Grid.SetColumn(openSiteBtn, 3);
            headerRow.Children.Add(openSiteBtn);
        }
        host.Children.Add(headerRow);

        host.Children.Add(CreateModStatusBanner());

        // 2. 独立搜索栏（顶部单独一行，清爽简洁，支持直接输中文自动译成英文搜 N 网）
        var searchRow = new Grid { ColumnSpacing = 8 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (!string.IsNullOrWhiteSpace(_modSearchQuery))
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var searchBox = new TextBox
        {
            Text = _modSearchQuery,
            PlaceholderText = "搜索 MOD（支持中文自动翻译检索）…",
            CornerRadius = controlRadius,
            MinHeight = 38,
            Padding = new Thickness(11, 8, 11, 7)
        };
        AutomationProperties.SetName(searchBox, "搜索 Nexus Mods 关键词");
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                _modSearchQuery = searchBox.Text.Trim();
                _ = LoadNexusBrowsePageAsync(game, page: 0);
                e.Handled = true;
            }
        };
        searchRow.Children.Add(searchBox);

        var nextSearchCol = 1;
        if (!string.IsNullOrWhiteSpace(_modSearchQuery))
        {
            var clearBtn = new Button
            {
                MinWidth = 38,
                MinHeight = 38,
                Padding = new Thickness(10, 6, 10, 6),
                CornerRadius = controlRadius,
                Background = LauncherPageTheme.Card,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Content = new FontIcon { Glyph = "\uE711", FontSize = 13, Foreground = LauncherPageTheme.MutedInk }
            };
            AutomationProperties.SetName(clearBtn, "清空搜索关键词");
            clearBtn.Click += (_, _) =>
            {
                _modSearchQuery = "";
                _modTranslatedSearchTerm = null;
                _ = LoadNexusBrowsePageAsync(game, page: 0);
            };
            Grid.SetColumn(clearBtn, nextSearchCol++);
            searchRow.Children.Add(clearBtn);
        }

        var searchBtn = new Button
        {
            MinWidth = 48,
            MinHeight = 38,
            Padding = new Thickness(14, 6, 14, 6),
            CornerRadius = controlRadius,
            Background = LauncherPageTheme.Accent,
            Foreground = LauncherPageTheme.OnAccent,
            BorderThickness = new Thickness(0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE721", FontSize = 13, Foreground = LauncherPageTheme.OnAccent },
                    new TextBlock { Text = "搜索", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.OnAccent }
                }
            }
        };
        AutomationProperties.SetName(searchBtn, "搜索 MOD");
        searchBtn.Click += (_, _) =>
        {
            _modSearchQuery = searchBox.Text.Trim();
            _ = LoadNexusBrowsePageAsync(game, page: 0);
        };
        Grid.SetColumn(searchBtn, nextSearchCol);
        searchRow.Children.Add(searchBtn);
        host.Children.Add(searchRow);

        // 3. 独立排序与类型分段栏（一体化分段胶囊容器：4 排序标签 + 更多分类下拉筛选）
        var sortBar = new Grid { ColumnSpacing = 3 };
        var sortInnerRadius = new CornerRadius(Math.Max(0, GameThemeVisuals.PanelCornerRadius(theme, 6)));
        var sortTabs = new (NexusModSort Sort, string Label, string FullName)[]
        {
            (NexusModSort.Endorsements, "热门", "热门赞赏"),
            (NexusModSort.Downloads, "下载", "最多下载"),
            (NexusModSort.Updated, "更新", "最近更新"),
            (NexusModSort.Created, "最新", "最新发布")
        };
        for (var i = 0; i < sortTabs.Length; i++)
        {
            sortBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tab = sortTabs[i];
            var active = _modBrowseSort == tab.Sort;
            var tabBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                MinWidth = 0,
                MinHeight = 32,
                Padding = new Thickness(4, 4, 4, 4),
                CornerRadius = sortInnerRadius,
                Background = active ? LauncherPageTheme.Accent : new SolidColorBrush(Color.FromArgb(0x00, 0x00, 0x00, 0x00)),
                Foreground = active ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk,
                BorderThickness = new Thickness(0),
                Content = new TextBlock
                {
                    Text = tab.Label,
                    FontSize = 11.5,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = active ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            AutomationProperties.SetName(tabBtn, $"按{tab.FullName}排序");
            ToolTipService.SetToolTip(tabBtn, tab.FullName);
            var capturedSort = tab.Sort;
            tabBtn.Click += (_, _) =>
            {
                if (_modBrowseSort == capturedSort) return;
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
                _modBrowseSort = capturedSort;
                _modSearchQuery = searchBox.Text.Trim();
                _ = LoadNexusBrowsePageAsync(game, page: 0);
            };
            Grid.SetColumn(tabBtn, i);
            sortBar.Children.Add(tabBtn);
        }

        // 第 5 个分类：更多分类（给中文分类名留足宽度）
        sortBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.55, GridUnitType.Star) });
        var hasCategoryFilter = !string.IsNullOrWhiteSpace(_modBrowseCategory);
        var activeCategoryLabel = hasCategoryFilter
            ? FormatModCategoryDisplayName(_modBrowseCategory!)
            : "更多分类";
        var moreCatForeground = hasCategoryFilter ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;

        var moreCatContent = new Grid
        {
            ColumnSpacing = 3,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        moreCatContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        moreCatContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var moreCatLabel = new TextBlock
        {
            Text = activeCategoryLabel,
            FontSize = 11.3,
            FontWeight = hasCategoryFilter ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = moreCatForeground,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var moreCatChevron = new FontIcon
        {
            Glyph = "\uE70D",
            FontSize = 8.5,
            Foreground = moreCatForeground,
            VerticalAlignment = VerticalAlignment.Center
        };
        moreCatContent.Children.Add(moreCatLabel);
        Grid.SetColumn(moreCatChevron, 1);
        moreCatContent.Children.Add(moreCatChevron);

        var catFlyout = BuildModCategoryMenuFlyout(game, config, searchBox, controlRadius);
        var moreCatBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MinWidth = 0,
            MinHeight = 32,
            Padding = new Thickness(5, 4, 5, 4),
            CornerRadius = sortInnerRadius,
            Background = hasCategoryFilter
                ? LauncherPageTheme.AccentTint
                : new SolidColorBrush(Color.FromArgb(0x00, 0x00, 0x00, 0x00)),
            Foreground = moreCatForeground,
            BorderBrush = hasCategoryFilter ? LauncherPageTheme.AccentBorder : null,
            BorderThickness = hasCategoryFilter ? new Thickness(1) : new Thickness(0),
            Content = moreCatContent,
            Flyout = catFlyout
        };
        AutomationProperties.SetName(moreCatBtn, hasCategoryFilter ? $"更多分类：当前已选{activeCategoryLabel}" : "更多分类：下拉选择 MOD 类型");
        ToolTipService.SetToolTip(moreCatBtn, hasCategoryFilter
            ? $"当前 MOD 类型：{activeCategoryLabel}（点击下拉切换或清除）"
            : "点击下拉选择 MOD 类型（界面菜单、动作动画、模型材质等）");
        Grid.SetColumn(moreCatBtn, sortTabs.Length);
        sortBar.Children.Add(moreCatBtn);
        _modCategoryFlyoutAnchor = moreCatBtn;

        host.Children.Add(new Border
        {
            Padding = new Thickness(3),
            CornerRadius = controlRadius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = sortBar
        });

        // 4. 列表区
        if (_modBrowseLoading)
        {
            var loadingStack = new StackPanel
            {
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(0, 26, 0, 26),
                Children =
                {
                    new ProgressRing { IsActive = true, Width = 30, Height = 30 },
                    new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(config.NexusGameDomain)
                            ? "正在匹配 Nexus Mods 游戏专区…"
                            : "正在从 Nexus Mods 加载 MOD 列表…",
                        FontSize = 12.2,
                        Foreground = LauncherPageTheme.MutedInk
                    }
                }
            };
            host.Children.Add(CreateDetailCard(loadingStack));
            return backBtn;
        }

        if (string.IsNullOrWhiteSpace(config.NexusGameDomain))
        {
            var unmatched = new StackPanel { Spacing = 8 };
            unmatched.Children.Add(new TextBlock
            {
                Text = _modBrowseError ?? $"未能自动匹配到「{game.DisplayName}」对应的 Nexus Mods 游戏专区，请手动搜索并选择游戏。",
                FontSize = 12,
                LineHeight = 19,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap
            });
            var pickBtn = SecondaryIconButton("手动搜索并绑定 N 网游戏", "\uE721", () => OpenSelectNexusGameDialogAsync(game));
            pickBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            unmatched.Children.Add(pickBtn);
            host.Children.Add(CreateDetailCard(unmatched));
            return pickBtn;
        }

        if (!string.IsNullOrWhiteSpace(_modBrowseError))
        {
            var errStack = new StackPanel { Spacing = 8 };
            errStack.Children.Add(new TextBlock
            {
                Text = _modBrowseError,
                FontSize = 12,
                Foreground = LauncherPageTheme.Warning,
                TextWrapping = TextWrapping.Wrap
            });
            var retryBtn = SecondaryIconButton("重试加载", "\uE72C", () => LoadNexusBrowsePageAsync(game, _modBrowsePage));
            retryBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            errStack.Children.Add(retryBtn);
            host.Children.Add(CreateDetailCard(errStack));
            return retryBtn;
        }

        if (_modBrowseItems.Count == 0)
        {
            var emptyStack = new StackPanel { Spacing = 8 };
            var emptyMsg = hasCategoryFilter
                ? (string.IsNullOrWhiteSpace(_modSearchQuery)
                    ? $"「{activeCategoryLabel}」分类下暂无可显示的 MOD。"
                    : (!string.IsNullOrWhiteSpace(_modTranslatedSearchTerm)
                        ? $"在「{activeCategoryLabel}」分类下未找到与「{_modSearchQuery}」（译为 \"{_modTranslatedSearchTerm}\"）匹配的 MOD。"
                        : $"在「{activeCategoryLabel}」分类下未找到包含「{_modSearchQuery}」的 MOD。"))
                : (string.IsNullOrWhiteSpace(_modSearchQuery)
                    ? "该游戏在 Nexus Mods 暂无可显示的 MOD。"
                    : (!string.IsNullOrWhiteSpace(_modTranslatedSearchTerm)
                        ? $"未找到与「{_modSearchQuery}」（译为 \"{_modTranslatedSearchTerm}\"）匹配的 MOD，请尝试换个关键词。"
                        : $"未找到包含「{_modSearchQuery}」的 MOD，请尝试更简短的关键词。"));
            emptyStack.Children.Add(new TextBlock
            {
                Text = emptyMsg,
                FontSize = 12,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap
            });
            if (hasCategoryFilter)
            {
                var clearCatBtn = SecondaryIconButton("查看全部类型", "\uE711", () =>
                {
                    _modBrowseCategory = null;
                    _modSearchQuery = searchBox.Text.Trim();
                    return LoadNexusBrowsePageAsync(game, page: 0);
                });
                clearCatBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
                emptyStack.Children.Add(clearCatBtn);
            }
            host.Children.Add(CreateDetailCard(emptyStack));
            return searchBox;
        }

        var totalPages = Math.Max(1, (_modBrowseTotalCount + ModBrowsePageSize - 1) / ModBrowsePageSize);

        // 统计与中英文切换条
        var metaRow = new Grid { ColumnSpacing = 8, Margin = new Thickness(2, 0, 2, 0) };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var countText = $"共 {_modBrowseTotalCount:N0} 个 · 第 {_modBrowsePage + 1}/{totalPages} 页";
        if (hasCategoryFilter)
            countText += $" · 类型：{activeCategoryLabel}";
        if (!string.IsNullOrWhiteSpace(_modTranslatedSearchTerm))
            countText += $" · 已译为 \"{_modTranslatedSearchTerm}\"";
        metaRow.Children.Add(new TextBlock
        {
            Text = countText,
            FontSize = 11.2,
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var translateStateText = new TextBlock
        {
            Text = _modTranslateToChinese ? "中文译文" : "英文原版",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = _modTranslateToChinese ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk
        };
        var translateIcon = new FontIcon
        {
            Glyph = "\uE8C1",
            FontSize = 11.5,
            Foreground = _modTranslateToChinese ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk
        };
        _modTranslateStateLabel = translateStateText;
        var langToggleBtn = new Button
        {
            MinHeight = 26,
            Padding = new Thickness(9, 3, 9, 3),
            CornerRadius = GetModBadgeRadius(),
            Background = LauncherPageTheme.Card,
            BorderBrush = _modTranslateToChinese ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    translateIcon,
                    translateStateText
                }
            }
        };
        AutomationProperties.SetName(langToggleBtn, "切换中文翻译与英文原文");
        langToggleBtn.Click += (_, _) =>
        {
            _modTranslateToChinese = !_modTranslateToChinese;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);

            var zh = _modTranslateToChinese;
            var fg = zh ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
            var border = zh ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            translateStateText.Text = zh ? "中文译文" : "英文原版";
            translateStateText.Foreground = fg;
            translateIcon.Foreground = fg;
            langToggleBtn.BorderBrush = border;
            RestControlBorders.Remove(langToggleBtn);
            RestControlBorders.Add(langToggleBtn, new RestBorder(border, langToggleBtn.BorderThickness));

            if (!string.IsNullOrWhiteSpace(_modBrowseCategory))
                moreCatLabel.Text = FormatModCategoryDisplayName(_modBrowseCategory);

            if (!zh)
                CancelModTranslations();

            foreach (var b in _modBrowseTranslationBindings)
            {
                if (zh)
                {
                    var zhTitle = ModTranslationService.TryGetCachedZh(b.Mod.Name);
                    b.TitleBlock.Text = !string.IsNullOrWhiteSpace(zhTitle) ? zhTitle : b.Mod.Name;
                    b.OriginalTitleBlock.Visibility = !string.IsNullOrWhiteSpace(zhTitle)
                        && !string.Equals(zhTitle, b.Mod.Name, StringComparison.OrdinalIgnoreCase)
                            ? Visibility.Visible
                            : Visibility.Collapsed;
                    if (b.SummaryBlock is not null && !string.IsNullOrWhiteSpace(b.Mod.Summary))
                    {
                        var zhSum = ModTranslationService.TryGetCachedZh(b.Mod.Summary);
                        b.SummaryBlock.Text = !string.IsNullOrWhiteSpace(zhSum) ? zhSum : b.Mod.Summary;
                    }
                    if (b.CategoryBlock is not null && !string.IsNullOrWhiteSpace(b.Mod.Category))
                        b.CategoryBlock.Text = ModTranslationService.TranslateCategoryInstant(b.Mod.Category);
                }
                else
                {
                    b.TitleBlock.Text = b.Mod.Name;
                    b.OriginalTitleBlock.Visibility = Visibility.Collapsed;
                    if (b.SummaryBlock is not null && !string.IsNullOrWhiteSpace(b.Mod.Summary))
                        b.SummaryBlock.Text = b.Mod.Summary;
                    if (b.CategoryBlock is not null && !string.IsNullOrWhiteSpace(b.Mod.Category))
                        b.CategoryBlock.Text = b.Mod.Category;
                }
            }

            if (zh && _modBrowseTranslationBindings.Count > 0)
                _ = TranslateBrowseBindingsAsync(game.Id);
        };
        Grid.SetColumn(langToggleBtn, 1);
        metaRow.Children.Add(langToggleBtn);
        host.Children.Add(metaRow);

        // 5. 大图 MOD 画廊卡片列表
        Control? firstModBtn = null;
        Control? restoreModBtn = null;
        var restoreTargetModId = _modBrowseLastClickedModId;
        foreach (var item in _modBrowseItems)
        {
            var installedForItem = GameLibraryModService.FindInstalledRecordsForNexusMod(config, item.GameDomain, item.ModId);
            var modBtn = BuildNexusBrowseModItem(game, item, installedForItem);
            firstModBtn ??= modBtn;
            if (restoreTargetModId.HasValue && item.ModId == restoreTargetModId.Value)
                restoreModBtn = modBtn;
            host.Children.Add(modBtn);
        }
        _modBrowseLastClickedModId = null;

        // 后台批量翻译本页所有 MOD 标题、简介、分类（原地平滑更新，零闪烁）
        if (_modTranslateToChinese && _modBrowseTranslationBindings.Count > 0)
            _ = TranslateBrowseBindingsAsync(game.Id);

        // 6. 翻页控件
        if (totalPages > 1)
        {
            var pager = new Grid { ColumnSpacing = 8 };
            pager.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pager.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pager.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var prevBtn = SecondaryIconButton("上一页", "\uE76B", () => LoadNexusBrowsePageAsync(game, Math.Max(0, _modBrowsePage - 1)));
            prevBtn.IsEnabled = _modBrowsePage > 0;
            prevBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            pager.Children.Add(prevBtn);

            var pageLabel = new TextBlock
            {
                Text = $"{_modBrowsePage + 1} / {totalPages}",
                FontSize = 12,
                Foreground = LauncherPageTheme.MutedInk,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            Grid.SetColumn(pageLabel, 1);
            pager.Children.Add(pageLabel);

            var nextBtn = SecondaryIconButton("下一页", "\uE76C", () => LoadNexusBrowsePageAsync(game, Math.Min(totalPages - 1, _modBrowsePage + 1)));
            nextBtn.IsEnabled = _modBrowsePage + 1 < totalPages;
            nextBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(nextBtn, 2);
            pager.Children.Add(nextBtn);

            host.Children.Add(pager);
        }

        return restoreModBtn ?? firstModBtn ?? searchBox;
    }

    private string FormatModCategoryDisplayName(string rawCategory)
    {
        if (string.IsNullOrWhiteSpace(rawCategory)) return "更多分类";
        return _modTranslateToChinese
            ? ModTranslationService.TranslateCategoryInstant(rawCategory)
            : rawCategory.Trim();
    }

    private MenuFlyout BuildModCategoryMenuFlyout(
        GameLibraryEntry game,
        GameModConfig config,
        TextBox searchBox,
        CornerRadius controlRadius)
    {
        TryCloseModCategoryFlyout();
        _modCategoryFlyoutEntries.Clear();
        _modCategoryFlyoutFocusIndex = -1;

        var presenterStyle = new Style(typeof(MenuFlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 360.0));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 196.0));
        presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, controlRadius));
        presenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, LauncherPageTheme.Popup));
        presenterStyle.Setters.Add(new Setter(Control.BorderBrushProperty, LauncherPageTheme.Border));
        presenterStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));

        var flyout = new MenuFlyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            MenuFlyoutPresenterStyle = presenterStyle
        };

        void ApplyCategorySelection(string? targetCategory)
        {
            var same = string.Equals(_modBrowseCategory ?? "", targetCategory ?? "", StringComparison.OrdinalIgnoreCase);
            if (same) return;
            _modCategoryFlyoutSelected = true;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            _modBrowseCategory = string.IsNullOrWhiteSpace(targetCategory) ? null : targetCategory;
            _modSearchQuery = searchBox.Text.Trim();
            _ = LoadNexusBrowsePageAsync(game, page: 0);
        }

        var allItem = new ToggleMenuFlyoutItem
        {
            Text = "全部类型（不限）",
            IsChecked = string.IsNullOrWhiteSpace(_modBrowseCategory)
        };
        Action selectAll = () => ApplyCategorySelection(null);
        allItem.Click += (_, _) => selectAll();
        flyout.Items.Add(allItem);
        _modCategoryFlyoutEntries.Add((allItem, selectAll));

        flyout.Items.Add(new MenuFlyoutSeparator());

        var catItemRefs = new List<(ToggleMenuFlyoutItem Item, NexusModCategoryFacet Facet)>();
        if (_modBrowseCategories.Count > 0)
        {
            foreach (var cat in _modBrowseCategories)
            {
                var capturedName = cat.Name;
                var displayName = FormatModCategoryDisplayName(cat.Name);
                var item = new ToggleMenuFlyoutItem
                {
                    Text = $"{displayName}  ({cat.Count:N0})",
                    IsChecked = string.Equals(_modBrowseCategory, capturedName, StringComparison.OrdinalIgnoreCase)
                };
                Action selectCat = () => ApplyCategorySelection(capturedName);
                item.Click += (_, _) => selectCat();
                flyout.Items.Add(item);
                _modCategoryFlyoutEntries.Add((item, selectCat));
                catItemRefs.Add((item, cat));
            }
        }
        else
        {
            var placeholderText = _modBrowseLoading
                ? "正在加载该游戏 MOD 类型…"
                : (string.IsNullOrWhiteSpace(config.NexusGameDomain)
                    ? "请先匹配 N 网游戏专区"
                    : "暂无可选 MOD 类型");
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = placeholderText,
                IsEnabled = false
            });
        }

        flyout.Opening += (_, _) =>
        {
            _modCategoryFlyoutSelected = false;
            foreach (var (item, facet) in catItemRefs)
            {
                var displayName = FormatModCategoryDisplayName(facet.Name);
                item.Text = $"{displayName}  ({facet.Count:N0})";
            }
        };

        flyout.Opened += (_, _) =>
        {
            _modCategoryFlyoutOpen = true;
            _modCategoryFlyoutFocusIndex = _modCategoryFlyoutEntries.FindIndex(e => e.Item.IsChecked);
            if (_modCategoryFlyoutFocusIndex < 0 && _modCategoryFlyoutEntries.Count > 0)
                _modCategoryFlyoutFocusIndex = 0;
            if (_modCategoryFlyoutFocusIndex >= 0 && _modCategoryFlyoutFocusIndex < _modCategoryFlyoutEntries.Count)
            {
                var targetItem = _modCategoryFlyoutEntries[_modCategoryFlyoutFocusIndex].Item;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_modCategoryFlyoutOpen && ReferenceEquals(_modCategoryFlyout, flyout))
                        targetItem.Focus(FocusState.Keyboard);
                });
            }
        };
        flyout.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_modCategoryFlyout, flyout)) return;
            _modCategoryFlyoutOpen = false;
            var selected = _modCategoryFlyoutSelected;
            _modCategoryFlyoutSelected = false;
            if (!selected && _modCategoryFlyoutAnchor is { } anchor && _modSubView == ModSubView.Browse && _game?.Id == game.Id)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_modSubView == ModSubView.Browse && _game?.Id == game.Id && ReferenceEquals(_modCategoryFlyoutAnchor, anchor))
                        SetDetailCursor(anchor, scrollIntoView: false);
                });
            }
        };

        _modCategoryFlyout = flyout;
        return flyout;
    }

    private bool TryCloseModCategoryFlyout()
    {
        if (!_modCategoryFlyoutOpen || _modCategoryFlyout is null) return false;
        _modCategoryFlyoutOpen = false;
        try { _modCategoryFlyout.Hide(); } catch { }
        return true;
    }

    private void HandleModCategoryFlyoutGamepad(GamepadButtons buttons)
    {
        if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
        {
            TryCloseModCategoryFlyout();
            return;
        }
        if (_modCategoryFlyoutEntries.Count == 0) return;

        if (buttons.HasFlag(GamepadButtons.DPadDown) || buttons.HasFlag(GamepadButtons.DPadUp))
        {
            var step = buttons.HasFlag(GamepadButtons.DPadDown) ? 1 : -1;
            var cur = _modCategoryFlyoutFocusIndex < 0 ? 0 : _modCategoryFlyoutFocusIndex;
            var next = Math.Clamp(cur + step, 0, _modCategoryFlyoutEntries.Count - 1);
            _modCategoryFlyoutFocusIndex = next;
            _modCategoryFlyoutEntries[next].Item.Focus(FocusState.Keyboard);
            return;
        }
        if (buttons.HasFlag(GamepadButtons.A))
        {
            var idx = _modCategoryFlyoutFocusIndex >= 0 && _modCategoryFlyoutFocusIndex < _modCategoryFlyoutEntries.Count
                ? _modCategoryFlyoutFocusIndex
                : 0;
            var select = _modCategoryFlyoutEntries[idx].Select;
            TryCloseModCategoryFlyout();
            select();
        }
    }

    private static Grid CreateBigModCoverBanner(
        string? pictureUrl,
        string? fallbackThumbUrl,
        double height,
        CornerRadius topRadius)
    {
        var coverGrid = new Grid
        {
            Height = height,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        // 默认占位底色 + 图标
        var bgBorder = new Border
        {
            CornerRadius = topRadius,
            Background = LauncherPageTheme.Surface,
            Child = new FontIcon
            {
                Glyph = "\uEA86",
                FontSize = 36,
                Foreground = LauncherPageTheme.MutedInk,
                Opacity = 0.28,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        coverGrid.Children.Add(bgBorder);

        var primaryUrl = !string.IsNullOrWhiteSpace(pictureUrl) ? pictureUrl : fallbackThumbUrl;
        if (!string.IsNullOrWhiteSpace(primaryUrl) && Uri.TryCreate(primaryUrl, UriKind.Absolute, out var uri))
        {
            var img = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            try
            {
                img.Source = new BitmapImage
                {
                    DecodePixelWidth = 720,
                    UriSource = uri
                };
            }
            catch { }

            if (!string.IsNullOrWhiteSpace(fallbackThumbUrl)
                && !string.Equals(primaryUrl, fallbackThumbUrl, StringComparison.OrdinalIgnoreCase))
            {
                var fellBack = false;
                img.ImageFailed += (_, _) =>
                {
                    if (fellBack) return;
                    fellBack = true;
                    if (Uri.TryCreate(fallbackThumbUrl, UriKind.Absolute, out var fbUri))
                        img.Source = new BitmapImage { DecodePixelWidth = 720, UriSource = fbUri };
                };
            }

            // 用 Border 裁剪圆角，保证大图顶部与卡片圆角严丝合缝
            var imageClip = new Border
            {
                CornerRadius = topRadius,
                Child = img
            };
            coverGrid.Children.Add(imageClip);
        }

        // 底部柔和暗色渐变遮罩，让叠加在封面上的作者/赞赏/下载数据清晰易读
        var scrim = new Border
        {
            CornerRadius = topRadius,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x28, 0x06, 0x09, 0x10), Offset = 0.0 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0x06, 0x09, 0x10), Offset = 0.35 },
                    new GradientStop { Color = Color.FromArgb(0x45, 0x06, 0x09, 0x10), Offset = 0.65 },
                    new GradientStop { Color = Color.FromArgb(0xDF, 0x06, 0x09, 0x10), Offset = 1.0 }
                }
            }
        };
        coverGrid.Children.Add(scrim);
        return coverGrid;
    }

    private Button BuildNexusBrowseModItem(GameLibraryEntry game, NexusModSummary mod, List<InstalledModRecord> installedRecords)
    {
        var isDownloaded = installedRecords.Count > 0;
        var hasNewerVersion = isDownloaded && GameLibraryModService.HasNewerNexusVersion(installedRecords, mod.Version);
        var theme = SettingsService.Current.EffectiveTileTheme;
        var r = GameThemeVisuals.PanelCornerRadius(theme, 12);
        var cardRadius = new CornerRadius(r);
        var topRadius = new CornerRadius(r, r, 0, 0);

        var cardStack = new StackPanel { Spacing = 0 };

        // 上半部分：168px 宽屏大封面 + 悬浮徽章与数据
        var cover = CreateBigModCoverBanner(mod.PictureUrl, mod.ThumbnailUrl, height: 168, topRadius: topRadius);

        // 左上角：分类胶囊（中文化）
        TextBlock? catTextBlock = null;
        if (!string.IsNullOrWhiteSpace(mod.Category))
        {
            var initialCat = _modTranslateToChinese
                ? ModTranslationService.TranslateCategoryInstant(mod.Category)
                : mod.Category;
            catTextBlock = new TextBlock
            {
                Text = initialCat,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xF1, 0xF5, 0xF9))
            };
            cover.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(10, 9, 0, 0),
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = GetModBadgeRadius(),
                Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x0B, 0x11, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = catTextBlock
            });
        }

        // 右上角：已下载绿标
        if (isDownloaded)
        {
            cover.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 9, 10, 0),
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = GetModBadgeRadius(),
                Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x10, 0xB9, 0x81)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = hasNewerVersion ? "✓ 已下载 · 有新版" : "✓ 已下载",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF))
                }
            });
        }

        // 封面底部左右数据条：作者/版本 + 赞赏/下载量
        var coverFooter = new Grid
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(11, 0, 11, 9),
            ColumnSpacing = 8
        };
        coverFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        coverFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftMetaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(mod.Author)) leftMetaParts.Add(mod.Author);
        if (!string.IsNullOrWhiteSpace(mod.Version)) leftMetaParts.Add($"v{mod.Version}");
        if (mod.UpdatedAt.HasValue) leftMetaParts.Add(mod.UpdatedAt.Value.ToLocalTime().ToString("yyyy-MM-dd"));
        coverFooter.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", leftMetaParts),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(0xE8, 0xF8, 0xFA, 0xFC)),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var statsPill = CreateModStatsPill(mod.Endorsements, mod.Downloads);
        Grid.SetColumn(statsPill, 1);
        coverFooter.Children.Add(statsPill);
        cover.Children.Add(coverFooter);

        cardStack.Children.Add(cover);

        // 下半部分：宽敞的中文标题 + 英文副行 + 中文简介
        var cachedTitleZh = _modTranslateToChinese ? ModTranslationService.TryGetCachedZh(mod.Name) : null;
        var cachedSummaryZh = _modTranslateToChinese ? ModTranslationService.TryGetCachedZh(mod.Summary) : null;
        var displayTitle = !string.IsNullOrWhiteSpace(cachedTitleZh) ? cachedTitleZh : mod.Name;
        var showOriginalSub = _modTranslateToChinese
            && !string.IsNullOrWhiteSpace(cachedTitleZh)
            && !string.Equals(cachedTitleZh, mod.Name, StringComparison.OrdinalIgnoreCase);

        var titleBlock = new TextBlock
        {
            Text = displayTitle,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2
        };

        var originalTitleBlock = new TextBlock
        {
            Text = mod.Name,
            FontSize = 10.5,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.72,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            Visibility = showOriginalSub ? Visibility.Visible : Visibility.Collapsed
        };

        var textBody = new StackPanel
        {
            Spacing = 4,
            Padding = new Thickness(12, 10, 12, 12),
            Children = { titleBlock, originalTitleBlock }
        };

        TextBlock? summaryBlock = null;
        if (!string.IsNullOrWhiteSpace(mod.Summary))
        {
            summaryBlock = new TextBlock
            {
                Text = !string.IsNullOrWhiteSpace(cachedSummaryZh) ? cachedSummaryZh : mod.Summary,
                FontSize = 11.8,
                LineHeight = 18.5,
                Foreground = LauncherPageTheme.MutedInk,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap
            };
            textBody.Children.Add(summaryBlock);
        }

        if (isDownloaded && hasNewerVersion)
        {
            textBody.Children.Add(new TextBlock
            {
                Text = $"有新版 v{mod.Version} 可更新",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(LauncherPageTheme.ReadableColor(Color.FromArgb(0xFF, 0xFB, 0x92, 0x3C))),
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        cardStack.Children.Add(textBody);

        _modBrowseTranslationBindings.Add(new BrowseCardTranslationBinding(
            mod, titleBlock, originalTitleBlock, summaryBlock, catTextBlock));

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            CornerRadius = cardRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = isDownloaded
                ? new SolidColorBrush(Color.FromArgb(0x88, 0x10, 0xB9, 0x81))
                : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = cardStack
        };
        AutomationProperties.SetName(btn, isDownloaded ? $"已下载 MOD {displayTitle}，点击查看详情" : $"查看 MOD 详情 {displayTitle}");
        btn.Click += (_, _) =>
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            OpenNexusModDetailView(game, mod, returnToManage: false);
        };
        return btn;
    }

    private async Task TranslateBrowseBindingsAsync(Guid expectedGameId)
    {
        var bindings = _modBrowseTranslationBindings.ToList();
        if (bindings.Count == 0) return;

        var ct = ResetModTranslateCts();
        var pendingTexts = new List<string>();
        foreach (var b in bindings)
        {
            if (ModTranslationService.TryGetCachedZh(b.Mod.Name) is null)
                pendingTexts.Add(b.Mod.Name);
            if (!string.IsNullOrWhiteSpace(b.Mod.Summary) && ModTranslationService.TryGetCachedZh(b.Mod.Summary) is null)
                pendingTexts.Add(b.Mod.Summary);
            if (!string.IsNullOrWhiteSpace(b.Mod.Category)
                && !ModTranslationService.ContainsChinese(ModTranslationService.TranslateCategoryInstant(b.Mod.Category)))
                pendingTexts.Add(b.Mod.Category);
        }
        foreach (var cat in _modBrowseCategories)
        {
            if (!ModTranslationService.ContainsChinese(ModTranslationService.TranslateCategoryInstant(cat.Name)))
                pendingTexts.Add(cat.Name);
        }

        if (pendingTexts.Count == 0) return;

        if (_modTranslateStateLabel is not null)
            _modTranslateStateLabel.Text = "翻译中…";

        try
        {
            void ApplyTranslations(Dictionary<string, string> translated)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_game?.Id != expectedGameId || ct.IsCancellationRequested || _modSubView != ModSubView.Browse || !_modTranslateToChinese)
                        return;

                    foreach (var b in bindings)
                    {
                        var zhTitle = ModTranslationService.TryGetCachedZh(b.Mod.Name)
                            ?? (translated.TryGetValue(b.Mod.Name.Trim(), out var t) ? t : null);
                        if (!string.IsNullOrWhiteSpace(zhTitle))
                        {
                            b.TitleBlock.Text = zhTitle;
                            b.OriginalTitleBlock.Visibility = !string.Equals(zhTitle, b.Mod.Name, StringComparison.OrdinalIgnoreCase)
                                ? Visibility.Visible
                                : Visibility.Collapsed;
                        }

                        if (b.SummaryBlock is not null && !string.IsNullOrWhiteSpace(b.Mod.Summary))
                        {
                            var zhSum = ModTranslationService.TryGetCachedZh(b.Mod.Summary)
                                ?? (translated.TryGetValue(b.Mod.Summary.Trim(), out var s) ? s : null);
                            if (!string.IsNullOrWhiteSpace(zhSum))
                                b.SummaryBlock.Text = zhSum;
                        }

                        if (b.CategoryBlock is not null && !string.IsNullOrWhiteSpace(b.Mod.Category))
                        {
                            var zhCat = ModTranslationService.TranslateCategoryInstant(b.Mod.Category);
                            if (!ModTranslationService.ContainsChinese(zhCat) && translated.TryGetValue(b.Mod.Category.Trim(), out var c))
                                zhCat = c;
                            if (!string.IsNullOrWhiteSpace(zhCat))
                                b.CategoryBlock.Text = zhCat;
                        }
                    }
                });
            }

            var translatedAll = await ModTranslationService.TranslateBatchToChineseAsync(
                pendingTexts, ct, onBatchReady: ApplyTranslations);
            if (_game?.Id != expectedGameId || ct.IsCancellationRequested || _modSubView != ModSubView.Browse || !_modTranslateToChinese)
                return;

            ApplyTranslations(translatedAll);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_game?.Id == expectedGameId && _modTranslateStateLabel is not null && _modTranslateToChinese)
                    _modTranslateStateLabel.Text = "中文译文";
            });
        }
        catch (OperationCanceledException) { }
        catch
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_modTranslateStateLabel is not null && _modTranslateToChinese)
                    _modTranslateStateLabel.Text = "中文译文";
            });
        }
    }

    private async Task AutoMatchAndLoadBrowseAsync(GameLibraryEntry game, bool skipInitialRebuild = false)
    {
        var seq = ++_modBrowseSeq;
        _modAutoMatchAttempted = true;
        _modBrowseLoading = true;
        _modBrowseError = null;
        if (!skipInitialRebuild)
            RebuildModSectionOnly(focusContent: false);

        var ct = ResetModCts();
        var handedOff = false;
        try
        {
            var matched = await NexusModsClient.MatchGameAsync(game, ct);
            if (_game?.Id != game.Id || ct.IsCancellationRequested || seq != _modBrowseSeq) return;
            if (matched is not null)
            {
                var config = GameLibraryModService.LoadConfig(game.Id);
                config.NexusGameDomain = matched.DomainName;
                config.NexusGameId = matched.Id;
                config.NexusGameName = matched.Name;
                await Task.Run(() => GameLibraryModService.SaveConfig(game.Id, config));
                if (_game?.Id != game.Id || ct.IsCancellationRequested || seq != _modBrowseSeq) return;
                _currentModConfig = config;
                handedOff = true;
                await LoadNexusBrowsePageAsync(game, page: 0, skipInitialRebuild: true);
                return;
            }
            _modBrowseLoading = false;
            _modBrowseError = $"未在 Nexus Mods 自动匹配到「{game.DisplayName}」，请点击下方按钮手动搜索并选择对应的游戏专区。";
            RebuildModSectionOnly(focusContent: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_game?.Id != game.Id || seq != _modBrowseSeq) return;
            _modBrowseLoading = false;
            _modBrowseError = "访问 Nexus Mods 失败（请检查网络连接或代理设置）：" + ex.Message;
            RebuildModSectionOnly(focusContent: true);
        }
        finally
        {
            if (!handedOff && seq == _modBrowseSeq)
                _modBrowseLoading = false;
        }
    }

    private async Task LoadNexusBrowsePageAsync(GameLibraryEntry game, int page, bool skipInitialRebuild = false)
    {
        var config = GameLibraryModService.LoadConfig(game.Id);
        if (string.IsNullOrWhiteSpace(config.NexusGameDomain)) return;

        var seq = ++_modBrowseSeq;
        _modBrowseLoading = true;
        _modBrowseError = null;
        _modBrowsePage = Math.Max(0, page);
        _modTranslatedSearchTerm = null;
        _modBrowseSavedScrollOffset = 0;
        _modBrowseLastClickedModId = null;
        if (!skipInitialRebuild)
            RebuildModSectionOnly(focusContent: false);

        var ct = ResetModCts();
        try
        {
            var effectiveQuery = _modSearchQuery;
            if (!string.IsNullOrWhiteSpace(_modSearchQuery) && ModTranslationService.ContainsChinese(_modSearchQuery))
            {
                var enQuery = await ModTranslationService.TranslateSearchKeywordToEnglishAsync(_modSearchQuery, ct);
                if (!string.IsNullOrWhiteSpace(enQuery) && !string.Equals(enQuery, _modSearchQuery, StringComparison.OrdinalIgnoreCase))
                {
                    effectiveQuery = enQuery;
                    _modTranslatedSearchTerm = enQuery;
                }
            }

            var catCacheKey = $"{config.NexusGameDomain!.Trim().ToLowerInvariant()}|{(config.IncludeAdultMods ? 1 : 0)}";
            if (!string.Equals(_modBrowseCategoriesKey, catCacheKey, StringComparison.OrdinalIgnoreCase))
            {
                var cachedCats = NexusModsClient.GetCachedGameCategories(config.NexusGameDomain, config.IncludeAdultMods);
                if (cachedCats is { Count: > 0 })
                {
                    _modBrowseCategories = cachedCats;
                    _modBrowseCategoriesKey = catCacheKey;
                }
            }

            var needCategories = !string.Equals(_modBrowseCategoriesKey, catCacheKey, StringComparison.OrdinalIgnoreCase)
                                 || _modBrowseCategories.Count == 0;
            var isUnfiltered = string.IsNullOrWhiteSpace(effectiveQuery) && string.IsNullOrWhiteSpace(_modBrowseCategory);
            var fetchFacetsInline = needCategories && isUnfiltered;

            Task<List<NexusModCategoryFacet>>? separateCategoriesTask = null;
            if (needCategories && !fetchFacetsInline)
            {
                separateCategoriesTask = NexusModsClient.GetGameCategoriesAsync(
                    config.NexusGameDomain!,
                    config.IncludeAdultMods,
                    ct);
            }

            var res = await NexusModsClient.BrowseModsAsync(
                config.NexusGameDomain!,
                effectiveQuery,
                _modBrowseSort,
                offset: _modBrowsePage * ModBrowsePageSize,
                count: ModBrowsePageSize,
                includeAdult: config.IncludeAdultMods,
                categoryName: _modBrowseCategory,
                includeCategoryFacets: fetchFacetsInline,
                ct: ct);

            List<NexusModCategoryFacet>? loadedCategories = res.CategoryFacets;
            if (separateCategoriesTask is not null)
            {
                try { loadedCategories = await separateCategoriesTask; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { }
            }

            if (_game?.Id != game.Id || ct.IsCancellationRequested || seq != _modBrowseSeq) return;
            if (loadedCategories is { Count: > 0 })
            {
                _modBrowseCategories = loadedCategories;
                _modBrowseCategoriesKey = catCacheKey;
            }
            _modBrowseTotalCount = res.TotalCount;
            _modBrowseItems = res.Items;
            _modBrowseLoadedForDomain = config.NexusGameDomain;
            _modBrowseLoading = false;
            RebuildModSectionOnly(focusContent: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_game?.Id != game.Id || seq != _modBrowseSeq) return;
            _modBrowseLoading = false;
            _modBrowseError = "加载 N 网列表失败：" + ex.Message;
            RebuildModSectionOnly(focusContent: true);
        }
        finally
        {
            if (seq == _modBrowseSeq)
                _modBrowseLoading = false;
        }
    }

    // =========================================================================
    //  3. 子视图：N 网 MOD 详情与文件下载（大图封面 + 全文中文化）
    // =========================================================================

    private void OpenNexusModDetailView(GameLibraryEntry game, NexusModSummary mod, bool returnToManage)
    {
        CancelModTranslations();
        if (!returnToManage && _modSubView == ModSubView.Browse)
        {
            var modIdx = FindDetailSectionIndex(GameLibraryCardIds.Mod);
            _modBrowseSavedScrollOffset = modIdx >= 0 && modIdx < _detailSections.Length
                ? _detailSections[modIdx].View.VerticalOffset
                : 0;
            _modBrowseLastClickedModId = mod.ModId;
        }
        _selectedNexusMod = mod;
        _selectedNexusModDetail = null;
        _selectedNexusModFiles = [];
        _selectedModTranslatedDescription = null;
        _modDetailError = null;
        _modDetailLoading = true;
        _modDetailReturnToManage = returnToManage;
        _modSubView = ModSubView.ModDetail;
        RebuildModSectionOnly(focusContent: true);
        _ = LoadNexusModDetailAsync(game, mod);
    }

    private async Task LoadNexusModDetailAsync(GameLibraryEntry game, NexusModSummary mod)
    {
        var seq = ++_modDetailSeq;
        _modDetailLoading = true;
        _modDetailError = null;
        var ct = ResetModCts();
        try
        {
            var detailTask = NexusModsClient.GetModDetailAsync(mod.GameId, mod.ModId, mod.GameDomain, ct);
            var filesTask = NexusModsClient.GetModFilesAsync(mod.GameId, mod.ModId, includeOld: false, ct);
            await Task.WhenAll(detailTask, filesTask);
            if (_game?.Id != game.Id || ct.IsCancellationRequested || seq != _modDetailSeq) return;

            _selectedNexusModDetail = detailTask.Result;
            if (_selectedNexusModDetail is not null)
                _selectedNexusMod = _selectedNexusModDetail.Summary;
            _selectedNexusModFiles = filesTask.Result;
            _modDetailLoading = false;
            RebuildModSectionOnly(focusContent: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_game?.Id != game.Id || seq != _modDetailSeq) return;
            _modDetailLoading = false;
            _modDetailError = "获取 MOD 详情或文件列表失败：" + ex.Message;
            RebuildModSectionOnly(focusContent: true);
        }
        finally
        {
            if (seq == _modDetailSeq)
                _modDetailLoading = false;
        }
    }

    private Control BuildModDetailPage(StackPanel host, GameLibraryEntry game, GameModConfig config)
    {
        CancelModTranslations();
        var mod = _selectedNexusMod!;

        var theme = SettingsService.Current.EffectiveTileTheme;
        var r = GameThemeVisuals.PanelCornerRadius(theme, 12);
        var controlRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));

        // 顶部返回 + 语言切换 + 打开 N 网原页
        var headerRow = new Grid { ColumnSpacing = 8 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var backBtn = SecondaryIconButton(_modDetailReturnToManage ? "返回管理" : "返回列表", "\uE72B", () =>
        {
            CloseModSubView();
            return Task.CompletedTask;
        });
        headerRow.Children.Add(backBtn);

        var headerTitle = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                CreateNexusModsLogo(15, branded: true),
                new TextBlock
                {
                    Text = $"Nexus #{mod.ModId}",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.MutedInk,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };
        Grid.SetColumn(headerTitle, 1);
        headerRow.Children.Add(headerTitle);

        var detailLangLabel = new TextBlock
        {
            Text = _modTranslateToChinese ? "中文" : "原文",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = _modTranslateToChinese ? LauncherPageTheme.Accent : LauncherPageTheme.Ink
        };
        var detailLangBtn = new Button
        {
            MinWidth = 68,
            MinHeight = 36,
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = controlRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = _modTranslateToChinese ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE8C1", FontSize = 12.5, Foreground = _modTranslateToChinese ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk },
                    detailLangLabel
                }
            }
        };
        AutomationProperties.SetName(detailLangBtn, "切换 MOD 详情中文与原文");
        detailLangBtn.Click += (_, _) =>
        {
            _modTranslateToChinese = !_modTranslateToChinese;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            RebuildModSectionOnly(focusContent: false);
        };
        Grid.SetColumn(detailLangBtn, 2);
        headerRow.Children.Add(detailLangBtn);

        var openPageBtn = new Button
        {
            MinWidth = 38,
            MinHeight = 36,
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = controlRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new FontIcon { Glyph = "\uE8A7", FontSize = 14, Foreground = LauncherPageTheme.Ink }
        };
        AutomationProperties.SetName(openPageBtn, "在浏览器打开 N 网 MOD 页面");
        ToolTipService.SetToolTip(openPageBtn, "在浏览器打开 N 网原页");
        openPageBtn.Click += (_, _) => OpenUrlExternal(NexusModsClient.GetModPageUrl(mod.GameDomain, mod.ModId));
        Grid.SetColumn(openPageBtn, 3);
        headerRow.Children.Add(openPageBtn);
        host.Children.Add(headerRow);

        host.Children.Add(CreateModStatusBanner());

        // MOD 大图封面 Hero 卡片
        var installedForMod = GameLibraryModService.FindInstalledRecordsForNexusMod(config, mod.GameDomain, mod.ModId);
        var isModDownloaded = installedForMod.Count > 0;
        var heroCardStack = new StackPanel { Spacing = 0 };
        var cover = CreateBigModCoverBanner(mod.PictureUrl, mod.ThumbnailUrl, height: 192, topRadius: new CornerRadius(r, r, 0, 0));

        if (!string.IsNullOrWhiteSpace(mod.Category))
        {
            var catZh = _modTranslateToChinese ? ModTranslationService.TranslateCategoryInstant(mod.Category) : mod.Category;
            cover.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(10, 10, 0, 0),
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = GetModBadgeRadius(),
                Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x0B, 0x11, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = catZh,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xF1, 0xF5, 0xF9))
                }
            });
        }

        if (isModDownloaded)
        {
            cover.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 10, 10, 0),
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = GetModBadgeRadius(),
                Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x10, 0xB9, 0x81)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "✓ 已下载",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF))
                }
            });
        }

        var heroFooter = new Grid
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 12, 10),
            ColumnSpacing = 8
        };
        heroFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heroFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var subMeta = new List<string>();
        if (!string.IsNullOrWhiteSpace(mod.Author)) subMeta.Add($"作者：{mod.Author}");
        if (!string.IsNullOrWhiteSpace(mod.Version)) subMeta.Add($"v{mod.Version}");
        if (mod.UpdatedAt.HasValue) subMeta.Add(mod.UpdatedAt.Value.ToLocalTime().ToString("yyyy-MM-dd"));
        heroFooter.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", subMeta),
            FontSize = 11.2,
            Foreground = new SolidColorBrush(Color.FromArgb(0xEC, 0xF8, 0xFA, 0xFC)),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var heroStats = CreateModStatsPill(mod.Endorsements, mod.Downloads);
        Grid.SetColumn(heroStats, 1);
        heroFooter.Children.Add(heroStats);
        cover.Children.Add(heroFooter);
        heroCardStack.Children.Add(cover);

        var cachedTitleZh = _modTranslateToChinese ? ModTranslationService.TryGetCachedZh(mod.Name) : null;
        var cachedSummaryZh = _modTranslateToChinese ? ModTranslationService.TryGetCachedZh(mod.Summary) : null;

        var detailTitleBlock = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(cachedTitleZh) ? cachedTitleZh : mod.Name,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        };
        var detailOrigTitleBlock = new TextBlock
        {
            Text = mod.Name,
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap,
            Visibility = _modTranslateToChinese && !string.IsNullOrWhiteSpace(cachedTitleZh)
                         && !string.Equals(cachedTitleZh, mod.Name, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed
        };

        var heroBody = new StackPanel
        {
            Spacing = 6,
            Padding = new Thickness(14, 12, 14, 12),
            Children = { detailTitleBlock, detailOrigTitleBlock }
        };

        TextBlock? detailSummaryBlock = null;
        if (!string.IsNullOrWhiteSpace(mod.Summary))
        {
            detailSummaryBlock = new TextBlock
            {
                Text = !string.IsNullOrWhiteSpace(cachedSummaryZh) ? cachedSummaryZh : mod.Summary,
                FontSize = 12.2,
                LineHeight = 19.5,
                Foreground = LauncherPageTheme.Ink,
                TextWrapping = TextWrapping.Wrap
            };
            heroBody.Children.Add(detailSummaryBlock);
        }

        Button? gotoManageBtn = null;
        var installedMainRecord = installedForMod.FirstOrDefault();
        if (isModDownloaded && installedMainRecord is not null)
        {
            var anyEnabled = installedForMod.Any(m => m.Enabled);
            var statusParts = new List<string> { anyEnabled ? "已启用" : "未启用" };
            if (!string.IsNullOrWhiteSpace(installedMainRecord.Version))
                statusParts.Add($"v{installedMainRecord.Version}");

            var installedStrip = new Grid
            {
                ColumnSpacing = 10,
                Padding = new Thickness(0, 10, 0, 0)
            };
            installedStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            installedStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var statusDot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = anyEnabled ? LauncherPageTheme.Success : LauncherPageTheme.Warning,
                VerticalAlignment = VerticalAlignment.Center
            };
            var statusInfo = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children =
                        {
                            statusDot,
                            new TextBlock
                            {
                                Text = string.Join(" · ", statusParts),
                                FontSize = 12,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = LauncherPageTheme.Ink
                            }
                        }
                    },
                    new TextBlock
                    {
                        Text = "不可重复下载，如需重装请先卸载",
                        FontSize = 11,
                        Foreground = LauncherPageTheme.MutedInk
                    }
                }
            };
            installedStrip.Children.Add(statusInfo);

            gotoManageBtn = SecondaryIconButton("前往管理", "\uEA86", () =>
            {
                _modSubView = ModSubView.Manage;
                _modDetailReturnToManage = false;
                RebuildModSectionOnly(focusContent: true);
                return Task.CompletedTask;
            });
            Grid.SetColumn(gotoManageBtn, 1);
            installedStrip.Children.Add(gotoManageBtn);

            heroBody.Children.Add(new Border
            {
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 4, 0, 0),
                Child = installedStrip
            });
        }
        heroCardStack.Children.Add(heroBody);

        var heroCard = new Border
        {
            CornerRadius = new CornerRadius(r),
            Padding = new Thickness(0),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = heroCardStack
        };
        host.Children.Add(heroCard);

        if (_modDetailLoading)
        {
            host.Children.Add(CreateDetailCard(new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(0, 14, 0, 14),
                Children =
                {
                    new ProgressRing { IsActive = true, Width = 26, Height = 26 },
                    new TextBlock { Text = "正在读取可下载文件与前置依赖…", FontSize = 12, Foreground = LauncherPageTheme.MutedInk }
                }
            }));
            return backBtn;
        }

        if (!string.IsNullOrWhiteSpace(_modDetailError))
        {
            var errStack = new StackPanel { Spacing = 8 };
            errStack.Children.Add(new TextBlock { Text = _modDetailError, FontSize = 12, Foreground = LauncherPageTheme.Warning, TextWrapping = TextWrapping.Wrap });
            var retryBtn = SecondaryIconButton("重新加载", "\uE72C", () => LoadNexusModDetailAsync(game, mod));
            errStack.Children.Add(retryBtn);
            host.Children.Add(CreateDetailCard(errStack));
            return retryBtn;
        }

        // 文件下载列表
        host.Children.Add(CreateSectionHeader($"可下载文件（{_selectedNexusModFiles.Count}）", "\uE896"));

        var deployHint = GameLibraryModService.PreviewDeployPathHint(
            game, config, _selectedNexusModDetail?.Description, _selectedNexusModFiles);
        if (deployHint is not null)
        {
            var hintColor = deployHint.FromDescription
                ? Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)
                : Color.FromArgb(0xFF, 0xA8, 0x79, 0xFF);
            var hintGrid = new Grid { ColumnSpacing = 8 };
            hintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            hintGrid.Children.Add(new FontIcon
            {
                Glyph = "\uE8B7",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(hintColor),
                VerticalAlignment = VerticalAlignment.Center
            });

            var pathText = new TextBlock
            {
                Text = $"自动部署：{deployHint.RelativeSubPath}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.Ink,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTipService.SetToolTip(pathText, $"下载后将自动对齐压缩包结构并部署至：{deployHint.RelativeSubPath}");
            Grid.SetColumn(pathText, 1);
            hintGrid.Children.Add(pathText);

            var srcBadge = CreateModTagBadge(deployHint.SourceLabel, hintColor);
            Grid.SetColumn(srcBadge, 2);
            hintGrid.Children.Add(srcBadge);

            host.Children.Add(new Border
            {
                Padding = new Thickness(10, 7, 10, 7),
                CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8)),
                Background = LauncherPageTheme.Surface,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x45, hintColor.R, hintColor.G, hintColor.B)),
                BorderThickness = new Thickness(1),
                Child = hintGrid
            });
        }

        Control? firstDownloadBtn = null;
        var fileDescBindings = new List<(string RawText, TextBlock Target)>();

        if (_selectedNexusModFiles.Count == 0)
        {
            host.Children.Add(CreateDetailCard(new TextBlock
            {
                Text = "未查询到当前可用的主文件或可选文件，可点击右上角打开 N 网原页查看。",
                FontSize = 12,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap
            }));
        }
        else
        {
            var isPremium = _nexusUserInfo?.IsPremium == true;
            foreach (var file in _selectedNexusModFiles)
            {
                var downloadedSameFile = GameLibraryModService.FindDownloadedRecordForFile(
                    config, mod.GameDomain, mod.ModId, file.FileId, file.FileName, file.Version, file.CategoryId);
                var fileRow = BuildNexusModFileCard(game, mod, file, isPremium, downloadedSameFile, installedMainRecord, out var dlBtn, out var fileDescBlock);
                if (dlBtn is not null)
                    firstDownloadBtn ??= dlBtn;
                if (fileDescBlock is not null && !string.IsNullOrWhiteSpace(file.Description))
                    fileDescBindings.Add((file.Description, fileDescBlock));
                host.Children.Add(fileRow);
            }
        }

        // 前置依赖（若有，含 已安装 / 目录已有 / 未启用 / 未安装 状态标识）
        var reqNoteBindings = new List<(NexusModRequirement Req, TextBlock Target)>();
        if (_selectedNexusModDetail is { Requirements.Count: > 0 } detailWithReq)
        {
            var reqStatuses = detailWithReq.Requirements
                .Select(req => (Req: req, Check: GameLibraryModService.CheckRequirementStatus(game, config, req)))
                .ToList();
            var missingCount = reqStatuses.Count(x => x.Check.State == ModRequirementInstallState.Missing);
            var disabledCount = reqStatuses.Count(x => x.Check.State == ModRequirementInstallState.InstalledDisabled);

            var reqHeaderRow = new Grid { ColumnSpacing = 8 };
            reqHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            reqHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            reqHeaderRow.Children.Add(CreateSectionHeader($"前置依赖（{detailWithReq.Requirements.Count}）", "\uE7BA"));

            Border reqSummaryBadge;
            if (missingCount == 0 && disabledCount == 0)
                reqSummaryBadge = CreateModTagBadge("✓ 前置已就绪", Color.FromArgb(0xFF, 0x34, 0xD3, 0x99));
            else if (missingCount > 0)
                reqSummaryBadge = CreateModTagBadge($"缺少 {missingCount} 项未安装", Color.FromArgb(0xFF, 0xF8, 0x71, 0x71));
            else
                reqSummaryBadge = CreateModTagBadge($"{disabledCount} 项已装未启用", Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24));
            Grid.SetColumn(reqSummaryBadge, 1);
            reqHeaderRow.Children.Add(reqSummaryBadge);
            host.Children.Add(reqHeaderRow);

            var reqList = new StackPanel { Spacing = 6 };
            foreach (var (req, check) in reqStatuses)
            {
                var (badgeText, badgeColor, iconGlyph, iconBrush) = check.State switch
                {
                    ModRequirementInstallState.InstalledEnabled =>
                        ("已安装", Color.FromArgb(0xFF, 0x34, 0xD3, 0x99), "\uE73E", LauncherPageTheme.Success),
                    ModRequirementInstallState.DetectedInGameDir =>
                        ("目录已有", Color.FromArgb(0xFF, 0x2D, 0xD4, 0xBF), "\uE73E", LauncherPageTheme.Success),
                    ModRequirementInstallState.InstalledDisabled =>
                        ("未启用", Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24), "\uE7BA", LauncherPageTheme.Warning),
                    _ =>
                        ("未安装", Color.FromArgb(0xFF, 0xF8, 0x71, 0x71), req.External ? "\uE8A7" : "\uEA86", LauncherPageTheme.Accent)
                };

                var rowGrid = new Grid { ColumnSpacing = 9 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                rowGrid.Children.Add(new FontIcon
                {
                    Glyph = iconGlyph,
                    FontSize = 14,
                    Foreground = iconBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });

                var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                textCol.Children.Add(new TextBlock
                {
                    Text = req.Name,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                if (!string.IsNullOrWhiteSpace(req.Notes))
                {
                    var initialNote = _modTranslateToChinese
                        ? (ModTranslationService.TryGetCachedZh(req.Notes) ?? req.Notes)
                        : req.Notes;
                    var noteBlock = new TextBlock
                    {
                        Text = initialNote,
                        FontSize = 10.8,
                        Foreground = LauncherPageTheme.MutedInk,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 2,
                        TextWrapping = TextWrapping.Wrap
                    };
                    textCol.Children.Add(noteBlock);
                    reqNoteBindings.Add((req, noteBlock));
                }
                else if (check.State == ModRequirementInstallState.InstalledDisabled)
                {
                    textCol.Children.Add(new TextBlock
                    {
                        Text = "已下载但未开启，点击即可直接启用",
                        FontSize = 10.8,
                        Foreground = LauncherPageTheme.Warning
                    });
                }
                else if (check.State == ModRequirementInstallState.DetectedInGameDir && !string.IsNullOrWhiteSpace(check.DetectedHint))
                {
                    textCol.Children.Add(new TextBlock
                    {
                        Text = $"已在游戏目录检测到 {check.DetectedHint}",
                        FontSize = 10.8,
                        Foreground = LauncherPageTheme.MutedInk
                    });
                }

                Grid.SetColumn(textCol, 1);
                rowGrid.Children.Add(textCol);

                var statusBadge = CreateModTagBadge(badgeText, badgeColor);
                Grid.SetColumn(statusBadge, 2);
                rowGrid.Children.Add(statusBadge);

                var reqBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    MinHeight = 42,
                    Padding = new Thickness(11, 8, 10, 8),
                    CornerRadius = controlRadius,
                    Background = LauncherPageTheme.Surface,
                    BorderBrush = check.IsSatisfied
                        ? new SolidColorBrush(Color.FromArgb(0x60, 0x34, 0xD3, 0x99))
                        : (check.State == ModRequirementInstallState.InstalledDisabled ? LauncherPageTheme.Warning : LauncherPageTheme.Border),
                    BorderThickness = new Thickness(1),
                    Content = rowGrid
                };
                AutomationProperties.SetName(reqBtn, $"前置依赖 {req.Name} {badgeText}");
                var capturedCheck = check;
                var capturedReq = req;
                reqBtn.Click += async (_, _) =>
                {
                    if (capturedCheck.State == ModRequirementInstallState.InstalledDisabled && capturedCheck.MatchedMod is { } disabledMod)
                    {
                        var opSeq = BeginModOp(game.Id);
                        if (opSeq == 0) return;
                        try
                        {
                            ShowModBanner($"正在启用前置 MOD「{disabledMod.Name}」…", indeterminate: true);
                            var (ok, msg) = await Task.Run(() => GameLibraryModService.SetModEnabled(game, disabledMod.Id, true));
                            if (!IsCurrentModOp(opSeq, game.Id)) return;
                            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
                            SetStatus(msg);
                            RebuildModSectionOnly(focusContent: false, preserveScroll: true);
                        }
                        finally
                        {
                            EndModOp(opSeq, game.Id);
                        }
                        return;
                    }

                    if (!capturedReq.External && capturedReq.ModId is > 0)
                    {
                        var target = new NexusModSummary(
                            capturedReq.ModId.Value, mod.GameId, mod.GameDomain,
                            capturedReq.Name, capturedReq.Notes ?? "", "", "", "", 0, 0, null, null, null, false);
                        OpenNexusModDetailView(game, target, _modDetailReturnToManage);
                    }
                    else if (!string.IsNullOrWhiteSpace(capturedReq.Url))
                    {
                        OpenUrlExternal(capturedReq.Url!);
                    }
                };
                reqList.Children.Add(reqBtn);
            }
            host.Children.Add(CreateDetailCard(reqList));
        }

        // MOD 详细说明（自动翻译中文 + 展开弹窗查看全文）
        TextBlock? detailDescBlock = null;
        if (_selectedNexusModDetail is { Description.Length: > 0 } det)
        {
            host.Children.Add(CreateSectionHeader("MOD 说明", "\uE8A5"));
            var activeDesc = _modTranslateToChinese && !string.IsNullOrWhiteSpace(_selectedModTranslatedDescription)
                ? _selectedModTranslatedDescription!
                : det.Description;
            var preview = activeDesc.Length > 420 ? activeDesc[..420] + "…" : activeDesc;
            var descStack = new StackPanel { Spacing = 8 };
            detailDescBlock = new TextBlock
            {
                Text = preview,
                FontSize = 11.8,
                LineHeight = 19.5,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap
            };
            descStack.Children.Add(detailDescBlock);
            if (det.Description.Length > 420)
            {
                descStack.Children.Add(SecondaryIconButton("查看完整说明", "\uE8A5", async () =>
                {
                    var fullText = _modTranslateToChinese && !string.IsNullOrWhiteSpace(_selectedModTranslatedDescription)
                        ? _selectedModTranslatedDescription!
                        : det.Description;
                    var titleToShow = _modTranslateToChinese
                        ? (ModTranslationService.TryGetCachedZh(mod.Name) ?? mod.Name)
                        : mod.Name;
                    var fullDialog = new ContentDialog
                    {
                        Title = CreateDialogHeader(titleToShow, "MOD 完整说明", "\uE8A5"),
                        Content = new ScrollViewer
                        {
                            MaxHeight = DialogMaxScrollHeight(168),
                            Content = new TextBlock
                            {
                                Text = fullText,
                                FontSize = 12,
                                LineHeight = 20,
                                Foreground = LauncherPageTheme.Ink,
                                TextWrapping = TextWrapping.Wrap,
                                IsTextSelectionEnabled = true
                            }
                        },
                        CloseButtonText = "关闭"
                    };
                    await ShowDialogAsync(fullDialog);
                }));
            }
            host.Children.Add(CreateDetailCard(descStack));
        }

        // 后台异步翻译详情页全部文本（标题、简介、文件说明、前置备注、MOD 说明正文）
        if (_modTranslateToChinese)
        {
            _ = TranslateDetailPageAsync(
                game.Id,
                mod,
                _selectedNexusModDetail,
                detailTitleBlock,
                detailOrigTitleBlock,
                detailSummaryBlock,
                detailDescBlock,
                fileDescBindings,
                reqNoteBindings,
                detailLangLabel);
        }

        return firstDownloadBtn ?? gotoManageBtn ?? backBtn;
    }

    private async Task TranslateDetailPageAsync(
        Guid expectedGameId,
        NexusModSummary mod,
        NexusModDetail? detail,
        TextBlock titleBlock,
        TextBlock origTitleBlock,
        TextBlock? summaryBlock,
        TextBlock? descBlock,
        List<(string RawText, TextBlock Target)> fileDescBindings,
        List<(NexusModRequirement Req, TextBlock Target)> reqBindings,
        TextBlock langLabel)
    {
        var ct = ResetModTranslateCts();
        var shortTexts = new List<string> { mod.Name };
        if (!string.IsNullOrWhiteSpace(mod.Summary)) shortTexts.Add(mod.Summary);
        foreach (var (raw, _) in fileDescBindings) shortTexts.Add(raw);
        foreach (var (req, _) in reqBindings)
        {
            if (!string.IsNullOrWhiteSpace(req.Notes)) shortTexts.Add(req.Notes);
        }

        var needDesc = detail is { Description.Length: > 0 } && string.IsNullOrWhiteSpace(_selectedModTranslatedDescription);
        var needShort = shortTexts.Any(t => ModTranslationService.TryGetCachedZh(t) is null);
        if (!needShort && !needDesc) return;

        langLabel.Text = "翻译中…";
        try
        {
            var shortTask = needShort
                ? ModTranslationService.TranslateBatchToChineseAsync(shortTexts, ct)
                : Task.FromResult(new Dictionary<string, string>());
            var descTask = needDesc && detail is not null
                ? ModTranslationService.TranslateLongTextToChineseAsync(detail.Description, ct)
                : Task.FromResult(_selectedModTranslatedDescription);

            await Task.WhenAll(shortTask, descTask);
            if (_game?.Id != expectedGameId || ct.IsCancellationRequested || _modSubView != ModSubView.ModDetail || !_modTranslateToChinese)
                return;

            var translatedMap = shortTask.Result;
            var translatedDesc = descTask.Result;
            if (!string.IsNullOrWhiteSpace(translatedDesc))
                _selectedModTranslatedDescription = translatedDesc;

            DispatcherQueue.TryEnqueue(() =>
            {
                if (_game?.Id != expectedGameId || ct.IsCancellationRequested || _modSubView != ModSubView.ModDetail || !_modTranslateToChinese)
                    return;

                var zhTitle = ModTranslationService.TryGetCachedZh(mod.Name)
                    ?? (translatedMap.TryGetValue(mod.Name.Trim(), out var t) ? t : null);
                if (!string.IsNullOrWhiteSpace(zhTitle))
                {
                    titleBlock.Text = zhTitle;
                    origTitleBlock.Visibility = !string.Equals(zhTitle, mod.Name, StringComparison.OrdinalIgnoreCase)
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }

                if (summaryBlock is not null && !string.IsNullOrWhiteSpace(mod.Summary))
                {
                    var zhSum = ModTranslationService.TryGetCachedZh(mod.Summary)
                        ?? (translatedMap.TryGetValue(mod.Summary.Trim(), out var s) ? s : null);
                    if (!string.IsNullOrWhiteSpace(zhSum))
                        summaryBlock.Text = zhSum;
                }

                foreach (var (raw, tb) in fileDescBindings)
                {
                    var zhFile = ModTranslationService.TryGetCachedZh(raw)
                        ?? (translatedMap.TryGetValue(raw.Trim(), out var f) ? f : null);
                    if (!string.IsNullOrWhiteSpace(zhFile))
                        tb.Text = zhFile;
                }

                foreach (var (req, tb) in reqBindings)
                {
                    if (string.IsNullOrWhiteSpace(req.Notes)) continue;
                    var zhNote = ModTranslationService.TryGetCachedZh(req.Notes)
                        ?? (translatedMap.TryGetValue(req.Notes.Trim(), out var n) ? n : null);
                    if (!string.IsNullOrWhiteSpace(zhNote))
                        tb.Text = zhNote;
                }

                if (descBlock is not null && !string.IsNullOrWhiteSpace(_selectedModTranslatedDescription))
                {
                    var text = _selectedModTranslatedDescription!;
                    descBlock.Text = text.Length > 420 ? text[..420] + "…" : text;
                }

                langLabel.Text = "中文";
            });
        }
        catch (OperationCanceledException) { }
        catch
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_modTranslateToChinese) langLabel.Text = "中文";
            });
        }
    }

    private Border BuildNexusModFileCard(
        GameLibraryEntry game,
        NexusModSummary mod,
        NexusModFile file,
        bool isPremium,
        InstalledModRecord? downloadedSameFile,
        InstalledModRecord? installedMainRecord,
        out Button? downloadBtn,
        out TextBlock? fileDescBlock)
    {
        downloadBtn = null;
        fileDescBlock = null;
        var isAlreadyDownloaded = downloadedSameFile is not null;
        var isUpdateCandidate = !isAlreadyDownloaded
            && file.CategoryId == 1
            && installedMainRecord is not null
            && !string.IsNullOrWhiteSpace(file.Version)
            && !string.IsNullOrWhiteSpace(installedMainRecord.Version)
            && !string.Equals(file.Version.Trim(), installedMainRecord.Version.Trim(), StringComparison.OrdinalIgnoreCase);

        var stack = new StackPanel { Spacing = 6 };
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(file.Name) ? file.FileName : file.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });

        var (catLabel, catColor) = file.CategoryId switch
        {
            1 => ("主文件", Color.FromArgb(0xFF, 0x34, 0xD3, 0x99)),
            2 => ("更新", Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)),
            3 => ("可选", Color.FromArgb(0xFF, 0xA8, 0x79, 0xFF)),
            _ => ("其他", Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8))
        };

        var fileMeta = new List<string>();
        if (!string.IsNullOrWhiteSpace(file.Version)) fileMeta.Add($"v{file.Version}");
        if (file.SizeBytes > 0) fileMeta.Add(GameLibraryModService.FormatFileSize(file.SizeBytes));
        if (file.UploadedAt.HasValue) fileMeta.Add(file.UploadedAt.Value.ToLocalTime().ToString("yyyy-MM-dd"));

        var metaRow = new Grid { ColumnSpacing = 7 };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaRow.Children.Add(CreateModTagBadge(catLabel, catColor));
        if (fileMeta.Count > 0)
        {
            var metaText = new TextBlock
            {
                Text = string.Join(" · ", fileMeta),
                FontSize = 11,
                Foreground = LauncherPageTheme.MutedInk,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };
            Grid.SetColumn(metaText, 1);
            metaRow.Children.Add(metaText);
        }
        left.Children.Add(metaRow);
        top.Children.Add(left);

        var actionRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 8));
        if (isAlreadyDownloaded)
        {
            // 非交互式翡翠绿状态胶囊：物理不可点击，且避免 Button.IsEnabled=false 在 WinUI3 下被系统灰化失色
            var doneGreen = LauncherPageTheme.ReadableColor(Color.FromArgb(0xFF, 0x34, 0xD3, 0x99));
            var donePill = new Border
            {
                MinHeight = 36,
                Padding = new Thickness(12, 6, 12, 6),
                CornerRadius = actionRadius,
                Background = new SolidColorBrush(Color.FromArgb(0x22, 0x10, 0xB9, 0x81)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, doneGreen.R, doneGreen.G, doneGreen.B)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new FontIcon
                        {
                            Glyph = "\uE73E",
                            FontSize = 12,
                            Foreground = new SolidColorBrush(doneGreen),
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = "已下载",
                            FontSize = 12,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(doneGreen),
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            ToolTipService.SetToolTip(donePill, "该文件已下载，不可重复下载；如需重装请先前往管理页卸载");
            Grid.SetColumn(donePill, 1);
            top.Children.Add(donePill);
        }
        else
        {
            var btnLabel = isUpdateCandidate ? "更新版本" : (isPremium ? "直接下载" : "下载 / 安装");
            downloadBtn = new Button
            {
                MinHeight = 36,
                Padding = new Thickness(12, 6, 12, 6),
                CornerRadius = actionRadius,
                Background = file.CategoryId == 1 ? LauncherPageTheme.Accent : LauncherPageTheme.Surface,
                Foreground = file.CategoryId == 1 ? LauncherPageTheme.OnAccent : LauncherPageTheme.Ink,
                BorderBrush = file.CategoryId == 1 ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children =
                    {
                        new FontIcon
                        {
                            Glyph = "\uE896",
                            FontSize = 12.5,
                            Foreground = file.CategoryId == 1 ? LauncherPageTheme.OnAccent : LauncherPageTheme.Accent
                        },
                        new TextBlock
                        {
                            Text = btnLabel,
                            FontSize = 12,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = file.CategoryId == 1 ? LauncherPageTheme.OnAccent : LauncherPageTheme.Ink
                        }
                    }
                }
            };
            var replaceTarget = isUpdateCandidate ? installedMainRecord : null;
            AutomationProperties.SetName(downloadBtn, $"{btnLabel} {file.Name}");
            downloadBtn.Click += async (_, _) => await HandleDownloadNexusFileAsync(game, mod, file, replaceTarget);
            Grid.SetColumn(downloadBtn, 1);
            top.Children.Add(downloadBtn);
        }
        stack.Children.Add(top);

        if (!string.IsNullOrWhiteSpace(file.Description))
        {
            var initialDesc = _modTranslateToChinese
                ? (ModTranslationService.TryGetCachedZh(file.Description) ?? file.Description)
                : file.Description;
            fileDescBlock = new TextBlock
            {
                Text = initialDesc,
                FontSize = 11.2,
                LineHeight = 17.5,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            stack.Children.Add(fileDescBlock);
        }

        return CreateDetailCard(stack);
    }

    // =========================================================================
    //  4. 子视图：MOD 卡片设置（API Key / NXM 直下 / 游戏绑定 / 部署目录）
    // =========================================================================

    private Control BuildModSettingsPage(StackPanel host, GameLibraryEntry game, GameModConfig config)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var controlRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));

        var headerRow = new Grid { ColumnSpacing = 8 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var backBtn = SecondaryIconButton("返回", "\uE72B", () =>
        {
            CloseModSubView();
            return Task.CompletedTask;
        });
        headerRow.Children.Add(backBtn);
        var title = CreateSectionHeader("MOD 卡片设置", "\uE713");
        Grid.SetColumn(title, 1);
        headerRow.Children.Add(title);
        host.Children.Add(headerRow);

        host.Children.Add(CreateModStatusBanner());

        // 0) 内置精简弹窗登录（推荐，登录一次永久记住，全程不跳外部浏览器）
        var webSession = NexusWebSessionService.Load();
        var webLoginStack = new StackPanel { Spacing = 8 };
        webLoginStack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                CreateNexusModsLogo(16, branded: true),
                new TextBlock
                {
                    Text = "Nexus Mods 账号登录（推荐）",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        });
        webLoginStack.Children.Add(new TextBlock
        {
            Text = webSession.IsLoggedIn
                ? (!string.IsNullOrWhiteSpace(webSession.Username)
                    ? $"已登录 N 网账号：{webSession.Username}（会话已持久保存，点击 MOD 即在内置弹窗下载并自动安装）"
                    : "已登录 N 网账号（会话已持久保存，点击 MOD 即在内置弹窗下载并自动安装）")
                : "在精简内置弹窗登录一次 Nexus Mods 即永久记住；后续下载任何 MOD 都自动接管进度、自动解压部署，全程不跳转外部浏览器（免费账号与会员通用）。",
            FontSize = 11.5,
            LineHeight = 18.5,
            Foreground = webSession.IsLoggedIn ? LauncherPageTheme.Success : LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        });
        var webLoginBtns = new Grid { ColumnSpacing = 8 };
        webLoginBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (webSession.IsLoggedIn)
            webLoginBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var loginBtn = SecondaryIconButton(
            webSession.IsLoggedIn ? "重新登录 / 切换账号" : "登录 N 网账号",
            "\uE77B",
            () => OpenNexusPopupLoginAsync());
        loginBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        webLoginBtns.Children.Add(loginBtn);

        if (webSession.IsLoggedIn)
        {
            var logoutBtn = DangerActionButton("退出登录", "\uE7E8", async () =>
            {
                await LogoutModWebSessionAsync();
                SetStatus("已退出 Nexus Mods 账号并清理本地会话。");
                RebuildModSectionOnly(focusContent: false);
            });
            Grid.SetColumn(logoutBtn, 1);
            webLoginBtns.Children.Add(logoutBtn);
        }
        webLoginStack.Children.Add(webLoginBtns);
        host.Children.Add(CreateDetailCard(webLoginStack));

        // 1) 进阶：Nexus Mods API Key 设置（可选）
        var apiStack = new StackPanel { Spacing = 8 };
        apiStack.Children.Add(CreateSectionHeader("进阶：Personal API Key（可选）", "\uE8D7"));

        var accountStatusText = new TextBlock
        {
            Text = _nexusUserInfo is not null
                ? $"已绑定 Key：{_nexusUserInfo.Name}（{(_nexusUserInfo.IsPremium ? "Premium 会员 · 支持后台静默一键直下" : "免费账号 · 建议优先使用上方直接登录下载")}）"
                : (NexusModsClient.HasApiKey
                    ? "已保存 API Key（点击下方「验证」刷新账号状态）"
                    : "可选配置：如您是 Premium 会员且希望跳过下载确认页、后台静默一键直下，可在此填入 Personal API Key。"),
            FontSize = 11.5,
            Foreground = _nexusUserInfo?.IsPremium == true ? LauncherPageTheme.Success : LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        };
        apiStack.Children.Add(accountStatusText);

        var keyBox = new PasswordBox
        {
            PlaceholderText = NexusModsClient.HasApiKey ? "已保存（输入新 Key 可覆盖）" : "粘贴 Nexus Personal API Key…",
            CornerRadius = controlRadius,
            MinHeight = 36
        };
        AutomationProperties.SetName(keyBox, "Nexus Mods Personal API Key");
        apiStack.Children.Add(keyBox);

        var apiBtnRow = new Grid { ColumnSpacing = 8 };
        apiBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        apiBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        apiBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var verifyBtn = SecondaryIconButton("验证并保存", "\uE73E", async () =>
        {
            var inputKey = keyBox.Password.Trim();
            if (string.IsNullOrWhiteSpace(inputKey))
                inputKey = NexusModsClient.LoadApiKey() ?? "";
            if (string.IsNullOrWhiteSpace(inputKey))
            {
                SetStatus("请先输入或粘贴 Nexus Personal API Key。");
                return;
            }
            var opSeq = BeginModOp(game.Id);
            if (opSeq == 0) return;
            ShowModBanner("正在向 Nexus Mods 验证 API Key…", indeterminate: true);
            try
            {
                var user = await NexusModsClient.ValidateApiKeyAsync(inputKey);
                await Task.Run(() => NexusModsClient.SaveApiKey(inputKey, user));
                _nexusUserInfo = user;
                if (!IsCurrentModOp(opSeq, game.Id)) return;
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
                SetStatus($"验证成功：{user.Name}（{(user.IsPremium ? "Premium 会员" : "免费账号")}）");
                RebuildModSectionOnly(focusContent: false, preserveScroll: true);
            }
            catch (Exception ex)
            {
                if (IsCurrentModOp(opSeq, game.Id))
                {
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                    SetStatus(ex.Message);
                }
            }
            finally { EndModOp(opSeq, game.Id); }
        });
        apiBtnRow.Children.Add(verifyBtn);

        var getKeyBtn = SecondaryIconButton("获取 API Key", "\uE8A7", () =>
        {
            OpenUrlExternal(NexusModsClient.ApiKeySettingsUrl);
            SetStatus("已在浏览器打开 Nexus API Keys 页面，滑到底部生成并复制 Personal API Key。");
            return Task.CompletedTask;
        });
        Grid.SetColumn(getKeyBtn, 1);
        apiBtnRow.Children.Add(getKeyBtn);

        var clearKeyBtn = DangerActionButton("清除", "\uE74D", () =>
        {
            NexusModsClient.ClearApiKey();
            _nexusUserInfo = null;
            SetStatus("已清除保存的 Nexus API Key。");
            RebuildModSectionOnly(focusContent: false, preserveScroll: true);
            return Task.CompletedTask;
        });
        clearKeyBtn.IsEnabled = NexusModsClient.HasApiKey;
        Grid.SetColumn(clearKeyBtn, 2);
        apiBtnRow.Children.Add(clearKeyBtn);

        apiStack.Children.Add(apiBtnRow);
        host.Children.Add(CreateDetailCard(apiStack));

        // 2) NXM 链接直下工具（方便免费用户粘贴 nxm:// 下载链接直接高速安装）
        var nxmStack = new StackPanel { Spacing = 8 };
        nxmStack.Children.Add(CreateSectionHeader("通过 NXM 链接直接下载", "\uE71B"));
        nxmStack.Children.Add(new TextBlock
        {
            Text = "配置 API Key 后（免费账号同样可用），在 N 网点击「Mod Manager Download」复制 nxm:// 链接粘贴到此处即可直接下载并安装。",
            FontSize = 11.2,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        });
        var nxmRow = new Grid { ColumnSpacing = 8 };
        nxmRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nxmRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nxmBox = new TextBox
        {
            PlaceholderText = "nxm://game/mods/123/files/456?key=...&expires=...",
            CornerRadius = controlRadius,
            MinHeight = 36
        };
        AutomationProperties.SetName(nxmBox, "NXM 下载链接");
        nxmRow.Children.Add(nxmBox);

        var nxmGoBtn = SecondaryIconButton("下载安装", "\uE896", async () =>
        {
            var raw = nxmBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                raw = await TryReadClipboardTextAsync() ?? "";
            await DownloadFromNxmUrlAsync(game, raw, metaOverride: null, replaceModId: null);
        });
        Grid.SetColumn(nxmGoBtn, 1);
        nxmRow.Children.Add(nxmGoBtn);
        nxmStack.Children.Add(nxmRow);
        host.Children.Add(CreateDetailCard(nxmStack));

        // 3) N 网游戏专区绑定
        var bindStack = new StackPanel { Spacing = 8 };
        bindStack.Children.Add(CreateSectionHeader("绑定的 N 网游戏专区", "\uE7FC"));
        bindStack.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(config.NexusGameName)
                ? $"当前绑定：{config.NexusGameName}（domain: {config.NexusGameDomain}）"
                : "当前尚未绑定（首次浏览时将自动按游戏名匹配）",
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        });
        var bindBtns = new Grid { ColumnSpacing = 8 };
        bindBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bindBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bindBtns.Children.Add(SecondaryIconButton("搜索切换游戏", "\uE721", () => OpenSelectNexusGameDialogAsync(game)));
        var resetBindBtn = SecondaryIconButton("重置自动匹配", "\uE72C", async () =>
        {
            config.NexusGameDomain = null;
            config.NexusGameId = null;
            config.NexusGameName = null;
            await Task.Run(() => GameLibraryModService.SaveConfig(game.Id, config));
            if (_game?.Id != game.Id) return;
            _modBrowseLoadedForDomain = null;
            _modBrowseItems = [];
            _modAutoMatchAttempted = false;
            SetStatus("已清除游戏绑定，下次浏览将重新自动匹配。");
            RebuildModSectionOnly(focusContent: false, preserveScroll: true);
        });
        Grid.SetColumn(resetBindBtn, 1);
        bindBtns.Children.Add(resetBindBtn);
        bindStack.Children.Add(bindBtns);
        host.Children.Add(CreateDetailCard(bindStack));

        // 4) MOD 部署目录
        var dirStack = new StackPanel { Spacing = 8 };
        dirStack.Children.Add(CreateSectionHeader("MOD 部署目标目录", "\uE8B7"));
        var resolvedDir = GameLibraryModService.ResolveDeployDirectory(game, config);
        dirStack.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(config.CustomDeployDirectory)
                ? $"手动指定：{config.CustomDeployDirectory}"
                : (!string.IsNullOrWhiteSpace(resolvedDir)
                    ? $"自动识别：{resolvedDir}"
                    : "未识别到游戏目录，请手动选择 MOD 部署目录"),
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        });
        var dirBtns = new Grid { ColumnSpacing = 8 };
        dirBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dirBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dirBtns.Children.Add(SecondaryIconButton("选择目录", "\uE8DA", async () =>
        {
            if (_modBusy) return;
            var folder = await CreateFolderPicker().PickSingleFolderAsync();
            if (folder is null) return;
            var opSeq = BeginModOp(game.Id);
            if (opSeq == 0) return;
            try
            {
                ShowModBanner("正在迁移 MOD 部署目录…", indeterminate: true);
                var (ok, msg) = await Task.Run(() => GameLibraryModService.ChangeDeployDirectory(game, folder.Path));
                if (!IsCurrentModOp(opSeq, game.Id)) return;
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
                SetStatus(msg);
                RebuildModSectionOnly(focusContent: false, preserveScroll: true);
            }
            finally { EndModOp(opSeq, game.Id); }
        }));
        var resetDirBtn = SecondaryIconButton("恢复自动识别", "\uE72C", async () =>
        {
            var opSeq = BeginModOp(game.Id);
            if (opSeq == 0) return;
            try
            {
                ShowModBanner("正在恢复自动识别的部署目录…", indeterminate: true);
                var (ok, msg) = await Task.Run(() => GameLibraryModService.ChangeDeployDirectory(game, null));
                if (!IsCurrentModOp(opSeq, game.Id)) return;
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
                SetStatus(msg);
                RebuildModSectionOnly(focusContent: false, preserveScroll: true);
            }
            finally { EndModOp(opSeq, game.Id); }
        });
        Grid.SetColumn(resetDirBtn, 1);
        dirBtns.Children.Add(resetDirBtn);
        dirStack.Children.Add(dirBtns);
        host.Children.Add(CreateDetailCard(dirStack));

        // 5) 浏览过滤偏好
        var prefRow = new Grid { ColumnSpacing = 10 };
        prefRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        prefRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        prefRow.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "显示成人内容（NSFW / 18+）", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink },
                new TextBlock { Text = "开启后在浏览与搜索 N 网时包含标记为成人的 MOD", FontSize = 11, Foreground = LauncherPageTheme.MutedInk }
            }
        });
        var adultToggle = new ToggleSwitch { IsOn = config.IncludeAdultMods, OnContent = "", OffContent = "", MinWidth = 0 };
        AutomationProperties.SetName(adultToggle, "显示成人内容开关");
        adultToggle.Toggled += (_, _) =>
        {
            config.IncludeAdultMods = adultToggle.IsOn;
            var gid = game.Id;
            _ = Task.Run(() => GameLibraryModService.SaveConfig(gid, config));
            _modBrowseLoadedForDomain = null;
            _modBrowseCategories = [];
            _modBrowseCategoriesKey = null;
        };
        Grid.SetColumn(adultToggle, 1);
        prefRow.Children.Add(adultToggle);
        host.Children.Add(CreateDetailCard(prefRow));

        return backBtn;
    }

    // =========================================================================
    //  5. 下载、导入、管理弹窗与核心动作
    // =========================================================================

    private async Task HandleDownloadNexusFileAsync(
        GameLibraryEntry game,
        NexusModSummary mod,
        NexusModFile file,
        InstalledModRecord? replaceTarget)
    {
        if (_modBusy) return;

        // 兜底防重复下载校验：若该文件已下载，则直接拦截
        var freshConfig = GameLibraryModService.LoadConfig(game.Id);
        var alreadyDownloaded = GameLibraryModService.FindDownloadedRecordForFile(
            freshConfig, mod.GameDomain, mod.ModId, file.FileId, file.FileName, file.Version, file.CategoryId);
        if (alreadyDownloaded is not null)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            var tip = $"「{alreadyDownloaded.Name}」已下载，不可重复下载（如需重装请先在管理页卸载）。";
            SetStatus(tip);
            FloatingToastService.Show(tip, warning: true);
            RebuildModSectionOnly(focusContent: false);
            return;
        }

        var apiKey = NexusModsClient.LoadApiKey();
        if (!string.IsNullOrWhiteSpace(apiKey) && _nexusUserInfo is null)
            _nexusUserInfo = await NexusModsClient.EnsureCurrentUserInfoAsync();

        var translatedName = _modTranslateToChinese ? ModTranslationService.TryGetCachedZh(mod.Name) : null;
        var translatedSummary = _modTranslateToChinese ? ModTranslationService.TryGetCachedZh(mod.Summary) : null;
        var meta = new ModImportMetadata(
            Name: !string.IsNullOrWhiteSpace(translatedName) ? translatedName : mod.Name,
            Author: mod.Author,
            Version: !string.IsNullOrWhiteSpace(file.Version) ? file.Version : mod.Version,
            Category: ModTranslationService.TranslateCategoryInstant(mod.Category),
            Summary: !string.IsNullOrWhiteSpace(translatedSummary) ? translatedSummary : mod.Summary,
            NexusGameDomain: mod.GameDomain,
            NexusGameId: mod.GameId,
            NexusModId: mod.ModId,
            NexusFileId: file.FileId,
            NexusFileName: file.FileName,
            ThumbnailUrl: mod.ThumbnailUrl ?? mod.PictureUrl,
            PageUrl: NexusModsClient.GetModPageUrl(mod.GameDomain, mod.ModId),
            DescriptionHint: _selectedNexusModDetail?.Description);

        // 1) Premium API Key：后台静默高速直下并自动安装
        if (!string.IsNullOrWhiteSpace(apiKey) && _nexusUserInfo?.IsPremium == true)
        {
            await DownloadAndInstallViaApiAsync(game, mod.GameDomain, mod.ModId, file.FileId, file.FileName, apiKey, null, null, meta, replaceTarget?.Id);
            return;
        }

        // 2) 内置精简下载弹窗（免费账号与会员通用，不跳外部浏览器；下载后切纯净进度界面并自动安装）
        await DownloadViaCompactPopupAndAutoInstallAsync(game, mod, file, apiKey, meta, replaceTarget?.Id);
    }

    private async Task OpenNexusPopupLoginAsync()
    {
        var result = await ShowModWebLoginModalAsync();
        if (result.LoggedIn)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            var msg = !string.IsNullOrWhiteSpace(result.Username)
                ? $"已登录 Nexus Mods（{result.Username}），现在可直接点击 MOD 在软件内弹窗下载安装。"
                : "已登录 Nexus Mods，现在可直接点击 MOD 在软件内弹窗下载安装。";
            FloatingToastService.Show(msg);
            if (_game is not null && CurrentDetailCardId == GameLibraryCardIds.Mod)
            {
                SetStatus(msg);
                RebuildModSectionOnly(focusContent: false);
            }
        }
    }

    private async Task DownloadViaCompactPopupAndAutoInstallAsync(
        GameLibraryEntry game,
        NexusModSummary mod,
        NexusModFile file,
        string? apiKey,
        ModImportMetadata meta,
        Guid? replaceModId)
    {
        var opSeq = BeginModOp(game.Id);
        if (opSeq == 0) return;

        var downloadPageUrl = NexusModsClient.GetFileDownloadPageUrl(mod.GameDomain, mod.ModId, file.FileId);
        var downloadsDir = GameLibraryModService.GetDownloadsDir(game.Id);
        var displayName = !string.IsNullOrWhiteSpace(meta.Name) ? meta.Name : mod.Name;
        NexusPopupDownloadResult popupResult;
        try
        {
            popupResult = await ShowModWebDownloadModalAsync(
                displayName,
                downloadPageUrl,
                downloadsDir,
                file.FileName,
                progress =>
                {
                    if (IsModWebModalOpen) return;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!IsCurrentModOp(opSeq, game.Id)) return;
                        var speedText = progress.BytesPerSecond > 0 ? $" · {GameLibraryModService.FormatFileSize((long)progress.BytesPerSecond)}/s" : "";
                        var sizeText = progress.TotalBytes is > 0
                            ? $"{GameLibraryModService.FormatFileSize(progress.BytesReceived)} / {GameLibraryModService.FormatFileSize(progress.TotalBytes.Value)}"
                            : GameLibraryModService.FormatFileSize(progress.BytesReceived);
                        ShowModBanner($"正在下载「{displayName}」（{sizeText}{speedText}）", progress: progress.Fraction, indeterminate: progress.Fraction is null);
                    });
                });

            if (!string.IsNullOrWhiteSpace(popupResult.DownloadedArchivePath) && File.Exists(popupResult.DownloadedArchivePath))
            {
                var downloadedPath = popupResult.DownloadedArchivePath!;
                try
                {
                    // 即使下载期间侧边栏被自动隐藏，依然强制完成解压、部署、启用并弹悬浮提示！
                    FloatingToastService.Show($"下载完成，正在自动解压并部署「{displayName}」…");
                    if (IsCurrentModOp(opSeq, game.Id))
                        ShowModBanner($"正在解压并部署「{displayName}」…", indeterminate: true);
                    var (ok, _, msg) = await Task.Run(() =>
                        GameLibraryModService.InstallFromArchive(game, downloadedPath, meta, enableImmediately: true, replaceModId: replaceModId));

                    FloatingToastService.Show(ok ? $"MOD 已自动安装：{msg}" : $"MOD 安装失败：{msg}", warning: !ok);
                    if (SettingsService.Current.UiSoundEnabled)
                        UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);

                    var dq = App.Main?.DispatcherQueue ?? DispatcherQueue;
                    dq?.TryEnqueue(() =>
                    {
                        if (IsCurrentModOp(opSeq, game.Id) && CurrentDetailCardId == GameLibraryCardIds.Mod)
                        {
                            SetStatus(msg);
                            if (ok) _modSubView = ModSubView.Manage;
                            RebuildModSectionOnly(focusContent: true);
                        }
                    });
                }
                finally
                {
                    try { if (File.Exists(downloadedPath)) File.Delete(downloadedPath); } catch { }
                }
                return;
            }
        }
        finally
        {
            EndModOp(opSeq, game.Id);
        }

        if (!string.IsNullOrWhiteSpace(popupResult.NxmUrl))
        {
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                await DownloadFromNxmUrlAsync(game, popupResult.NxmUrl!, meta, replaceModId);
            }
            else
            {
                FloatingToastService.Show("免费账号请点击网页中的「Slow Download（免费下载）」，下载将自动接管并安装。", warning: true);
            }
            return;
        }

        if (!popupResult.Cancelled && !string.IsNullOrWhiteSpace(popupResult.ErrorMessage))
        {
            FloatingToastService.Show($"内置下载弹窗启动失败：{popupResult.ErrorMessage}", warning: true);
            if (_game?.Id == game.Id)
                await OpenFreeDownloadGuideDialogAsync(game, mod, file, meta, replaceModId);
        }
    }

    private async Task OpenFreeDownloadGuideDialogAsync(
        GameLibraryEntry game,
        NexusModSummary mod,
        NexusModFile file,
        ModImportMetadata meta,
        Guid? replaceModId)
    {
        var downloadPageUrl = NexusModsClient.GetFileDownloadPageUrl(mod.GameDomain, mod.ModId, file.FileId);
        var hasApiKey = NexusModsClient.HasApiKey;

        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock
        {
            Text = hasApiKey
                ? "当前为 Nexus 免费账号，N 网规定仅 Premium 会员可通过 API 直接拉取文件。您可以通过以下任意一种方式一键安装此 MOD："
                : "尚未配置 Nexus Premium API Key。您可以通过以下任意一种方式下载并安装此 MOD：",
            FontSize = 12,
            LineHeight = 19,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        });

        var statusLabel = new TextBlock
        {
            FontSize = 11.5,
            Foreground = LauncherPageTheme.Accent,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        ContentDialog? dialog = null;
        Func<Task>? nextAction = null;

        stack.Children.Add(CreateDialogActionTile(
            "1. 打开 N 网下载页（免费 Slow Download）",
            "在浏览器下载后，点击下方「扫描 Downloads 自动导入」即可一键安装",
            "\uE8A7",
            () =>
            {
                OpenUrlExternal(downloadPageUrl);
                statusLabel.Text = "已在浏览器打开下载页，完成下载后点下方「扫描 Downloads 自动导入」即可。";
                statusLabel.Visibility = Visibility.Visible;
                return Task.CompletedTask;
            }));

        stack.Children.Add(CreateDialogActionTile(
            "2. 扫描 Downloads 自动导入刚下载的包",
            $"自动匹配 {file.FileName} 或 MOD #{mod.ModId} 压缩包",
            "\uE72C",
            async () =>
            {
                statusLabel.Text = "正在扫描系统「下载」目录…";
                statusLabel.Visibility = Visibility.Visible;
                var found = await Task.Run(() => GameLibraryModService.ScanSystemDownloads(file.FileName, mod.ModId));
                if (found.Count == 0)
                {
                    statusLabel.Text = "暂未在「下载」目录发现匹配压缩包，请先完成浏览器下载，或使用下方手动选择。";
                    statusLabel.Visibility = Visibility.Visible;
                    return;
                }
                var top = found[0];
                nextAction = () => InstallArchiveWithProgressAsync(game, top.FullPath, meta, replaceModId);
                dialog?.Hide();
            }));

        stack.Children.Add(CreateDialogActionTile(
            "3. 粘贴 nxm:// 链接高速直下",
            hasApiKey ? "从剪贴板读取 nxm:// 链接并用您的 API Key 直接拉取" : "需先在 MOD 设置中填入免费的 Nexus API Key",
            "\uE71B",
            async () =>
            {
                if (!hasApiKey)
                {
                    statusLabel.Text = "请先在 MOD 设置中保存 Nexus API Key（免费账号即可），再使用 nxm:// 链接直下。";
                    statusLabel.Visibility = Visibility.Visible;
                    return;
                }
                var clip = await TryReadClipboardTextAsync();
                if (!NexusModsClient.TryParseNxmUrl(clip, out _))
                {
                    statusLabel.Text = "剪贴板中未检测到有效的 nxm:// 链接，请在网页右键「Mod Manager Download」复制链接后再点此项。";
                    statusLabel.Visibility = Visibility.Visible;
                    return;
                }
                nextAction = () => DownloadFromNxmUrlAsync(game, clip!, meta, replaceModId);
                dialog?.Hide();
            }));

        stack.Children.Add(CreateDialogActionTile(
            "4. 手动选择已下载的本地压缩包",
            "选择任意 .zip / .7z / .rar 并自动绑定此 N 网 MOD 信息",
            "\uE8E5",
            () =>
            {
                nextAction = async () =>
                {
                    var picked = await Picker(".zip", ".7z", ".rar").PickSingleFileAsync();
                    if (picked is not null && _game?.Id == game.Id)
                        await InstallArchiveWithProgressAsync(game, picked.Path, meta, replaceModId);
                };
                dialog?.Hide();
                return Task.CompletedTask;
            }));

        stack.Children.Add(statusLabel);

        dialog = new ContentDialog
        {
            Title = CreateDialogHeader("下载与安装 MOD", $"{mod.Name} · {file.Name}", "\uE896"),
            Content = new ScrollViewer { Content = stack, MaxHeight = DialogMaxScrollHeight(168) },
            CloseButtonText = "取消"
        };
        await ShowDialogAsync(dialog);
        if (nextAction is not null && _game?.Id == game.Id) await nextAction();
    }

    private async Task DownloadFromNxmUrlAsync(
        GameLibraryEntry game,
        string rawUrl,
        ModImportMetadata? metaOverride,
        Guid? replaceModId)
    {
        if (_modBusy || _game?.Id != game.Id) return;
        if (!NexusModsClient.TryParseNxmUrl(rawUrl, out var req) || req is null)
        {
            SetStatus("未识别到有效的 nxm:// 链接（格式应为 nxm://游戏/mods/ID/files/ID?key=...&expires=...）。");
            return;
        }
        var freshConfig = GameLibraryModService.LoadConfig(game.Id);
        var dup = GameLibraryModService.FindDownloadedRecordForFile(freshConfig, req.GameDomain, req.ModId, req.FileId);
        if (dup is not null)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            var tip = $"「{dup.Name}」的该文件已下载，不可重复下载。";
            SetStatus(tip);
            FloatingToastService.Show(tip, warning: true);
            return;
        }
        var apiKey = NexusModsClient.LoadApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            SetStatus("使用 nxm:// 直下需要先在 MOD 设置中配置 Nexus API Key（免费账号即可）。");
            return;
        }

        // 若缺少元数据则顺手通过公开 GraphQL 补齐名称、作者、封面
        var meta = metaOverride;
        if (meta is null)
        {
            var metaOpSeq = BeginModOp(game.Id);
            if (metaOpSeq == 0) return;
            try
            {
                ShowModBanner("正在解析 NXM 链接对应的 MOD 信息…", indeterminate: true);
                var gameInfo = await NexusModsClient.GetGameByDomainAsync(req.GameDomain);
                if (!IsCurrentModOp(metaOpSeq, game.Id)) return;
                if (gameInfo is not null)
                {
                    var detail = await NexusModsClient.GetModDetailAsync(gameInfo.Id, req.ModId, req.GameDomain);
                    if (!IsCurrentModOp(metaOpSeq, game.Id)) return;
                    if (detail is not null)
                    {
                        var s = detail.Summary;
                        meta = new ModImportMetadata(
                            Name: s.Name, Author: s.Author, Version: s.Version, Category: s.Category,
                            Summary: s.Summary, NexusGameDomain: req.GameDomain, NexusGameId: gameInfo.Id,
                            NexusModId: req.ModId, NexusFileId: req.FileId, ThumbnailUrl: s.ThumbnailUrl ?? s.PictureUrl,
                            PageUrl: NexusModsClient.GetModPageUrl(req.GameDomain, req.ModId),
                            DescriptionHint: detail.Description);
                    }
                }
            }
            catch { }
            finally
            {
                EndModOp(metaOpSeq, game.Id);
            }
            if (_game?.Id != game.Id) return;
        }

        var fallbackFile = $"nexus-{req.ModId}-{req.FileId}.zip";
        await DownloadAndInstallViaApiAsync(game, req.GameDomain, req.ModId, req.FileId, fallbackFile, apiKey, req.Key, req.Expires, meta, replaceModId);
    }

    private async Task DownloadAndInstallViaApiAsync(
        GameLibraryEntry game,
        string gameDomain,
        int modId,
        int fileId,
        string fileNameHint,
        string apiKey,
        string? nxmKey,
        long? nxmExpires,
        ModImportMetadata? meta,
        Guid? replaceModId)
    {
        var opSeq = BeginModOp(game.Id);
        if (opSeq == 0) return;
        var ct = ResetModCts();
        string? downloadedArchive = null;
        try
        {
            ShowModBanner("正在向 Nexus Mods 请求高速下载节点…", indeterminate: true);
            var links = await NexusModsClient.GetDownloadLinksAsync(gameDomain, modId, fileId, apiKey, nxmKey, nxmExpires, ct);
            if (!IsCurrentModOp(opSeq, game.Id) || ct.IsCancellationRequested) return;
            if (links.Count == 0)
            {
                SetStatus("Nexus Mods 未返回可用的下载节点。");
                return;
            }

            var chosen = links[0];
            var safeFileName = SanitizeFileName(string.IsNullOrWhiteSpace(fileNameHint) ? $"mod-{modId}-{fileId}.zip" : fileNameHint);
            // 从 CDN URL 校正真实扩展名（避免 .7z / .rar 被误存为 .zip）
            if (Uri.TryCreate(chosen.Uri, UriKind.Absolute, out var cdnUri))
            {
                var uriFile = Path.GetFileName(cdnUri.AbsolutePath);
                if (!string.IsNullOrWhiteSpace(uriFile) && Path.HasExtension(uriFile))
                    safeFileName = SanitizeFileName(uriFile);
            }

            downloadedArchive = Path.Combine(GameLibraryModService.GetDownloadsDir(game.Id), safeFileName);
            var lastProgressTick = 0L;
            var progress = new Progress<ModDownloadProgress>(p =>
            {
                var now = Environment.TickCount64;
                var isFinal = p.TotalBytes is > 0 && p.BytesReceived >= p.TotalBytes.Value;
                if (!isFinal && lastProgressTick != 0 && now - lastProgressTick < 150) return;
                lastProgressTick = now;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!IsCurrentModOp(opSeq, game.Id)) return;
                    var speedText = p.BytesPerSecond > 0 ? $" · {GameLibraryModService.FormatFileSize((long)p.BytesPerSecond)}/s" : "";
                    var sizeText = p.TotalBytes is > 0
                        ? $"{GameLibraryModService.FormatFileSize(p.BytesReceived)} / {GameLibraryModService.FormatFileSize(p.TotalBytes.Value)}"
                        : GameLibraryModService.FormatFileSize(p.BytesReceived);
                    ShowModBanner($"正在下载 {safeFileName}（{sizeText}{speedText}）", progress: p.Fraction, indeterminate: p.Fraction is null);
                });
            });

            await NexusModsClient.DownloadFileAsync(chosen.Uri, downloadedArchive, progress, ct);
            if (!IsCurrentModOp(opSeq, game.Id) || ct.IsCancellationRequested) return;

            ShowModBanner("下载完成，正在解压并部署 MOD…", indeterminate: true);
            var (ok, _, msg) = await Task.Run(() =>
                GameLibraryModService.InstallFromArchive(game, downloadedArchive, meta, enableImmediately: true, replaceModId: replaceModId), ct);

            if (!IsCurrentModOp(opSeq, game.Id)) return;
            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
            SetStatus(msg);
            if (ok)
            {
                _modSubView = ModSubView.Manage;
                RebuildModSectionOnly(focusContent: true);
            }
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentModOp(opSeq, game.Id))
                SetStatus("已取消 MOD 下载。");
        }
        catch (Exception ex)
        {
            if (IsCurrentModOp(opSeq, game.Id))
            {
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                SetStatus(ex.Message);
            }
        }
        finally
        {
            EndModOp(opSeq, game.Id);
            if (!string.IsNullOrWhiteSpace(downloadedArchive))
            {
                try { if (File.Exists(downloadedArchive)) File.Delete(downloadedArchive); } catch { }
            }
        }
    }

    private async Task InstallArchiveWithProgressAsync(GameLibraryEntry game, string archivePath, ModImportMetadata? meta, Guid? replaceModId)
    {
        var opSeq = BeginModOp(game.Id);
        if (opSeq == 0) return;
        try
        {
            ShowModBanner($"正在解压并安装 {Path.GetFileName(archivePath)}…", indeterminate: true);
            var (ok, _, msg) = await Task.Run(() =>
                GameLibraryModService.InstallFromArchive(game, archivePath, meta, enableImmediately: true, replaceModId: replaceModId));
            if (!IsCurrentModOp(opSeq, game.Id)) return;
            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
            SetStatus(msg);
            if (ok)
            {
                _modSubView = ModSubView.Manage;
                RebuildModSectionOnly(focusContent: true);
            }
        }
        finally
        {
            EndModOp(opSeq, game.Id);
        }
    }

    private async Task OpenModImportChooserAsync(GameLibraryEntry game)
    {
        if (_modBusy || _game?.Id != game.Id) return;
        var recentDownloads = await Task.Run(() => GameLibraryModService.ScanSystemDownloads());
        if (_modBusy || _game?.Id != game.Id) return;
        var stack = new StackPanel { Spacing = 8 };
        ContentDialog? dialog = null;
        Func<Task>? nextAction = null;

        stack.Children.Add(CreateDialogActionTile(
            "选择本地 MOD 压缩包",
            "支持 .zip / .7z / .rar 或单个 .pak / .esp / .dll 文件",
            "\uE8E5",
            () =>
            {
                nextAction = async () =>
                {
                    var picked = await Picker(".zip", ".7z", ".rar", ".pak", ".esp", ".esm", ".dll").PickSingleFileAsync();
                    if (picked is not null && _game?.Id == game.Id)
                        await InstallArchiveWithProgressAsync(game, picked.Path, meta: null, replaceModId: null);
                };
                dialog?.Hide();
                return Task.CompletedTask;
            }));

        stack.Children.Add(CreateDialogActionTile(
            "导入本地 MOD 文件夹",
            "将已解压的 MOD 目录直接纳入统一启用与还原管理",
            "\uE8B7",
            () =>
            {
                nextAction = async () =>
                {
                    var folder = await CreateFolderPicker().PickSingleFolderAsync();
                    if (folder is null) return;
                    var opSeq = BeginModOp(game.Id);
                    if (opSeq == 0) return;
                    try
                    {
                        ShowModBanner($"正在导入文件夹 {folder.Name}…", indeterminate: true);
                        var (ok, _, msg) = await Task.Run(() => GameLibraryModService.InstallFromFolder(game, folder.Path));
                        if (!IsCurrentModOp(opSeq, game.Id)) return;
                        if (SettingsService.Current.UiSoundEnabled)
                            UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
                        SetStatus(msg);
                        RebuildModSectionOnly(focusContent: true);
                    }
                    finally
                    {
                        EndModOp(opSeq, game.Id);
                    }
                };
                dialog?.Hide();
                return Task.CompletedTask;
            }));

        if (recentDownloads.Count > 0)
        {
            stack.Children.Add(CreateSectionHeader($"最近下载的压缩包（{recentDownloads.Count}）", "\uE896"));
            foreach (var item in recentDownloads.Take(5))
            {
                stack.Children.Add(CreateDialogActionTile(
                    item.FileName,
                    $"{GameLibraryModService.FormatFileSize(item.SizeBytes)} · {item.LastWriteTime.ToLocalTime():MM-dd HH:mm}",
                    "\uE896",
                    () =>
                    {
                        nextAction = () => InstallArchiveWithProgressAsync(game, item.FullPath, meta: null, replaceModId: null);
                        dialog?.Hide();
                        return Task.CompletedTask;
                    }));
            }
        }

        dialog = new ContentDialog
        {
            Title = CreateDialogHeader("导入本地 MOD", game.DisplayName, "\uE8E5"),
            Content = new ScrollViewer { Content = stack, MaxHeight = DialogMaxScrollHeight(168) },
            CloseButtonText = "关闭"
        };
        await ShowDialogAsync(dialog);
        if (nextAction is not null && _game?.Id == game.Id) await nextAction();
    }

    private async Task OpenInstalledModManageDialogAsync(
        GameLibraryEntry game,
        InstalledModRecord mod,
        int index,
        int totalCount,
        ModConflictInfo? conflict)
    {
        var stack = new StackPanel { Spacing = 10 };

        // 信息摘要卡片
        var infoLines = new List<string>
        {
            $"状态：{(mod.Enabled ? "已启用" : "未启用")} · 优先级 #{index + 1} / {totalCount}",
            $"文件：{mod.FileCount} 个（{GameLibraryModService.FormatFileSize(mod.SizeBytes)}）",
            $"来源包：{mod.SourceArchiveName}"
        };
        if (!string.IsNullOrWhiteSpace(mod.Version))
            infoLines.Add($"当前版本：v{mod.Version}" + (mod.HasUpdate ? $"（N网最新：v{mod.LatestVersion}）" : ""));
        if (conflict is not null)
            infoLines.Add($"文件冲突：与 {string.Join("、", conflict.ConflictingModNames)} 存在 {conflict.ConflictFileCount} 个重叠文件（排在更靠后的 MOD 会覆盖前者）");

        stack.Children.Add(CreateDetailCard(new TextBlock
        {
            Text = string.Join("\n", infoLines),
            FontSize = 11.8,
            LineHeight = 19,
            Foreground = conflict is not null ? LauncherPageTheme.Warning : LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        }));

        // 目标相对子路径编辑
        var subPathBox = CreateDialogTextBox(mod.TargetSubPath ?? "", "留空则直接部署到游戏根目录，例如 Data 或 mods");
        stack.Children.Add(CreateDialogLabeledField("单 MOD 部署子路径（可选）", subPathBox, "用于补全部分压缩包缺少的顶层文件夹"));

        ContentDialog? dialog = null;
        Func<Task>? nextAction = null;

        stack.Children.Add(CreateDialogActionTile(
            "保存部署子路径",
            "修改后若该 MOD 已启用将自动重新部署到新路径",
            "\uE74E",
            () =>
            {
                var nextSub = subPathBox.Text.Trim();
                nextAction = async () =>
                {
                    var opSeq = BeginModOp(game.Id);
                    if (opSeq == 0) return;
                    try
                    {
                        ShowModBanner($"正在更新「{mod.Name}」部署子路径…", indeterminate: true);
                        var (ok, msg) = await Task.Run(() => GameLibraryModService.UpdateModTargetSubPath(game, mod.Id, nextSub));
                        if (!IsCurrentModOp(opSeq, game.Id)) return;
                        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
                        SetStatus(msg);
                        RebuildModSectionOnly(focusContent: false, preserveScroll: true);
                    }
                    finally { EndModOp(opSeq, game.Id); }
                };
                dialog?.Hide();
                return Task.CompletedTask;
            }));

        if (totalCount > 1)
        {
            var orderGrid = new Grid { ColumnSpacing = 8 };
            orderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            orderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var upBtn = SecondaryIconButton("上移（降低覆盖）", "\uE74A", () =>
            {
                nextAction = async () =>
                {
                    var opSeq = BeginModOp(game.Id);
                    if (opSeq == 0) return;
                    try
                    {
                        ShowModBanner($"正在调整「{mod.Name}」加载顺序…", indeterminate: true);
                        var (_, msg) = await Task.Run(() => GameLibraryModService.MoveModOrder(game, mod.Id, -1));
                        if (!IsCurrentModOp(opSeq, game.Id)) return;
                        SetStatus(msg);
                        RebuildModSectionOnly(focusContent: false, preserveScroll: true);
                    }
                    finally { EndModOp(opSeq, game.Id); }
                };
                dialog?.Hide();
                return Task.CompletedTask;
            });
            upBtn.IsEnabled = index > 0;
            orderGrid.Children.Add(upBtn);

            var downBtn = SecondaryIconButton("下移（提高覆盖）", "\uE74B", () =>
            {
                nextAction = async () =>
                {
                    var opSeq = BeginModOp(game.Id);
                    if (opSeq == 0) return;
                    try
                    {
                        ShowModBanner($"正在调整「{mod.Name}」加载顺序…", indeterminate: true);
                        var (_, msg) = await Task.Run(() => GameLibraryModService.MoveModOrder(game, mod.Id, +1));
                        if (!IsCurrentModOp(opSeq, game.Id)) return;
                        SetStatus(msg);
                        RebuildModSectionOnly(focusContent: false, preserveScroll: true);
                    }
                    finally { EndModOp(opSeq, game.Id); }
                };
                dialog?.Hide();
                return Task.CompletedTask;
            });
            downBtn.IsEnabled = index < totalCount - 1;
            Grid.SetColumn(downBtn, 1);
            orderGrid.Children.Add(downBtn);
            stack.Children.Add(orderGrid);
        }

        if (mod.NexusModId is > 0 && mod.NexusGameId is > 0 && !string.IsNullOrWhiteSpace(mod.NexusGameDomain))
        {
            stack.Children.Add(CreateDialogActionTile(
                mod.HasUpdate ? $"前往下载新版（v{mod.LatestVersion}）" : "在卡包中查看 N 网文件页",
                "查看所有版本文件并直接下载更新或重装",
                "\uE896",
                () =>
                {
                    nextAction = () =>
                    {
                        var stub = new NexusModSummary(
                            mod.NexusModId.Value, mod.NexusGameId.Value, mod.NexusGameDomain!,
                            mod.Name, mod.Summary, mod.Author, mod.Version, mod.Category,
                            0, 0, mod.ThumbnailUrl, mod.ThumbnailUrl, mod.UpdatedAt, false);
                        OpenNexusModDetailView(game, stub, returnToManage: true);
                        return Task.CompletedTask;
                    };
                    dialog?.Hide();
                    return Task.CompletedTask;
                }));
        }

        if (!string.IsNullOrWhiteSpace(mod.PageUrl))
        {
            stack.Children.Add(CreateDialogActionTile(
                "在浏览器打开 N 网主页",
                mod.PageUrl!,
                "\uE8A7",
                () =>
                {
                    OpenUrlExternal(mod.PageUrl!);
                    return Task.CompletedTask;
                }));
        }

        stack.Children.Add(CreateDialogActionTile(
            "打开本地暂存文件夹",
            "查看该 MOD 解压后的全部原始文件结构",
            "\uE8B7",
            () =>
            {
                OpenFolderExternal(GameLibraryModService.GetModStagingDir(game.Id, mod));
                return Task.CompletedTask;
            }));

        stack.Children.Add(CreateDialogActionTile(
            "卸载此 MOD",
            "安全移除已部署文件、还原原版游戏备份并删除本地缓存",
            "\uE74D",
            () =>
            {
                nextAction = () => ConfirmUninstallModAsync(game, mod);
                dialog?.Hide();
                return Task.CompletedTask;
            },
            danger: true));

        dialog = new ContentDialog
        {
            Title = CreateDialogHeader(mod.Name, "MOD 管理与选项", "\uEA86"),
            Content = new ScrollViewer { Content = stack, MaxHeight = DialogMaxScrollHeight(168) },
            CloseButtonText = "关闭"
        };
        await ShowDialogAsync(dialog);
        if (nextAction is not null && _game?.Id == game.Id) await nextAction();
    }

    private async Task ConfirmUninstallModAsync(GameLibraryEntry game, InstalledModRecord mod)
    {
        if (_modBusy || _game?.Id != game.Id) return;
        var confirm = new ContentDialog
        {
            Title = CreateDialogHeader("卸载 MOD", mod.Name, "\uE74D"),
            Content = new TextBlock
            {
                Text = $"确定要卸载「{mod.Name}」吗？\n如该 MOD 处于启用状态，将自动移除其部署文件并还原覆盖前的原始游戏文件。",
                FontSize = 12.5,
                LineHeight = 20,
                Foreground = LauncherPageTheme.Ink,
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = "确认卸载",
            CloseButtonText = "取消"
        };
        if (await ShowDialogAsync(confirm) != ContentDialogResult.Primary) return;

        var opSeq = BeginModOp(game.Id);
        if (opSeq == 0) return;
        try
        {
            ShowModBanner($"正在卸载「{mod.Name}」…", indeterminate: true);
            var (ok, msg) = await Task.Run(() => GameLibraryModService.UninstallMod(game, mod.Id));
            if (!IsCurrentModOp(opSeq, game.Id)) return;
            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
            SetStatus(msg);
            RebuildModSectionOnly(focusContent: true, preserveScroll: true);
        }
        finally
        {
            EndModOp(opSeq, game.Id);
        }
    }

    private async Task ToggleAllModsAsync(GameLibraryEntry game, bool enable)
    {
        var opSeq = BeginModOp(game.Id);
        if (opSeq == 0) return;
        try
        {
            ShowModBanner(enable ? "正在启用全部 MOD…" : "正在禁用全部 MOD 并还原原文件…", indeterminate: true);
            var (ok, msg) = await Task.Run(() => GameLibraryModService.SetAllModsEnabled(game, enable));
            if (!IsCurrentModOp(opSeq, game.Id)) return;
            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
            SetStatus(msg);
            RebuildModSectionOnly(focusContent: false, preserveScroll: true);
        }
        finally
        {
            EndModOp(opSeq, game.Id);
        }
    }

    private async Task CheckModUpdatesAsync(GameLibraryEntry game)
    {
        if (_modBusy || _game?.Id != game.Id) return;
        var config = GameLibraryModService.LoadConfig(game.Id);
        var nexusGroups = config.Mods
            .Where(m => m.NexusModId is > 0 && m.NexusGameId is > 0)
            .GroupBy(m => m.NexusGameId!.Value)
            .ToList();

        if (nexusGroups.Count == 0)
        {
            SetStatus("当前没有来自 Nexus Mods 的已安装 MOD 可供检查更新。");
            return;
        }

        var opSeq = BeginModOp(game.Id);
        if (opSeq == 0) return;
        var ct = ResetModCts();
        try
        {
            ShowModBanner("正在向 Nexus Mods 检查已安装 MOD 的最新版本…", indeterminate: true);
            var updatedCount = 0;
            foreach (var grp in nexusGroups)
            {
                var ids = grp.Select(m => m.NexusModId!.Value).Distinct().ToList();
                var latestMap = await NexusModsClient.CheckLatestVersionsAsync(grp.Key, ids, ct);
                if (!IsCurrentModOp(opSeq, game.Id) || ct.IsCancellationRequested) return;
                foreach (var mod in grp)
                {
                    if (latestMap.TryGetValue(mod.NexusModId!.Value, out var latestVer))
                    {
                        mod.LatestVersion = latestVer;
                        if (mod.HasUpdate) updatedCount++;
                    }
                }
            }
            await Task.Run(() => GameLibraryModService.SaveConfig(game.Id, config), ct);
            if (!IsCurrentModOp(opSeq, game.Id) || ct.IsCancellationRequested) return;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            SetStatus(updatedCount > 0 ? $"检查完成：发现 {updatedCount} 个 MOD 有新版本！" : "检查完成：所有 Nexus MOD 均为最新版本。");
            RebuildModSectionOnly(focusContent: false, preserveScroll: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsCurrentModOp(opSeq, game.Id))
            {
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                SetStatus("检查更新失败：" + ex.Message);
            }
        }
        finally
        {
            EndModOp(opSeq, game.Id);
        }
    }

    private async Task OpenSelectNexusGameDialogAsync(GameLibraryEntry game)
    {
        var initialQuery = game.MatchName;
        var searchBox = CreateDialogTextBox(initialQuery, "输入游戏英文名（如 Cyberpunk 2077 / Skyrim）…");
        var resultsPanel = new StackPanel { Spacing = 6 };
        var statusText = new TextBlock
        {
            Text = "输入关键词点击搜索，选择要绑定的 Nexus Mods 游戏专区。",
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        };

        ContentDialog? dialog = null;
        NexusGameInfo? pickedGame = null;
        var searchSeq = 0;
        var dialogClosed = false;

        async Task DoSearchAsync(string keyword)
        {
            var seq = ++searchSeq;
            statusText.Text = "正在搜索 Nexus Mods 游戏目录…";
            resultsPanel.Children.Clear();
            try
            {
                var games = await NexusModsClient.SearchGamesAsync(keyword, 15);
                if (dialogClosed || seq != searchSeq) return;
                if (games.Count == 0)
                {
                    statusText.Text = "未找到匹配游戏，请尝试更换英文关键词或清空查看热门游戏。";
                    return;
                }
                statusText.Text = $"找到 {games.Count} 个游戏，点选即可绑定：";
                foreach (var g in games)
                {
                    resultsPanel.Children.Add(CreateDialogActionTile(
                        g.Name,
                        $"{g.DomainName} · {g.ModCount:N0} 个 MOD",
                        "\uE7FC",
                        () =>
                        {
                            pickedGame = g;
                            dialog?.Hide();
                            return Task.CompletedTask;
                        }));
                }
            }
            catch (Exception ex)
            {
                if (!dialogClosed && seq == searchSeq)
                    statusText.Text = "搜索失败：" + ex.Message;
            }
        }

        var searchRow = new Grid { ColumnSpacing = 8 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                _ = DoSearchAsync(searchBox.Text.Trim());
                e.Handled = true;
            }
        };
        searchRow.Children.Add(searchBox);
        var searchBtn = SecondaryIconButton("搜索", "\uE721", () => DoSearchAsync(searchBox.Text.Trim()));
        Grid.SetColumn(searchBtn, 1);
        searchRow.Children.Add(searchBtn);

        var root = new StackPanel
        {
            Spacing = 10,
            Children = { searchRow, statusText, resultsPanel }
        };

        dialog = new ContentDialog
        {
            Title = CreateDialogHeader("选择 Nexus Mods 游戏", game.DisplayName, "\uE774"),
            Content = new ScrollViewer { Content = root, MaxHeight = DialogMaxScrollHeight(168) },
            CloseButtonText = "取消"
        };

        _ = DoSearchAsync(initialQuery);
        await ShowDialogAsync(dialog);
        dialogClosed = true;

        if (pickedGame is not null && _game?.Id == game.Id)
        {
            var config = GameLibraryModService.LoadConfig(game.Id);
            config.NexusGameDomain = pickedGame.DomainName;
            config.NexusGameId = pickedGame.Id;
            config.NexusGameName = pickedGame.Name;
            await Task.Run(() => GameLibraryModService.SaveConfig(game.Id, config));
            if (_game?.Id != game.Id) return;
            _currentModConfig = config;
            _modBrowseLoadedForDomain = null;
            _modSearchQuery = "";
            _modBrowseCategory = null;
            _modBrowseCategories = [];
            _modBrowseCategoriesKey = null;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            SetStatus($"已绑定 Nexus 游戏：{pickedGame.Name}");
            if (_modSubView == ModSubView.Browse)
                await LoadNexusBrowsePageAsync(game, page: 0);
            else
                RebuildModSectionOnly(focusContent: true);
        }
    }

    private static async Task<string?> TryReadClipboardTextAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text))
                return (await content.GetTextAsync())?.Trim();
        }
        catch { }
        return null;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "mod.zip" : cleaned;
    }
}
