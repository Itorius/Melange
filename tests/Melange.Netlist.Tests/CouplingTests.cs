using Melange.Analysis;
using Melange.Core;
using Melange.Core.Units;
using Melange.Library;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

public class CouplingTests
{
    private static readonly SimulationProfile Profile = new("Transient", new Tran(new Time(1e-3)));

    /// <summary>A source on the first of three windings, the others with a load each.</summary>
    private static (Circuit Circuit, ComponentInstance[] Windings) Transformer(string first = "L1")
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "SINE(0 1 10k)"));
        c.Part("ground", "G1", 0, 64);
        c.Label("in", 0, 0);
        var windings = new ComponentInstance[3];
        for (var i = 0; i < 3; i++)
        {
            var x = 200 * (i + 1);
            windings[i] = c.Part("inductor", i == 0 ? first : $"L{i + 1}", x, 0, ("value", $"{i + 1}m"));
            c.Part("ground", $"G{i + 2}", x, 64);
            c.Label(i == 0 ? "in" : $"out{i}", x, 0);
            c.Part("resistor", $"R{i + 1}", x + 96, 0, ("value", "1k"));
            c.Part("ground", $"G{i + 5}", x + 96, 64);
            c.Label(i == 0 ? "in" : $"out{i}", x + 96, 0);
        }

        return (c, windings);
    }

    private static SchematicDocument Couple(SchematicDocument document, string coefficient, params ComponentInstance[] windings) => document.UpdateSheet(document.Sheets[0].Id,
        s => s with { Couplings = s.Couplings.Add(new InductorCoupling(ObjectId.NewId(), $"K{s.Couplings.Count + 1}", [.. windings.Select(w => w.Id)], coefficient)) });

    private static (string[] LTspice, string[] Ngspice) Lines(SchematicDocument document)
    {
        var result = new Elaborator(ComponentCatalog.Basic).Elaborate(document, Profile, "t");
        Assert.DoesNotContain(result.Diagnostics, d => d.IsError);
        string[] Of(INetlistDialect dialect) => [.. dialect.Write(result.Document).Text.Split('\n').Where(l => l.StartsWith('K'))];
        return (Of(new LTspiceDialect()), Of(new NgspiceDialect()));
    }

    [Fact]
    public void Ngspice_gets_a_line_for_every_two_inductors()
    {
        var (circuit, windings) = Transformer();

        var (ltspice, ngspice) = Lines(Couple(circuit.Document(), "990m", windings));

        Assert.Equal(["K1 L1 L2 L3 990m"], ltspice);
        Assert.Equal(["K1_1_2 L1 L2 990m", "K1_1_3 L1 L3 990m", "K1_2_3 L2 L3 990m"], ngspice);
    }

    [Fact]
    public void The_line_has_the_names_of_the_netlist()
    {
        // SPICE knows an inductor by its first letter, so this one is called Lprimary there.
        var (circuit, windings) = Transformer("primary");

        var (ltspice, ngspice) = Lines(Couple(circuit.Document(), "{k}", windings[0], windings[2]));

        Assert.Equal(["K1 Lprimary L3 {k}"], ltspice);
        Assert.Equal(ltspice, ngspice);
    }

    [Fact]
    public void A_block_couples_its_own_inductors()
    {
        var inner = new Circuit("Trafo");
        var primary = inner.Part("inductor", "L1", 0, 0, ("value", "1m"));
        var secondary = inner.Part("inductor", "L2", 200, 0, ("value", "4m"));
        inner.Port("a", 0, 0);
        inner.Port("b", 200, 0, PortDirection.Output);
        inner.Part("ground", "G1", 0, 64);
        inner.Part("ground", "G2", 200, 64);
        var top = new Circuit();
        top.Part("ground", "G1", 0, 64);
        top.Part("voltage", "V1", 0, 0, ("value", "1"));
        top.Block(inner.Sheet, "X1", 0, 0);
        var document = Circuit.Document(top, inner).UpdateSheet(inner.Sheet.Id, s => s with { Couplings = [new InductorCoupling(ObjectId.NewId(), "K1", [primary.Id, secondary.Id], "1")] });

        var elaborated = new Elaborator(ComponentCatalog.Basic).Elaborate(document, Profile, "t").Document;

        Assert.Empty(elaborated.Couplings);
        Assert.Equal("K1 L1 L2 1", Assert.Single(Assert.Single(elaborated.Subcircuits).Couplings).ToSpice());
        foreach (var text in new[] { new LTspiceDialect().Write(elaborated).Text, new NgspiceDialect().Write(elaborated).Text })
        {
            Assert.InRange(text.IndexOf("\nK1 L1 L2 1\n", StringComparison.Ordinal), text.IndexOf(".subckt", StringComparison.Ordinal), text.IndexOf(".ends", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_coupling_that_cannot_work_is_an_error()
    {
        var (circuit, windings) = Transformer();
        var document = circuit.Document();
        var resistor = document.Sheets[0].Components.Single(c => c.Designator == "R2");
        var gone = new ComponentInstance(ObjectId.NewId(), windings[0].Definition, "L9", default);

        foreach (var (wrong, message) in new[]
        {
            (Couple(document, "1", windings[0], resistor), "R2, which is no inductor"),
            (Couple(document, "1", windings[0], gone), "not on sheet Main"),
            (Couple(Couple(document, "1", windings[0], windings[1]), "0.5", windings[1], windings[0]), "already coupled"),
        })
        {
            var problems = DesignChecks.Run(wrong, ComponentCatalog.Basic).Diagnostics.Where(d => d.Code == NetlistCodes.Coupling).ToList();
            Assert.NotEmpty(problems);
            Assert.All(problems, p => Assert.Contains(message, p.Message, StringComparison.Ordinal));
            Assert.Contains(windings[0].Id, problems[0].Objects);
            Assert.True(new Elaborator(ComponentCatalog.Basic).Elaborate(wrong, Profile, "t").HasErrors);
        }
    }
}
