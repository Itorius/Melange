using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Melange.Controls.Tests;

internal static class Pixels
{
    /// <summary>The colour of one pixel of a captured frame (frames here are opaque, so premultiplication does not matter).</summary>
    public static unsafe Color At(WriteableBitmap bitmap, double x, double y)
    {
        using var buffer = bitmap.Lock();
        var pixel = ((uint*)buffer.Address)[((int)y * buffer.RowBytes / 4) + (int)x];
        byte r = (byte)(pixel >> 16), g = (byte)(pixel >> 8), b = (byte)pixel;
        if (buffer.Format == PixelFormat.Rgba8888)
        {
            (r, b) = (b, r);
        }

        return Color.FromArgb((byte)(pixel >> 24), r, g, b);
    }

    /// <summary>Whether the 3x3 pixels around (x, y) include one within a small tolerance of <paramref name="colour"/>.</summary>
    public static bool IsNear(WriteableBitmap bitmap, double x, double y, Color colour, int tolerance = 40)
    {
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                var c = At(bitmap, x + dx, y + dy);
                if (Math.Abs(c.R - colour.R) <= tolerance && Math.Abs(c.G - colour.G) <= tolerance && Math.Abs(c.B - colour.B) <= tolerance)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
