using Melange.Core.Diagnostics;
using Melange.Library;

namespace Melange.Netlist.Tests;

public class DesignChecksTests
{
    private static CheckResult Check(Circuit circuit, Func<string, bool>? hasSymbol = null) =>
        DesignChecks.Run(circuit.RawDocument(), ComponentCatalog.Basic, hasSymbol);

    private static IEnumerable<Diagnostic> Of(CheckResult result, string code) => result.Diagnostics.Where(d => d.Code == code);

    [Fact]
    public void A_complete_circuit_has_no_problems()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();

        Assert.Empty(Check(circuit, _ => true).Diagnostics);
    }

    [Fact]
    public void A_pin_alone_on_its_net_is_reported_but_a_labelled_one_is_not()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "1"));
        c.Part("ground", "G1", 0, 64);
        var r1 = c.Part("resistor", "R1", 100, 0, ("value", "1k"));
        c.Wire(0, 0, 100, 0);
        c.Part("resistor", "R2", 200, 0, ("value", "1k"));
        c.Wire(0, 0, 0, -64);
        c.Wire(0, -64, 200, -64);
        c.Wire(200, -64, 200, 0);
        c.Label("probe", 200, 64);

        var problems = Of(Check(c), DesignChecks.UnconnectedPin).ToList();

        var problem = Assert.Single(problems);
        Assert.Equal("R1 pin 2 is not connected.", problem.Message);
        Assert.Equal([r1.Id], problem.Objects);
    }

    [Fact]
    public void A_circuit_without_ground_is_an_error()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "1"));
        c.Part("resistor", "R1", 0, 0, ("value", "1k"));

        Assert.Single(Of(Check(c), DesignChecks.NoGround));
        Assert.Empty(Of(Check(new Circuit()), DesignChecks.NoGround));
    }

    [Fact]
    public void Duplicate_designators_name_every_part_involved()
    {
        var c = new Circuit();
        var a = c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        var b = c.Part("resistor", "r1", 100, 0, ("value", "1k"));
        c.Part("ground", "G1", 0, 64);

        var problem = Assert.Single(Of(Check(c), DesignChecks.DuplicateDesignator));
        Assert.Equal([a.Id, b.Id], problem.Objects);
    }

    [Fact]
    public void A_required_value_without_a_default_must_be_given()
    {
        var c = new Circuit();
        var r1 = c.Part("resistor", "R1", 0, 0);
        c.Part("voltage", "V1", 100, 0);
        c.Part("ground", "G1", 0, 64);

        var problem = Assert.Single(Of(Check(c), DesignChecks.MissingValue));
        Assert.Equal("R1 needs a value.", problem.Message);
        Assert.Equal([r1.Id], problem.Objects);
    }

    [Fact]
    public void A_part_without_a_symbol_is_one_problem_and_still_netlists()
    {
        var (circuit, _, r1, _) = Circuit.RcLowPass();

        var result = Check(circuit, reference => !reference.EndsWith(":resistor", StringComparison.Ordinal));

        var problem = Assert.Single(Of(result, DesignChecks.MissingSymbol));
        Assert.Equal([r1.Id], problem.Objects);
        Assert.Equal(DiagnosticSeverity.Warning, problem.Severity);
        Assert.Equal(3, result.Connectivity.Nets.Length);
    }

    [Fact]
    public void Wires_know_their_net()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var result = Check(circuit);
        var wire = circuit.RawDocument().Sheets[0].Wires.First(w => w.A == new Melange.Core.Geometry.GridPoint(100, 64));

        Assert.Equal("out", result.NetOf(wire.Id)!.Name);
    }
}
