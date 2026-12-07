using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Color = Windows.UI.Color;

namespace GameLocker.Services;

internal static class WindowEdgeTint
{
    private const int ExtendedFrameBounds = 9;
    private const uint RootWindow = 2;
    private const int SamplesPerRow = 7;

    internal static Color? Sample(nint window, nint bar, bool barAtTop, double scale)
    {
        if (!IsWindowVisible(bar) || MonitorFromWindow(window, 0) != MonitorFromWindow(bar, 0) ||
            !GetWindowRect(bar, out var barBounds) ||
            (DwmGetWindowAttribute(window, ExtendedFrameBounds, out var frame, Marshal.SizeOf<RECT>()) < 0 &&
             !GetWindowRect(window, out frame))) return null;

        var left = Math.Max(barBounds.Left, frame.Left);
        var right = Math.Min(barBounds.Right, frame.Right);
        var inset = Math.Max(2, (int)Math.Round(2 * scale));
        var depth = Math.Clamp((int)Math.Round(10 * scale), 6, 24);
        var near = barAtTop ? Math.Max(barBounds.Bottom, frame.Top) + inset
            : Math.Min(barBounds.Top, frame.Bottom) - inset - 1;
        var far = barAtTop ? Math.Min(frame.Bottom - 1, near + depth) : Math.Max(frame.Top, near - depth);
        if (right - left < 64 || near < frame.Top || near >= frame.Bottom || near == far) return null;

        Span<Point> points = stackalloc Point[SamplesPerRow * 2];
        var count = 0;
        var top = Math.Min(near, far);
        var bottom = Math.Max(near, far);
        for (var column = 1; column <= SamplesPerRow; column++)
        {
            var x = left + (right - left) * column / (SamplesPerRow + 1);
            AddPoint(x, near, points, ref count, window);
            AddPoint(x, far, points, ref count, window);
        }
        if (count < 3 || GetForegroundWindow() != window) return null;

        try
        {
            // Copy the narrow edge strip once and read only the points belonging to the foreground window.
            var size = new Size(right - left, bottom - top + 1);
            using var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(left, top, 0, 0, size, CopyPixelOperation.SourceCopy);
            if (GetForegroundWindow() != window) return null;

            Span<byte> red = stackalloc byte[count];
            Span<byte> green = stackalloc byte[count];
            Span<byte> blue = stackalloc byte[count];
            for (var i = 0; i < count; i++)
            {
                var point = points[i];
                var color = bitmap.GetPixel(point.X - left, point.Y - top);
                red[i] = color.R;
                green[i] = color.G;
                blue[i] = color.B;
            }
            return Color.FromArgb(255, Median(red), Median(green), Median(blue));
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    private static void AddPoint(int x, int y, Span<Point> points, ref int count, nint window)
    {
        var point = new Point(x, y);
        var hit = WindowFromPoint(point);
        if (hit == window || (hit != 0 && GetAncestor(hit, RootWindow) == window)) points[count++] = point;
    }

    private static byte Median(Span<byte> samples)
    {
        samples.Sort();
        return samples[samples.Length / 2];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out RECT value, int size);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);
}
