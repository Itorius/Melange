using System.Numerics;
using Melange.Results.Decimation;
using Melange.Results.LTspice;

namespace Melange.Results.Tests;

public class DecimationTests
{
    [Fact]
    public void Pyramid_queries_match_a_brute_force_scan()
    {
        var random = new Random(1);
        var y = Enumerable.Range(0, 5000).Select(_ => random.NextDouble() * 10 - 5).ToArray();
        y[1234] = double.NaN;
        var pyramid = MinMaxPyramid.Build(Source(Enumerable.Range(0, y.Length).Select(i => (double)i).ToArray(), y), TestContext.Current.CancellationToken);

        for (var n = 0; n < 2000; n++)
        {
            var a = random.Next(y.Length + 1);
            var b = random.Next(a, y.Length + 1);
            var expected = y[a..b].Where(v => !double.IsNaN(v)).ToArray();
            var actual = pyramid.Query(a, b);
            if (expected.Length == 0)
            {
                Assert.True(actual.IsEmpty);
            }
            else
            {
                Assert.Equal(expected.Min(), actual.Min);
                Assert.Equal(expected.Max(), actual.Max);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(1000)]
    public void Pyramid_handles_any_length(int length)
    {
        var y = Enumerable.Range(0, length).Select(i => Math.Sin(i)).ToArray();
        var pyramid = MinMaxPyramid.Build(Source(Enumerable.Range(0, length).Select(i => (double)i).ToArray(), y), TestContext.Current.CancellationToken);

        Assert.Equal(new MinMax(y.Min(), y.Max()), pyramid.Query(0, length));
        Assert.True(pyramid.Query(0, 0).IsEmpty);
    }

    [Fact]
    public void Decimated_columns_keep_the_exact_min_and_max_of_their_samples()
    {
        var random = new Random(2);
        var x = TestVectors.RisingScale(random, 100_000);
        var y = x.Select(_ => random.NextDouble()).ToArray();
        var pyramid = MinMaxPyramid.Build(Source(x, y), TestContext.Current.CancellationToken);
        var output = new TracePoints();

        for (var n = 0; n < 50; n++)
        {
            var x0 = random.NextDouble() * x[^1];
            var x1 = x0 + (random.NextDouble() * (x[^1] - x0));
            var edges = Edges(x0, x1, random.Next(50, 1500));
            Decimator.Decimate(pyramid, 0, x.Length, edges, output);

            Assert.True(output.IsRaw || output.Count <= (4 * (edges.Length - 1)) + 2);
            var drawnX = output.X.ToArray();
            var drawnY = output.Y.ToArray();
            Assert.All(drawnX.Zip(drawnX.Skip(1)), p => Assert.True(p.Second >= p.First));
            for (var c = 0; c < edges.Length - 1; c++)
            {
                var last = c == edges.Length - 2;
                var samples = Slice(x, y, edges[c], edges[c + 1], last);
                var drawn = Slice(drawnX, drawnY, edges[c], edges[c + 1], last);
                Assert.Equal(samples.Length == 0, drawn.Length == 0);
                if (samples.Length > 0)
                {
                    Assert.Equal(samples.Min(), drawn.Min());
                    Assert.Equal(samples.Max(), drawn.Max());
                }
            }

            // Points come in sample order, and the neighbours outside the view are included.
            Assert.True(output.X[0] <= x0 || x[0] >= x0);
            Assert.True(output.X[^1] >= x1 || x[^1] <= x1);
        }
    }

    [Fact]
    public void A_single_sample_spike_survives_every_zoom_level()
    {
        const int Count = 1_000_000;
        var x = Enumerable.Range(0, Count).Select(i => (double)i).ToArray();
        var y = new double[Count];
        y[777_777] = 1;
        y[123_456] = -1;
        var pyramid = MinMaxPyramid.Build(Source(x, y), TestContext.Current.CancellationToken);
        var output = new TracePoints();

        foreach (var (from, to) in new[] { (0.0, Count - 1.0), (700_000.0, 800_000.0), (777_000.0, 778_000.0), (100_000.0, 900_000.0) })
        {
            Decimator.Decimate(pyramid, 0, Count, Edges(from, to, 997), output);
            Assert.Equal(1, Max(output));
            if (from <= 123_456)
            {
                Assert.Equal(-1, Min(output));
            }
        }
    }

    [Fact]
    public void Decimating_reads_a_small_part_of_a_large_trace()
    {
        const int Count = 1_000_000;
        var scale = TestVectors.Real("time", Enumerable.Range(0, Count).Select(i => (double)i));
        var vector = TestVectors.Real("V(out)", Enumerable.Range(0, Count).Select(i => Math.Sin(i * 1e-3)));
        var pyramid = MinMaxPyramid.Build(new TraceSamples(scale, vector), TestContext.Current.CancellationToken);
        var before = TestVectors.Reads(scale) + TestVectors.Reads(vector);

        Decimator.Decimate(pyramid, 0, Count, Edges(0, Count, 2000), new TracePoints());

        var reads = TestVectors.Reads(scale) + TestVectors.Reads(vector) - before;
        Assert.True(reads < 300_000, $"{reads} reads");
    }

    [Fact]
    public void Few_visible_samples_are_returned_as_they_are_with_their_neighbours()
    {
        var x = Enumerable.Range(0, 100).Select(i => i * 0.5).ToArray();
        var y = x.Select(v => v * v).ToArray();
        var output = new TracePoints();

        Decimator.Decimate(MinMaxPyramid.Build(Source(x, y), TestContext.Current.CancellationToken), 0, x.Length, Edges(10, 20, 500), output);

        Assert.True(output.IsRaw);
        Assert.Equal(x.Where(v => v >= 9.5 && v <= 20.5), output.X.ToArray());
        Assert.Equal(output.X.ToArray().Select(v => v * v), output.Y.ToArray());
    }

    [Fact]
    public void A_falling_sweep_is_decimated_in_sample_order()
    {
        // A DC sweep from 10 V down to 0 V.
        var x = Enumerable.Range(0, 100_000).Select(i => 10 - (i * 1e-4)).ToArray();
        var y = x.Select(v => Math.Sin(v * 5)).ToArray();
        y[50_000] = 3;
        var output = new TracePoints();

        Decimator.Decimate(MinMaxPyramid.Build(Source(x, y), TestContext.Current.CancellationToken), 0, x.Length, Edges(2, 8, 300), output);

        Assert.False(output.IsRaw);
        Assert.Equal(3, Max(output));
        var xs = output.X.ToArray();
        Assert.All(xs.Zip(xs.Skip(1)), p => Assert.True(p.Second <= p.First));
        Assert.True(xs[0] >= 8 && xs[^1] <= 2);
    }

    [Fact]
    public void Each_step_is_decimated_on_its_own()
    {
        // Two runs of the same sweep: 0..1 with y = 1, then 0..1 with y = 2.
        var x = Enumerable.Range(0, 20_000).Select(i => (i % 10_000) / 9_999.0).ToArray();
        var y = Enumerable.Range(0, 20_000).Select(i => i < 10_000 ? 1.0 : 2.0).ToArray();
        var pyramid = MinMaxPyramid.Build(Source(x, y), TestContext.Current.CancellationToken);
        var output = new TracePoints();

        Decimator.Decimate(pyramid, 10_000, 10_000, Edges(0, 1, 100), output);
        Assert.All(output.Y.ToArray(), v => Assert.Equal(2, v));

        Decimator.Decimate(pyramid, 0, 10_000, Edges(0.2, 0.8, 2000), output);
        Assert.True(output.IsRaw);
        Assert.All(output.Y.ToArray(), v => Assert.Equal(1, v));
        Assert.Equal((2000, 8000), Decimator.VisibleRange(pyramid.Source, 0, 10_000, 0.2, 0.8));
    }

    [Fact]
    public void Complex_vectors_are_decimated_on_a_derived_quantity()
    {
        var frequency = TestVectors.Complex("frequency", [1, 10, 100]);
        var gain = TestVectors.Complex("V(out)", [new Complex(1, 0), new Complex(0, 0.1), new Complex(-0.01, 0)]);

        var db = new TraceSamples(frequency, gain, TraceQuantity.MagnitudeDb);
        var phase = new TraceSamples(frequency, gain, TraceQuantity.PhaseDegrees);
        var y = new double[3];

        db.ReadY(0, y);
        Assert.Equal([0, -20, -40], y.Select(v => Math.Round(v, 9)));
        phase.ReadY(0, y);
        Assert.Equal([0, 90, 180], y.Select(v => Math.Round(v, 9)));
        Assert.Equal(new MinMax(-40, 0), MinMaxPyramid.Build(db, TestContext.Current.CancellationToken).Query(0, 3));
        Assert.Equal(100, db.X(2));
    }

    [Fact]
    public void Zero_magnitude_in_dB_is_a_gap_not_minus_infinity()
    {
        var frequency = TestVectors.Complex("frequency", [1, 10, 100]);
        var gain = TestVectors.Complex("V(out)", [new Complex(1, 0), Complex.Zero, new Complex(0.1, 0)]);
        var db = new TraceSamples(frequency, gain, TraceQuantity.MagnitudeDb);

        Assert.True(double.IsNaN(db.Y(1)));
        Assert.Equal(new MinMax(-20, 0), MinMaxPyramid.Build(db, TestContext.Current.CancellationToken).Query(0, 3));
    }

    [Fact]
    public async Task A_failed_pyramid_build_is_retried()
    {
        var scale = TestVectors.Real("x", [0, 1, 2]);
        var flaky = new FlakyStorage();
        var source = new TraceSamples(scale, new ResultVector("y", VectorKind.Other, flaky));
        var cache = new PyramidCache();

        await Assert.ThrowsAsync<IOException>(() => cache.GetAsync(source));
        flaky.Broken = false;
        var pyramid = await cache.GetAsync(source);

        Assert.Equal(new MinMax(0, 2), pyramid.Query(0, 3));
        Assert.Same(pyramid, await cache.GetAsync(source));
    }

    private sealed class FlakyStorage : IVectorStorage
    {
        public bool Broken { get; set; } = true;

        public int Length => 3;

        public bool IsComplex => false;

        public double GetReal(int index) => Broken ? throw new IOException("The drive went away.") : index;

        public Complex GetComplex(int index) => new(GetReal(index), 0);
    }

    [Theory]
    [InlineData("tran.raw")]
    [InlineData("tran-fast.raw")]
    [InlineData("ac.raw")]
    [InlineData("stepped.raw")]
    public void Bulk_reads_from_mapped_files_match_single_reads(string fixture)
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice(fixture));
        var plot = data.Plots[0];
        foreach (var vector in plot.Vectors.Prepend(plot.Scale!))
        {
            var bulk = new Complex[vector.Length - 3];
            vector.ReadComplex(3, bulk);
            var reals = new double[vector.Length - 3];
            vector.ReadReal(3, reals);
            for (var i = 0; i < bulk.Length; i++)
            {
                Assert.Equal(vector.GetComplex(i + 3), bulk[i]);
                Assert.Equal(vector[i + 3], reals[i]);
            }
        }

        var before = data.DataReads;
        plot.Vectors[0].ReadReal(0, new double[10]);
        Assert.Equal(before + 10, data.DataReads);
        Assert.Throws<ArgumentOutOfRangeException>(() => plot.Vectors[0].ReadReal(plot.PointCount - 5, new double[10]));
    }

    /// <summary>The y values whose x is in [from, to) (or [from, to] when <paramref name="closed"/>); x must be sorted.</summary>
    private static double[] Slice(double[] x, double[] y, double from, double to, bool closed)
    {
        var a = LowerBound(x, from);
        var b = closed ? LowerBound(x, BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(to) + 1)) : LowerBound(x, to);
        return y[a..Math.Max(a, b)];
    }

    private static int LowerBound(double[] x, double value)
    {
        int lo = 0, hi = x.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (x[mid] >= value)
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return lo;
    }

    private static TraceSamples Source(double[] x, double[] y) => new(TestVectors.Real("x", x), TestVectors.Real("y", y));

    private static double[] Edges(double from, double to, int columns) =>
        [.. Enumerable.Range(0, columns + 1).Select(k => from + ((to - from) * k / columns))];

    private static double Max(TracePoints points) => points.Y.ToArray().Max();

    private static double Min(TracePoints points) => points.Y.ToArray().Min();

    [Fact]
    public void Continuous_phase_has_no_jumps_and_restarts_at_each_step()
    {
        // Three poles: the phase falls from 0 towards -270°, past where a single angle jumps to +180°.
        var f = Enumerable.Range(0, 61).Select(i => Math.Pow(10, i / 10.0)).ToArray();
        var gain = f.Select(x => 1 / Complex.Pow(new Complex(1, x / 1000), 3)).ToArray();
        var twice = TestVectors.Complex("V(out)", [.. gain, .. gain]);
        StepRange Step(int index) => new(index, index * f.Length, f.Length, new Dictionary<string, double>());

        var phase = ContinuousPhase.Of(twice, [Step(0), Step(1)]).ToArray();

        Assert.Equal(phase[..f.Length], phase[f.Length..]);
        Assert.Equal(-135, phase[30], 6);
        Assert.InRange(phase[f.Length - 1], -270, -269);
        Assert.All(phase[..f.Length].Zip(phase[1..f.Length]), p => Assert.True(p.Second < p.First));
    }

    [Fact]
    public void Continuous_phase_leaves_gaps_where_there_is_none()
    {
        var phase = ContinuousPhase.Of(TestVectors.Complex("x", [new(-1, 0.01), Complex.Zero, new(-1, -0.01)]), [new StepRange(0, 0, 3, new Dictionary<string, double>())]);
        Assert.InRange(phase[0], 179, 180);
        Assert.True(double.IsNaN(phase[1]));
        Assert.InRange(phase[2], 180, 181);
    }
}
