using Melange.Results.Decimation;
using Melange.Results.Measurements;

namespace Melange.Results.Tests;

public class SignalStatisticsTests
{
    private static StepRange Step(int start, int count) => new(0, start, count, new Dictionary<string, double>());

    private static TraceSamples Trace(double[] x, double[] y) => new(TestVectors.Real("x", x), TestVectors.Real("y", y));

    [Fact]
    public void Averages_are_over_the_axis_and_not_over_the_samples()
    {
        // A ramp from 0 to 1, with most of its samples near the start.
        var stats = SignalStatistics.Measure(Trace([0, 0.01, 0.02, 0.03, 1], [0, 0.01, 0.02, 0.03, 1]), Step(0, 5))!;

        Assert.Equal(0.5, stats.Average, 1e-12);
        Assert.Equal(1 / Math.Sqrt(3), stats.Rms, 1e-12);
        Assert.Equal((0, 1, 0, 1), (stats.Min, stats.Max, stats.MinAt, stats.MaxAt));
    }

    [Theory]
    [InlineData(0.5, 2.5, 0.5, 1.5, 2)]
    [InlineData(1.0, 2.0, 1.0, 2.0, 2)]
    [InlineData(1.25, 1.75, 1.25, 1.75, 1.75)]
    [InlineData(3.0, 9.0, 1.0, 1.0, 1)]
    public void A_range_ends_between_samples(double from, double to, double first, double last, double max)
    {
        var stats = SignalStatistics.Measure(Trace([0, 1, 2, 3], [0, 1, 2, 1]), Step(0, 4), from, to)!;

        Assert.Equal((first, last, max), (stats.First, stats.Last, stats.Max));
        Assert.Equal((from, Math.Min(to, 3)), (stats.Start, stats.Stop));
    }

    [Fact]
    public void Only_the_step_counts_and_its_axis_may_fall()
    {
        var trace = Trace([0, 1, 2, 1, 0], [100, 100, 4, 2, 0]);

        var stats = SignalStatistics.Measure(trace, Step(2, 3))!;

        Assert.Equal((4, 0, 2), (stats.First, stats.Last, stats.Average));
        Assert.Equal(1, SignalStatistics.Measure(trace, Step(2, 3), 0, 1)!.Average);
    }

    [Fact]
    public void Nothing_to_measure_is_null()
    {
        var trace = Trace([0, 1], [double.NaN, double.NaN]);

        Assert.Null(SignalStatistics.Measure(trace, Step(0, 0)));
        Assert.Null(SignalStatistics.Measure(trace, Step(0, 2)));
        Assert.Null(SignalStatistics.Measure(trace, Step(0, 2), 5, 6));
    }

    [Fact]
    public void A_long_trace_matches_the_direct_sum()
    {
        var random = new Random(4);
        var x = TestVectors.RisingScale(random, 50_000);
        var y = x.Select(_ => random.NextDouble()).ToArray();

        var stats = SignalStatistics.Measure(Trace(x, y), Step(0, x.Length))!;

        var area = Enumerable.Range(1, x.Length - 1).Sum(i => (x[i] - x[i - 1]) * (y[i] + y[i - 1]) / 2);
        Assert.Equal(area / x[^1], stats.Average, 1e-9);
        Assert.Equal((y.Min(), y.Max()), (stats.Min, stats.Max));
    }
}
