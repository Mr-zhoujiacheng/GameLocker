using GameLocker.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GameLocker.Controls;

internal static class SquareGameCover
{
    // 宿主只负责裁出圆角，图像本身必须是 1:1。
    internal static void AddTo(Grid host, string? path, int decodeWidth = 360)
    {
        if (GameLibraryMediaCache.GetOrCreateBitmap(path, decodeWidth) is not { } bitmap) return;
        var layer = new Grid { IsHitTestVisible = false, Opacity = 0 };
        var poster = new Image { Stretch = Stretch.Uniform };
        void OnDecoded()
        {
            if (bitmap.PixelWidth <= 0 || bitmap.PixelWidth != bitmap.PixelHeight) return;
            layer.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 24, 28, 38));
            layer.Opacity = 1;
        }
        if (bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0) OnDecoded();
        else poster.ImageOpened += (_, _) => OnDecoded();
        poster.Source = bitmap;
        layer.Children.Add(poster);
        host.Children.Add(layer);
    }
}
