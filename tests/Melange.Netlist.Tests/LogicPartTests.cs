using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Library.Basic;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

public class LogicPartTests
{
    private static readonly SimulationProfile Profile = new("Bias", new OperatingPoint());

    /// <summary>The case, the part and its values. Each is written with resistors on its pins, and among buffers.</summary>
    public static TheoryData<string, string, (string, string)[]> Parts => new()
    {
        { "inverter", "inverter", [] },
        { "buffer", "buffer", [("supply", "3.3"), ("threshold", "1"), ("delay", "1n"), ("edge", "4n")] },
        { "buffer-parameters", "buffer", [("supply", "{v}"), ("delay", "{t}"), ("edge", "{t/2}")] },
        { "and", "and", [] },
        { "or", "or", [] },
        { "nand", "nand", [] },
        { "nor", "nor", [] },
        { "xor", "xor", [("supply", "1.8")] },
        { "schmitt", "schmitt", [] },
        { "schmitt-thresholds", "schmitt", [("lower", "1"), ("upper", "{v/2}")] },
        { "dflipflop", "dflipflop", [] },
        { "srflipflop", "srflipflop", [] },
    };

    private static void Source(Circuit c, string net)
    {
        c.Part("voltage", "V1", 3000, 0, ("value", "PULSE(0 5 0 1n 1n 50n 100n)"));
        c.Part("ground", "GV1", 3000, 64);
        c.Label(net, 3000, 0);
    }

    private static Circuit With(string part, (string, string)[] properties, bool digital, out ComponentInstance instance)
    {
        var c = new Circuit();
        instance = c.Part(part, "A1", 0, 0, properties);
        foreach (var (i, pin) in BasicLibrary.Find(part)!.Pins.Index())
        {
            var x = 400 + (i * 200);
            c.Label(pin.Name, pin.Position.X, pin.Position.Y);
            if (digital)
            {
                c.Part("buffer", "A" + pin.Name, x, 0);
                c.Label(pin.Name, pin.IsOutput ? x : x + 80, 0);
                c.Label(pin.IsOutput ? pin.Name + "2" : "source", pin.IsOutput ? x + 80 : x, 0);
            }
            else
            {
                c.Part("resistor", "R" + pin.Name, x, 0, ("value", "1k"));
                c.Label(pin.Name, x, 0);
                c.Part("ground", "G" + pin.Name, x, 64);
            }
        }

        if (digital)
        {
            Source(c, "source");
        }

        c.Directive(".param v=5 t=20n");
        return c;
    }

    private static NetlistArtifact Write(SchematicDocument schematic, INetlistDialect dialect)
    {
        var elaborated = new Elaborator(ComponentCatalog.Basic).Elaborate(schematic, Profile, "Logic", dialect);
        Assert.Empty(elaborated.Diagnostics);
        var artifact = dialect.Write(elaborated.Document);
        Assert.Empty(artifact.Diagnostics);
        return artifact;
    }

    private static string Ngspice(params Circuit[] circuits) => Write(Circuit.Document(circuits), new NgspiceDialect()).Text;

    private static void Verify(string name, params Circuit[] circuits)
    {
        Golden.Verify("logic-" + name, "ngspice.cir", Ngspice(circuits));
        Golden.Verify("logic-" + name, "ltspice.net", Write(Circuit.Document(circuits), new LTspiceDialect()).Text);
    }

    [Theory]
    [MemberData(nameof(Parts))]
    public void Every_part_is_written_for_both_simulators(string name, string part, (string, string)[] properties)
    {
        Verify(name, With(part, properties, digital: false, out _));
        Verify(name + "-digital", With(part, properties, digital: true, out _));
        Assert.Empty(DesignChecks.Run(With(part, properties, digital: false, out _).Document(), ComponentCatalog.Basic).Diagnostics);
    }

    [Fact]
    public void The_golden_netlists_have_every_part() =>
        Assert.Empty(LogicParts.All.Select(b => b.Name).Except(Parts.Select(b => b.Data.Item2)));

    /// <summary>A flip-flop that divides by two: the net of QN and D has logic pins only, Q also has a resistor, and the clock a source.</summary>
    [Fact]
    public void A_net_with_logic_pins_only_is_digital_and_any_other_gets_converters()
    {
        var c = new Circuit();
        Source(c, "clk");
        c.Part("dflipflop", "A1", 0, 0);
        c.Label("clk", 0, 32);
        c.Label("loop", 0, 0);
        c.Label("loop", 96, 32);
        c.Label("q", 96, 0);
        c.Part("resistor", "R1", 500, 0, ("value", "1k"));
        c.Part("ground", "G2", 500, 64);
        c.Label("q", 500, 0);

        Verify("divider", c);
    }

    /// <summary>The preset, clear and an output that is not used need no wire; an input does.</summary>
    [Fact]
    public void Unused_pins_need_no_wire()
    {
        var c = new Circuit();
        c.Part("dflipflop", "A1", 0, 0);
        c.Label("d", 0, 0);
        c.Label("q", 96, 0);
        c.Part("inverter", "A2", 300, 0);
        c.Label("q", 300, 0);
        c.Label("d", 380, 0);

        var elaborated = new Elaborator(ComponentCatalog.Basic).Elaborate(c.Document(), Profile, "Loose");
        var check = DesignChecks.Run(c.Document(), ComponentCatalog.Basic).Diagnostics;

        foreach (var diagnostics in new IReadOnlyList<Diagnostic>[] { elaborated.Diagnostics, check })
        {
            var problem = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
            Assert.Contains("CLK", problem.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>An inverter between the ports in and out.</summary>
    private static Circuit Inner()
    {
        var c = new Circuit("Inner");
        c.Part("inverter", "A1", 0, 0);
        c.Port("in", 0, 0);
        c.Port("out", 80, 0, PortDirection.Output);
        return c;
    }

    private static Circuit Uses(Circuit inner, bool withResistor)
    {
        var c = new Circuit();
        Source(c, "start");
        c.Part("buffer", "A1", 0, 200);
        c.Label("start", 0, 200);
        c.Label("a", 80, 200);
        c.Block(inner.Sheet, "X1", 400, 0);
        c.Label("a", 400, 0);
        c.Label("b", 560, 0);
        c.Part("inverter", "A2", 800, 200);
        c.Label("b", 800, 200);
        c.Label("other", 880, 200);
        c.Block(inner.Sheet, "X2", 1200, 0);
        c.Label("other", 1200, 0);
        c.Label("c", 1360, 0);
        c.Part("buffer", "A3", 1600, 200);
        c.Label("c", 1600, 200);
        c.Label("end", 1680, 200);
        if (withResistor)
        {
            c.Part("resistor", "R1", 1600, 0, ("value", "1k"));
            c.Part("ground", "G1", 1600, 64);
            c.Label("c", 1600, 0);
        }

        return c;
    }

    [Fact]
    public void A_digital_net_goes_through_the_port_of_a_block()
    {
        var inner = Inner();
        Verify("block-digital", Uses(inner, withResistor: false), inner);
    }

    /// <summary>The block is written once, so its output is a voltage in the other use too.</summary>
    [Fact]
    public void A_port_is_digital_only_when_it_is_in_every_use()
    {
        var inner = Inner();
        Verify("block-mixed", Uses(inner, withResistor: true), inner);
    }

    [Fact]
    public void Ground_and_global_nets_are_voltages()
    {
        var c = new Circuit();
        c.Part("inverter", "A1", 0, 0);
        c.Part("ground", "G1", 0, 0);
        c.Label("x", 80, 0);
        c.Part("and", "A2", 300, 0);
        c.Label("x", 300, 0);
        c.Label("x", 300, 32);
        c.Label("y", 396, 16);

        var text = Ngspice(c);

        Assert.Contains("[0] [melange_lgia_A1]", text, StringComparison.Ordinal);
        Assert.Contains("A2 [melange_d_x melange_d_x] melange_d_y", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("buffer", "supply", "0", "the supply voltage has to be above 0")]
    [InlineData("buffer", "edge", "0", "has to be above 0")]
    [InlineData("and", "delay", "-1n", "the delay cannot be below 0")]
    [InlineData("or", "threshold", "5", "the input threshold has to be between 0 and the supply voltage")]
    [InlineData("schmitt", "upper", "1", "the lower threshold has to be below the upper threshold")]
    [InlineData("schmitt", "lower", "-1", "the lower threshold has to be between 0 and the supply voltage")]
    public void Values_that_do_not_go_together_are_reported_before_the_run(string part, string parameter, string value, string message)
    {
        var circuit = With(part, [(parameter, value)], digital: false, out var instance).Document();

        var result = new Elaborator(ComponentCatalog.Basic).Elaborate(circuit, Profile, "Bad");
        foreach (var problem in new[] { Assert.Single(result.Diagnostics), Assert.Single(DesignChecks.Run(circuit, ComponentCatalog.Basic).Diagnostics) })
        {
            Assert.Equal((LogicElements.ValueCode, DiagnosticSeverity.Error), (problem.Code, problem.Severity));
            Assert.Equal([instance.Id], problem.Objects);
            Assert.Contains(message, problem.Message, StringComparison.Ordinal);
        }

        foreach (var dialect in new INetlistDialect[] { new LTspiceDialect(), new NgspiceDialect() })
        {
            Assert.Contains("\n* A1 not written: ", dialect.Write(result.Document).Text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("supply", "{v}")]
    [InlineData("threshold", "{v}")]
    [InlineData("delay", "0")]
    public void Values_that_are_right_or_not_known_yet_are_not_reported(string parameter, string value) =>
        Assert.Empty(DesignChecks.Run(With("buffer", [(parameter, value)], digital: false, out _).Document(), ComponentCatalog.Basic).Diagnostics);

    [Fact]
    public void Two_outputs_on_a_net_are_reported_for_ngspice()
    {
        var c = With("buffer", [], digital: false, out var first);
        var second = c.Part("inverter", "A2", 0, 200);
        c.Label("A", 0, 200);
        c.Label("Y", 80, 200);

        var problem = Assert.Single(DesignChecks.Run(c.Document(), ComponentCatalog.Basic, dialect: new NgspiceDialect()).Diagnostics);

        Assert.Equal((LogicElements.JoinedOutputsCode, DiagnosticSeverity.Error), (problem.Code, problem.Severity));
        Assert.Equal([first.Id, second.Id], problem.Objects.Order());
    }

    [Theory]
    [InlineData("1.8", "", false)]
    [InlineData("1.8", "0.9", true)]
    [InlineData("3.3", "", true)]
    public void A_net_whose_level_does_not_reach_an_input_is_a_voltage(string supply, string threshold, bool isDigital)
    {
        var c = new Circuit();
        c.Part("buffer", "A1", 0, 0, ("supply", supply));
        c.Label("a", 0, 0);
        c.Label("net", 80, 0);
        c.Part("buffer", "A2", 300, 0, threshold.Length == 0 ? [] : [("threshold", threshold)]);
        c.Label("net", 300, 0);
        c.Label("b", 380, 0);
        Source(c, "a");

        Assert.Equal(isDigital, Ngspice(c).Contains("melange_d_net", StringComparison.Ordinal));
    }

    /// <summary>The clock "a" and "b" are digital nets; "s" has a source.</summary>
    private static SchematicDocument TwoBuffers()
    {
        var c = new Circuit();
        Source(c, "s");
        foreach (var (x, from, to) in new[] { (0, "s", "a"), (300, "a", "b"), (600, "b", "end") })
        {
            c.Part("buffer", "A" + to, x, 0);
            c.Label(from, x, 0);
            c.Label(to, x + 80, 0);
        }

        return c.Document();
    }

    private static NetlistArtifact Write(SimulationProfile profile, INetlistDialect dialect) =>
        dialect.Write(new Elaborator(ComponentCatalog.Basic).Elaborate(TwoBuffers(), profile, "Logic", dialect).Document);

    private static IEnumerable<string> Lines(NetlistArtifact artifact, string start) => artifact.Text.Split('\n').Where(l => l.StartsWith(start, StringComparison.Ordinal));

    [Fact]
    public void Saved_signals_can_be_digital_in_ngspice_and_are_voltages_in_LTspice()
    {
        var profile = Profile with { Saves = ["D(a)", "V(b)", "V(s)"] };

        var ngspice = Write(profile, new NgspiceDialect());
        var ltspice = Write(profile, new LTspiceDialect());

        Assert.Empty(ngspice.Diagnostics.Concat(ltspice.Diagnostics));
        Assert.Equal(["* digital net by Melange: a 5", "* digital net by Melange: b 5"], Lines(ngspice, "* digital"));
        Assert.Equal([".save v(s)"], Lines(ngspice, ".save").Select(l => l.ToLowerInvariant()));
        Assert.Equal([".save V(a) V(b) V(s)"], Lines(ltspice, ".save"));
    }

    /// <summary>ngspice crashes on a list that names nothing it has, so there is none.</summary>
    [Fact]
    public void Saving_digital_signals_alone_writes_no_list_for_ngspice()
    {
        var text = Write(Profile with { Saves = ["D(a)"] }, new NgspiceDialect());

        Assert.Empty(Lines(text, ".save"));
        Assert.Equal(["* digital net by Melange: a 5"], Lines(text, "* digital"));
    }

    [Fact]
    public void Digital_signals_only_go_with_analyses_that_have_them()
    {
        var ac = new SimulationProfile("AC", new Ac(AcSweepType.Decade, 10, new Core.Units.Frequency(1), new Core.Units.Frequency(10))) { Saves = ["D(a)", "V(s)"] };

        var artifact = Write(ac, new NgspiceDialect());

        Assert.Empty(Lines(artifact, "* digital"));
        Assert.Equal((NgspiceCodes.NoDigitalResults, DiagnosticSeverity.Warning), (Assert.Single(artifact.Diagnostics).Code, artifact.Diagnostics[0].Severity));
    }

    [Fact]
    public void A_measurement_of_a_digital_signal_says_what_to_use_in_LTspice()
    {
        var profile = new SimulationProfile("Run", new Tran(new Core.Units.Time(1e-6))) { Measurements = [new RangeMeasurement("duty", RangeStatistic.Average, "D(a)")] };

        Assert.Empty(Write(profile, new NgspiceDialect()).Diagnostics);
        Assert.Contains("V(a) works in both simulators", Write(profile, new LTspiceDialect()).Diagnostics[0].Message, StringComparison.Ordinal);
    }
}
