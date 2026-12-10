using System;
using System.Collections.Generic;
using System.IO;
using GameLocker.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

/// <summary>
/// 主题融合的猫娘衣橱编辑页：
/// 复用 LauncherPageTheme 全部 8 套主题配色；
/// 提供 3 套已解锁坐姿服装（含按 ROG / 微星 / 壹号本 / GPD / 拯救者 / AYANEO / 通用 PC 自动变换的限定装）+ 后 3 套锁定服装，
/// 以及发色、头饰特效与动作过渡试看。
/// </summary>
public sealed partial class MascotWardrobePage : Page, ISettingsGamepad
{
    private const double TwoColumnMinWidth = 620;

    private bool _previewMusic;
    private bool _previewSleeping;
    private readonly SelectionGlow? _glow;
    private readonly Button[] _previewButtons;
    private readonly List<Button> _navigationButtons = [];
    private Button? _selectedButton;
    private bool _twoColumns;
    private bool _ready;

    private readonly List<(string Id, Button Button, Border Frame, bool IsLocked)> _outfitFrames = [];
    private readonly List<(string Id, Border Frame, Border Ring)> _hairFrames = [];
    private readonly List<(string Id, Border Frame)> _accFrames = [];

    public MascotWardrobePage()
    {
        InitializeComponent();
        FocusRing.Attach(this);
        if (Content is Panel root)
            _glow = SelectionGlow.Attach(root, SelectionGlow.GlowProfile.Compact,
                themeBrush: LauncherPageTheme.Accent, adjustTargetBorder: false);
        _previewButtons = [HappyPreviewBtn, TiltPreviewBtn, KickPreviewBtn, SleepPreviewBtn, HeadphonePreviewBtn, ResetOutfitBtn];
        foreach (var button in _previewButtons)
            button.Click += (_, _) => SelectButton(button);

        PreviewMascot.IsPreviewMode = true;
        ContentScroll.SizeChanged += (_, _) => UpdateResponsiveLayout();
        Loaded += (_, _) =>
        {
            UpdateResponsiveLayout();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_selectedButton is { } button) SelectButton(button, scroll: true);
            });
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = true;
        _previewMusic = false;
        _previewSleeping = false;
        HeadphonePreviewBtn.Content = "试戴耳机过渡";
        SleepPreviewBtn.Content = "入睡过渡";
        OutfitHintText.Visibility = Visibility.Collapsed;

        _navigationButtons.Clear();
        _navigationButtons.AddRange(_previewButtons);
        BuildOutfitCards();
        BuildHairCards();
        BuildAccessoryCards();
        RefreshSelectionState();

        PreviewMascot.SetMusicPlaying(false);
        PreviewMascot.SetPageActive(true);
        UpdateResponsiveLayout();
        var outfit = MascotWardrobeService.ResolveOutfit(SettingsService.Current.MascotOutfit);
        var selected = _outfitFrames.FirstOrDefault(item => item.Id == outfit.Id).Button;
        SelectButton(selected ?? _previewButtons[0], scroll: IsLoaded);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _ready = false;
        _glow?.Hide();
        _selectedButton = null;
        PreviewMascot.SetPageActive(false);
    }

    public bool IsCapturing => false;

    public void HandleGamepad(GamepadButtons buttons)
    {
        if (!_ready || _selectedButton is not { } selected
            || buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View)) return;

        var (dx, dy) = (buttons & GamepadService.DirectionMask) switch
        {
            GamepadButtons.DPadLeft => (-1, 0),
            GamepadButtons.DPadRight => (1, 0),
            GamepadButtons.DPadUp => (0, -1),
            GamepadButtons.DPadDown => (0, 1),
            _ => (0, 0)
        };
        if (dx != 0 || dy != 0)
            MoveSelection(selected, dx, dy);
        else if (buttons.HasFlag(GamepadButtons.A) && selected.IsEnabled
            && FrameworkElementAutomationPeer.CreatePeerForElement(selected)?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
            invoke.Invoke();
    }

    public void CaptureButtons(GamepadButtons pressed) { }

    public void NotifyAllReleased() { }

    private void RegisterButton(Button button, string name)
    {
        AutomationProperties.SetName(button, name);
        _navigationButtons.Add(button);
        button.Click += (_, _) => SelectButton(button);
    }

    private void SelectButton(Button button, bool scroll = false)
    {
        if (!_ready) return;
        _selectedButton = button;
        var target = button.Content as Border ?? (FrameworkElement)button;
        FocusRing.HideCurrent(XamlRoot);
        _glow?.Show(target);
        if (scroll) SelectionGlow.ScrollIntoView(ContentScroll, target);
    }

    private void MoveSelection(Button current, int dx, int dy)
    {
        if (current.ActualWidth <= 0 || current.ActualHeight <= 0) return;
        var origin = GetButtonBounds(current);
        var currentInPreview = _previewButtons.Contains(current);
        Button? best = null;
        var bestScore = double.PositiveInfinity;

        foreach (var button in _navigationButtons)
        {
            if (ReferenceEquals(button, current) || !button.IsEnabled || button.Visibility != Visibility.Visible
                || button.ActualWidth <= 0 || button.ActualHeight <= 0) continue;

            var acrossPanels = currentInPreview != _previewButtons.Contains(button);
            if (acrossPanels && (_twoColumns ? dx == 0 : dy == 0)) continue;
            var bounds = GetButtonBounds(button);
            var score = DirectionScore(origin, bounds, dx, dy, acrossPanels);
            if (score >= bestScore) continue;
            best = button;
            bestScore = score;
        }

        if (best is not null) SelectButton(best, scroll: true);
    }

    private Rect GetButtonBounds(Button button) => button.TransformToVisual(RootLayout)
        .TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));

    private static double DirectionScore(Rect origin, Rect target, int dx, int dy, bool acrossPanels)
    {
        var x = (target.Left + target.Right - origin.Left - origin.Right) / 2;
        var y = (target.Top + target.Bottom - origin.Top - origin.Bottom) / 2;
        var forward = dx * x + dy * y;
        if (forward <= 1) return double.PositiveInfinity;

        if (dx != 0 && !acrossPanels && Math.Min(origin.Bottom, target.Bottom) <= Math.Max(origin.Top, target.Top))
            return double.PositiveInfinity;

        var sideways = Math.Abs(dx * y + dy * x);
        var gap = dx switch
        {
            -1 => origin.Left - target.Right,
            1 => target.Left - origin.Right,
            _ when dy < 0 => origin.Top - target.Bottom,
            _ => target.Top - origin.Bottom
        };
        return Math.Max(0, gap) + forward * 0.25 + sideways * 0.55;
    }

    private void UpdateResponsiveLayout()
    {
        if (ContentScroll is null || RootLayout is null) return;
        double w = ContentScroll.ViewportWidth;
        if (w <= 0) return;

        var wide = w >= TwoColumnMinWidth;
        var changedColumns = wide != _twoColumns;
        _twoColumns = wide;
        if (_twoColumns)
        {
            StageColumn.Width = new GridLength(Math.Clamp(w * 0.36, 250, 300));
            ControlsColumn.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(StagePanel, 0);
            Grid.SetColumn(StagePanel, 0);
            Grid.SetColumnSpan(StagePanel, 1);
            Grid.SetRow(ControlsPanel, 0);
            Grid.SetColumn(ControlsPanel, 1);
            Grid.SetColumnSpan(ControlsPanel, 1);
        }
        else
        {
            StageColumn.Width = new GridLength(1, GridUnitType.Star);
            ControlsColumn.Width = new GridLength(0);
            Grid.SetRow(StagePanel, 0);
            Grid.SetColumn(StagePanel, 0);
            Grid.SetColumnSpan(StagePanel, 2);
            Grid.SetRow(ControlsPanel, 1);
            Grid.SetColumn(ControlsPanel, 0);
            Grid.SetColumnSpan(ControlsPanel, 2);
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (changedColumns && _selectedButton is { } selected) SelectButton(selected, scroll: true);
            else _glow?.Refresh();
        });
    }

    private void BuildOutfitCards()
    {
        OutfitGrid.Children.Clear();
        OutfitGrid.ColumnDefinitions.Clear();
        OutfitGrid.RowDefinitions.Clear();
        _outfitFrames.Clear();

        const int cols = 3;
        for (int c = 0; c < cols; c++)
            OutfitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var outfits = MascotWardrobeService.GetAllOutfits();
        int rows = (outfits.Count + cols - 1) / cols;
        for (int r = 0; r < rows; r++)
            OutfitGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < outfits.Count; i++)
        {
            var o = outfits[i];
            var thumb = new Image
            {
                Width = 62,
                Height = 62,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = o.IsLocked ? 0.38 : 1.0
            };
            try
            {
                if (File.Exists(o.FilePath))
                    thumb.Source = new BitmapImage(new Uri(o.FilePath));
            }
            catch { }

            var inner = new Grid();
            var stack = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(thumb);
            stack.Children.Add(new TextBlock
            {
                Text = o.Name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = o.IsLocked ? LauncherPageTheme.MutedInk : LauncherPageTheme.Ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            inner.Children.Add(stack);

            if (o.IsBrandAdaptive)
            {
                // 右上角精致「限定」角标（锁定态也保留显示，表明该格为品牌限定战衣）
                inner.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(5, 1.5, 5, 1.5),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = LauncherPageTheme.Accent,
                    Child = new TextBlock
                    {
                        Text = "限定",
                        FontSize = 9.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = LauncherPageTheme.OnAccent
                    }
                });
            }

            if (o.IsLocked)
            {
                // 锁定遮罩与锁图标胶囊
                var lockPill = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(7, 3, 7, 3),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 14),
                    Background = new SolidColorBrush(Color.FromArgb(185, 15, 20, 30)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(85, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 4,
                        Children =
                        {
                            new FontIcon
                            {
                                Glyph = "\uE72E",
                                FontSize = 10.5,
                                Foreground = new SolidColorBrush(Color.FromArgb(235, 226, 232, 240)),
                                VerticalAlignment = VerticalAlignment.Center
                            },
                            new TextBlock
                            {
                                Text = "未解锁",
                                FontSize = 10,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = new SolidColorBrush(Color.FromArgb(235, 226, 232, 240)),
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        }
                    }
                };
                inner.Children.Add(lockPill);
            }

            var frame = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6, 8, 6, 8),
                Child = inner
            };
            var btn = new Button
            {
                Content = frame,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                IsTabStop = false
            };

            var outfitInfo = o;
            btn.Click += (_, _) =>
            {
                if (outfitInfo.IsLocked)
                {
                    OutfitHintText.Text = "群友专属套装，加群获取套装兑换码";
                    OutfitHintText.Visibility = Visibility.Visible;
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        if (_ready && OutfitHintText.Visibility == Visibility.Visible)
                            SelectionGlow.ScrollIntoView(ContentScroll, OutfitHintText);
                    });
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
                    return;
                }

                OutfitHintText.Visibility = Visibility.Collapsed;
                SettingsService.Update(s => { s.ShowMascot = true; s.MascotOutfit = outfitInfo.Id; });
                MascotWardrobeService.NotifyAppearanceChanged();
                RefreshSelectionState();
                PreviewMascot.TriggerPreviewReaction("happy");
                PlaySelectSound();
            };

            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            OutfitGrid.Children.Add(btn);
            _outfitFrames.Add((o.Id, btn, frame, o.IsLocked));
            RegisterButton(btn, o.Name);
        }
    }

    private void BuildHairCards()
    {
        HairGrid.Children.Clear();
        HairGrid.ColumnDefinitions.Clear();
        HairGrid.RowDefinitions.Clear();
        _hairFrames.Clear();

        const int cols = 4;
        for (int c = 0; c < cols; c++)
            HairGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = (MascotWardrobeService.HairPresets.Length + cols - 1) / cols;
        for (int r = 0; r < rows; r++)
            HairGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < MascotWardrobeService.HairPresets.Length; i++)
        {
            var hair = MascotWardrobeService.HairPresets[i];
            var dotColor = ParseHex(hair.SwatchHex, Color.FromArgb(255, 201, 166, 242));
            var ring = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Background = new SolidColorBrush(dotColor)
                }
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(ring);
            row.Children.Add(new TextBlock
            {
                Text = hair.Name,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = LauncherPageTheme.Ink,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var frame = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 6, 8, 6),
                Child = row
            };
            var btn = new Button
            {
                Content = frame,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                IsTabStop = false
            };
            var id = hair.Id;
            btn.Click += (_, _) =>
            {
                SettingsService.Update(s => s.MascotHairColor = id);
                MascotWardrobeService.NotifyAppearanceChanged();
                RefreshSelectionState();
                PlaySelectSound();
            };
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            HairGrid.Children.Add(btn);
            _hairFrames.Add((hair.Id, frame, ring));
            RegisterButton(btn, hair.Name);
        }
    }

    private void BuildAccessoryCards()
    {
        AccessoryGrid.Children.Clear();
        AccessoryGrid.ColumnDefinitions.Clear();
        AccessoryGrid.RowDefinitions.Clear();
        _accFrames.Clear();

        const int cols = 3;
        for (int c = 0; c < cols; c++)
            AccessoryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = (MascotWardrobeService.AccessoryPresets.Length + cols - 1) / cols;
        for (int r = 0; r < rows; r++)
            AccessoryGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < MascotWardrobeService.AccessoryPresets.Length; i++)
        {
            var acc = MascotWardrobeService.AccessoryPresets[i];
            var dotColor = ParseHex(acc.SwatchHex, LauncherPageTheme.Accent.Color);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(dotColor),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock
            {
                Text = acc.Name,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = LauncherPageTheme.Ink,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var frame = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 7, 9, 7),
                Child = row
            };
            var btn = new Button
            {
                Content = frame,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                IsTabStop = false
            };
            var id = acc.Id;
            btn.Click += (_, _) =>
            {
                SettingsService.Update(s => s.MascotAccessory = id);
                MascotWardrobeService.NotifyAppearanceChanged();
                RefreshSelectionState();
                PlaySelectSound();
            };
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            AccessoryGrid.Children.Add(btn);
            _accFrames.Add((acc.Id, frame));
            RegisterButton(btn, acc.Name);
        }
    }

    private void RefreshSelectionState()
    {
        var s = SettingsService.Current;
        var outfit = MascotWardrobeService.ResolveOutfit(s.MascotOutfit);
        var hair = MascotWardrobeService.ResolveHair(s.MascotHairColor);
        var acc = MascotWardrobeService.ResolveAccessory(s.MascotAccessory);

        PreviewMascot.ApplyCustomAppearance(outfit.Id, hair.Id, acc.Id);
        SummaryText.Text = $"{outfit.Name} · {hair.Name} · {acc.Name}";

        foreach (var (id, button, frame, isLocked) in _outfitFrames)
        {
            bool active = !isLocked && string.Equals(id, outfit.Id, StringComparison.OrdinalIgnoreCase);
            frame.Background = active ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            frame.BorderBrush = active ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            frame.BorderThickness = new Thickness(active ? 1.8 : 1);
            frame.Opacity = isLocked ? 0.72 : 1.0;
            AutomationProperties.SetItemStatus(button, isLocked ? "未解锁" : active ? "已穿戴" : "");
        }

        foreach (var (id, frame, ring) in _hairFrames)
        {
            bool active = string.Equals(id, hair.Id, StringComparison.OrdinalIgnoreCase);
            frame.Background = active ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            frame.BorderBrush = active ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            frame.BorderThickness = new Thickness(active ? 1.6 : 1);
            ring.BorderBrush = active ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            ring.BorderThickness = new Thickness(active ? 1.8 : 1);
        }

        foreach (var (id, frame) in _accFrames)
        {
            bool active = string.Equals(id, acc.Id, StringComparison.OrdinalIgnoreCase);
            frame.Background = active ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            frame.BorderBrush = active ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            frame.BorderThickness = new Thickness(active ? 1.6 : 1);
        }
    }

    private void OnResetDefaultClick(object sender, RoutedEventArgs e)
    {
        OutfitHintText.Visibility = Visibility.Collapsed;
        SettingsService.Update(s =>
        {
            s.ShowMascot = true;
            s.MascotOutfit = "maid";
            s.MascotHairColor = "default";
            s.MascotAccessory = "none";
            s.MascotScale = 1.0;
        });
        MascotWardrobeService.NotifyAppearanceChanged();
        RefreshSelectionState();
        PreviewMascot.TriggerPreviewReaction("happy");
        PlaySelectSound();
    }

    private void OnPreviewHappy(object sender, RoutedEventArgs e)
    {
        _previewSleeping = false;
        SleepPreviewBtn.Content = "入睡过渡";
        PreviewMascot.TriggerPreviewReaction("happy");
    }

    private void OnPreviewTilt(object sender, RoutedEventArgs e)
    {
        _previewSleeping = false;
        SleepPreviewBtn.Content = "入睡过渡";
        PreviewMascot.TriggerPreviewReaction("tilt");
    }

    private void OnPreviewKick(object sender, RoutedEventArgs e)
    {
        _previewSleeping = false;
        SleepPreviewBtn.Content = "入睡过渡";
        PreviewMascot.TriggerPreviewReaction("kick");
    }

    private void OnPreviewSleep(object sender, RoutedEventArgs e)
    {
        _previewSleeping = !_previewSleeping;
        SleepPreviewBtn.Content = _previewSleeping ? "唤醒过渡" : "入睡过渡";
        PreviewMascot.TriggerPreviewReaction("sleep");
    }

    private void OnPreviewHeadphones(object sender, RoutedEventArgs e)
    {
        _previewMusic = !_previewMusic;
        _previewSleeping = false;
        SleepPreviewBtn.Content = "入睡过渡";
        HeadphonePreviewBtn.Content = _previewMusic ? "摘下耳机过渡" : "试戴耳机过渡";
        PreviewMascot.SetMusicPlaying(_previewMusic);
    }

    private static void PlaySelectSound()
    {
        if (SettingsService.Current.UiSoundEnabled)
            UiSound.Play(UiSoundKind.Select);
    }

    private static Color ParseHex(string hex, Color fallback)
    {
        try
        {
            var raw = hex.Trim().TrimStart('#');
            if (raw.Length == 6)
            {
                byte r = Convert.ToByte(raw[..2], 16);
                byte g = Convert.ToByte(raw[2..4], 16);
                byte b = Convert.ToByte(raw[4..6], 16);
                return Color.FromArgb(255, r, g, b);
            }
        }
        catch { }
        return fallback;
    }
}
