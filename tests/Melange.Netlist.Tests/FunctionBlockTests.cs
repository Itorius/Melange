using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Library.Basic;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

public class FunctionBlockTests
{
    private static readonly SimulationProfile Profile = new("Bias", new OperatingPoint());

    /// <summary>The case, the block, its values, and whether LTspice can run it.</summary>
    public static TheoryData<string, string, (string, string)[], bool> Blocks => new()
    {
        { "gain", "gain", [("gain", "{k}")], true },
        { "gain-offsets", "gain", [("gain", "4k7"), ("in_offset", "-10m"), ("out_offset", "{k/2}")], true },
        { "sum", "sum", [("gain2", "-1")], true },
        { "sum3", "sum3", [("gain1", "2"), ("gain2", "-1"), ("gain3", "{k}")], true },
        { "multiplier", "multiplier", [("gain", "100m")], true },
        { "divider", "divider", [], true },
        { "limiter", "limiter", [("min", "0"), ("max", "{k}")], true },
        { "integrator", "integrator", [("gain", "1k"), ("ic", "0.5")], true },
        { "integrator-limits", "integrator", [("gain", "1k"), ("max", "5")], false },
        { "differentiator", "differentiator", [("gain", "1m")], true },
        { "transfer", "transfer", [], true },
        { "transfer-second-order", "transfer", [("gain", "2"), ("num", "1m 1"), ("den", "1u 1m 1")], true },
        { "transfer-integrating", "transfer", [("num", "10m 100"), ("den", "1u 1 0")], true },
        { "transfer-parameters", "transfer", [("gain", "{k}"), ("num", "1"), ("den", "{1/(w * w)} {2 * z / w} 1")], true },
        { "transfer-constant", "transfer", [("num", "3"), ("den", "2")], true },
        { "table", "table", [("x", "-1 0 {k}"), ("y", "0 1M 2")], true },
        { "hysteresis", "hysteresis", [("lower", "1"), ("upper", "2"), ("max", "5")], false },
        { "hysteresis-parameters", "hysteresis", [("lower", "{-k}"), ("upper", "{k}")], false },
        { "slewrate", "slewrate", [("rise", "1M"), ("fall", "2M")], false },
    };

    private static Circuit With(string block, (string, string)[] properties, out ComponentInstance part)
    {
        var c = new Circuit();
        part = c.Part(block, "A1", 0, 0, properties);
        foreach (var (i, pin) in BasicLibrary.Find(block)!.Pins.Index())
        {
            var x = 400 + (i * 100);
            c.Label(pin.Name, pin.Position.X, pin.Position.Y);
            c.Part("resistor", "R" + pin.Name, x, 0, ("value", "1k"));
            c.Label(pin.Name, x, 0);
            c.Part("ground", "G" + pin.Name, x, 64);
        }

        c.Directive(".param k=2 w=1k z=0.7");
        return c;
    }

    private static NetlistArtifact Write(SchematicDocument schematic, INetlistDialect dialect)
    {
        var elaborated = new Elaborator(ComponentCatalog.Basic).Elaborate(schematic, Profile, "Function block", dialect);
        Assert.Empty(elaborated.Diagnostics);
        return dialect.Write(elaborated.Document);
    }

    [Theory]
    [MemberData(nameof(Blocks))]
    public void Every_block_is_written_for_both_simulators_or_needs_ngspice(string name, string block, (string, string)[] properties, bool inLTspice)
    {
        var circuit = With(block, properties, out var part).Document();

        var ngspice = Write(circuit, new NgspiceDialect());
        Assert.Empty(ngspice.Diagnostics);
        Golden.Verify("function-block-" + name, "ngspice.cir", ngspice.Text);

        var ltspice = Write(circuit, new LTspiceDialect());
        var inProblemsList = DesignChecks.Run(circuit, ComponentCatalog.Basic, dialect: new LTspiceDialect()).Diagnostics;
        if (inLTspice)
        {
            Assert.Empty(ltspice.Diagnostics);
            Assert.Empty(inProblemsList);
            Golden.Verify("function-block-" + name, "ltspice.net", ltspice.Text);
            return;
        }

        foreach (var problem in new[] { Assert.Single(ltspice.Diagnostics), Assert.Single(inProblemsList) })
        {
            Assert.Equal((FunctionBlocks.NeedsNgspiceCode, DiagnosticSeverity.Error), (problem.Code, problem.Severity));
            Assert.Equal([part.Id], problem.Objects);
            Assert.Contains("Choose ngspice", problem.Message, StringComparison.Ordinal);
        }

        Assert.Contains("\n* A1 not written: ", ltspice.Text, StringComparison.Ordinal);
        Assert.Empty(DesignChecks.Run(circuit, ComponentCatalog.Basic, dialect: new NgspiceDialect()).Diagnostics);
    }

    [Fact]
    public void The_golden_netlists_have_every_block() =>
        Assert.Empty(FunctionBlockParts.All.Select(b => b.Name).Except(Blocks.Select(b => b.Data.Item2)));

    [Theory]
    [InlineData("transfer", "num", "1 0 0", "a higher power of s (s^2) than the denominator (s^1)")]
    [InlineData("transfer", "den", "0 1", "starts with 0")]
    [InlineData("transfer", "den", "0 0", "the denominator is 0")]
    [InlineData("transfer", "num", "{a} 1 1", "a higher power of s (s^2) than the denominator (s^1)")]
    [InlineData("transfer", "den", "0 {a}", "starts with 0")]
    [InlineData("table", "x", "0 1 {k}", "3 inputs but 2 outputs")]
    [InlineData("integrator", "min", "1", "the initial value has to be between")]
    [InlineData("integrator", "max", "-1", "the initial value has to be between")]
    [InlineData("table", "x", "0 1 2", "3 inputs but 2 outputs")]
    [InlineData("table", "x", "1 1m", "1m comes after 1")]
    [InlineData("limiter", "min", "2", "the lowest output has to be below the highest output")]
    [InlineData("hysteresis", "upper", "-1", "the lower threshold has to be below the upper threshold")]
    [InlineData("slewrate", "fall", "-1", "the fastest fall has to be above 0")]
    public void Values_that_do_not_go_together_are_reported_before_the_run(string block, string parameter, string value, string message)
    {
        var circuit = With(block, [(parameter, value)], out var part).Document();

        var result = new Elaborator(ComponentCatalog.Basic).Elaborate(circuit, Profile, "Bad");
        var elaborated = Assert.Single(result.Diagnostics);
        var check = Assert.Single(DesignChecks.Run(circuit, ComponentCatalog.Basic).Diagnostics);

        foreach (var problem in new[] { elaborated, check })
        {
            Assert.Equal((FunctionBlocks.ValueCode, DiagnosticSeverity.Error), (problem.Code, problem.Severity));
            Assert.Equal([part.Id], problem.Objects);
            Assert.Contains(message, problem.Message, StringComparison.Ordinal);
        }

        // The netlist is written all the same, to look at.
        foreach (var dialect in new INetlistDialect[] { new LTspiceDialect(), new NgspiceDialect() })
        {
            Assert.Contains("\n* A1 not written: ", dialect.Write(result.Document).Text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("transfer", "num", "0 0 1")]
    [InlineData("transfer", "den", "{a} 1")]
    [InlineData("table", "x", "{a} 0")]
    [InlineData("limiter", "min", "{a}")]
    public void Values_that_are_right_or_not_known_yet_are_not_reported(string block, string parameter, string value) =>
        Assert.Empty(DesignChecks.Run(With(block, [(parameter, value)], out _).Document(), ComponentCatalog.Basic).Diagnostics);

    [Fact]
    public void A_factor_s_above_and_below_the_line_is_cancelled()
    {
        string Text(string num, string den) => Write(With("transfer", [("num", num), ("den", den)], out _).Document(), new NgspiceDialect()).Text;

        Assert.Equal(Text("1", "1m 1"), Text("1 0", "1m 1 0"));
    }
}
