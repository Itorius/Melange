using Melange.Results.Decimation;

namespace Melange.Results.Measurements;

/// <summary>
/// The usual numbers of a trace between two points of its x axis. The average and the RMS value are over the axis (over time in
/// a transient), not over the samples, which lie closer together where more happens; between samples the trace is a straight line. Gaps do not count.
/// </summary>
/// <param name="Start">Where the range starts.</param>
/// <param name="Stop">Where it ends.</param>
/// <param name="Min">The smallest value.</param>
/// <param name="MinAt">Where that is.</param>
/// <param name="Max">The largest value.</param>
/// <param name="MaxAt">Where that is.</param>
/// <param name="Average">The average value.</param>
/// <param name="Rms">The root mean square value.</param>
/// <param name="First">The value at the start.</param>
/// <param name="Last">The value at the end.</param>
public sealed record SignalStatistics(double Start, double Stop, double Min, double MinAt, double Max, double MaxAt, double Average, double Rms, double First, double Last)
{
    private const int ChunkSize = 1 << 14;

    /// <summary>
    /// Measures one step, whole or between <paramref name="from"/> and <paramref name="to"/>; null when it has no values there.
    /// </summary>
    public static SignalStatistics? Measure(TraceSamples source, StepRange step, double? from = null, double? to = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(step);
        if (step.Count == 0)
        {
            return null;
        }

        double a = source.X(step.Start), b = source.X(step.Start + step.Count - 1);
        var low = Math.Max(from ?? double.NegativeInfinity, Math.Min(a, b));
        var high = Math.Min(to ?? double.PositiveInfinity, Math.Max(a, b));
        if (!(low <= high))
        {
            return null;
        }

        var sum = new Sum();
        var (lo, hi) = Decimator.VisibleRange(source, step.Start, step.Count, low, high);

        // The ends of the range are mostly between samples. A falling scale is walked from its high end.
        var (first, last) = a <= b ? (low, high) : (high, low);
        Add(first);
        var x = new double[Math.Min(ChunkSize, Math.Max(hi - lo, 1))];
        var y = new double[x.Length];
        for (var at = lo; at < hi; at += x.Length)
        {
            var count = Math.Min(x.Length, hi - at);
            source.ReadX(at, x.AsSpan(0, count));
            source.ReadY(at, y.AsSpan(0, count));
            for (var i = 0; i < count; i++)
            {
                sum.Add(x[i], y[i]);
            }
        }

        Add(last);
        return sum.Result(low, high);

        void Add(double end)
        {
            if (TraceLookup.ValueAt(source, step.Start, step.Count, end) is { } value)
            {
                sum.Add(end, value);
            }
        }
    }

    private sealed class Sum
    {
        private (double X, double Y)? _first;
        private (double X, double Y) _last;
        private (double X, double Y) _min = (0, double.PositiveInfinity);
        private (double X, double Y) _max = (0, double.NegativeInfinity);
        private double _width;
        private double _area;
        private double _square;
        private bool _isGap;

        public void Add(double x, double y)
        {
            if (!double.IsFinite(y))
            {
                _isGap = true;
                return;
            }

            if (_first is null)
            {
                _first = (x, y);
            }
            else if (!_isGap)
            {
                var width = Math.Abs(x - _last.X);
                _width += width;
                _area += width * (_last.Y + y) / 2;
                _square += width * ((_last.Y * _last.Y) + (_last.Y * y) + (y * y)) / 3;
            }

            _isGap = false;
            _last = (x, y);
            _min = y < _min.Y ? (x, y) : _min;
            _max = y > _max.Y ? (x, y) : _max;
        }

        public SignalStatistics? Result(double start, double stop) => _first is not { } first ? null : new SignalStatistics(
            start, stop, _min.Y, _min.X, _max.Y, _max.X,
            _width > 0 ? _area / _width : _last.Y,
            _width > 0 ? Math.Sqrt(_square / _width) : Math.Abs(_last.Y),
            first.Y, _last.Y);
    }
}
