using System.Diagnostics;
using Melange.Results.Decimation;
using Melange.Results.LTspice;
using Melange.Testing;

namespace Melange.Results.Tests;

/// <summary>A synthetic file large enough to show that opening stays lazy and frames stay cheap.</summary>
public sealed class LargeFileTests : IDisposable
{
    private const int Points = 1_000_000;
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"melange-large-{Guid.NewGuid():N}.raw");

    public LargeFileTests() => SyntheticRaw.WriteTransient(_path, Points);

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Opening_reads_only_the_header()
    {
        using var data = LTspiceRawReader.Open(_path);

        var plot = Assert.Single(data.Plots);
        Assert.Equal(Points, plot.PointCount);
        Assert.Equal(["V(clk)", "V(out)", "I(R1)"], plot.Vectors.Select(v => v.Name));
        Assert.Equal(0, data.DataReads);
    }

    [Fact]
    public void The_spikes_survive_decimation_of_the_whole_file()
    {
        using var data = LTspiceRawReader.Open(_path);
        var plot = data.Plots[0];
        var source = new TraceSamples(plot.Scale!, plot.Find("V(out)")!);
        var pyramid = MinMaxPyramid.Build(source, TestContext.Current.CancellationToken);
        var output = new TracePoints();
        var end = plot.Scale![Points - 1];

        var before = data.DataReads;
        var clock = Stopwatch.StartNew();
        Decimator.Decimate(pyramid, 0, Points, [.. Enumerable.Range(0, 2001).Select(k => end * k / 2000)], output);
        clock.Stop();

        // Every column of a 2000-pixel view: at most 4 points each, a few reads per column.
        Assert.InRange(output.Count, 2000, 8002);
        Assert.True(data.DataReads - before < 2000 * 200, $"{data.DataReads - before} reads");
        var vout = plot.Find("V(out)")!;
        foreach (var spike in SyntheticRaw.Spikes(Points))
        {
            // The spike is the highest sample of its pixel column, so the drawn column reaches it.
            var x = plot.Scale[spike];
            var near = Enumerable.Range(0, output.Count).Where(i => Math.Abs(output.X[i] - x) <= end / 2000).Max(i => output.Y[i]);
            Assert.True(near >= vout[spike], $"The spike at {x} s ({vout[spike]}) is missing (max {near}).");
            Assert.True(vout[spike] > vout[spike - 1] + 0.4);
        }
    }
}
