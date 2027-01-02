using System.Numerics;
using System.Text;
using Melange.Core.Diagnostics;
using Melange.Results.Decimation;
using Melange.Results.Digital;
using Melange.Results.Expressions;
using Melange.Results.Measurements;
using Melange.Results.Ngspice;
using static Melange.Results.Digital.LogicState;

namespace Melange.Results.Tests;

/// <summary>Digital signals: reading them from VCD files, and using them with the vectors of a plot.</summary>
public sealed class DigitalTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}.vcd");

    public void Dispose() => File.Delete(_file);

    private static IReadOnlyList<VcdSection> Read(string text) => VcdReader.Read(new MemoryStream(Encoding.ASCII.GetBytes(text)), "x.vcd");

    private static LogicWave Wave(params (double, LogicState)[] changes)
    {
        var wave = new LogicWave.Builder();
        foreach (var (time, state) in changes)
        {
            wave.Add(time, state);
        }

        return wave.Build();
    }

    private static (double, LogicState)[] Changes(LogicWave wave) => [.. Enumerable.Range(0, wave.Count).Select(i => (wave.Times[i], wave.States[i]))];

    private static ResultVector Of(string name, VectorKind kind, params double[] values) => new(name, kind, new CountingStorage([.. values.Select(v => new Complex(v, 0))], false));

    private static StepRange Step(int index, int start, int count) => new(index, start, count, new Dictionary<string, double>());

    /// <summary>A voltage at 0, 1, 2, 3 and 4 s, and a clock between those points.</summary>
    private static Plot Mixed(params (double, LogicState)[] changes) =>
        new("tran", AnalysisKind.Transient, Of("time", VectorKind.Time, 0, 1, 2, 3, 4), [Of("V(a)", VectorKind.Voltage, 0, 10, 20, 30, 40)], [Step(0, 0, 5)], false)
        {
            Digital = [new DigitalSignal("clk", 3.3, [Wave(changes)])],
        };

    /// <summary>A file with two nets, whose changes are these.</summary>
    private string Vcd(string text, string scale = "1 s")
    {
        File.WriteAllText(_file, $"$timescale {scale} $end\n$var wire 1 ! a $end\n$var wire 1 \" x1.b $end\n$enddefinitions $end\n{text}");
        return _file;
    }

    private static readonly NgspiceDigitalNet[] Nets = [new("a", "A", 5), new("x1:b", "x1.b", 3.3), new("gone", "gone", 5)];

    /// <summary>The clock is high for 50 ns from 100 ns on, the enable from 220 ns to 421 ns, and the flip-flop never had a state.</summary>
    [Theory]
    [InlineData("digital-42.vcd")]
    [InlineData("digital-47.vcd")]
    public void The_signals_of_ngspice_are_read_with_their_states(string file)
    {
        using var data = NgspiceRawReader.Open(Fixtures.Ngspice("digital.raw"));
        var plot = NgspiceDigital.Add(data.Plots[0], Fixtures.Ngspice(file), [new("c", "melange_d_c", 5), new("q", "melange_d_q", 5), new("bus", "melange_d_bus", 3.3)]);

        Assert.Equal(["D(c)", "D(q)", "D(bus)"], plot.Digital.Select(d => d.Name));
        var clock = Changes(plot.Digital[0].Runs[0]);
        Assert.Equal([Low, High, Low, High, Low, High, Low, High, Low], clock.Select(c => c.Item2));
        Assert.Equal([0, 100, 150, 200, 250, 300, 350, 400, 450], clock.Select(c => Math.Floor(c.Item1 * 1e9)));
        Assert.Equal([(0, Unknown)], Changes(plot.Digital[1].Runs[0]));
        var bus = Changes(plot.Digital[2].Runs[0]);
        Assert.Equal([HighImpedance, Unknown, HighImpedance], bus.Select(c => c.Item2));
        Assert.Equal([0, 221, 422], bus.Select(c => Math.Floor(c.Item1 * 1e9)));
        Assert.Same(data.Plots[0].Vectors, plot.Vectors);
    }

    [Theory]
    [InlineData("1 ps", 7e-12)]
    [InlineData("10ps", 7e-11)]
    [InlineData("100 fs", 7e-13)]
    [InlineData("1 us", 7e-6)]
    [InlineData("1 s", 7)]
    public void Times_are_in_the_scale_of_the_file(string scale, double at)
    {
        var section = Assert.Single(VcdReader.Read(Vcd("#0\n0!\n#7\n1!\n", scale)));

        Assert.Equal(at, section.Signals["a"][1].Time, at * 1e-9);
    }

    [Fact]
    public void Numbers_and_wider_signals_are_passed_over()
    {
        var section = Assert.Single(Read("$timescale 1 s $end $var real 64 r real $end $var wire 8 w bus $end $var wire 1 ! a $end $enddefinitions $end #0 r1.5 r b0101 w 1! #1 0!"));

        Assert.Equal([(0, High), (1, Low)], Assert.Single(section.Signals).Value);
    }

    [Theory]
    [InlineData("$timescale 1 s $end\n$var wire 1 ! a", "cut short")]
    [InlineData("$timescale 1 parsec $end", "time scale")]
    [InlineData("$enddefinitions $end\n#1e9\n", "not a time")]
    [InlineData("nonsense", "not part")]
    public void What_is_no_VCD_file_is_refused(string text, string reason) =>
        Assert.Contains(reason, Assert.Throws<RawFormatException>(() => Read(text)).Message, StringComparison.Ordinal);

    [Fact]
    public void A_long_file_is_read_across_its_buffers()
    {
        var text = new StringBuilder("$timescale 1 ns $end\n$var wire 1 ! a $end\n$enddefinitions $end\n");
        for (var i = 0; i < 40000; i++)
        {
            text.Append('#').Append(i * 7).Append('\n').Append(i % 2).Append("!\n");
        }

        var changes = Assert.Single(Read(text.ToString())).Signals["a"];

        Assert.Equal(40000, changes.Count);
        Assert.True(changes.Index().All(c => c.Item.State == (c.Index % 2 == 0 ? Low : High) && Math.Abs(c.Item.Time - (c.Index * 7e-9)) < 1e-15));
    }

    [Fact]
    public void A_wave_has_only_real_changes_and_the_last_of_those_at_one_time()
    {
        var wave = Wave((0, Low), (1, Low), (2, High), (2, Low), (3, High), (4, Unknown), (4, HighImpedance));

        Assert.Equal([(0, Low), (3, High), (4, HighImpedance)], Changes(wave));
        Assert.Equal([Low, Low, High, High, HighImpedance], new[] { -1, 2.9, 3, 3.9, 9 }.Select(t => wave.At(t)));
        Assert.Null(LogicWave.Empty.At(0));
    }

    [Fact]
    public void Steps_have_signals_of_their_own_and_the_nets_of_one_run_can_be_in_two_files()
    {
        var first = File.ReadAllText(Vcd("#0\n0!\n1\"\n#1\n1!\n"));
        const string Second = "$timescale 1 s $end\n$var wire 1 ! a $end\n$enddefinitions $end\n#0\n1!\n";
        const string Rest = "$timescale 1 s $end\n$var wire 1 ! x1.b $end\n$enddefinitions $end\n#0\nz!\n";
        File.WriteAllText(_file, NgspiceDigital.HeaderOf(0) + first + NgspiceDigital.HeaderOf(2) + Second + Rest);
        var plot = new Plot("tran", AnalysisKind.Transient, Of("time", VectorKind.Time, 0, 2, 0, 2), [], [Step(0, 0, 2), Step(1, 2, 0), Step(2, 2, 2)], false);

        var digital = NgspiceDigital.Add(plot, _file, Nets).Digital;

        Assert.Equal(["a", "x1:b"], digital.Select(d => d.Net));
        Assert.Equal([2, 0, 1], digital[0].Runs.Select(r => r.Count));
        Assert.Equal([High, null, HighImpedance], digital[1].Runs.Select(r => r.At(0)));
    }

    [Theory]
    [InlineData(new double[] { 0, 1, 2, 3, 4 }, "#0\n0!\n#2\n1!\n#3\n0!\n", new double[] { 0, 0, 1, 0, 0 })]
    [InlineData(new double[] { 4, 3, 2, 1, 0 }, "#4\n0!\n#2\n1!\n#1\n0!\n", new double[] { 0, 0, 1, 0, 0 })]
    public void A_sweep_changes_at_its_points_in_both_directions(double[] axis, string changes, double[] expected)
    {
        var plot = new Plot("dc", AnalysisKind.Dc, Of("v1", VectorKind.Voltage, axis), [], [Step(0, 0, 5)], false);

        Assert.Equal(expected, NgspiceDigital.Add(plot, Vcd(changes), Nets).Find("D(a)")!.ToArray());
    }

    [Fact]
    public void A_transient_that_is_saved_from_a_time_on_starts_at_0()
    {
        var plot = new Plot("tran", AnalysisKind.Transient, Of("time", VectorKind.Time, 0, 5), [], [Step(0, 0, 2)], false);

        Assert.Equal([(0, High), (2, Low)], Changes(NgspiceDigital.Add(plot, Vcd("#10\n1!\n#12\n0!\n"), Nets, savedFrom: 10).Digital[0].Runs[0]));
    }

    [Fact]
    public void A_plot_has_a_net_as_a_state_and_as_a_voltage()
    {
        var plot = Mixed((0, Low), (1.5, High), (2.5, Unknown), (3.5, HighImpedance));

        Assert.Equal([0, 0, 1, double.NaN, double.NaN], plot.Find("d(CLK)")!.ToArray());
        Assert.Equal([0, 0, 3.3, double.NaN, double.NaN], plot.Find("V(clk)")!.ToArray());
        Assert.Equal([0, 1], plot.Find("D(clk)")!.ToArray(1, 2));
        Assert.Equal((VectorKind.Digital, VectorKind.Voltage), (plot.Find("D(clk)")!.Kind, plot.Find("V(clk)")!.Kind));
        Assert.Null(plot.Find("D(a)"));
        Assert.Same(plot.Find("D(clk)"), plot.Find("D(clk)"));
    }

    [Fact]
    public void Formulas_take_digital_signals_and_still_have_derivatives()
    {
        var plot = Mixed((0, Low), (1.5, High));

        Assert.Equal([0, 0, 20, 30, 40], Parse("V(a)*D(clk)"));
        Assert.Equal([1, 1, 0, 0, 0], Parse("1-D(clk)"));
        Assert.Equal([0, 0, 3.3, 3.3, 3.3], Parse("V(clk)"));
        Assert.Equal([10, 10, 10, 10, 10], Parse("D(V(a))"));

        double[] Parse(string text)
        {
            Assert.True(TraceExpression.TryParse(text, plot, out var expression, out var problem), problem?.Message);
            return expression!.Vector.ToArray();
        }
    }

    [Fact]
    public void Measuring_uses_the_changes_and_not_the_points_of_the_plot()
    {
        // High for 0.75 s of 4 s, between two points.
        var plot = Mixed((0, Low), (1.125, High), (1.875, Low));
        var curve = DigitalCurve.Of(plot, plot.Find("D(clk)")!)!;

        var stats = SignalStatistics.Measure(new TraceSamples(curve.Scale, curve.Values), curve.Steps[0])!;

        Assert.Equal((0, 1, 0.75 / 4), (stats.Min, stats.Max, stats.Average));
        Assert.Null(DigitalCurve.Of(plot, plot.Find("V(a)")!));
    }

    [Fact]
    public void An_unknown_state_is_no_part_of_an_average()
    {
        var plot = Mixed((0, Low), (1, High), (2, Unknown));
        var curve = DigitalCurve.Of(plot, plot.Find("V(clk)")!)!;

        Assert.Equal(3.3 / 2, SignalStatistics.Measure(new TraceSamples(curve.Scale, curve.Values), curve.Steps[0])!.Average, 1e-12);
    }

    [Fact]
    public void A_CSV_file_has_a_row_for_each_change_with_the_states()
    {
        var plot = Mixed((0, Low), (1.5, High), (2, Unknown), (2.25, HighImpedance));
        using var output = new MemoryStream();

        CsvExport.WriteCurves(output, plot.Scale!, [new("V(a)", plot.Find("V(a)")!), new("D(clk)", plot.Find("D(clk)")!)], plot.Steps, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("time (s),V(a) (V),D(clk)\r\n0,0,0\r\n1,10,0\r\n1.5,15,1\r\n2,20,x\r\n2.25,22.5,z\r\n3,30,z\r\n4,40,z\r\n", Encoding.UTF8.GetString(output.ToArray()).TrimStart('\uFEFF'));
    }

    private static readonly LogicState[] Mixture = [High, Low, HighImpedance, HighImpedance, HighImpedance, HighImpedance, Low, Unknown, Low, Low];

    [Theory]
    [InlineData(BusFormat.Hexadecimal, "2F", "2zx")]
    [InlineData(BusFormat.Decimal, "47", "x")]
    [InlineData(BusFormat.Binary, "101111", "10zzzz0x00")]
    public void A_bus_is_a_number_and_its_undefined_digits_show(BusFormat format, string defined, string undefined)
    {
        Assert.Equal(defined, format.Write([High, Low, High, High, High, High]));
        Assert.Equal(undefined, format.Write(Mixture));
        Assert.Equal(format == BusFormat.Binary ? "zz" : "z", format.Write([HighImpedance, HighImpedance]));
    }

    [Fact]
    public void A_bus_changes_when_one_of_its_signals_does()
    {
        var bus = new BusWave([Wave((0, Low), (2, High)), Wave((0, Low), (1, High), (2, Low), (3, Unknown))], BusFormat.Decimal);

        Assert.Equal([0, 1, 2, 3], bus.Times.ToArray());
        Assert.Equal(["0", "1", "2", "x"], Enumerable.Range(0, bus.Count).Select(bus.TextAt));
        Assert.Equal((0, 1, 3), (bus.IndexAt(-1), bus.IndexAt(1.5), bus.IndexAt(9)));
        Assert.Equal(0, new BusWave([Wave((0, Low)), LogicWave.Empty], BusFormat.Binary).Count);
    }

    [Fact]
    public void A_voltage_is_a_signal_that_changes_where_it_crosses_the_threshold()
    {
        var plot = Mixed((0, Low), (1.5, High));

        Assert.Equal([(0, Low), (2.5, High)], Changes(Lane(plot, "logic(V(a), 25)").Bits[0]));
        Assert.Equal([(0, High), (1.5, Low)], Changes(Lane(plot, "logic(-V(a), -15)").Bits[0]));
        Assert.Equal([(0, High), (4, Unknown)], Changes(Lane(plot, "logic(0*V(a)/(V(a)-40), 0)").Bits[0]));

        // Of a digital net the changes are known, and do not have to be looked for between the points.
        Assert.Equal([(0, Low), (1.5, High)], Changes(Lane(plot, "logic(V(clk), 1)").Bits[0]));
    }

    [Fact]
    public void A_sweep_that_goes_down_gives_a_signal_that_goes_up()
    {
        var plot = new Plot("dc", AnalysisKind.Dc, Of("x", VectorKind.Voltage, 4, 3, 2, 1, 0), [Of("V(a)", VectorKind.Voltage, 40, 30, 20, 10, 0)], [Step(0, 0, 5)], false);

        Assert.Equal([(0, Low), (2.5, High)], Changes(Lane(plot, "logic(V(a), 25)").Bits[0]));
    }

    [Fact]
    public void Formulas_read_signals_together_as_a_number()
    {
        var plot = Mixed((0, Low), (1.5, High), (3.5, Unknown));

        Assert.True(TraceExpression.TryParse("hex(D(clk), logic(V(a), 25), D(clk))", plot, out var bus, out _));
        Assert.Equal([0, 0, 5, 7, double.NaN], bus!.Vector.ToArray());
        Assert.Equal([0, 1.5, 2.5, 3.5], Lane(plot, "hex(D(clk), logic(V(a), 25), D(clk))").Times.ToArray());

        // A bus can be part of another one, which also gives it another format.
        var wider = Lane(plot, "bin(dec(D(clk), logic(V(a), 25)), D(clk))");
        Assert.Equal(["000", "101", "111", "x1x"], Enumerable.Range(0, wider.Count).Select(wider.TextAt));
        Assert.Null(LogicLane.Of(plot.Find("V(clk)")!));
        Assert.Null(LogicLane.Of(plot.Find("V(a)")!));
    }

    [Theory]
    [InlineData("hex(V(a))", "logic(V(out), 2.5)")]
    [InlineData("logic(V(a))", "threshold")]
    [InlineData("logic(V(a), V(a))", "threshold")]
    public void A_voltage_needs_a_threshold_to_be_a_signal(string text, string hint)
    {
        Assert.False(TraceExpression.TryParse(text, Mixed((0, Low)), out _, out var problem));
        Assert.Contains(hint, problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_name_of_a_bus_stands_for_its_nets()
    {
        double[] time = [0, 1, 2, 3];
        ResultVector Voltage(int bit) => Of($"V(d[{bit}])", VectorKind.Voltage, [.. time.Select(t => ((int)t >> bit & 1) * 5.0)]);
        var plot = new Plot("tran", AnalysisKind.Transient, Of("time", VectorKind.Time, time), [Voltage(0), Voltage(1), Of("V(a)", VectorKind.Voltage, 0, 0, 5, 5)], [Step(0, 0, 4)], false)
        {
            Digital = [new DigitalSignal("q[0]", 5, [Wave((0, Low), (1.5, High))]), new DigitalSignal("q[1]", 5, [Wave((0, High))])],
        };

        Assert.Equal([0, 1, 2, 3], Values("hex(logic(V(d[1:0]), 2.5))"));
        Assert.Equal([0, 2, 1, 3], Values("dec(logic(V(D[0:1]), 2.5))"));
        Assert.Equal([2, 2, 3, 3], Values("hex(D(q[1:0]))"));

        // Next to other signals, and two buses combined net by net.
        Assert.Equal([0, 1, 6, 7], Values("hex(logic(V(a), 2.5), logic(V(d[1:0]), 2.5))"));
        Assert.Equal([0, 1, 2, 3], Values("hex(logic(V(d[1:0]) + V(d[1:0]), 5))"));

        Assert.Equal("d[2:0] has 3 nets, and another bus here has 2.", Problem("hex(logic(V(d[1:0]) - V(d[2:0]), 1))").Message);
        Assert.Contains("V(d[2])", Problem("hex(logic(V(d[2:0]), 1))").Message, StringComparison.Ordinal);
        Problem("V(d[1:0])");
        Problem("hex(logic(V(d[1:0]), 2.5)");

        double[] Values(string text)
        {
            Assert.True(TraceExpression.TryParse(text, plot, out var expression, out var problem), problem?.Message);
            return expression!.Vector.ToArray();
        }

        Diagnostic Problem(string text)
        {
            Assert.False(TraceExpression.TryParse(text, plot, out _, out var problem));
            return problem!;
        }
    }

    [Fact]
    public void A_CSV_file_has_the_values_of_a_bus()
    {
        var plot = Mixed((0, Low), (1.5, High), (3, HighImpedance));
        Assert.True(TraceExpression.TryParse("bin(D(clk), logic(V(a), 25))", plot, out var bus, out _));
        using var output = new MemoryStream();

        CsvExport.WriteCurves(output, plot.Scale!, [new("count", bus!.Vector)], plot.Steps, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("time (s),count\r\n0,00\r\n1,00\r\n1.5,10\r\n2,10\r\n2.5,11\r\n3,z1\r\n4,z1\r\n", Encoding.UTF8.GetString(output.ToArray()).TrimStart('\uFEFF'));
    }

    private static BusWave Lane(Plot plot, string text)
    {
        Assert.True(TraceExpression.TryParse(text, plot, out var expression, out var problem), problem?.Message);
        return LogicLane.Of(expression!.Vector)!.Read(plot.Scale!, plot.Steps[0]);
    }
}
