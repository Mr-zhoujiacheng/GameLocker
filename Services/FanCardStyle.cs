using Windows.UI;

namespace GameLocker.Services;

internal static class FanCardStyle
{
    public const double Height = 225;
    public const double CornerRadius = 12;
    public const double MaxSpacing = 98;
    public const double Tilt = 2.2;
    public const double EdgeDrop = 34;
    public const double ExposedHeight = 124;
    public const double HotScale = 1.14;
    public const double Push = 42;
    public const byte RestBorderAlpha = 0x33;
    public const byte HotBorderAlpha = 0xF0;
    public const int SlideMilliseconds = 240;
    public const int SelectionMilliseconds = 300;

    public static (Color Color, float Offset)[] Gradient(Color accent, bool transparent)
    {
        if (transparent)
            return [(Color.FromArgb(0x3A, accent.R, accent.G, accent.B), 0f),
                    (Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 1f)];

        Color Tone(double factor, byte offset) => Color.FromArgb(0xFF,
            (byte)(accent.R * factor + offset),
            (byte)(accent.G * factor + offset),
            (byte)(accent.B * factor + offset));

        return [(Tone(0.46, 30), 0f), (Tone(0.24, 18), 0.55f),
                (Color.FromArgb(0xFF, 0x12, 0x14, 0x1A), 1f)];
    }
}
