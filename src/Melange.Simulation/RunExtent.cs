using Melange.Results;

namespace Melange.Simulation;

/// <summary>What a run is going to cover, to tell how far along it is while it goes on.</summary>
/// <param name="Start">Where the x axis starts.</param>
/// <param name="Stop">Where it stops; below <paramref name="Start"/> for a sweep downwards.</param>
/// <param name="Steps">How often the analysis is repeated (sweeps and tolerance runs).</param>
public sealed record RunExtent(double Start, double Stop, long Steps = 1)
{
    /// <summary>
    /// The ends of the x axis of a plot that is still growing. They are counted from its first point, because a transient
    /// that saves from a later time may number its points from there or from 0.
    /// </summary>
    public (double From, double To)? RangeOf(Plot plot)
    {
        ArgumentNullException.ThrowIfNull(plot);
        return plot is { Scale: { Length: > 0 } scale } && double.IsFinite(Stop - Start) && Stop != Start ? (scale[0], scale[0] + (Stop - Start)) : null;
    }

    /// <summary>How much of the run is done, from 0 to 1; null when there are more steps than expected.</summary>
    public double? FractionOf(Plot plot)
    {
        ArgumentNullException.ThrowIfNull(plot);
        if (RangeOf(plot) is not var (from, to) || plot.Steps.Count > Steps)
        {
            return null;
        }

        var at = plot.Scale![plot.PointCount - 1];
        var done = plot.IsLogScale && from > 0 && to > 0 && at > 0 ? Math.Log(at / from) / Math.Log(to / from) : (at - from) / (to - from);
        return double.IsFinite(done) ? (plot.Steps.Count - 1 + Math.Clamp(done, 0, 1)) / Steps : null;
    }
}
