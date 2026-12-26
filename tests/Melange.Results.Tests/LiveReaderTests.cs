using System.Text;
using Melange.Results.Decimation;
using Melange.Results.LTspice;

namespace Melange.Results.Tests;

/// <summary>
/// Following a raw file while it is written. The files are the fixtures of real runs, written again piece by piece, with the
/// number of points left at 0 as LTspice leaves it until the end.
/// </summary>
public sealed class LiveReaderTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"melange-live-{Guid.NewGuid():N}.raw");

    public void Dispose() => File.Delete(_path);

    /// <summary>A fixture's header without its number of points, and its data.</summary>
    private static (byte[] Header, byte[] Data) Unfinished(string fixture, string points = "0")
    {
        var bytes = File.ReadAllBytes(Fixtures.LTspice(fixture));
        var marker = Encoding.Unicode.GetBytes("Binary:\n");
        var end = bytes.AsSpan().IndexOf(marker) + marker.Length;
        var header = Encoding.Unicode.GetString(bytes, 0, end);
        var line = header.Split('\n').Single(l => l.StartsWith("No. Points:", StringComparison.Ordinal));
        return (Encoding.Unicode.GetBytes(header.Replace(line, "No. Points:" + points.PadLeft(line.Length - 11), StringComparison.Ordinal)), bytes[end..]);
    }

    private void Append(ReadOnlySpan<byte> bytes)
    {
        using var file = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        file.Write(bytes);
    }

    private static void AssertSame(Plot expected, Plot actual, int points)
    {
        Assert.Equal((expected.Kind, expected.IsComplex, expected.IsLogScale), (actual.Kind, actual.IsComplex, actual.IsLogScale));
        Assert.Equal(points, actual.PointCount);
        foreach (var (a, b) in expected.Vectors.Prepend(expected.Scale!).Zip(actual.Vectors.Prepend(actual.Scale!), (a, b) => (a, b)))
        {
            Assert.Equal((a.Name, a.Unit, a.IsComplex), (b.Name, b.Unit, b.IsComplex));
            Assert.Equal(a.ToArray(0, points), b.ToArray());
            Assert.Equal(a.GetComplex(points - 1), b.GetComplex(points - 1));
        }
    }

    [Theory]
    [InlineData("tran.raw")]
    [InlineData("stepped.raw")]
    [InlineData("ac.raw")]
    [InlineData("dc.raw")]
    public void Every_piece_shows_the_points_so_far_and_all_of_them_are_the_whole_result(string fixture)
    {
        using var whole = LTspiceRawReader.Open(Fixtures.LTspice(fixture));
        var expected = whole.Plots[0];
        var (header, data) = Unfinished(fixture);
        var rowSize = data.Length / expected.PointCount;
        var reader = new LTspiceLiveReader(_path);

        Assert.False(reader.Poll(TestContext.Current.CancellationToken)); // no file yet
        Append(header.AsSpan(0, 100));
        Assert.False(reader.Poll(TestContext.Current.CancellationToken)); // half a header
        Append(header.AsSpan(100));
        Assert.False(reader.Poll(TestContext.Current.CancellationToken)); // no points
        Assert.Null(reader.Plot);

        // Pieces that end in the middle of a row.
        var piece = (rowSize * 3) + 5;
        var plots = new List<Plot>();
        for (var at = 0; at < data.Length; at += piece)
        {
            Append(data.AsSpan(at, Math.Min(piece, data.Length - at)));
            if (reader.Poll(TestContext.Current.CancellationToken))
            {
                plots.Add(reader.Plot!);

                // The first point of a step can be all zeros; it counts once another one follows.
                var rows = Math.Min(at + piece, data.Length) / rowSize;
                Assert.Equal(data.AsSpan((rows - 1) * rowSize, rowSize).ContainsAnyExcept((byte)0) ? rows : rows - 1, reader.Plot!.PointCount);
            }
        }

        Assert.False(reader.Poll(TestContext.Current.CancellationToken));
        Assert.Equal(expected.Steps.Select(s => (s.Index, s.Start, s.Count)), plots[^1].Steps.Select(s => (s.Index, s.Start, s.Count)));

        // Also those from earlier are still right.
        Assert.All(plots, p => AssertSame(expected, p, p.PointCount));
        Assert.Equal(expected.PointCount, plots[^1].PointCount);
    }

    [Fact]
    public void Space_that_was_not_written_yet_is_not_data()
    {
        using var whole = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var (header, data) = Unfinished("tran.raw");
        var rowSize = data.Length / whole.Plots[0].PointCount;
        var reader = new LTspiceLiveReader(_path);

        // The file is made larger first, then filled.
        File.WriteAllBytes(_path, [.. header, .. data.AsSpan(0, 10 * rowSize), .. new byte[data.Length - (10 * rowSize)]]);
        Assert.True(reader.Poll(TestContext.Current.CancellationToken));
        AssertSame(whole.Plots[0], reader.Plot!, 10);

        File.WriteAllBytes(_path, [.. header, .. data]);
        Assert.True(reader.Poll(TestContext.Current.CancellationToken));
        AssertSame(whole.Plots[0], reader.Plot!, whole.Plots[0].PointCount);
    }

    [Fact]
    public void Reading_stops_at_the_limit()
    {
        var (header, data) = Unfinished("tran.raw");
        File.WriteAllBytes(_path, [.. header, .. data]);
        var reader = new LTspiceLiveReader(_path, maxBytes: data.Length / 2);

        Assert.True(reader.Poll(TestContext.Current.CancellationToken));

        Assert.True(reader.IsFull);
        Assert.Equal(18, reader.Plot!.PointCount);
        Assert.False(reader.Poll(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("tran-fast.raw")]
    [InlineData("tran-ascii.raw")]
    [InlineData("op.raw")]
    [InlineData("tf.raw")]
    public void Files_that_cannot_be_followed_are_left_alone(string fixture)
    {
        var reader = new LTspiceLiveReader(Fixtures.LTspice(fixture));

        Assert.False(reader.Poll(TestContext.Current.CancellationToken));
        Assert.True(reader.IsUnsupported);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("")]
    public void The_file_of_a_stopped_run_opens_with_what_it_has(string points)
    {
        using var whole = LTspiceRawReader.Open(Fixtures.LTspice("stepped.raw"));
        var expected = whole.Plots[0];
        var (header, data) = Unfinished("stepped.raw", points);
        var rowSize = data.Length / expected.PointCount;
        var kept = expected.Steps[1].Start + 7;
        File.WriteAllBytes(_path, [.. header, .. data.AsSpan(0, (kept * rowSize) + 3)]);

        using var opened = LTspiceRawReader.Open(_path);

        AssertSame(expected, opened.Plots[0], kept);
        Assert.Equal([expected.Steps[0].Count, 7], opened.Plots[0].Steps.Select(s => s.Count));
    }

    [Fact]
    public void A_stopped_run_without_data_opens_empty()
    {
        File.WriteAllBytes(_path, Unfinished("tran.raw").Header);
        using var opened = LTspiceRawReader.Open(_path);
        Assert.Equal(0, opened.Plots[0].PointCount);
    }

    [Fact]
    public async Task A_pyramid_continued_from_a_shorter_one_is_the_same_as_a_new_one()
    {
        var random = new Random(3);
        var x = Enumerable.Range(0, 5000).Select(i => (double)i).ToArray();
        var y = x.Select(_ => random.NextDouble()).ToArray();
        var cache = new PyramidCache();
        ResultVector? before = null;
        foreach (var length in new[] { 1, 31, 32, 33, 100, 4000, 4000, 5000 })
        {
            // The last point changes when the next one is known, as in a derivative.
            double[] values = [.. y[..(length - 1)], 5];
            var vector = TestVectors.Real("V", values);
            if (before is not null)
            {
                cache.Grow(new Dictionary<ResultVector, ResultVector> { [before] = vector });
            }

            var source = new TraceSamples(TestVectors.Real("time", x[..length]), vector);
            var grown = await cache.GetAsync(source);
            var built = MinMaxPyramid.Build(source, TestContext.Current.CancellationToken);
            Assert.Equal(built.SizeInBytes, grown.SizeInBytes);
            for (var n = 0; n < 300; n++)
            {
                var a = random.Next(length + 1);
                var b = random.Next(a, length + 1);
                Assert.Equal(built.Query(a, b), grown.Query(a, b));
            }

            before = vector;
        }
    }
}
