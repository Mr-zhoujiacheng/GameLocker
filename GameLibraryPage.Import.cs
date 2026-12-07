using GameLocker.Models;
using GameLocker.Services;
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
        var choices = new List<(GameLibraryEntry Game, CheckBox Check)>();
        var candidates = new StackPanel { Spacing = 2 };
        var status = new TextBlock { Foreground = LauncherPageTheme.MutedInk, TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var platforms = new Grid { ColumnSpacing = 5, RowSpacing = 5 };
        for (var column = 0; column < 4; column++)
            platforms.ColumnDefinitions.Add(new ColumnDefinition());
        for (var row = 0; row < (GameLibraryPlatformScanner.Platforms.Length + 3) / 4; row++)
            platforms.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var browse = new Button
        {
            Content = "选择文件",
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = LauncherPageTheme.Surface,
            Foreground = LauncherPageTheme.Ink,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.TileTheme, 8))
        };
        var dropZone = new Border
        {
            AllowDrop = true,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE898", FontSize = 22, Foreground = LauncherPageTheme.Ink },
                    new TextBlock
                    {
                        Text = "将游戏程序或快捷方式拖到这里",
                        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                        Foreground = LauncherPageTheme.Ink
                    },
                    new TextBlock
                    {
                        Text = ".exe、.lnk、.url", TextAlignment = TextAlignment.Center,
                        FontSize = 12, Foreground = LauncherPageTheme.MutedInk
                    },
                    browse
                }
            }
        };
        var body = new StackPanel { Spacing = 10, Children = { Body("选择平台扫描已安装的游戏"), platforms, dropZone, status, candidates } };
        var dialog = new ContentDialog
        {
            Title = "添加游戏",
            Content = new ScrollViewer { Content = body, MaxHeight = Math.Clamp(XamlRoot.Size.Height - 152, 120, 440) },
            PrimaryButtonText = "添加所选",
            CloseButtonText = "关闭",
            IsPrimaryButtonEnabled = false
        };

        void UpdateConfirmation() => dialog.IsPrimaryButtonEnabled =
            !loading && choices.Any(choice => choice.Check.IsChecked == true);

        void ShowStatus(string message)
        {
            status.Text = message;
            status.Visibility = Visibility.Visible;
        }

        void AddCandidates(IEnumerable<GameLibraryEntry> games)
        {
            foreach (var game in games.OrderBy(game => game.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            {
                if (choices.Any(choice => GameLibraryStore.SameEntry(choice.Game, game))) continue;
                var check = new CheckBox
                {
                    IsChecked = true,
                    Content = Body(game.Platform is null ? game.DisplayName : $"{game.DisplayName} · {game.Platform}")
                };
                check.Checked += (_, _) => UpdateConfirmation();
                check.Unchecked += (_, _) => UpdateConfirmation();
                choices.Add((game, check));
                candidates.Children.Add(check);
            }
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
            token.ThrowIfCancellationRequested();
            AddCandidates(games);
            var skipped = paths.Count - games.Count;
            ShowStatus(games.Count == 0 ? "这些文件中没有可添加的游戏入口。"
                : skipped > 0 ? $"识别到 {games.Count} 个游戏入口，另有 {skipped} 个文件无法识别。"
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
            if (App.Main is null) return;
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
            if (imported.FirstOrDefault() is { } first)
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
        var color = Windows.UI.Color.FromArgb(255, (byte)(design.Background >> 16), (byte)(design.Background >> 8), (byte)design.Background);
        var icon = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(color),
            Child = new Image
            {
                Width = 20, Height = 20, IsHitTestVisible = false,
                Source = new SvgImageSource(new Uri($"ms-appx:///Assets/GameLibraryPlatforms/{design.Icon}.svg"))
            }
        };
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(3, 5, 3, 4), MinHeight = 61,
            Background = LauncherPageTheme.Surface,
            Foreground = LauncherPageTheme.Ink,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.TileTheme, 8)),
            Content = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    icon,
                    new TextBlock
                    {
                        Text = design.Label, FontSize = 11, TextAlignment = TextAlignment.Center,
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
        void Refresh() => DispatcherQueue.TryEnqueue(() =>
        {
            if (App.Main?.IsCurrentPage(this) == true) Reload();
        });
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
        var query = new TextBox { Header = "游戏名", Text = game.DisplayName };
        if (await ShowDialogAsync("匹配资料与封面", query, "搜索") != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(query.Text)) return;
        SetStatus("正在查询资料和封面…");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var entries = await GameLibraryScraper.SearchAsync(query.Text.Trim(), timeout.Token);
            if (entries.Count == 0) { SetStatus("未找到匹配的游戏。可以换一个游戏名，或从本地选择封面。"); return; }
            var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 360 };
            foreach (var entry in entries)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                if (entry.Image is not null)
                    row.Children.Add(new Image { Source = new BitmapImage(entry.Image), Width = 96, Height = 45 });
                row.Children.Add(Body($"{entry.Name}{(entry.Year is null ? "" : $" · {entry.Year}")} · {entry.Source}"));
                list.Items.Add(row);
            }
            list.SelectedIndex = 0;
            if (await ShowDialogAsync("选择匹配结果", list, "应用") != ContentDialogResult.Primary || list.SelectedIndex < 0)
            { SetStatus(null); return; }
            using var applyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var matched = await GameLibraryScraper.SaveAsync(game, entries[list.SelectedIndex], applyTimeout.Token);
            if (matched) { Reload(); RefreshDetailContent(); }
            SetStatus(matched ? "已更新游戏资料" : "游戏记录已经变更，请返回后重试。");
        }
        catch (Exception error) { SetStatus($"查询失败。{error.Message}"); }
    }

    private async Task PickCoverAsync(Models.GameLibraryEntry game)
    {
        var file = await Picker(".png", ".jpg", ".jpeg", ".webp", ".bmp").PickSingleFileAsync();
        if (file is null) return;
        if (await IconExtractService.ExtractAsync(file.Path) is not { } png) { SetStatus("无法读取这个图片"); return; }
        var cover = await GameLibraryScraper.SaveManualCoverAsync(Path.Combine(Models.LaunchItem.IconsDir, png));
        await ChangeGame(game, entry => entry with { CustomCover = cover });
    }

    private async Task PickHeroAsync(Models.GameLibraryEntry game)
    {
        var file = await Picker(".png", ".jpg", ".jpeg", ".webp", ".bmp").PickSingleFileAsync();
        if (file is null) return;
        var hero = await GameLibraryScraper.SaveManualCoverAsync(file.Path);
        await ChangeGame(game, entry => entry with { CustomHero = hero });
    }
}
