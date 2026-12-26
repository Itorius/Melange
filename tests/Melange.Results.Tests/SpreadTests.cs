using Melange.Results.Decimation;
using Melange.Results.Measurements;

namespace Melange.Results.Tests;

public class SpreadTests
{
    private static Envelope Of(int columns, params (double[] X, double[] Y)[] curves)
    {
        var envelope = new Envelope(columns);
        var edges = Enumerable.Range(0, columns + 1).Select(k => (double)k).ToArray();
        foreach (var (x, y) in curves)
        {
            var points = new TracePoints();
            var source = new TraceSamples(TestVectors.Real("x", x), TestVectors.Real("y", y));
            Decimator.Decimate(MinMaxPyramid.Build(source, TestContext.Current.CancellationToken), 0, x.Length, edges, points);
            envelope.Add(points, v => v);
        }

        return envelope;
    }

    [Fact]
    public void An_envelope_holds_curves_with_different_points_everywhere_between_them()
    {
        // One line in two points, and one with a point in the middle.
        var envelope = Of(4, ([0, 4], [0, 4]), ([0, 2, 4], [1, 5, 1]));

        Assert.Equal([0, 1, 2, 1], envelope.Low.ToArray());
        Assert.Equal([3, 5, 5, 4], envelope.High.ToArray());
    }

    [Fact]
    public void Falling_x_gives_the_same_envelope()
    {
        var rising = Of(4, ([0, 1.5, 4], [0, 3, -1]));
        var falling = Of(4, ([4, 1.5, 0], [-1, 3, 0]));

        Assert.Equal(rising.Low.ToArray(), falling.Low.ToArray());
        Assert.Equal(rising.High.ToArray(), falling.High.ToArray());
    }

    [Fact]
    public void Columns_without_a_curve_are_empty()
    {
        var envelope = Of(6, ([1, 2, 3, 4], [1, 1, double.NaN, 1]));

        Assert.True(envelope.Low[0] <= envelope.High[0]); // The column that ends where the curve starts.
        Assert.Equal(1, envelope.Low[1]);
        Assert.True(envelope.Low[3] > envelope.High[3] || envelope.High[3] == 1);
        Assert.True(envelope.Low[5] > envelope.High[5]);
    }

    [Fact]
    public void An_envelope_of_many_points_holds_every_sample()
    {
        var random = new Random(3);
        var curves = Enumerable.Range(0, 5).Select(_ =>
        {
            var x = Enumerable.Range(0, 20_000).Select(i => i / 19_999.0 * 50).ToArray();
            return (X: x, Y: x.Select(v => Math.Sin(v) + random.NextDouble()).ToArray());
        }).ToArray();
        var envelope = Of(50, curves);

        foreach (var (x, y) in curves)
        {
            for (var i = 0; i < x.Length; i++)
            {
                var k = Math.Min((int)x[i], 49);
                Assert.InRange(y[i], envelope.Low[k], envelope.High[k]);
            }
        }
    }

    [Fact]
    public void Measurements_are_summed_up_over_the_runs()
    {
        MeasuredValue[] values =
        [
            new("rise", 0, 10), new("rise", 1, 8), new("rise", 2, 12), new("rise", 3, 13), new("rise", 4, null),
            new("top", 0, null), new("top", 1, 1),
        ];

        var spread = MeasurementSpread.Of(values);

        Assert.Equal(["rise", "top"], spread.Select(s => s.Name));
        var rise = spread[0];
        Assert.Equal((10d, 1, 3, 11d, 3, 1), (rise.Nominal, rise.Lowest!.Step, rise.Highest!.Step, rise.Mean, rise.Count, rise.Failed));
        Assert.Equal(Math.Sqrt(7), rise.Deviation!.Value, 12);
        Assert.Null(spread[1].Nominal);
        Assert.Null(spread[1].Deviation);
        Assert.Equal(1, spread[1].Failed);
    }
}
