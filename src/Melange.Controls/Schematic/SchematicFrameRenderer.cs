using System.Diagnostics;
using Avalonia;
using SkiaSharp;

namespace Melange.Controls.Schematic;

/// <summary>
/// Prepares and paints a canvas's frame onto any Skia canvas, timing each half: what the control does per frame,
/// for benchmarks and frame-time checks without a window.
/// </summary>
internal sealed class SchematicFrameRenderer : IDisposable
{
    private readonly SchematicPainter _painter = new();

    /// <summary>The painter, for tests.</summary>
    public SchematicPainter Painter => _painter;

    public (TimeSpan Prepare, TimeSpan Paint) Render(SchematicCanvas canvas, Size size, SKCanvas target)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(target);
        var started = Stopwatch.GetTimestamp();
        var frame = canvas.BuildFrame(size);
        var prepared = Stopwatch.GetElapsedTime(started);

        started = Stopwatch.GetTimestamp();
        _painter.Paint(target, frame);
        target.Flush();
        return (prepared, Stopwatch.GetElapsedTime(started));
    }

    public void Dispose() => _painter.Dispose();
}
