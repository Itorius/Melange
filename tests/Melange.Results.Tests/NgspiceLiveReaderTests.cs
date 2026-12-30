using System.Text;
using Melange.Results.Ngspice;

namespace Melange.Results.Tests;

/// <summary>
/// Following a raw file while ngspice writes it. The files are the fixtures of real runs, written again piece by piece, with the
/// number of points at 0 as ngspice leaves it until a plot is complete.
/// </summary>
public sealed class NgspiceLiveReaderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("melange-live-").FullName;

    private string Raw => StepFile(0);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string StepFile(int step) => Path.Combine(_folder, $"step{step}.raw");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The first plot of a fixture: its header with and without the number of points, its rows, and what follows it.</summary>
    private static (byte[] Unfinished, byte[] Header, byte[] Data, byte[] After) Parts(string fixture)
    {
        var bytes = File.ReadAllBytes(Fixtures.Ngspice(fixture));
        var end = bytes.AsSpan().IndexOf("Binary:\n"u8) + 8;
        var header = Encoding.Latin1.GetString(bytes, 0, end);
        var lines = header.Split('\n');
        int Number(string name) => int.Parse(lines.Single(l => l.StartsWith(name, StringComparison.Ordinal))[name.Length..], System.Globalization.CultureInfo.InvariantCulture);
        var line = lines.Single(l => l.StartsWith("No. Points:", StringComparison.Ordinal));
        var size = Number("No. Points:") * Number("No. Variables:") * (header.Contains("Flags: complex", StringComparison.Ordinal) ? 16 : 8);
        var unfinished = Encoding.Latin1.GetBytes(header.Replace(line, "No. Points: 0".PadRight(line.Length), StringComparison.Ordinal));
        return (unfinished, bytes[..end], bytes[end..(end + size)], bytes[(end + size)..]);
    }

    private static void Append(string path, ReadOnlySpan<byte> bytes)
    {
        using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        file.Write(bytes);
    }

    private static void AssertSame(Plot expected, Plot actual, int points)
    {
        Assert.Equal((expected.Name, expected.Kind, expected.IsComplex, expected.IsLogScale), (actual.Name, actual.Kind, actual.IsComplex, actual.IsLogScale));
        Assert.Equal((points, points), (actual.PointCount, actual.SettledCount));
        Assert.Equal(expected.Vectors.Count, actual.Vectors.Count);
        foreach (var (a, b) in expected.Vectors.Prepend(expected.Scale!).Zip(actual.Vectors.Prepend(actual.Scale!)))
        {
            Assert.Equal((a.Name, a.Kind, a.Unit, a.IsComplex), (b.Name, b.Kind, b.Unit, b.IsComplex));
            Assert.Equal(a.ToArray(0, points), b.ToArray());
            Assert.Equal(a.GetComplex(points - 1), b.GetComplex(points - 1));
        }
    }

    [Theory]
    [InlineData("tran.raw", null, 0)]
    [InlineData("tran.raw", null, 1e-4)]
    [InlineData("ac.raw", null, 0)]
    [InlineData("dc.raw", "VCE", 0)]
    [InlineData("noise.raw", null, 0)]
    public void Every_piece_shows_the_points_so_far_and_all_of_them_are_the_whole_result(string fixture, string? sweep, double savedFrom)
    {
        using var whole = NgspiceRawReader.Open(Fixtures.Ngspice(fixture), sweep, savedFrom: savedFrom);
        var expected = whole.Plots[0];
        var (unfinished, header, data, after) = Parts(fixture);
        var rowSize = data.Length / expected.PointCount;
        var reader = new NgspiceLiveReader(Raw, sweep, savedFrom);

        Assert.False(reader.Poll(Token)); // no file yet
        Append(Raw, unfinished.AsSpan(0, 60));
        Assert.False(reader.Poll(Token)); // half a header
        Append(Raw, unfinished.AsSpan(60, unfinished.Length - 61));
        Assert.False(reader.Poll(Token)); // all of it but the last line break
        Append(Raw, unfinished.AsSpan(unfinished.Length - 1));
        Assert.False(reader.Poll(Token)); // no points
        Assert.Null(reader.Plot);

        // Pieces that end in the middle of a row.
        var piece = (rowSize * 3) + 5;
        var plots = new List<Plot>();
        for (var at = 0; at < data.Length; at += piece)
        {
            Append(Raw, data.AsSpan(at, Math.Min(piece, data.Length - at)));
            if (reader.Poll(Token))
            {
                plots.Add(reader.Plot!);
            }
        }

        // The number of points is filled in, then another plot follows: that is not more of this one.
        File.WriteAllBytes(Raw, [.. header, .. data, .. after, .. after.Length > 0 ? [] : header]);
        if (reader.Poll(Token))
        {
            plots.Add(reader.Plot!);
        }

        Assert.False(reader.Poll(Token));
        Assert.True(reader.IsUpToDate);
        Assert.True(plots.Count > 1);

        // Also those from earlier are still right.
        Assert.All(plots, p => AssertSame(expected, p, p.PointCount));
        Assert.Equal(expected.PointCount, plots[^1].PointCount);
    }

    [Fact]
    public void Space_that_was_not_written_yet_is_not_data()
    {
        using var whole = NgspiceRawReader.Open(Fixtures.Ngspice("tran.raw"));
        var (unfinished, header, data, _) = Parts("tran.raw");
        var rowSize = data.Length / whole.Plots[0].PointCount;
        var reader = new NgspiceLiveReader(Raw);

        File.WriteAllBytes(Raw, [.. unfinished, .. data.AsSpan(0, 10 * rowSize), .. new byte[data.Length - (10 * rowSize)]]);
        Assert.True(reader.Poll(Token));
        AssertSame(whole.Plots[0], reader.Plot!, 10);

        File.WriteAllBytes(Raw, [.. header, .. data]);
        Assert.True(reader.Poll(Token));
        AssertSame(whole.Plots[0], reader.Plot!, whole.Plots[0].PointCount);
    }

    [Theory]
    [InlineData("op.raw")]
    [InlineData("tran-ascii.raw")]
    public void Single_values_and_text_files_are_not_followed(string fixture)
    {
        File.Copy(Fixtures.Ngspice(fixture), Raw);
        var reader = new NgspiceLiveReader(Raw);

        Assert.False(reader.Poll(Token));
        Assert.True(reader.IsUnsupported);
    }

    [Fact]
    public void It_stops_at_the_limit_and_reads_large_pieces_in_several_looks()
    {
        var (unfinished, _, data, _) = Parts("tran.raw");
        using var whole = NgspiceRawReader.Open(Fixtures.Ngspice("tran.raw"));
        var rowSize = data.Length / whole.Plots[0].PointCount;
        File.WriteAllBytes(Raw, [.. unfinished, .. data]);
        var reader = new NgspiceLiveReader(Raw, maxBytes: 12 * rowSize, maxNewBytes: 5 * rowSize);

        Assert.True(reader.Poll(Token));
        Assert.Equal((5, false, false), (reader.Plot!.PointCount, reader.IsUpToDate, reader.IsFull));
        Assert.True(reader.Poll(Token));
        Assert.True(reader.Poll(Token));
        Assert.Equal((12, true), (reader.Plot!.PointCount, reader.IsFull));
        Assert.False(reader.Poll(Token));
    }

    /// <summary>Writes the points of a step: V(a) = 100 * step + point.</summary>
    private void Write(int step, int points, bool isDone = false)
    {
        var header = $"Title: * t (step {step + 1} of 4)\nDate: x\nPlotname: Transient Analysis\nFlags: real\nNo. Variables: 2\nNo. Points: {(isDone ? points : 0),-8}\nVariables:\n\t0\ttime\ttime\n\t1\tv(a)\tvoltage\nBinary:\n";
        File.WriteAllBytes(StepFile(step), [.. Encoding.ASCII.GetBytes(header), .. Enumerable.Range(0, points).SelectMany(p => BitConverter.GetBytes((double)p).Concat(BitConverter.GetBytes((100.0 * step) + p)))]);
    }

    private static double[] Values(params (int Step, int Points)[] steps) => [.. steps.SelectMany(s => Enumerable.Range(0, s.Points).Select(p => (100.0 * s.Step) + p))];

    [Fact]
    public void Steps_that_run_at_the_same_time_make_one_plot()
    {
        var live = new NgspiceLiveSteps(StepFile, s => new Dictionary<string, double> { ["R"] = 10 * s });
        Assert.False(live.Poll(Token));

        // The second one is faster than the first.
        live.Start(0);
        live.Start(1);
        Write(0, 3);
        Write(1, 5);
        Assert.True(live.Poll(Token));
        var first = live.Plot!;
        Assert.Equal(Values((0, 3), (1, 5)), first.Find("v(a)")!.ToArray());
        Assert.Equal([(0, 0, 3), (1, 3, 5)], first.Steps.Select(s => (s.Index, s.Start, s.Count)));
        Assert.Equal([0, 10], first.Steps.Select(s => s.Parameters["R"]));
        Assert.Equal(3, first.SettledCount);
        Assert.Equal([0, 1], live.Unfinished.Select(s => s.Step));

        // It ends, and the fourth begins to write before the third.
        Write(1, 6, isDone: true);
        live.End(1);
        live.Start(2);
        live.Start(3);
        Write(3, 2);
        Write(0, 4);
        Assert.True(live.Poll(Token));
        Assert.Equal(Values((0, 4), (1, 6), (3, 2)), live.Plot!.Find("v(a)")!.ToArray());
        Assert.Equal([(0, 0, 4), (1, 4, 6), (2, 10, 0), (3, 10, 2)], live.Plot.Steps.Select(s => (s.Index, s.Start, s.Count)));
        Assert.Equal(4, live.Plot.SettledCount);
        Assert.Equal([0, 3], live.Unfinished.Select(s => s.Step));

        // Once the first is done too, the second's points stay where they are.
        Write(0, 5, isDone: true);
        live.End(0);
        Assert.True(live.Poll(Token));
        Assert.Equal(11, live.Plot!.SettledCount);

        // The third fails without a result.
        live.End(2);
        Write(3, 4, isDone: true);
        live.End(3);
        Assert.True(live.Poll(Token));
        Assert.Equal(Values((0, 5), (1, 6), (3, 4)), live.Plot!.Find("v(a)")!.ToArray());
        Assert.Equal((15, 15), (live.Plot.PointCount, live.Plot.SettledCount));
        Assert.Empty(live.Unfinished);
        Assert.False(live.Poll(Token));

        // The first plot is as it was.
        Assert.Equal(Values((0, 3), (1, 5)), first.Find("v(a)")!.ToArray());
    }

    [Fact]
    public void The_limit_is_for_all_steps_together()
    {
        var live = new NgspiceLiveSteps(StepFile, _ => new Dictionary<string, double>(), maxBytes: 10 * 16);
        live.Start(0);
        live.Start(1);
        Write(0, 6);
        Write(1, 6);

        Assert.True(live.Poll(Token));
        Assert.True(live.IsFull);
        Assert.False(live.Poll(Token));
    }
}
