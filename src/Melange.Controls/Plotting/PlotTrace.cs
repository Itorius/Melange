using Avalonia.Media;
using Melange.Results.Decimation;

namespace Melange.Controls.Plotting;

/// <summary>Which y axis a trace is drawn against.</summary>
public enum PlotAxis
{
    Left,
    Right,
}

/// <summary>
/// One line in a <see cref="WaveformPlot"/>: a trace's samples <c>[Start, Start + Count)</c> (one step
/// of a stepped run, or all of them) and how to draw it. Its pyramid must be built already
/// (<see cref="PyramidCache"/>), so drawing never scans the whole vector.
/// </summary>
public sealed class PlotTrace
{
    public PlotTrace(string name, Color color, MinMaxPyramid pyramid, int start = 0, int? count = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(pyramid);
        var length = pyramid.Source.Length;
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, length);
        var n = count ?? length - start;
        ArgumentOutOfRangeException.ThrowIfNegative(n, nameof(count));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(n, length - start, nameof(count));
        Name = name;
        Label = name;
        Color = color;
        Pyramid = pyramid;
        Start = start;
        Count = n;
    }

    public string Name { get; }

    /// <summary>The name with the step it shows (<c>V(out) R=1k</c>); the name when not stepped.</summary>
    public string Label { get; init; } = "";

    public Color Color { get; }

    public MinMaxPyramid Pyramid { get; }

    public TraceSamples Source => Pyramid.Source;

    public int Start { get; }

    public int Count { get; }

    public double Thickness { get; init; } = 1.5;

    public bool Dashed { get; init; }

    public PlotAxis Axis { get; init; }

    /// <summary>
    /// Another view of the same vector, read along with this one by the cursors: the phase trace of
    /// an AC magnitude trace.
    /// </summary>
    public PlotTrace? Paired { get; init; }

    /// <summary>The x span of the samples; null when there are none.</summary>
    public AxisRange? XExtent()
    {
        if (Count == 0)
        {
            return null;
        }

        double a = Source.X(Start), b = Source.X(Start + Count - 1);
        return double.IsFinite(a) && double.IsFinite(b) ? new AxisRange(a, b) : null;
    }

    /// <summary>The min and max y of the samples whose x is in <paramref name="x"/>.</summary>
    public MinMax YExtent(AxisRange x)
    {
        var (lo, hi) = Decimator.VisibleRange(Source, Start, Count, x.Min, x.Max);
        return Pyramid.Query(lo, hi);
    }
}
