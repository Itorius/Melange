using Avalonia.Media;
using Melange.Results.Digital;

namespace Melange.Controls.Plotting;

/// <summary>A digital signal, or a bus of several, on a line of its own below the traces of a <see cref="WaveformPlot"/>.</summary>
public sealed class PlotLane
{
    /// <param name="name">What it shows, as in <see cref="PlotTrace.Name"/>.</param>
    /// <param name="color">The colour of its line.</param>
    /// <param name="wave">The values and when they change.</param>
    /// <param name="end">Where the last value ends.</param>
    public PlotLane(string name, Color color, BusWave wave, double end)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(wave);
        Name = name;
        Label = name;
        Color = color;
        Wave = wave;
        End = end;
    }

    public string Name { get; }

    /// <summary>The name shown beside the lane.</summary>
    public string Label { get; init; }

    /// <summary>Which of several runs this is, shown below the name: <c>R=1k</c>. Empty for the only one.</summary>
    public string Detail { get; init; } = "";

    public Color Color { get; }

    public BusWave Wave { get; }

    public double End { get; }

    /// <summary>The x span of the values; null when there are none.</summary>
    public AxisRange? XExtent() => Wave.Count > 0 && double.IsFinite(End) ? new AxisRange(Wave.Times[0], End) : null;

    /// <summary>The value at a place on the x axis; null outside the run.</summary>
    public string? TextAt(double x) => XExtent() is { } extent && extent.Contains(x) ? Wave.TextAt(Wave.IndexAt(x)) : null;

    /// <summary>The name with the run.</summary>
    public override string ToString() => Detail.Length == 0 ? Label : $"{Label} {Detail}";
}
