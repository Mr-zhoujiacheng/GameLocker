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

    internal readonly record struct Track(double Center, double FirstLeft, double Spacing, int Count)
    {
        public double Left(int index) => FirstLeft + index * Spacing;

        public double Drop(int index, double height = EdgeDrop) =>
            Center > 0 ? Math.Pow(Math.Abs(index - Center) / Center, 2) * height : 0;

        public int Layer(int index) => (int)Math.Max(1, Count - Math.Ceiling(Math.Abs(index - Center)));
    }

    public static double ScaleForViewport(double availWidth, double availHeight, int slotCount)
    {
        var wScale = availWidth >= 840
            ? 1.0
            : Math.Clamp(0.60 + (availWidth - 340) / 500.0 * 0.40, 0.56, 1.0);
        if (availWidth < 560 && slotCount > 4)
            wScale *= Math.Clamp(1.0 - (slotCount - 4) * 0.04, 0.84, 1.0);
        var hScale = availHeight > 0 && availHeight < 680
            ? Math.Clamp(availHeight / 680.0, 0.64, 1.0)
            : 1.0;
        return Math.Clamp(Math.Min(wScale, hScale), 0.54, 1.0);
    }

    public static double CardWidth(double width, double scale = 1) => Math.Clamp(width * 0.23, 150 * scale, 200 * scale);

    public static Track Arrange(double width, double cardWidth, double cardHeight, int count, double scale = 1)
    {
        var center = (count - 1) / 2.0;
        var maxTilt = Math.Abs(center) * Tilt * Math.PI / 180;
        var side = Math.Clamp(cardHeight * Math.Sin(maxTilt) + cardWidth * (HotScale - 1) / 2 + 12 * scale,
            10 * scale, 76 * scale);
        var intervals = Math.Max(0, count - 1);
        var usable = Math.Max(cardWidth, width - side * 2);
        var spacing = intervals > 0 ? Math.Clamp((usable - cardWidth) / intervals, 0, MaxSpacing * scale) : 0;
        var total = cardWidth + spacing * intervals;
        var firstLeft = Math.Max(4, (width - total) / 2);
        return new Track(center, firstLeft, spacing, count);
    }

    public static double NeighborPush(int index, int selected, double scale = 1) => selected < 0 ? 0 :
        Math.Sign(index - selected) * Math.Max(0, 3 - Math.Abs(index - selected)) / 3.0 * Push * scale;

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
