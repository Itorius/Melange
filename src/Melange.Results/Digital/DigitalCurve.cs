using System.Numerics;

namespace Melange.Results.Digital;

/// <summary>
/// A digital signal as a curve with points of its own: both states at each time it changes, so that its edges are upright and where
/// they are. Measuring and sampling this is exact, unlike the signal at the points of the plot. Unknown states are gaps.
/// </summary>
/// <param name="Scale">The times.</param>
/// <param name="Values">The values: 0 and 1, or the voltages of a low and a high level.</param>
/// <param name="Steps">The part of each run, by its index.</param>
public sealed record DigitalCurve(ResultVector Scale, ResultVector Values, IReadOnlyList<StepRange> Steps)
{
    /// <summary>The curve of a vector that is a digital signal; null for any other, and for one without an axis.</summary>
    public static DigitalCurve? Of(Plot plot, ResultVector vector)
    {
        ArgumentNullException.ThrowIfNull(plot);
        ArgumentNullException.ThrowIfNull(vector);
        if (vector.Storage is not DigitalStorage digital || plot.Scale is not { } scale)
        {
            return null;
        }

        var (x, y) = (new List<Complex>(), new List<Complex>());
        var steps = new List<StepRange>(plot.Steps.Count);
        foreach (var step in plot.Steps)
        {
            var start = x.Count;
            if (step.Count > 0)
            {
                Add(digital.Signal.Runs[step.Index], scale[step.Start], scale[step.Start + step.Count - 1]);
            }

            steps.Add(step with { Start = start, Count = x.Count - start });
        }

        return new DigitalCurve(
            new ResultVector(scale.Name, scale.Kind, new ArrayStorage([.. x], complex: false), scale.Unit),
            new ResultVector(vector.Name, vector.Kind, new ArrayStorage([.. y], complex: false), vector.Unit),
            steps);

        void Add(LogicWave wave, double a, double b)
        {
            var times = wave.Times;
            var states = wave.States;
            var (from, to) = (Math.Min(a, b), Math.Max(a, b));
            for (var i = 0; i < wave.Count; i++)
            {
                var at = i == 0 ? from : Math.Clamp(times[i], from, to);
                if (i > 0)
                {
                    Point(at, states[i - 1]);
                }

                Point(at, states[i]);
            }

            if (wave.Count > 0)
            {
                Point(to, states[^1]);
            }
        }

        void Point(double at, LogicState state)
        {
            x.Add(at);
            y.Add(state.ToNumber() * digital.High);
        }
    }
}
