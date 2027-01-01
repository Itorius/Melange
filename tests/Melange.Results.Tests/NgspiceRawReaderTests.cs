using System.Globalization;
using System.Numerics;
using System.Text;
using Melange.Results.LTspice;
using Melange.Results.Measurements;
using Melange.Results.Ngspice;

namespace Melange.Results.Tests;

public sealed class NgspiceRawReaderTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}.raw");

    public void Dispose() => File.Delete(_file);

    private static Dataset Open(string name, string? sweep = null) => NgspiceRawReader.Open(Fixtures.Ngspice(name), sweep);

    private Dataset Write(string text, params double[] values)
    {
        using (var stream = File.Create(_file))
        {
            stream.Write(Encoding.ASCII.GetBytes(text));
            foreach (var value in values)
            {
                stream.Write(BitConverter.GetBytes(value));
            }
        }

        return NgspiceRawReader.Open(_file);
    }

    private static string Header(string points, string variables, int count, string plot = "Transient Analysis", string data = "Binary") =>
        $"Title: * t\nDate: now\nPlotname: {plot}\nFlags: real\nNo. Variables: {count}\nNo. Points: {points}\nVariables:\n{variables}{data}:\n";

    [Theory]
    [InlineData("v({0})")] // ngspice 42
    [InlineData("{0}")] // ngspice 43 and later
    public void S_parameters_have_their_usual_names_and_the_noise_figure_a_plot_of_its_own(string form)
    {
        string[] names = ["S_1_1", "S_1_2", "S_2_1", "S_2_2", "Y_1_1", "Z_1_1", "Cy_1_1", "NF", "SOpt", "NFmin", "Rn"];
        var variables = $"\t0\tfrequency\tfrequency\tgrid=3\n\t1\tv(nf)\tvoltage\n{string.Concat(names.Select((n, i) => $"\t{i + 2}\t{string.Format(CultureInfo.InvariantCulture, form, n)}\tnotype\n"))}";
        using var data = Write(Header("1", variables, names.Length + 2, "SP Analysis").Replace("real", "complex", StringComparison.Ordinal),
            [1e6, 0, 9, 9, .. names.SelectMany((_, i) => new double[] { i + 1, -1 })]);

        Assert.Equal(["SP Analysis", "Noise figure"], data.Plots.Select(p => p.Name));
        Assert.All(data.Plots, p => Assert.Equal((AnalysisKind.SParameters, "frequency", true), (p.Kind, p.Scale!.Name, p.IsLogScale)));
        Assert.Equal([("S11", ""), ("S12", ""), ("S21", ""), ("S22", ""), ("Y11", "S"), ("Z11", "Ω"), ("Sopt", "")], data.Plots[0].Vectors.Select(v => (v.Name, v.Unit)));
        Assert.Equal(new Complex(3, -1), data.Plots[0].Find("S21")!.GetComplex(0));
        Assert.Equal([("NF", "dB", 8), ("NFmin", "dB", 10), ("Rn", "Ω", 11)], data.Plots[1].Vectors.Select(v => (v.Name, v.Unit, v[0])));
        Assert.False(data.Plots[1].IsComplex);
        Assert.Equal(2, SParameterVectors.PortCount(data.Plots[0]));
    }

    [Theory]
    [InlineData("v1#Input_impedance", "output_impedance_at_V(out)", "")]
    [InlineData("v1#Input_impedance", "v2#Output_impedance", "S")]
    [InlineData("i1#Input_impedance", "output_impedance_at_V(a,b)", "Ω")]
    [InlineData("i1#Input_impedance", "v2#Output_impedance", "")]
    public void A_transfer_function_has_the_names_and_units_of_what_it_is(string input, string output, string unit)
    {
        using var data = Write(Header("1", $"\t0\tv(Transfer_function)\tvoltage\n\t1\tv({input})\tvoltage\n\t2\tv({output})\tvoltage\n", 3, "Transfer Function"), 0.5, 2000, 500);

        var plot = Assert.Single(data.Plots);
        Assert.Equal(AnalysisKind.TransferFunction, plot.Kind);
        Assert.Null(plot.Scale);
        Assert.Equal([("gain", unit, 0.5), ("Rin", "Ω", 2000), ("Rout", "Ω", 500)], plot.Vectors.Select(v => (v.Name, v.Unit, v[0])));
    }

    [Theory]
    [InlineData("tran.raw")]
    [InlineData("tran-ascii.raw")]
    public void A_transient_charges_the_capacitor_in_a_block(string name)
    {
        using var data = Open(name);
        var plot = Assert.Single(data.Plots);

        Assert.Equal(AnalysisKind.Transient, plot.Kind);
        Assert.Equal((VectorKind.Time, "time"), (plot.Scale!.Kind, plot.Scale.Name));
        Assert.Equal(["V(in)", "V(out)", "I(x1:r1)", "I(v1)"], plot.Vectors.Select(v => v.Name));
        var (voltage, current) = (plot.Find("V(out)")!, plot.Find("I(X1:R1)")!);
        Assert.Equal((VectorKind.Voltage, VectorKind.Current), (voltage.Kind, current.Kind));
        Assert.Equal(1e-3, plot.Scale[plot.PointCount - 1], 1e-12);
        for (var i = 0; i < plot.PointCount; i++)
        {
            // After the ramp of 1 us, which counts as half of it.
            var t = plot.Scale[i];
            if (t > 2e-6)
            {
                var expected = 1 - Math.Exp(-(t - 0.5e-6) / 1e-3);
                Assert.Equal(expected, voltage[i], 1e-3);
                Assert.Equal((1 - expected) / 1e3, current[i], 1e-6);
            }
        }
    }

    [Theory]
    [InlineData("ac.raw")]
    [InlineData("ac-ascii.raw")]
    public void An_AC_analysis_has_complex_values_along_a_logarithmic_axis(string name)
    {
        using var data = Open(name);
        var plot = Assert.Single(data.Plots);

        Assert.True(plot is { Kind: AnalysisKind.Ac, IsComplex: true, IsLogScale: true, PointCount: 31 });
        Assert.Equal(["V(in)", "V(out)", "I(r1)", "I(v1)"], plot.Vectors.Select(v => v.Name));
        for (var i = 0; i < plot.PointCount; i++)
        {
            var expected = 1 / new Complex(1, 2 * Math.PI * plot.Scale![i] * 1e-3);
            Assert.True((expected - plot.Find("V(out)")!.GetComplex(i)).Magnitude < 1e-9);
            Assert.True((((1 - expected) / 1e3) - plot.Find("I(R1)")!.GetComplex(i)).Magnitude < 1e-12);
        }
    }

    [Fact]
    public void A_DC_sweep_is_over_the_source_it_swept()
    {
        using var data = Open("dc.raw", "VCE");
        var plot = Assert.Single(data.Plots);

        Assert.Equal((AnalysisKind.Dc, "VCE", VectorKind.Voltage), (plot.Kind, plot.Scale!.Name, plot.Scale.Kind));
        Assert.Equal([5, 4, 3, 2, 1], plot.Scale.ToArray());

        // Nodes inside the transistor and those Melange added are not part of the circuit.
        Assert.Equal(["I(vce)", "Ib(q1)", "Ic(q1)", "Ie(q1)", "V(b)", "V(c)"], plot.Vectors.Select(v => v.Name).Order(StringComparer.Ordinal));
        for (var i = 0; i < plot.PointCount; i++)
        {
            Assert.Equal(10e-6, plot.Find("Ib(Q1)")![i], 1e-10);
            Assert.Equal(1e-3, plot.Find("Ic(Q1)")![i], 1e-8);
            Assert.Equal(-1.01e-3, plot.Find("Ie(Q1)")![i], 1e-8);
        }

        using var unnamed = Open("dc.raw");
        Assert.Equal("v-sweep", unnamed.Plots[0].Scale!.Name);
    }

    [Fact]
    public void An_operating_point_has_no_axis()
    {
        using var data = Open("op.raw");
        var plot = Assert.Single(data.Plots);

        Assert.Equal(AnalysisKind.OperatingPoint, plot.Kind);
        Assert.Null(plot.Scale);
        Assert.Equal(1, plot.PointCount);
        Assert.Equal(7.5, plot.Find("V(out)")![0], 1e-9);
        Assert.Equal(-2.5e-3, plot.Find("I(V1)")![0], 1e-12);
    }

    [Fact]
    public void A_transfer_function_has_the_gain_and_the_resistances()
    {
        using var data = Open("transfer-function.raw");
        var plot = Assert.Single(data.Plots);

        Assert.Equal(AnalysisKind.TransferFunction, plot.Kind);
        Assert.Null(plot.Scale);
        Assert.Equal([("gain", "", 0.75), ("Rin", "Ω", 4000), ("Rout", "Ω", 750)], plot.Vectors.Select(v => (v.Name, v.Unit, Math.Round(v[0], 6))));
    }

    [Fact]
    public void Noise_has_the_names_and_units_of_LTspice()
    {
        using var data = Open("noise.raw");
        var plot = Assert.Single(data.Plots);

        Assert.True(plot is { Kind: AnalysisKind.Noise, IsLogScale: true });
        Assert.All(["V(onoise)", "V(inoise)", "V(r1)", "V(x1:r1)", "V(q1)", "V(q1.sic)", "V(rb)"], n => Assert.Equal("V/√Hz", plot.Find(n)?.Unit));

        Assert.Null(plot.Find("V(r1.thermal)"));
        Assert.Equal(plot.Find("V(onoise)")![0] / plot.Find("V(inoise)")![0], plot.Find("gain")![0], 1e-9);

        // What the parts add is all there is, each counted once.
        var summary = Assert.Single(NoiseSummary.Measure(plot));
        Assert.Equal(1, summary.Shares.Sum(s => s.Share), 1e-6);
        Assert.Equal(["V(q1)", "V(r1)", "V(rb)", "V(x1:r1)"], summary.Shares.Select(s => s.Vector.Name).Order(StringComparer.Ordinal));

        // Both resistors of 1 kOhm see the same impedance.
        Assert.Equal(plot.Find("V(r1)")![0], plot.Find("V(x1:r1)")![0], 1e-15);
    }

    [Fact]
    public void Noise_at_a_current_source_is_a_current()
    {
        using var data = Open("noise-current.raw");

        Assert.Equal("A/√Hz", data.Plots[0].Find("I(inoise)")?.Unit);
        Assert.Null(data.Plots[0].Find("V(inoise)"));
    }

    [Theory]
    [InlineData("v(out)", "V(out)")]
    [InlineData("out", "V(out)")]
    [InlineData("v(x1.x2.out)", "V(x1:x2:out)")]
    [InlineData("v(q1#base)", null)]
    [InlineData("v(x1.melange_i_r1)", null)]
    [InlineData("i(v1)", "I(v1)")]
    [InlineData("i(v.x1.vmelange_ix_x2__in+)", "Ix(x1:x2:in+)")]
    [InlineData("i(vmelange_ix_x_1__out__1)", "Ix(x_1:out__1)")]
    [InlineData("v1#branch", "I(v1)")]
    [InlineData("l.x1.l1#branch", "I(x1:l1)")]
    [InlineData("i(l.x1.x2.l1)", "I(x1:x2:l1)")]
    [InlineData("i(vmelange_i_r1)", "I(r1)")]
    [InlineData("i(v.x1.vmelange_ic_q_out)", "Ic(x1:q_out)")]
    [InlineData("i(@r1[i])", "I(r1)")]
    [InlineData("i(a1)", null)]
    [InlineData("v(melange_fb1_a1)", null)]
    [InlineData("@m.x1.m1[id]", "Id(x1:m1)")]
    [InlineData("@m1[gm]", "@m1[gm]")]
    public void Names_are_those_of_LTspice(string name, string? expected) => Assert.Equal(expected, NgspiceRawReader.NameOf(name));

    [Theory]
    [InlineData("")]
    [InlineData("0       ")]
    public void The_points_of_a_stopped_run_are_counted(string points)
    {
        using var data = Write(Header(points, "\t0\ttime\ttime\n\t1\tv(a)\tvoltage\n", 2), 0, 1, 1, 2, 2, 3, 0, 0, 5);

        Assert.Equal([0, 1, 2], data.Plots[0].Scale!.ToArray());
        Assert.Equal([1, 2, 3], data.Plots[0].Find("V(a)")!.ToArray());
    }

    [Theory]
    [InlineData("i(l1)", "i(vmelange_i_l1)", 2)]
    [InlineData("i(vmelange_i_l1)", "i(l1)", 1)]
    public void The_current_into_a_part_counts_and_not_that_of_its_inductance_alone(string first, string second, double expected)
    {
        using var data = Write(Header("1", $"\t0\t{first}\tcurrent\n\t1\t{second}\tcurrent\n", 2, "Operating Point", "Values") + "0\t1\n\t2\n\n");

        var vector = Assert.Single(data.Plots[0].Vectors);
        Assert.Equal("I(l1)", vector.Name);
        Assert.Equal(expected, vector[0]);
    }

    [Fact]
    public void A_file_can_have_several_plots()
    {
        var values = Header("1", "\t0\tv(a)\tvoltage\n", 1, "Operating Point", "Values") + "0\t1.5\n\n"
            + Header("2", "\t0\ttime\ttime\n\t1\tv(a)\tvoltage\n", 2, data: "Values") + "0\t0\n\tnan\n\n1\t1\n\t-inf\n\n";
        using var data = Write(values);

        Assert.Equal([AnalysisKind.OperatingPoint, AnalysisKind.Transient], data.Plots.Select(p => p.Kind));
        Assert.Equal(1.5, data.Plots[0].Vectors[0][0]);
        Assert.Equal([double.NaN, double.NegativeInfinity], data.Plots[1].Vectors[0].ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Title: x\n")]
    [InlineData("nonsense\n")]
    [InlineData("Title: * t\nPlotname: Transient Analysis\nFlags: real\nNo. Variables: 2\nNo. Points: 1\nVariables:\n\t0\ttime\ttime\nBinary:\n")]
    [InlineData("Title: * t\nPlotname: Transient Analysis\nFlags: real\nNo. Variables: 1\nNo. Points: 9\nVariables:\n\t0\ttime\ttime\nBinary:\n12345678")]
    [InlineData("Title: * t\nPlotname: Transient Analysis\nFlags: real\nNo. Variables: 1\nNo. Points: 2\nVariables:\n\t0\ttime\ttime\nValues:\n0\t1\n")]
    [InlineData("Title: * t\nPlotname: Transient Analysis\nFlags: real\nNo. Variables: 1\nNo. Points: 1\nVariables:\n\t0\ttime\ttime\nValues:\n0\tx\n")]
    [InlineData("Title: * t\nPlotname: Transient Analysis\nFlags: real\nNo. Variables: 1\nNo. Points: many\nVariables:\n\t0\ttime\ttime\nValues:\n0\t1\n")]
    public void Broken_files_are_refused_with_a_reason(string text) => Assert.Throws<RawFormatException>(() => Write(text));

    [Fact]
    public void Each_reader_knows_its_own_files()
    {
        var folder = Path.GetDirectoryName(Path.GetDirectoryName(Fixtures.Ngspice("tran.raw")))!;
        Assert.All(Directory.GetFiles(Path.Combine(folder, "ngspice"), "*.raw"), f => Assert.Equal((true, false), (NgspiceRawReader.CanRead(f), LTspiceRawReader.CanRead(f))));
        Assert.All(Directory.GetFiles(Path.Combine(folder, "ltspice"), "*.raw"), f => Assert.Equal((false, true), (NgspiceRawReader.CanRead(f), LTspiceRawReader.CanRead(f))));
        Assert.False(NgspiceRawReader.CanRead(Fixtures.Ngspice("tran.cir")));
        Assert.False(NgspiceRawReader.CanRead(Fixtures.Ngspice("nowhere.raw")));
    }

    [Fact]
    public void Values_are_read_when_they_are_asked_for()
    {
        using var data = Open("tran.raw");
        Assert.Equal(0, data.DataReads);
        _ = data.Plots[0].Vectors[0][3];
        Assert.Equal(1, data.DataReads);
    }

    /// <summary>One step as ngspice writes it: a title that says which one, and V(a) = 10 * step + point.</summary>
    private static string Step(int step, int points, string plot = "Transient Analysis", string axis = "time") =>
        $"Title: * t (step {step} of 4)\nPlotname: {plot}\nFlags: real\nNo. Variables: {(axis.Length > 0 ? 2 : 1)}\nNo. Points: {points}\nVariables:\n"
        + (axis.Length > 0 ? $"\t0\t{axis}\t{axis}\n\t1\tv(a)\tvoltage\nValues:\n" : "\t0\tv(a)\tvoltage\nValues:\n")
        + string.Concat(Enumerable.Range(0, points).Select(p => axis.Length > 0 ? $"{p}\t{p}\n\t{(10 * step) + p}\n\n" : $"{p}\t{(10 * step) + p}\n\n"));

    private Dataset OpenSteps(string text)
    {
        File.WriteAllText(_file, text);
        return NgspiceRawReader.Open(_file, null, s => new Dictionary<string, double> { ["r"] = 100 * (s + 1) });
    }

    [Fact]
    public void Steps_after_each_other_are_one_plot()
    {
        using var data = OpenSteps(Step(1, 3) + Step(2, 2) + Step(4, 4));

        Assert.Equal("* t", data.Title);
        var plot = Assert.Single(data.Plots);
        Assert.True(plot.IsStepped);

        // Step 3 failed: it has no points, and step 4 keeps its number.
        Assert.Equal([(0, 0, 3, 100.0), (1, 3, 2, 200), (2, 5, 0, 300), (3, 5, 4, 400)], plot.Steps.Select(s => (s.Index, s.Start, s.Count, s.Parameters["r"])));
        Assert.Equal([0, 1, 2, 0, 1, 0, 1, 2, 3], plot.Scale!.ToArray());
        var a = plot.Find("V(a)")!;
        Assert.Equal([10, 11, 12, 20, 21, 40, 41, 42, 43], a.ToArray());
        Assert.Equal([12, 20, 21, 40], a.ToArray(2, 4));
        Assert.Equal([10, 11, 12, 20, 21, 40, 41, 42, 43], Enumerable.Range(0, a.Length).Select(i => a[i]));
        var complex = new System.Numerics.Complex[3];
        a.ReadComplex(4, complex);
        Assert.Equal([21, 40, 41], complex.Select(c => c.Real));
        Assert.Throws<ArgumentOutOfRangeException>(() => a[9]);
        Assert.Throws<ArgumentOutOfRangeException>(() => a.ToArray(8, 2));
    }

    [Fact]
    public void Steps_of_an_operating_point_are_points_over_the_stepped_value()
    {
        using var data = OpenSteps(Step(1, 1, "Operating Point", "") + Step(2, 1, "Operating Point", "") + Step(4, 1, "Operating Point", ""));

        var plot = Assert.Single(data.Plots);
        Assert.Equal("r", plot.Scale!.Name);
        Assert.Equal([100, 200, 400], plot.Scale.ToArray());
        Assert.Equal([10, 20, 40], plot.Find("V(a)")!.ToArray());
        Assert.Equal([1, 1, 0, 1], plot.Steps.Select(s => s.Count));
    }

    [Fact]
    public void Steps_with_different_signals_do_not_fit_together()
    {
        Assert.Throws<RawFormatException>(() => OpenSteps(Step(1, 2) + Step(2, 2).Replace("v(a)", "v(b)", StringComparison.Ordinal)));
        Assert.Throws<RawFormatException>(() => OpenSteps(Step(1, 2) + Step(1, 2)));
    }
}
