using Avalonia.Media;
using Melange.Results.Decimation;

namespace Melange.Controls.Plotting;

/// <summary>Which y axis a trace is drawn against.</summary>
public enum PlotAxis
{
    /// <summary>The left axis of the plot.</summary>
    Left,

    /// <summary>The right axis, or one of its own in a pane below with <see cref="WaveformPlot.StackedAxes"/>.</summary>
    Right,

    /// <summary>The axis of a plot of its own below the others, with the same x axis: for a third unit.</summary>
    Below,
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

    /// <summary>Drawn over the traces that are not, wherever it is in the list.</summary>
    public bool OnTop { get; init; }

    /// <summary>
    /// Other runs of the same vector, as sample ranges (start and count): the area between their lowest and highest
    /// values is filled behind the line. Empty for a line alone.
    /// </summary>
    public IReadOnlyList<(int Start, int Count)> Band { get; init; } = [];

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

    /// <summary>The min and max y of the samples, and of the band, whose x is in <paramref name="x"/>.</summary>
    public MinMax YExtent(AxisRange x)
    {
        var extent = Extent(Start, Count);
        foreach (var (start, count) in Band)
        {
            extent = extent.Include(Extent(start, count));
        }

        return extent;

        MinMax Extent(int start, int count)
        {
            var (lo, hi) = Decimator.VisibleRange(Source, start, count, x.Min, x.Max);
            return Pyramid.Query(lo, hi);
        }
    }
}
