using Melange.Results.Decimation;

namespace Melange.Results.Measurements;

/// <summary>
/// The usual numbers read off one step of a Bode plot. A number that does not exist in the simulated range (no unity
/// crossing, a gain that never falls) is null.
/// </summary>
/// <param name="Step">The run measured.</param>
/// <param name="LowerCutoff">Where a high-pass or band-pass response rises to half power; null for a low-pass one.</param>
/// <param name="UpperCutoff">Where the response falls to half power (-3 dB).</param>
/// <param name="UnityGain">Where the gain crosses 0 dB; the crossing with the smallest phase margin when there are more.</param>
/// <param name="PhaseMargin">Degrees of phase left at <paramref name="UnityGain"/> before -180°.</param>
/// <param name="PhaseCrossover">Where the phase crosses -180°; the crossing with the smallest gain margin when there are more.</param>
/// <param name="GainMargin">How far, in dB, the gain is below 0 dB at <paramref name="PhaseCrossover"/>.</param>
/// <param name="IsInverted">
/// The low-frequency phase is that of a loop gain measured with its sign turned around, so the margins count to 0° instead of to -180°.
/// </param>
public sealed record FrequencyResponse(
    StepRange Step,
    double? LowerCutoff,
    double? UpperCutoff,
    double? UnityGain,
    double? PhaseMargin,
    double? PhaseCrossover,
    double? GainMargin,
    bool IsInverted)
{
    /// <summary>Half power, the exact value behind "-3 dB".</summary>
    private static readonly double HalfPower = 10 * Math.Log10(2);

    /// <summary>A gain that changes less than this, in dB per decade, counts as settled at that end of the sweep.</summary>
    private const double FlatSlope = 3;

    /// <summary>A settled end this far, in dB, below the peak is a floor and not the pass band.</summary>
    private const double Floor = 20;

    /// <summary>Measures every step of an AC result.</summary>
    public static IReadOnlyList<FrequencyResponse> Measure(ResultVector frequency, ResultVector response, IReadOnlyList<StepRange> steps)
    {
        ArgumentNullException.ThrowIfNull(frequency);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(steps);
        var phase = ContinuousPhase.Of(response, steps);
        return [.. steps.Select(step => Measure(step, Points(frequency, response, phase, step)))];
    }

    private static List<Point> Points(ResultVector frequency, ResultVector response, ResultVector phase, StepRange step)
    {
        var points = new List<Point>(step.Count);
        for (var i = step.Start; i < step.Start + step.Count; i++)
        {
            // 0 Hz has no place on a log axis, and a zero or missing value has no gain in dB.
            var point = new Point(Math.Log10(frequency[i]), 20 * Math.Log10(response.GetComplex(i).Magnitude), phase[i]);
            if (double.IsFinite(point.LogF) && double.IsFinite(point.Gain) && double.IsFinite(point.Phase))
            {
                points.Add(point);
            }
        }

        return points;
    }

    private static FrequencyResponse Measure(StepRange step, List<Point> points)
    {
        if (points.Count < 2)
        {
            return new FrequencyResponse(step, null, null, null, null, null, null, false);
        }

        var (lower, upper) = Cutoffs(points);

        // The slope at the start says how many integrators there are, and so which phase to expect there: 0° for a
        // flat gain, -90° for one integrator, -180° for two. Half a turn away from that, the loop is measured inverted.
        var halfTurns = (int)Math.Round(((StartSlope(points) * 90 / 20) - points[0].Phase) / 180);
        var loop = points.ConvertAll(p => p with { Phase = p.Phase + (180 * halfTurns) });

        var unity = Crossings(loop, p => p.Gain).Select(p => (p.LogF, Margin: 180 + p.Phase)).ToList();
        var turn = Crossings(loop, p => p.Phase + 180).Select(p => (p.LogF, Margin: -p.Gain)).ToList();
        (double LogF, double Margin)? phaseMargin = unity.Count > 0 ? unity.MinBy(c => Math.Abs(c.Margin)) : null;
        (double LogF, double Margin)? gainMargin = turn.Count > 0 ? turn.MinBy(c => Math.Abs(c.Margin)) : null;
        return new FrequencyResponse(step, lower, upper,
            Hertz(phaseMargin?.LogF), phaseMargin?.Margin, Hertz(gainMargin?.LogF), gainMargin?.Margin, halfTurns % 2 != 0);
    }

    private static (double? Lower, double? Upper) Cutoffs(List<Point> points)
    {
        var peak = 0;
        for (var i = 1; i < points.Count; i++)
        {
            if (points[i].Gain > points[peak].Gain)
            {
                peak = i;
            }
        }

        var last = points.Count - 1;

        // Low-pass: relative to the low-frequency gain, also when the response peaks before it falls.
        if (IsPassBand(StartSlope(points), points[0].Gain))
        {
            return (null, Down(0, points[0].Gain));
        }

        // High-pass: the same from the other end.
        if (IsPassBand(EndSlope(points), points[last].Gain))
        {
            return (Up(last, points[last].Gain), null);
        }

        // Band-pass: around the peak. A gain that is still changing at the end of the sweep has no pass band to compare with.
        return peak == 0 || peak == last ? (null, null) : (Up(peak, points[peak].Gain), Down(peak, points[peak].Gain));

        bool IsPassBand(double slope, double gain) => Math.Abs(slope) < FlatSlope && points[peak].Gain - gain <= Floor;

        double? Down(int from, double reference) => Hertz(FirstOrNull(Crossings(points[from..], p => p.Gain - reference + HalfPower)));

        double? Up(int to, double reference) => Hertz(FirstOrNull(Crossings(points[..(to + 1)], p => p.Gain - reference + HalfPower).Reverse()));
    }

    private static double? FirstOrNull(IEnumerable<Point> points)
    {
        foreach (var point in points)
        {
            return point.LogF;
        }

        return null;
    }

    private static double? Hertz(double? logF) => logF is { } l ? Math.Pow(10, l) : null;

    /// <summary>The gain's slope over the first tenth of a decade, in dB per decade.</summary>
    private static double StartSlope(List<Point> points)
    {
        var to = points.FindIndex(1, p => p.LogF >= points[0].LogF + 0.1);
        return Slope(points[0], points[to < 0 ? points.Count - 1 : to]);
    }

    private static double EndSlope(List<Point> points)
    {
        var from = points.FindLastIndex(points.Count - 2, p => p.LogF <= points[^1].LogF - 0.1);
        return Slope(points[Math.Max(from, 0)], points[^1]);
    }

    private static double Slope(Point a, Point b) => b.LogF > a.LogF ? (b.Gain - a.Gain) / (b.LogF - a.LogF) : 0;

    /// <summary>Where <paramref name="value"/> changes sign, with the other values interpolated there.</summary>
    private static IEnumerable<Point> Crossings(List<Point> points, Func<Point, double> value)
    {
        // Points at exactly zero belong to the crossing only when the sign differs on their two sides.
        var before = -1;
        for (var i = 0; i < points.Count; i++)
        {
            var v = value(points[i]);
            if (v == 0)
            {
                continue;
            }

            if (before >= 0 && Math.Sign(value(points[before])) != Math.Sign(v))
            {
                if (i - before > 1)
                {
                    yield return points[before + 1];
                }
                else
                {
                    var a = points[before];
                    var b = points[i];
                    var t = value(a) / (value(a) - v);
                    yield return new Point(a.LogF + (t * (b.LogF - a.LogF)), a.Gain + (t * (b.Gain - a.Gain)), a.Phase + (t * (b.Phase - a.Phase)));
                }
            }

            before = i;
        }
    }

    private readonly record struct Point(double LogF, double Gain, double Phase);
}
