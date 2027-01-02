using GameLocker.Services;
using GameLocker.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GameLocker.Controls;

/// <summary>
/// 设置子页统一标题栏，包含返回按钮、中英文标题和本页的手柄提示。
/// 所有设置子页的返回行为一致（回到设置主页），因此由控件直接处理。
/// </summary>
public sealed partial class SettingsHeader : UserControl
{
    public SettingsHeader()
    {
        InitializeComponent();
    }

    /// <summary>页面中文标题</summary>
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(SettingsHeader),
        new PropertyMetadata("", (d, e) => ((SettingsHeader)d).TitleText.Text = (string)e.NewValue));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>标题下方的英文副标题（宽字距小字，留空则不占位）</summary>
    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(SettingsHeader),
        new PropertyMetadata("", (d, e) => ((SettingsHeader)d).ApplySubtitle((string)e.NewValue)));

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public static readonly DependencyProperty HintsProperty = DependencyProperty.Register(
        nameof(Hints), typeof(string), typeof(SettingsHeader),
        new PropertyMetadata("", (d, e) => ((SettingsHeader)d).HintBar.Hints = (string)e.NewValue));

    public string Hints
    {
        get => (string)GetValue(HintsProperty);
        set => SetValue(HintsProperty, value);
    }

    internal void SetHintsVisible(bool visible) => HintBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void ApplySubtitle(string text)
    {
        SubtitleText.Text = text;
        SubtitleText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ApplyTypography(TileTheme theme, FontFamily headingFont)
    {
        TitleText.FontFamily = headingFont;
        HintBar.ApplyTypography(theme);
    }

    internal void ApplyPanelStyle(TileTheme theme)
    {
        var showRule = theme is TileTheme.MechaWorkshop or TileTheme.BlackGold
            or TileTheme.Cyberpunk or TileTheme.RetroCrt or TileTheme.PopComic
            or TileTheme.CrimsonObsidian or TileTheme.AuroraEmerald
            or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch;
        MechaHeaderRule.Visibility = showRule ? Visibility.Visible : Visibility.Collapsed;
        MechaHeaderRule.Opacity = theme is TileTheme.BlackGold or TileTheme.AuroraEmerald
            or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch ? 0.55
            : theme == TileTheme.PopComic ? 0.85 : 0.75;
        if (theme is TileTheme.MechaWorkshop or TileTheme.PixelArcade or TileTheme.PopComic or TileTheme.RetroCrt
            or TileTheme.BigScreenPlayStation or TileTheme.BigScreenXbox or TileTheme.BigScreenSwitch
            || LauncherAppearance.UsesSharedPanelMaterial(theme))
        {
            Background = LauncherPageTheme.Header;
        }
        else
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        var emblem = ConsoleThemeVisuals.CreateHeaderEmblem(theme);
        if (ConsoleEmblemHost is not null)
        {
            ConsoleEmblemHost.Content = emblem;
            ConsoleEmblemHost.Visibility = emblem is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        var backRadius = GameThemeVisuals.PanelCornerRadius(theme, 11);
        BackButton.CornerRadius = new CornerRadius(backRadius);
        HintBar.ApplyPanelStyle(theme);
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => App.Main?.ShowSettingsHub();
}
