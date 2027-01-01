using System.Text;
using Melange.Results.LTspice;

namespace Melange.Results.Tests;

/// <summary>Fixtures from LTspice 26.2.1 (tests/fixtures/ltspice). Expected values come from circuit theory and LTspice's own .meas results.</summary>
public class LTspiceRawReaderTests
{
    private const double R = 1e3;
    private const double C = 100e-9;

    [Fact]
    public void Transient_header_and_values()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));

        var plot = Assert.Single(data.Plots);
        Assert.Equal(AnalysisKind.Transient, plot.Kind);
        Assert.False(plot.IsComplex);
        Assert.False(plot.IsStepped);
        Assert.Equal("time", plot.Scale!.Name);
        Assert.Equal(VectorKind.Time, plot.Scale.Kind);
        Assert.Equal(["V(in)", "V(out)", "I(C1)", "I(R1)", "I(V1)"], plot.Vectors.Select(v => v.Name));
        Assert.Equal(36, plot.PointCount);
        Assert.Equal("V", plot.Find("v(out)")!.Unit);
        Assert.Equal(VectorKind.Current, plot.Find("I(R1)")!.Kind);

        var time = plot.Scale.ToArray();
        Assert.Equal(0, time[0]);
        Assert.Equal(500e-6, time[^1], 1e-12);
        Assert.All(time.Zip(time.Skip(1)), p => Assert.True(p.Second > p.First));

        // The input pulse rises to 1 V; V(out) follows 1 - exp(-t/RC) within the run's numerical
        // error (50 us max step), and its peak matches LTspice's own .meas (0.99386 in meas.log).
        var vout = plot.Find("V(out)")!;
        var vin = plot.Find("V(in)")!;
        Assert.Equal(1.0, vin[vin.Length - 1], 6);
        Assert.Equal(0.99386292696, vout[vout.Length - 1], 6);
        for (var i = 5; i < time.Length; i++)
        {
            Assert.True(Math.Abs((1 - Math.Exp(-time[i] / (R * C))) - vout[i]) < 0.01, $"V(out) at {time[i]} s is {vout[i]}");
        }
    }

    [Fact]
    public void What_Melange_adds_for_parasitics_and_function_blocks_is_left_out()
    {
        string[] names = ["V(out)", "V(melange_lser_r1)", "V(x1:melange_lser_r1)", "I(Lmelange_lser_R1)", "I(x1:Cmelange_cpar_r1)", "I(R1)", "V(melange_out)", "V(melange_fb1_a1)", "I(Bmelange_fb_A1)", "I(x1:Gmelange_fb1x2_a1)", "I(Rmelange_fbr1_A1)", "V(melange_lgc_a1)", "I(Vmelange_lgc_A1)", "I1(Amelange_lg_a1)", "I7(x1:Amelange_lg_a1)"];
        var path = Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}.raw");
        try
        {
            File.WriteAllText(path, $"Title: * t\nPlotname: Operating Point\nFlags: real\nNo. Variables: {names.Length}\nNo. Points: 1\nVariables:\n"
                + string.Concat(names.Select((n, i) => $"\t{i}\t{n}\t{(n[0] == 'V' ? "voltage" : "device_current")}\n"))
                + "Values:\n0" + string.Concat(names.Select((_, i) => $"\t{i}\n")));

            using var data = LTspiceRawReader.Open(path);

            Assert.Equal([("V(out)", 0), ("I(R1)", 5), ("V(melange_out)", 6)], data.Plots[0].Vectors.Select(v => (v.Name, v[0])));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Ac_values_are_complex_and_follow_the_RC_response()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("ac.raw"));

        var plot = Assert.Single(data.Plots);
        Assert.Equal(AnalysisKind.Ac, plot.Kind);
        Assert.True(plot.IsComplex);
        Assert.Equal(VectorKind.Frequency, plot.Scale!.Kind);
        Assert.Equal(21, plot.PointCount); // 10 Hz to 100 kHz, 5 per decade
        Assert.Equal(10, plot.Scale[0], 9);
        Assert.Equal(100e3, plot.Scale[^1] is var f ? f : 0, 6);

        var vout = plot.Find("V(out)")!;
        Assert.True(vout.IsComplex);
        for (var i = 0; i < plot.PointCount; i++)
        {
            var w = 2 * Math.PI * plot.Scale[i] * R * C;
            var expected = 1 / Math.Sqrt(1 + (w * w));
            Assert.Equal(expected, vout.GetComplex(i).Magnitude, 9);
            Assert.Equal(-Math.Atan(w), vout.GetComplex(i).Phase, 9);
        }
    }

    [Fact]
    public void Dc_sweep_is_a_divider()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("dc.raw"));

        var plot = Assert.Single(data.Plots);
        Assert.Equal(AnalysisKind.Dc, plot.Kind);
        Assert.Equal("V1", plot.Scale!.Name);
        Assert.Equal([0.0, 2, 4, 6, 8, 10], plot.Scale.ToArray());
        var vout = plot.Find("V(out)")!;
        for (var i = 0; i < plot.PointCount; i++)
        {
            Assert.Equal(plot.Scale[i] * 2 / 3, vout[i], 5);
        }
    }

    [Fact]
    public void Operating_point_has_no_scale()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("op.raw"));

        var plot = Assert.Single(data.Plots);
        Assert.Equal(AnalysisKind.OperatingPoint, plot.Kind);
        Assert.Null(plot.Scale);
        Assert.Equal(1, plot.PointCount);
        Assert.Equal(10, plot.Find("V(in)")![0], 9);
        Assert.Equal(20.0 / 3, plot.Find("V(out)")![0], 5);
        Assert.Equal(10 / 3000.0, plot.Find("I(R1)")![0], 8);
    }

    [Fact]
    public void Stepped_run_is_split_at_each_restart_and_labelled_from_the_log()
    {
        using var raw = LTspiceRawReader.Open(Fixtures.LTspice("stepped.raw"));
        var log = LTspiceLogReader.Read(Fixtures.LTspice("stepped.log"));
        using var data = LTspiceLogReader.WithStepParameters(raw, log);

        var plot = Assert.Single(data.Plots);
        Assert.True(plot.IsStepped);
        Assert.Equal([0, 30, 60], plot.Steps.Select(s => s.Start));
        Assert.Equal([30, 30, 30], plot.Steps.Select(s => s.Count));
        Assert.Equal([1000.0, 2000, 4000], plot.Steps.Select(s => s.Parameters["R"]));

        // Each step's peak V(out) matches LTspice's own measurement table.
        var vout = plot.Find("V(out)")!;
        var peaks = plot.Steps.Select(s => vout.ToArray(s.Start, s.Count).Max()).ToList();
        Assert.Equal(log.Measurements.Where(m => m.Name == "vmax").Select(m => m.Value!.Value), peaks, (a, b) => Math.Abs(a - b) < 1e-6);

        // The dataset carries the measurements, with steps counted from 0 like the plot's.
        Assert.Equal([0, 1, 2], data.Measurements.Select(m => m.Step!.Value));
        Assert.Equal(peaks, data.Measurements.Select(m => m.Value!.Value), (a, b) => Math.Abs(a - b) < 1e-6);
    }

    [Fact]
    public void Ascii_raw_matches_binary()
    {
        using var ascii = LTspiceRawReader.Open(Fixtures.LTspice("tran-ascii.raw"));
        using var binary = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));

        var a = Assert.Single(ascii.Plots);
        var b = Assert.Single(binary.Plots);
        Assert.Equal(b.Vectors.Select(v => v.Name), a.Vectors.Select(v => v.Name));
        Assert.Equal(b.Scale!.ToArray(), a.Scale!.ToArray(), (x, y) => Math.Abs(x - y) <= 1e-15 + (1e-12 * Math.Abs(x)));
        Assert.Equal(b.Find("V(out)")!.ToArray(), a.Find("V(out)")!.ToArray(), (x, y) => Math.Abs(x - y) <= 1e-6 * Math.Max(1, Math.Abs(x)));
    }

    [Fact]
    public void Fastaccess_columns_match_the_row_layout()
    {
        // tran-fast.raw is tran.raw converted with LTspice -FastAccess.
        using var fast = LTspiceRawReader.Open(Fixtures.LTspice("tran-fast.raw"));
        using var rows = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));

        Assert.Equal(rows.Plots[0].Scale!.ToArray(), fast.Plots[0].Scale!.ToArray());
        foreach (var vector in rows.Plots[0].Vectors)
        {
            Assert.Equal(vector.ToArray(), fast.Plots[0].Find(vector.Name)!.ToArray());
        }
    }

    [Fact]
    public void Transfer_function_has_no_scale()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tf.raw"));

        var plot = Assert.Single(data.Plots);
        Assert.Equal(AnalysisKind.TransferFunction, plot.Kind);
        Assert.Null(plot.Scale);
        Assert.Equal(["gain", "Rin", "Rout"], plot.Vectors.Select(v => v.Name));
        Assert.Equal(["", "Ω", "Ω"], plot.Vectors.Select(v => v.Unit));
        Assert.Equal(2.0 / 3, plot.Find("gain")![0], 9); // 2k / (1k + 2k)
        Assert.Equal(3000, plot.Find("Rin")![0], 3);
        Assert.Equal(2000.0 / 3, plot.Find("Rout")![0], 3);
    }

    [Fact]
    public void Stepped_operating_point_has_one_step_per_point()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("stepped-op.raw"));

        var plot = Assert.Single(data.Plots);
        Assert.True(plot.IsStepped);
        Assert.Equal("r", plot.Scale!.Name);
        Assert.Equal([1000.0, 2000, 4000], plot.Steps.Select(s => s.Parameters["R"]));
        var vout = plot.Find("V(out)")!;
        Assert.Equal([10 * 2 / 3.0, 10 * 2 / 4.0, 10 * 2 / 6.0], vout.ToArray(), (a, b) => Math.Abs(a - b) < 1e-5);
    }

    [Theory]
    [InlineData("id\tcurrent", "id")]
    [InlineData("v1\tvoltage", "v1")]
    public void A_stepped_source_is_what_the_steps_are_over(string column, string name)
    {
        // For a source, LTspice gives the first column its type and not "param".
        var file = File.ReadAllBytes(Fixtures.LTspice("stepped-op.raw"));
        var (old, changed) = (Encoding.Unicode.GetBytes("\t0\tr\tparam\n"), Encoding.Unicode.GetBytes($"\t0\t{column}\n"));
        var at = file.AsSpan().IndexOf(old);
        Assert.True(at > 0);
        var path = Path.Combine(Path.GetTempPath(), $"melange-source-{Guid.NewGuid():N}.raw");
        File.WriteAllBytes(path, [.. file[..at], .. changed, .. file[(at + old.Length)..]]);
        try
        {
            using var data = LTspiceRawReader.Open(path);
            var plot = Assert.Single(data.Plots);
            Assert.Equal([1000.0, 2000, 4000], plot.Steps.Select(s => s.Parameters[name]));
            Assert.DoesNotContain(plot.Vectors, v => v.Name == name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Open_dataset_does_not_lock_the_file_against_rewriting()
    {
        var path = Path.Combine(Path.GetTempPath(), $"melange-share-{Guid.NewGuid():N}.raw");
        File.Copy(Fixtures.LTspice("tran.raw"), path);
        try
        {
            using var data = LTspiceRawReader.Open(path);
            _ = data.Plots[0].Find("V(out)")![0];

            using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            Assert.True(writer.CanWrite);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Utf16_header_with_BOM_and_non_BMP_title_is_read()
    {
        var path = Path.Combine(Path.GetTempPath(), $"melange-bom-{Guid.NewGuid():N}.raw");
        try
        {
            var header = "Title: rc \U0001F39B\nPlotname: Operating Point\nFlags: real\nNo. Variables: 1\nNo. Points: 1\nVariables:\n\t0\tV(a)\tvoltage\nBinary:\n";
            using (var file = File.Create(path))
            using (var writer = new BinaryWriter(file))
            {
                writer.Write(System.Text.Encoding.Unicode.GetPreamble());
                writer.Write(System.Text.Encoding.Unicode.GetBytes(header));
                writer.Write(1.5);
            }

            using var data = LTspiceRawReader.Open(path);

            Assert.Equal("rc \U0001F39B", data.Title);
            Assert.Equal(1.5, data.Plots[0].Find("V(a)")![0]);
            Assert.True(LTspiceRawReader.CanRead(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ToArray_checks_its_range()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var vector = data.Plots[0].Vectors[0];

        Assert.Throws<ArgumentOutOfRangeException>(() => vector.ToArray(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => vector.ToArray(30, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => vector.ToArray(int.MaxValue, 1));
    }

    [Fact]
    public void CanRead_is_false_for_unreadable_paths()
    {
        Assert.False(LTspiceRawReader.CanRead("no|such?file.raw"));
        Assert.False(LTspiceRawReader.CanRead(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
    }

    [Fact]
    public void Opening_reads_only_the_header()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        Assert.Equal(0, data.DataReads);

        _ = data.Plots[0].Find("V(out)")![3];
        Assert.Equal(1, data.DataReads);
    }

    [Fact]
    public void Large_file_opens_without_reading_its_data()
    {
        // 2M points of a synthetic file: the header plus ~56 MB of rows that are never touched.
        var path = Path.Combine(Path.GetTempPath(), $"melange-large-{Guid.NewGuid():N}.raw");
        try
        {
            const int points = 2_000_000;
            var header = "Title: large\nDate: x\nPlotname: Transient Analysis\nFlags: real forward\nNo. Variables: 2\n" +
                         $"No. Points: {points}\nOffset: 0\nCommand: test\nVariables:\n\t0\ttime\ttime\n\t1\tV(a)\tvoltage\nBinary:\n";
            using (var file = File.Create(path))
            {
                file.Write(System.Text.Encoding.Unicode.GetBytes(header));
                file.SetLength(file.Length + (points * 12L));
            }

            using var data = LTspiceRawReader.Open(path);

            Assert.Equal(points, data.Plots[0].PointCount);
            Assert.Equal(0, data.DataReads);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Negative_time_marker_reads_as_positive()
    {
        var path = Path.Combine(Path.GetTempPath(), $"melange-sign-{Guid.NewGuid():N}.raw");
        try
        {
            var header = "Title: t\nPlotname: Transient Analysis\nFlags: real forward\nNo. Variables: 2\nNo. Points: 2\nVariables:\n\t0\ttime\ttime\n\t1\tV(a)\tvoltage\nBinary:\n";
            using (var file = File.Create(path))
            using (var writer = new BinaryWriter(file))
            {
                writer.Write(System.Text.Encoding.Unicode.GetBytes(header));
                writer.Write(0.0);
                writer.Write(1f);
                writer.Write(-1e-6); // sign bit set as a marker
                writer.Write(2f);
            }

            using var data = LTspiceRawReader.Open(path);

            Assert.Equal([0.0, 1e-6], data.Plots[0].Scale!.ToArray());
            Assert.Equal(2, data.Plots[0].Find("V(a)")![1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("Title: x\nNo. Variables: 2\nNo. Points: 1\nVariables:\n\t0\ttime\ttime\nBinary:\n")]
    [InlineData("Title: x\nNo. Variables: 1\nNo. Points: 5\nVariables:\n\t0\ttime\ttime\nBinary:\n")]
    [InlineData("Title: x\nNo. Points: 1\n")]
    public void Malformed_files_throw_a_format_exception(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"melange-bad-{Guid.NewGuid():N}.raw");
        try
        {
            File.WriteAllBytes(path, System.Text.Encoding.Unicode.GetBytes(text));
            Assert.Throws<RawFormatException>(() => LTspiceRawReader.Open(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CanRead_recognises_raw_files()
    {
        Assert.True(LTspiceRawReader.CanRead(Fixtures.LTspice("tran.raw")));
        Assert.True(LTspiceRawReader.CanRead(Fixtures.LTspice("tran-ascii.raw")));
        Assert.False(LTspiceRawReader.CanRead(Fixtures.LTspice("tran.net")));
    }
}
