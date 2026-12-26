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
public sealed record PlotTheme(Color Background, Color Foreground, Color Grid, Color Axis, Color Selection, Color Cursor)
{
    public static PlotTheme Light { get; } = new(
        Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0x6B, 0x62, 0x5A), Color.FromRgb(0xEC, 0xE6, 0xDF),
        Color.FromRgb(0x6B, 0x62, 0x5A), Color.FromArgb(0x33, 0xC2, 0x41, 0x0C), Color.FromRgb(0x1C, 0x19, 0x17));

    public static PlotTheme Dark { get; } = new(
        Color.FromRgb(0x26, 0x22, 0x20), Color.FromRgb(0xA3, 0x9A, 0x92), Color.FromRgb(0x38, 0x33, 0x2F),
        Color.FromRgb(0xA3, 0x9A, 0x92), Color.FromArgb(0x40, 0xF2, 0x68, 0x1C), Color.FromRgb(0xED, 0xE8, 0xE3));

    /// <summary>The plot colours for <paramref name="variant"/> from the tokens around <paramref name="host"/>.</summary>
    public static PlotTheme Resolve(IResourceHost host, ThemeVariant variant)
    {
        var fallback = variant == ThemeVariant.Dark ? Dark : Light;
        Color Token(string name, Color otherwise) =>
            host.TryFindResource($"MelangePlot{name}Color", variant, out var value) && value is Color c ? c : otherwise;

        return new PlotTheme(
            Token("Background", fallback.Background), Token("Text", fallback.Foreground), Token("Grid", fallback.Grid),
            Token("Axis", fallback.Axis), Token("Selection", fallback.Selection), Token("Cursor", fallback.Cursor));
    }
}

/// <summary>
/// A decimated trace in pixel coordinates: x0, y0, x1, y1, ... Dense (decimated) traces are drawn
/// without antialiasing: they are mostly vertical min/max spans, which antialiasing only blurs and
/// makes several times slower to rasterise.
/// </summary>
internal sealed record TraceLine(float[] Points, int Length, Color Color, double Thickness, bool Dashed, bool Antialias = true, bool InLowerPane = false);

/// <summary>A filled area behind the traces, as a closed polygon in pixels: x0, y0, x1, y1, ...</summary>
internal sealed record BandArea(float[] Points, Color Color, bool InLowerPane);

/// <summary>A cursor line at pixel <paramref name="X"/>, with a marker where it crosses its trace, and in the lower pane its paired trace (NaN: none).</summary>
internal sealed record CursorMark(double X, double MarkerY, string Label, Color MarkerColor, double LowerMarkerY = double.NaN);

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
    IReadOnlyList<BandArea>? Bands = null);
