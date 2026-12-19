using GameLocker.Models;
using GameLocker.Controls;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private static readonly Dictionary<string, (string Label, string Icon, uint Background)> PlatformTiles = new()
    {
        ["Steam"] = ("Steam", "steam", 0x173B57),
        ["Epic"] = ("Epic", "epicgames", 0x25272B),
        ["Xbox / Microsoft Store"] = ("Xbox / 商店", "xbox", 0x107C10),
        ["GOG"] = ("GOG", "gogdotcom", 0x73327B),
        ["Ubisoft Connect"] = ("Ubisoft", "ubisoft", 0x25272B),
        ["EA app"] = ("EA app", "ea", 0xAD3939),
        ["Battle.net"] = ("Battle.net", "battledotnet", 0x175489),
        ["WeGame"] = ("WeGame", "wegame", 0x8A540C)
    };

    private async Task OpenAddAsync(IReadOnlyList<string>? droppedFiles = null)
    {
        if (_game is not null || _dialog is not null || XamlRoot is null) return;

        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var loading = false;
        var theme = SettingsService.Current.TileTheme;
        var cardRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10));
        var btnRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var pillRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));

        var choices = new List<(GameLibraryEntry Game, CheckBox Check)>();
        var candidates = new StackPanel { Spacing = 6 };
        var candidateCountText = new TextBlock
        {
            Text = "0 款",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Accent
        };
        var candidatesHeader = new Grid { ColumnSpacing = 8 };
        candidatesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        candidatesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        candidatesHeader.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border { Width = 3, Height = 13, CornerRadius = new CornerRadius(1.5), Background = LauncherPageTheme.Accent, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "待添加游戏", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink, VerticalAlignment = VerticalAlignment.Center }
            }
        });
        var candidateCountPill = new Border
        {
            CornerRadius = pillRadius,
            Padding = new Thickness(7, 2, 7, 2),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = candidateCountText
        };
        Grid.SetColumn(candidateCountPill, 1);
        candidatesHeader.Children.Add(candidateCountPill);
        var candidatesSection = new StackPanel
        {
            Spacing = 7,
            Visibility = Visibility.Collapsed,
            Children = { candidatesHeader, candidates }
        };

        var status = new TextBlock
        {
            FontSize = 11.5,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var statusBanner = new Border
        {
            Visibility = Visibility.Collapsed,
            CornerRadius = btnRadius,
            Padding = new Thickness(10, 7, 10, 7),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            Child = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
                },
                Children =
                {
                    new FontIcon { Glyph = "\uE946", FontSize = 12.5, Foreground = LauncherPageTheme.Accent, VerticalAlignment = VerticalAlignment.Center },
                }
            }
        };
        Grid.SetColumn(status, 1);
        ((Grid)statusBanner.Child).Children.Add(status);

        var platforms = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (var column = 0; column < 4; column++)
            platforms.ColumnDefinitions.Add(new ColumnDefinition());
        for (var row = 0; row < (GameLibraryPlatformScanner.Platforms.Length + 3) / 4; row++)
            platforms.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var browse = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uE8DA", FontSize = 12.5, Foreground = LauncherPageTheme.Accent, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "浏览文件", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink, VerticalAlignment = VerticalAlignment.Center }
                }
            },
            Padding = new Thickness(12, 7, 12, 7),
            VerticalAlignment = VerticalAlignment.Center,
            Background = LauncherPageTheme.Card,
            Foreground = LauncherPageTheme.Ink,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = btnRadius
        };
        AutomationProperties.SetName(browse, "浏览本地游戏文件");

        var formatPills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        foreach (var ext in new[] { ".exe", ".lnk", ".url" })
        {
            formatPills.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 5)),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Background = LauncherPageTheme.Card,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = ext, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.MutedInk }
            });
        }

        var dropGrid = new Grid { ColumnSpacing = 11 };
        dropGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dropGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dropGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dropGrid.Children.Add(new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "\uE898", FontSize = 16, Foreground = LauncherPageTheme.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        var dropInfo = new StackPanel
        {
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "拖入游戏程序或快捷方式", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink, TextWrapping = TextWrapping.Wrap },
                formatPills
            }
        };
        Grid.SetColumn(dropInfo, 1);
        dropGrid.Children.Add(dropInfo);
        Grid.SetColumn(browse, 2);
        dropGrid.Children.Add(browse);

        var dropZone = new Border
        {
            AllowDrop = true,
            CornerRadius = cardRadius,
            Padding = new Thickness(12, 11, 12, 11),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            Child = dropGrid
        };

        var platformSection = CreateDialogSectionCard("自动扫描平台", "点击平台图标读取已安装游戏", "\uE7FC", platforms);
        var body = new StackPanel
        {
            Spacing = 10,
            MinWidth = DialogContentWidth,
            Children = { platformSection, dropZone, statusBanner, candidatesSection }
        };
        var dialog = new ContentDialog
        {
            Title = CreateDialogHeader("添加游戏", "自动扫描游戏平台或手动导入本地启动项", "\uE710"),
            Content = new ScrollViewer { Content = body, MaxHeight = DialogMaxScrollHeight(168) },
            PrimaryButtonText = "添加所选",
            CloseButtonText = "关闭",
            IsPrimaryButtonEnabled = false
        };

        void UpdateConfirmation()
        {
            var checkedCount = choices.Count(choice => choice.Check.IsChecked == true);
            dialog.IsPrimaryButtonEnabled = !loading && checkedCount > 0;
            candidateCountText.Text = choices.Count > 0 ? $"已选 {checkedCount} / {choices.Count}" : "0 款";
            candidatesSection.Visibility = choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void ShowStatus(string message)
        {
            status.Text = message;
            statusBanner.Visibility = Visibility.Visible;
        }

        void AddCandidates(IEnumerable<GameLibraryEntry> games)
        {
            foreach (var game in games.OrderBy(game => game.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            {
                if (choices.Any(choice => GameLibraryStore.SameEntry(choice.Game, game))) continue;
                var rowContent = new Grid { ColumnSpacing = 8 };
                rowContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var titleStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                titleStack.Children.Add(new TextBlock
                {
                    Text = game.DisplayName,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (!string.IsNullOrWhiteSpace(game.Target))
                {
                    titleStack.Children.Add(new TextBlock
                    {
                        Text = game.Platform is not null ? game.Platform : Path.GetFileName(game.Target),
                        FontSize = 10.5,
                        Foreground = LauncherPageTheme.MutedInk,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
                rowContent.Children.Add(titleStack);

                var tag = new Border
                {
                    CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 5)),
                    Padding = new Thickness(6, 1.5, 6, 1.5),
                    Background = game.Platform is not null ? LauncherPageTheme.AccentTint : LauncherPageTheme.Card,
                    BorderBrush = game.Platform is not null ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = game.Platform is null ? "本地" : ShortPlatformLabel(game.Platform),
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = game.Platform is not null ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk
                    }
                };
                Grid.SetColumn(tag, 1);
                rowContent.Children.Add(tag);

                var check = new CheckBox
                {
                    IsChecked = true,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    MinWidth = 0,
                    Padding = new Thickness(8, 0, 0, 0),
                    Content = rowContent
                };
                check.Checked += (_, _) => UpdateConfirmation();
                check.Unchecked += (_, _) => UpdateConfirmation();
                choices.Add((game, check));

                candidates.Children.Add(new Border
                {
                    CornerRadius = btnRadius,
                    Padding = new Thickness(10, 6, 10, 6),
                    Background = LauncherPageTheme.Surface,
                    BorderBrush = LauncherPageTheme.Border,
                    BorderThickness = new Thickness(1),
                    Child = check
                });
            }
            UpdateConfirmation();
        }

        async Task LoadCandidatesAsync(Func<Task> load)
        {
            if (loading || token.IsCancellationRequested) return;
            loading = true;
            UpdateConfirmation();
            try { await load(); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (OperationCanceledException) { ShowStatus("平台扫描超时，可以再次点击平台图标重试。"); }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested) ShowStatus($"无法读取游戏。{error.Message}");
            }
            finally
            {
                loading = false;
                UpdateConfirmation();
            }
        }

        async Task ReadFilesAsync(IReadOnlyList<string> paths)
        {
            if (paths.Count == 0 || token.IsCancellationRequested) return;
            ShowStatus("正在读取游戏文件…");
            var games = await Task.Run(() => paths.Select(GameLibraryImport.FromFile).OfType<GameLibraryEntry>().ToList(), token);
            var toolsSkipped = games.RemoveAll(GameLibraryPlatformScanner.IsNonGameTool);
            token.ThrowIfCancellationRequested();
            AddCandidates(games);
            var skipped = paths.Count - games.Count;
            ShowStatus(games.Count == 0
                ? (toolsSkipped > 0 ? $"已过滤 {toolsSkipped} 个非游戏工具（如壁纸/缩放软件），没有可添加的游戏入口。" : "没有可添加的入口。请选择游戏主程序、有效快捷方式或支持的平台链接。")
                : skipped > 0
                    ? (toolsSkipped > 0 ? $"识别到 {games.Count} 个游戏入口，已跳过 {toolsSkipped} 个工具和 {skipped - toolsSkipped} 个无效文件。" : $"识别到 {games.Count} 个游戏入口，另有 {skipped} 个文件无法识别。")
                    : $"识别到 {games.Count} 个游戏入口。");
        }

        for (var i = 0; i < GameLibraryPlatformScanner.Platforms.Length; i++)
        {
            var platform = GameLibraryPlatformScanner.Platforms[i];
            var tile = CreatePlatformTile(platform, PlatformTiles[platform]);
            Grid.SetColumn(tile, i % 4);
            Grid.SetRow(tile, i / 4);
            platforms.Children.Add(tile);
            tile.Click += async (_, _) =>
            {
                await LoadCandidatesAsync(async () =>
                {
                    ShowStatus($"正在扫描 {platform}…");
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(90));
                    var results = await GameLibraryPlatformScanner.ScanAsync([platform], timeout.Token);
                    token.ThrowIfCancellationRequested();
                    foreach (var result in results)
                    {
                        AddCandidates(result.Games);
                        ShowStatus(result.Error is not null ? $"{platform} · {result.Error}（{result.Games.Count} 款）"
                            : result.Games.Count > 0 ? $"{platform} 找到 {result.Games.Count} 款游戏。"
                            : $"{platform} 未发现可添加的已安装游戏。");
                    }
                });
            };
        }

        browse.Click += async (_, _) =>
        {
            if (_externalHostWindow is null && App.Main is null) return;
            await LoadCandidatesAsync(async () =>
            {
                var files = await Picker(".exe", ".lnk", ".url").PickMultipleFilesAsync();
                await ReadFilesAsync(files.Select(file => file.Path).ToArray());
            });
        };
        dropZone.DragOver += (_, e) =>
        {
            e.Handled = true;
            e.AcceptedOperation = !loading && e.DataView.Contains(StandardDataFormats.StorageItems)
                ? DataPackageOperation.Copy : DataPackageOperation.None;
        };
        dropZone.Drop += async (_, e) =>
        {
            e.Handled = true;
            if (loading || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            await LoadCandidatesAsync(async () => await ReadFilesAsync(await ReadDropPathsAsync(e)));
        };
        if (droppedFiles is not null)
            dialog.Opened += async (_, _) => await LoadCandidatesAsync(() => ReadFilesAsync(droppedFiles));

        try
        {
            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
            var selected = choices.Where(choice => choice.Check.IsChecked == true).Select(choice => choice.Game).ToArray();
            if (selected.Length == 0) return;
            var imported = GameLibraryStore.Import(selected);
            SetStatus($"已添加 {imported.Count} 款游戏，已有 {selected.Length - imported.Count} 款");
            Reload();
            if (!IsDialogHostOnly && imported.FirstOrDefault() is { } first)
            {
                if (_favoritesOnly) SelectLibraryTab(favoritesOnly: false);
                GameGrid.SelectedItem = _games.Find(game => game.Id == first.Id);
                FocusLibrary();
            }
            GameLibrarySessions.Update(_games);
            QueueScrape(imported);
        }
        catch (Exception error) { SetStatus($"添加失败。{error.Message}"); }
        finally { lifetime.Cancel(); }
    }

    private static Button CreatePlatformTile(string platform, (string Label, string Icon, uint Background) design)
    {
        var theme = SettingsService.Current.TileTheme;
        var color = Windows.UI.Color.FromArgb(255, (byte)(design.Background >> 16), (byte)(design.Background >> 8), (byte)design.Background);
        var icon = new Border
        {
            Width = 34, Height = 34,
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8)),
            Background = new SolidColorBrush(color),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(46, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = new Image
            {
                Width = 19, Height = 19, IsHitTestVisible = false,
                Source = new SvgImageSource(new Uri($"ms-appx:///Assets/GameLibraryPlatforms/{design.Icon}.svg"))
            }
        };
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(4, 7, 4, 6), MinHeight = 64,
            Background = LauncherPageTheme.Card,
            Foreground = LauncherPageTheme.Ink,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8)),
            Content = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    icon,
                    new TextBlock
                    {
                        Text = design.Label, FontSize = 11, FontWeight = FontWeights.Medium,
                        TextAlignment = TextAlignment.Center,
                        Foreground = LauncherPageTheme.Ink,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            }
        };
        var label = $"扫描 {platform}";
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        return button;
    }

    private bool CanDropOnLibrary(DragEventArgs e) => !_readingLibraryDrop && _game is null && _dialog is null
        && e.DataView.Contains(StandardDataFormats.StorageItems);

    private void LibraryDragOver(object sender, DragEventArgs e)
    {
        if (CanDropOnLibrary(e)) e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void LibraryDrop(object sender, DragEventArgs e)
    {
        if (!CanDropOnLibrary(e)) return;
        IReadOnlyList<string> paths;
        _readingLibraryDrop = true;
        try { paths = await ReadDropPathsAsync(e); }
        catch (Exception error) { SetStatus($"无法读取拖入的文件。{error.Message}"); return; }
        finally { _readingLibraryDrop = false; }
        if (App.Main?.IsCurrentPage(this) == true) await OpenAddAsync(paths);
    }

    private static async Task<IReadOnlyList<string>> ReadDropPathsAsync(DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            return items.Select(item => item.Path).ToArray();
        }
        finally { deferral.Complete(); }
    }

    private void QueueScrape(IEnumerable<Models.GameLibraryEntry> games)
    {
        var batch = games.ToArray();
        void Refresh() => DispatcherQueue.TryEnqueue(OnScrapeUpdated);
        GameLibraryScraper.Enqueue(batch, Refresh);
        _ = PrimeLocalIconsAsync(batch, Refresh);
    }

    private static async Task PrimeLocalIconsAsync(IEnumerable<Models.GameLibraryEntry> games, Action refresh)
    {
        foreach (var game in games)
        {
            var target = game.Executable ?? game.Target;
            if (File.Exists(target)) await IconExtractService.GetOrExtractIconPathAsync(target).ConfigureAwait(false);
        }
        refresh();
    }

    private async Task ScrapeManuallyAsync(Models.GameLibraryEntry game)
    {
        var theme = SettingsService.Current.TileTheme;
        var query = CreateDialogTextBox(game.MatchName, "输入中文或英文游戏名…");
        var searchBody = new StackPanel
        {
            Spacing = 10,
            MinWidth = DialogContentWidth,
            Children =
            {
                CreateDialogSectionCard(
                    "搜索关键词",
                    "将同时查询 Steam 商店与 Wikidata 资料库",
                    "\uE721",
                    CreateDialogLabeledField("游戏名称", query, "英文原名通常更精准"))
            }
        };
        var searchDialog = new ContentDialog
        {
            Title = CreateDialogHeader("匹配资料与封面", game.DisplayName, "\uE721"),
            Content = searchBody,
            PrimaryButtonText = "搜索",
            CloseButtonText = "取消"
        };
        if (await ShowDialogAsync(searchDialog) != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(query.Text)) return;
        SetStatus("正在查询资料和封面…");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var entries = await GameLibraryScraper.SearchAsync(query.Text.Trim(), timeout.Token);
            if (entries.Count == 0) { SetStatus("未找到匹配的游戏。可以换一个游戏名，或从本地选择封面。"); return; }

            var thumbRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));
            var pillRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 5));
            var list = new ListView
            {
                SelectionMode = ListViewSelectionMode.Single,
                MaxHeight = DialogMaxScrollHeight(196),
                Padding = new Thickness(4)
            };
            foreach (var entry in entries)
            {
                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(2, 4, 2, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var thumbBox = new Grid { Width = 88, Height = 42, Background = LauncherPageTheme.Card };
                thumbBox.Children.Add(new FontIcon
                {
                    Glyph = "\uE7FC",
                    FontSize = 15,
                    Foreground = LauncherPageTheme.MutedInk,
                    Opacity = 0.65,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
                if (entry.Image is not null)
                    thumbBox.Children.Add(new Image { Source = new BitmapImage(entry.Image), Stretch = Stretch.UniformToFill });
                row.Children.Add(new Border
                {
                    CornerRadius = thumbRadius,
                    BorderBrush = LauncherPageTheme.Border,
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = thumbBox
                });

                var metaPills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                metaPills.Children.Add(new Border
                {
                    CornerRadius = pillRadius,
                    Padding = new Thickness(6, 1.5, 6, 1.5),
                    Background = entry.Source == "Steam" ? LauncherPageTheme.AccentTint : LauncherPageTheme.Card,
                    BorderBrush = entry.Source == "Steam" ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = entry.Source,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = entry.Source == "Steam" ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk
                    }
                });
                if (!string.IsNullOrWhiteSpace(entry.Year))
                {
                    metaPills.Children.Add(new Border
                    {
                        CornerRadius = pillRadius,
                        Padding = new Thickness(6, 1.5, 6, 1.5),
                        Background = LauncherPageTheme.Card,
                        BorderBrush = LauncherPageTheme.Border,
                        BorderThickness = new Thickness(1),
                        Child = new TextBlock { Text = entry.Year, FontSize = 10, Foreground = LauncherPageTheme.MutedInk }
                    });
                }

                var infoCol = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                infoCol.Children.Add(new TextBlock
                {
                    Text = entry.Name,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                infoCol.Children.Add(metaPills);
                Grid.SetColumn(infoCol, 1);
                row.Children.Add(infoCol);
                list.Items.Add(row);
            }
            list.SelectedIndex = 0;

            var pickerHost = new Border
            {
                MinWidth = DialogContentWidth,
                CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10)),
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Child = list
            };
            var pickerDialog = new ContentDialog
            {
                Title = CreateDialogHeader("选择匹配结果", $"找到 {entries.Count} 条候选资料 · 应用后更新封面、壁纸与简介", "\uE8FD"),
                Content = pickerHost,
                PrimaryButtonText = "应用",
                CloseButtonText = "取消"
            };
            if (await ShowDialogAsync(pickerDialog) != ContentDialogResult.Primary || list.SelectedIndex < 0)
            { SetStatus(null); return; }
            using var applyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var matched = await GameLibraryScraper.SaveAsync(game, entries[list.SelectedIndex], applyTimeout.Token);
            if (matched)
            {
                Reload();
                if (!IsDialogHostOnly) RefreshDetailContent();
            }
            SetStatus(matched ? "已更新游戏资料" : "游戏记录已经变更，请返回后重试。");
        }
        catch (Exception error) { SetStatus($"查询失败。{error.Message}"); }
    }

    private async Task PickCoverAsync(Models.GameLibraryEntry game)
    {
        var file = await Picker(".png", ".jpg", ".jpeg", ".webp", ".bmp").PickSingleFileAsync();
        if (file is null) return;
        if (await SavePickedCoverAsync(file.Path) is { } cover)
            await ChangeGame(game, entry => entry with { CustomCover = cover });
    }

    private async Task<string?> SavePickedCoverAsync(string path)
    {
        if (await IconExtractService.ExtractAsync(path) is { } png)
            return await GameLibraryScraper.SaveManualCoverAsync(Path.Combine(Models.LaunchItem.IconsDir, png));
        SetStatus("无法读取这张图片");
        return null;
    }

    private async Task PickSquareCoverAsync(GameLibraryEntry game)
    {
        string? pickedPath = null;
        const string hint = "请选择 1:1 正方形图片，圆角会自动添加。恢复默认会优先使用商店方形封面，其次使用游戏图标。";
        var message = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, Foreground = LauncherPageTheme.Ink };
        var preview = new Grid
        {
            Width = 164, Height = 164, CornerRadius = new CornerRadius(24),
            Background = LauncherPageTheme.Surface, HorizontalAlignment = HorizontalAlignment.Center
        };
        void ShowPreview(string? path)
        {
            preview.Children.Clear();
            SquareGameCover.AddTo(preview, path);
            preview.Children.Insert(0, new FontIcon { Glyph = "\uE7FC", FontSize = 36, Foreground = LauncherPageTheme.Ink });
        }
        ShowPreview(game.SquareCoverPath);
        var buttons = new Grid { ColumnSpacing = 10 };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var dialog = new ContentDialog
        {
            Title = CreateDialogHeader("方形封面", game.DisplayName, "\uE8B9"),
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    preview,
                    message,
                    buttons
                }
            },
            PrimaryButtonText = "应用", CloseButtonText = "取消",
            IsPrimaryButtonEnabled = false
        };
        buttons.Children.Add(ActionButton("选择图片", async () =>
        {
            var file = await Picker(".png", ".jpg", ".jpeg", ".webp", ".bmp").PickSingleFileAsync();
            if (file is null) return;
            try
            {
                using var input = File.OpenRead(file.Path);
                if (!await GameLibraryScraper.IsSquareImageAsync(input))
                {
                    message.Text = "这张图片不是正方形。请换一张宽高相同的图片，例如 600 × 600。";
                    return;
                }
            }
            catch
            {
                message.Text = "无法读取图片，请重新选择。";
                return;
            }
            message.Text = hint;
            pickedPath = file.Path;
            ShowPreview(pickedPath);
            dialog.IsPrimaryButtonEnabled = true;
        }));
        var reset = ActionButton("恢复默认", () =>
        {
            pickedPath = null;
            message.Text = hint;
            ShowPreview(game.DefaultSquareCoverPath);
            dialog.IsPrimaryButtonEnabled = game.CustomSquareCover is not null;
            return Task.CompletedTask;
        });
        Grid.SetColumn(reset, 1);
        buttons.Children.Add(reset);
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        string? cover = null;
        if (pickedPath is not null)
        {
            cover = await SavePickedCoverAsync(pickedPath);
            if (cover is null) return;
        }
        if (cover != game.CustomSquareCover)
            await ChangeGame(game, entry => entry with { CustomSquareCover = cover });
    }

    private async Task PickHeroAsync(Models.GameLibraryEntry game)
    {
        var file = await Picker(".png", ".jpg", ".jpeg", ".webp", ".bmp").PickSingleFileAsync();
        if (file is null) return;
        var hero = await GameLibraryScraper.SaveManualCoverAsync(file.Path);
        await ChangeGame(game, entry => entry with { CustomHero = hero });
    }
}
