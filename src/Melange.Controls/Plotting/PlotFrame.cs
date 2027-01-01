using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Melange.Controls.Plotting;

/// <summary>
/// Colours of the plot, from the Melange plot tokens (Theme/Tokens.axaml). The built-in
/// <see cref="Light"/> and <see cref="Dark"/> values repeat the tokens for hosts without the
/// Melange theme; a test keeps them equal.
/// </summary>
public sealed record PlotTheme(Color Background, Color Foreground, Color Grid, Color Axis, Color Selection, Color Cursor, Color Unknown)
{
    public static PlotTheme Light { get; } = new(
        Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0x6B, 0x62, 0x5A), Color.FromRgb(0xEC, 0xE6, 0xDF),
        Color.FromRgb(0x6B, 0x62, 0x5A), Color.FromArgb(0x33, 0xC2, 0x41, 0x0C), Color.FromRgb(0x1C, 0x19, 0x17), Color.FromRgb(0xB9, 0x1C, 0x1C));

    public static PlotTheme Dark { get; } = new(
        Color.FromRgb(0x26, 0x22, 0x20), Color.FromRgb(0xA3, 0x9A, 0x92), Color.FromRgb(0x38, 0x33, 0x2F),
        Color.FromRgb(0xA3, 0x9A, 0x92), Color.FromArgb(0x40, 0xF2, 0x68, 0x1C), Color.FromRgb(0xED, 0xE8, 0xE3), Color.FromRgb(0xF8, 0x71, 0x71));

    /// <summary>The plot colours for <paramref name="variant"/> from the tokens around <paramref name="host"/>.</summary>
    public static PlotTheme Resolve(IResourceHost host, ThemeVariant variant)
    {
        var fallback = variant == ThemeVariant.Dark ? Dark : Light;
        Color Token(string name, Color otherwise) =>
            host.TryFindResource($"MelangePlot{name}Color", variant, out var value) && value is Color c ? c : otherwise;

        return new PlotTheme(
            Token("Background", fallback.Background), Token("Text", fallback.Foreground), Token("Grid", fallback.Grid),
            Token("Axis", fallback.Axis), Token("Selection", fallback.Selection), Token("Cursor", fallback.Cursor),
            Token("Unknown", fallback.Unknown));
    }
}

/// <summary>
/// A decimated trace in pixel coordinates: x0, y0, x1, y1, ... Dense (decimated) traces are drawn
/// without antialiasing: they are mostly vertical min/max spans, which antialiasing only blurs and
/// makes several times slower to rasterise.
/// </summary>
internal sealed record TraceLine(float[] Points, int Length, Color Color, double Thickness, bool Dashed, bool Antialias = true, PlotPane Pane = PlotPane.Main);

/// <summary>A filled area behind the traces, as a closed polygon in pixels: x0, y0, x1, y1, ...</summary>
internal sealed record BandArea(float[] Points, Color Color, PlotPane Pane);

/// <summary>The rectangles of a plot, from top to bottom.</summary>
internal enum PlotPane
{
    /// <summary>The left axis, and the right one unless it has a pane of its own.</summary>
    Main,

    /// <summary>The right axis' traces, when the axes are stacked.</summary>
    Lower,

    /// <summary>The traces of <see cref="PlotAxis.Below"/>.</summary>
    Below,

    /// <summary>The lanes of digital signals.</summary>
    Lanes,
}

/// <summary>A cursor line at pixel <paramref name="X"/>, with a marker in each pane where it crosses its trace or the paired one (NaN: none).</summary>
internal sealed record CursorMark(double X, double MarkerY, string Label, Color MarkerColor, double LowerMarkerY = double.NaN, double BelowMarkerY = double.NaN);

/// <summary>A pane of its own below the plot, with its axis on the left.</summary>
internal sealed record PaneFrame(Rect Area, AxisRange Y, IReadOnlyList<Tick> Ticks, string Unit);

/// <summary>What a Nyquist plot shows besides its curves, in pixels.</summary>
/// <param name="UnitCircle">The circle of gain 1, where it is near the view: x0, y0, x1, y1, ... with NaN between its parts.</param>
/// <param name="Critical">The point that must not be encircled; null when it is outside the view.</param>
/// <param name="CriticalLabel">Its value.</param>
/// <param name="Arrows">Triangles on the curves that point to higher frequencies.</param>
/// <param name="Points">Marked points of curves: the cursors, and the one under the pointer.</param>
/// <param name="Smith">The grid of a Smith chart, in place of the axes through the origin.</param>
internal sealed record NyquistMarks(float[] UnitCircle, Point? Critical, string CriticalLabel, IReadOnlyList<(float[] Corners, Color Color)> Arrows, IReadOnlyList<PointMark> Points, SmithGrid? Smith = null);

/// <summary>A marked point of a curve. A cursor's label is on a tag, and a frequency's beside the point.</summary>
internal sealed record PointMark(Point At, string Label, Color Color, bool IsCursor);

/// <summary>
/// Everything one frame draws, computed on the UI thread and then painted on the render thread.
/// Immutable once built. With a <see cref="LowerArea"/>, the right axis' traces are drawn there, against
/// <see cref="Y2"/> on its left side.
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
    string? Stats = null,
    Rect? LowerArea = null,
    IReadOnlyList<BandArea>? Bands = null,
    PaneFrame? Below = null,
    NyquistMarks? Nyquist = null,
    LanesFrame? Lanes = null);
