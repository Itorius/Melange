using Avalonia;
using Avalonia.Media;

namespace Melange.Controls.Plotting;

/// <summary>Colours of the plot, for the light or dark theme.</summary>
public sealed record PlotTheme(Color Background, Color Foreground, Color Grid, Color Axis, Color Selection)
{
    public static PlotTheme Light { get; } = new(Colors.White, Color.FromRgb(0x22, 0x22, 0x22), Color.FromRgb(0xE4, 0xE4, 0xE4), Color.FromRgb(0x88, 0x88, 0x88), Color.FromArgb(0x40, 0x33, 0x77, 0xDD));

    public static PlotTheme Dark { get; } = new(Color.FromRgb(0x1C, 0x1C, 0x1E), Color.FromRgb(0xDD, 0xDD, 0xDD), Color.FromRgb(0x36, 0x36, 0x3A), Color.FromRgb(0x80, 0x80, 0x80), Color.FromArgb(0x50, 0x66, 0x99, 0xFF));
}

/// <summary>
/// A decimated trace in pixel coordinates: x0, y0, x1, y1, ... Dense (decimated) traces are drawn
/// without antialiasing: they are mostly vertical min/max spans, which antialiasing only blurs and
/// makes several times slower to rasterise.
/// </summary>
internal sealed record TraceLine(float[] Points, int Length, Color Color, double Thickness, bool Dashed, bool Antialias = true);

/// <summary>A cursor line at pixel <paramref name="X"/>, with a marker where it crosses its trace (NaN: none).</summary>
internal sealed record CursorMark(double X, double MarkerY, string Label, Color MarkerColor);

/// <summary>
/// Everything one frame draws, computed on the UI thread and then painted on the render thread.
/// Immutable once built.
/// </summary>
internal sealed record PlotFrame(
    Size Size,
    Rect PlotArea,
    AxisRange X,
    AxisRange Y,
    bool XLogarithmic,
    IReadOnlyList<Tick> XTicks,
    IReadOnlyList<Tick> YTicks,
    string XUnit,
    string YUnit,
    IReadOnlyList<TraceLine> Traces,
    PlotTheme Theme,
    Rect? ZoomBox,
    string? Message,
    IReadOnlyList<CursorMark> Cursors,
    AxisRange? Y2 = null,
    IReadOnlyList<Tick>? Y2Ticks = null,
    string Y2Unit = "",
    string? Stats = null);
