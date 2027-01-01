using System.Numerics;
using Melange.Analysis;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Results.Expressions;
using Melange.Results.Measurements;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// Takes measurements from results, as LTspice's <c>.meas</c> defines them: averages are over the axis, between samples a signal
/// is a straight line, and AC values are in dB with a phase. S-parameters are like AC values, but a real expression of them, such as
/// <c>dB(S21)</c>, stays as it is. A digital signal is measured at its own times, and
/// has no value while it is unknown. What cannot be measured, such as a crossing that does not happen, has no value.
/// </summary>
internal static class NgspiceMeasurements
{
    /// <summary>How far outside the results a point may be, as a part of their range: rounding, not a mistake.</summary>
    private const double Rounding = 1e-9;

    public static IEnumerable<MeasuredValue> Evaluate(Plot plot, IEnumerable<Measurement> measurements) =>
        measurements.SelectMany(m => plot.Steps.Select(s => Evaluate(plot, m, s) with { Step = plot.IsStepped ? s.Index : null }));

    /// <summary>The measurements of S-parameters, each from the plot that has its signal: the noise figure is in one of its own.</summary>
    public static IEnumerable<MeasuredValue> Evaluate(IReadOnlyList<Plot> plots, IEnumerable<Measurement> measurements) =>
        measurements.SelectMany(m => Evaluate(plots.FirstOrDefault(p => p.Kind == plots[0].Kind && MeasurementCards.Vectors(m).All(v => Signal.Find(p, v) is not null)) ?? plots[0], [m]));

    private static MeasuredValue Evaluate(Plot plot, Measurement measurement, StepRange step)
    {
        var failed = new MeasuredValue(measurement.Name, null, null);
        switch (measurement)
        {
            case RangeMeasurement range when Signal.Read(plot, range.Vector, step)?.Between(range.From, range.To) is { } part:
                return Value(range.Statistic switch
                {
                    RangeStatistic.Average => part.Average,
                    RangeStatistic.Rms => part.Rms,
                    RangeStatistic.Min => part.Known.MinBy(part.Size),
                    RangeStatistic.Max => part.Known.MaxBy(part.Size),
                    RangeStatistic.PeakToPeak => part.Known.Max(part.Size) - part.Known.Min(part.Size),
                    _ when plot.Kind == AnalysisKind.Noise => Math.Sqrt(NoiseSummary.Power(part.X, [.. part.Y.Select(y => y.Real)])),
                    _ => part.Integral,
                }, null, part.IsComplex);
            case ValueAtMeasurement { At: null } at when Signal.Read(plot, at.Vector, step) is { Y.Length: > 0 } signal:
                return Value(signal.Y[0], null, signal.IsComplex);
            case ValueAtMeasurement { At: { } point } at when Signal.Read(plot, at.Vector, step) is { } signal && signal.At(point) is { } value:
                return Value(value, point, signal.IsComplex);
            case ValueWhenMeasurement found when Signal.Read(plot, found.When.Vector, step)?.Find(found.When) is { } x && Signal.Read(plot, found.Vector, step) is { } signal && signal.At(x) is { } value:
                return Value(value, x, signal.IsComplex);
            case IntervalMeasurement interval when Signal.Read(plot, interval.Trigger.Vector, step)?.Find(interval.Trigger) is { } from && Signal.Read(plot, interval.Target.Vector, step)?.Find(interval.Target) is { } to:
                return failed with { Value = to - from };
            default:
                return failed;
        }

        MeasuredValue Value(Complex value, double? at, bool isComplex)
        {
            if (!Complex.IsFinite(value) || (isComplex && value == Complex.Zero))
            {
                return failed with { At = at };
            }

            return isComplex
                ? new MeasuredValue(measurement.Name, null, 20 * Math.Log10(value.Magnitude), at, value.Phase * 180 / Math.PI)
                : new MeasuredValue(measurement.Name, null, value.Real, at);
        }
    }

    /// <summary>A signal along a rising axis.</summary>
    private sealed record Signal(double[] X, Complex[] Y, bool IsComplex)
    {
        public static ResultVector? Find(Plot plot, string name) =>
            plot.Find(name) ?? (TraceExpression.TryParse(name, plot, out var expression, out _) ? expression!.Vector : null);

        public static Signal? Read(Plot plot, string name, StepRange step)
        {
            var vector = Find(plot, name);
            if (vector is null || step.Count == 0)
            {
                return null;
            }

            var scale = plot.Scale;
            if (DigitalCurve.Of(plot, vector) is { } digital && digital.Steps[step.Index] is { Count: > 0 } own)
            {
                (vector, scale, step) = (digital.Values, digital.Scale, own);
            }

            var y = new Complex[step.Count];
            vector.ReadComplex(step.Start, y);
            var x = scale?.ToArray(step.Start, step.Count) ?? new double[step.Count];
            if (x[0] > x[^1])
            {
                Array.Reverse(x);
                Array.Reverse(y);
            }

            return new Signal(x, y, plot.Kind == AnalysisKind.SParameters ? vector.IsComplex : plot.IsComplex);
        }

        /// <summary>The values where there is one; a digital signal has none while it is unknown.</summary>
        public Complex[] Known => Array.Exists(Y, v => !double.IsNaN(v.Real)) ? Array.FindAll(Y, v => !double.IsNaN(v.Real)) : Y;

        /// <summary>What sorts values and crosses a level: the magnitude of a complex value.</summary>
        public double Size(Complex value) => IsComplex ? value.Magnitude : value.Real;

        public Complex Integral => Sum((a, b) => (a + b) / 2);

        public Complex Average => X[^1] > X[0] ? Integral / (X[^1] - X[0]) : Y[^1];

        public double Rms => X[^1] > X[0]
            ? Math.Sqrt(Sum((a, b) => ((a * Complex.Conjugate(a)) + (((a * Complex.Conjugate(b)) + (b * Complex.Conjugate(a))) / 2) + (b * Complex.Conjugate(b))) / 3).Real / (X[^1] - X[0]))
            : Y[^1].Magnitude;

        private Complex Sum(Func<Complex, Complex, Complex> mean)
        {
            var sum = Complex.Zero;
            for (var i = 1; i < X.Length; i++)
            {
                sum += mean(Y[i - 1], Y[i]) * (X[i] - X[i - 1]);
            }

            return sum;
        }

        public Complex? At(double x)
        {
            var slack = (X[^1] - X[0]) * Rounding;
            if (!(x >= X[0] - slack && x <= X[^1] + slack))
            {
                return null;
            }

            var after = Array.BinarySearch(X, x);
            if (after >= 0)
            {
                // At an edge, the state after it.
                while (after + 1 < X.Length && X[after + 1] == x)
                {
                    after++;
                }

                return Y[after];
            }

            after = ~after;
            return after == 0 ? Y[0] : after == X.Length ? Y[^1] : Y[after - 1] + ((Y[after] - Y[after - 1]) * ((x - X[after - 1]) / (X[after] - X[after - 1])));
        }

        /// <summary>The part between two points, which are mostly between samples; null when there is none.</summary>
        public Signal? Between(double? from, double? to)
        {
            var low = Math.Max(from ?? X[0], X[0]);
            var high = Math.Min(to ?? X[^1], X[^1]);
            if (!(low <= high) || At(low) is not { } first || At(high) is not { } last)
            {
                return null;
            }

            var inside = Enumerable.Range(0, X.Length).Where(i => X[i] > low && X[i] < high).ToList();
            return new Signal([low, .. inside.Select(i => X[i]), high], [first, .. inside.Select(i => Y[i]), last], IsComplex);
        }

        /// <summary>Where the signal crosses a level. Through a time without a value it does so at the end of it.</summary>
        public double? Find(Crossing crossing)
        {
            double? last = null;
            var count = 0;
            var known = double.NaN;
            for (var i = 1; i < X.Length; i++)
            {
                double a = Size(Y[i - 1]) - crossing.Level, b = Size(Y[i]) - crossing.Level;
                var isGap = double.IsNaN(a);
                known = isGap ? known : a;
                a = known;
                var isCrossed = (crossing.Edge != CrossingEdge.Fall && a < 0 && b >= 0) || (crossing.Edge != CrossingEdge.Rise && a > 0 && b <= 0);
                if (!isCrossed)
                {
                    continue;
                }

                last = isGap ? X[i] : X[i - 1] + ((X[i] - X[i - 1]) * (a / (a - b)));
                if (++count == crossing.Occurrence)
                {
                    return last;
                }
            }

            return crossing.Occurrence is null ? last : null;
        }
    }
}
