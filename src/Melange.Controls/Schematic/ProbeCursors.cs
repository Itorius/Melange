using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Melange.Controls.Schematic;

/// <summary>What a click would plot where the pointer is, while probing.</summary>
public enum ProbeTarget
{
    /// <summary>Not probing: the ordinary pointer.</summary>
    None,

    /// <summary>Nothing there has a voltage or a current to plot.</summary>
    Nothing,

    /// <summary>A wire, label or port: the net's voltage.</summary>
    Voltage,

    /// <summary>A digital net, or a bus: its states, in a lane.</summary>
    Digital,

    /// <summary>A part: its current.</summary>
    Current,
}

/// <summary>
/// The pointers for probing: a probe tip for a voltage, one of another colour with a pulse for a digital net, a clamp for a current, and a grey tip where there is nothing to
/// plot. Drawn for the screen's scale with a light edge, so they are seen on light and dark sheets.
/// </summary>
internal static class ProbeCursors
{
    /// <summary>The size of a pointer in units of the interface.</summary>
    private const int Size = 32;

    private static readonly Dictionary<(ProbeTarget, double), Cursor> Cache = [];

    // Pointing down and left, as LTspice's: the tip, the needle, the collar and the handle.
    private static readonly Geometry Needle = Geometry.Parse("M3 29 L9 23");
    private static readonly Geometry Handle = Geometry.Parse("M8 20 L12 24 L27.5 8.5 A2.8 2.8 0 0 0 23.5 4.5 Z");

    // Beside the tip of a digital probe.
    private static readonly Geometry Pulse = Geometry.Parse("M14.5 29 H18.5 V21.5 H24.5 V29 H28.5");

    // The jaws of a clamp around the pointer, with the gap they close, and its handle.
    private static readonly Geometry Jaws = Geometry.Parse("M4 25 A8 8 0 1 1 9 28.5");
    private static readonly Geometry Grip = Geometry.Parse("M16 14 L18.5 16.5 L28.5 6.5 A1.8 1.8 0 0 0 26 4 Z");

    /// <summary>The pointer for a target; null for the ordinary one.</summary>
    public static Cursor? For(ProbeTarget target, double scaling)
    {
        if (target == ProbeTarget.None)
        {
            return null;
        }

        var key = (target, scaling);
        if (!Cache.TryGetValue(key, out var cursor))
        {
            var (x, y) = target == ProbeTarget.Current ? (10.0, 21.0) : (3.0, 29.0);
            cursor = new Cursor(Draw(target, scaling), new PixelPoint((int)Math.Round(x * scaling), (int)Math.Round(y * scaling)));
            Cache[key] = cursor;
        }

        return cursor;
    }

    internal static Bitmap Draw(ProbeTarget target, double scaling)
    {
        var pixels = (int)Math.Ceiling(Size * scaling);
        var bitmap = new RenderTargetBitmap(new PixelSize(pixels, pixels), new Vector(96, 96));
        var ink = new SolidColorBrush(target == ProbeTarget.Nothing ? Color.FromRgb(0x8C, 0x8C, 0x8C) : Color.FromRgb(0x1C, 0x19, 0x17));
        var body = new SolidColorBrush(target switch
        {
            ProbeTarget.Voltage => Color.FromRgb(0xDC, 0x26, 0x26),
            ProbeTarget.Digital => Color.FromRgb(0x25, 0x63, 0xEB),
            ProbeTarget.Current => Color.FromRgb(0xF5, 0x9E, 0x0B),
            _ => Color.FromRgb(0xD6, 0xD3, 0xD1),
        });
        using var context = bitmap.CreateDrawingContext();
        using (context.PushTransform(Matrix.CreateScale(scaling, scaling)))
        {
            var (line, solid) = target == ProbeTarget.Current ? (Jaws, Grip) : (Needle, Handle);
            var edge = new Pen(Brushes.White, 5.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            context.DrawGeometry(null, edge, line);
            context.DrawGeometry(null, new Pen(Brushes.White, 4, lineJoin: PenLineJoin.Round), solid);
            context.DrawGeometry(null, new Pen(ink, 2.5, lineCap: PenLineCap.Round), line);
            context.DrawGeometry(body, new Pen(ink, 1.2, lineJoin: PenLineJoin.Round), solid);
            if (target == ProbeTarget.Digital)
            {
                context.DrawGeometry(null, new Pen(Brushes.White, 5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Pulse);
                context.DrawGeometry(null, new Pen(body, 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Pulse);
            }
        }

        return bitmap;
    }
}
