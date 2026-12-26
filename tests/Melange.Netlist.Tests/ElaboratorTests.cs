using Melange.Library;

namespace Melange.Netlist.Tests;

public class ElaboratorTests
{
    private static readonly Elaborator Elaborator = new(ComponentCatalog.Basic);

    [Fact]
    public void Rc_low_pass_produces_the_expected_IR()
    {
        var (circuit, v1, r1, c1) = Circuit.RcLowPass();

        var result = Elaborator.Elaborate(circuit.Document(), Circuit.Tran, "RC low-pass");

        Assert.Empty(result.Diagnostics);
        var document = result.Document;
        Assert.Equal("RC low-pass", document.Title);
        Assert.Same(Circuit.Tran, document.Profile);
        Assert.Equal(
            [("C1", "out 0"), ("R1", "in out"), ("V1", "in 0")],
            document.Elements.Select(e => (e.Name, string.Join(' ', e.Nodes))));
        Assert.Equal("1k", document.Elements.Single(e => e.Name == "R1").Properties["value"]);
        Assert.Equal(c1.Id, document.Elements[0].Origin.Object);
        Assert.Equal(circuit.Sheet.Id, document.Elements[0].Origin.Sheet);
        _ = (v1, r1);
    }

    [Fact]
    public void Every_element_maps_back_to_its_component()
    {
        var (circuit, v1, r1, c1) = Circuit.RcLowPass();

        var document = Elaborator.Elaborate(circuit.Document(), Circuit.Tran, "rc").Document;

        Assert.Equal(v1.Id, document.SourceMap.ComponentOf("V1"));
        Assert.Equal(r1.Id, document.SourceMap.ComponentOf("r1")); // names ignore case
        Assert.Equal(c1.Id, document.SourceMap.ComponentOf("C1"));
        Assert.All(document.Elements, e => Assert.Equal(e.Origin.Object, document.SourceMap.ComponentOf(e.Name)));
        Assert.Equal("out", document.SourceMap.NodeOf("OUT")!.DisplayName);
        Assert.Equal("0", document.SourceMap.NodeOf("0")!.Node);
    }

    [Fact]
    public void Elements_are_in_natural_designator_order()
    {
        var c = new Circuit();
        foreach (var name in new[] { "R10", "R2", "C1", "R1" })
        {
            c.Part(name[0] == 'C' ? "capacitor" : "resistor", name, 0, 0, ("value", "1"));
        }

        c.Part("ground", "G", 0, 0);

        var document = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t").Document;

        Assert.Equal(["C1", "R1", "R2", "R10"], document.Elements.Select(e => e.Name));
    }

    [Fact]
    public void No_ground_is_an_error()
    {
        var c = new Circuit();
        c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Part("ground", "G1", 500, 500); // not connected to anything

        var result = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t");

        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == NetlistCodes.NoGround);
    }

    [Fact]
    public void Unconnected_pin_is_a_warning_on_the_component()
    {
        var c = new Circuit();
        var r1 = c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Part("ground", "G1", 0, 64);

        var result = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t");

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NetlistCodes.UnconnectedPin, diagnostic.Code);
        Assert.Equal([r1.Id], diagnostic.Objects);
        Assert.False(result.HasErrors);
    }

    [Theory]
    [InlineData("stub wire")]
    [InlineData("lone label")]
    public void Pin_with_only_a_stub_is_unconnected(string what)
    {
        var c = new Circuit();
        var r1 = c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Part("ground", "G1", 0, 64);
        if (what == "stub wire")
        {
            c.Wire(0, 0, -100, 0);
        }
        else
        {
            c.Label("x", 0, 0);
        }

        var result = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t");

        Assert.Contains(result.Diagnostics, d => d.Code == NetlistCodes.UnconnectedPin && d.Objects.SequenceEqual([r1.Id]));
    }

    [Fact]
    public void Legal_net_names_keep_their_name()
    {
        var c = new Circuit();
        c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Part("resistor", "R2", 100, 0, ("value", "1k"));
        c.Part("ground", "G1", 0, 64);
        c.Part("ground", "G2", 100, 64);
        c.Label("a-b", 0, 0);
        c.Label("a_b", 100, 0);

        var map = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t").Document.SourceMap;

        Assert.Equal("a_b", map.NodeOf("a_b")!.DisplayName);
        Assert.Equal("a-b", map.NodeOf("a_b_2")!.DisplayName);
    }

    [Fact]
    public void Renamed_elements_are_reported()
    {
        var c = new Circuit();
        var r = c.Part("resistor", "R-load", 0, 0, ("value", "1k"));
        c.Part("ground", "G1", 0, 64);
        c.Part("ground", "G2", 0, 0);

        var result = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t");

        Assert.Equal("R_load", Assert.Single(result.Document.Elements).Name);
        Assert.Contains(result.Diagnostics, d => d.Code == NetlistCodes.RenamedElement && d.Objects.SequenceEqual([r.Id]));
    }

    [Fact]
    public void Directive_using_a_renamed_net_is_a_warning()
    {
        var c = new Circuit();
        c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Part("ground", "G1", 0, 64);
        c.Label("v out", 0, 0);
        var directive = c.Directive(".ic V(v out)=1");

        var result = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t");

        Assert.Contains(result.Diagnostics, d => d.Code == NetlistCodes.DirectiveUsesRenamedName && d.Objects.SequenceEqual([directive.Id]));
    }

    [Fact]
    public void Catalog_with_duplicate_references_explains_itself()
    {
        var e = Assert.Throws<ArgumentException>(() => new ComponentCatalog([.. Melange.Library.Basic.BasicLibrary.All, Melange.Library.Basic.BasicLibrary.Resistor]));
        Assert.Contains("melange-basic:resistor", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_designators_are_an_error_and_names_stay_unique()
    {
        var c = new Circuit();
        c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Part("resistor", "r1", 0, 0, ("value", "2k"));
        c.Part("ground", "G1", 0, 64);

        // Bypass the edit check (as a hand-edited file could) by building the sheet directly.
        var result = Elaborator.Elaborate(c.RawDocument(), Circuit.Tran, "t");

        Assert.Contains(result.Diagnostics, d => d.Code == NetlistCodes.DuplicateDesignator && d.Objects.Count == 2);
        Assert.Equal(2, result.Document.Elements.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Missing_parameter_and_unknown_component_are_errors_on_the_instance()
    {
        var c = new Circuit();
        var r1 = c.Part("resistor", "R1", 0, 0);
        var u1 = new Melange.Schematic.ComponentInstance(Melange.Core.ObjectId.NewId(), Melange.Schematic.ComponentRef.Parse("ltspice:opamp"), "U1", new(300, 0));
        c.Part("ground", "G1", 0, 64);
        var document = new Melange.Schematic.Editing.AddObjects(c.Sheet.Id, [u1]).Apply(c.Document());

        var result = Elaborator.Elaborate(document, Circuit.Tran, "t");

        Assert.Contains(result.Diagnostics, d => d.Code == LibraryCodes.MissingParameter && d.Objects.SequenceEqual([r1.Id]));
        Assert.Contains(result.Diagnostics, d => d.Code == NetlistCodes.UnknownComponent && d.Objects.SequenceEqual([u1.Id]));
        Assert.DoesNotContain(result.Document.Elements, e => e.Name == "U1");
    }

    [Fact]
    public void Net_names_are_made_legal_and_recorded()
    {
        var c = new Circuit();
        c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Part("ground", "G1", 0, 64);
        c.Label("V+ rail", 0, 0);

        var result = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t");

        var element = Assert.Single(result.Document.Elements);
        Assert.Equal("V__rail", element.Nodes[0]);
        Assert.Equal("V+ rail", result.Document.SourceMap.NodeOf("V__rail")!.DisplayName);
        Assert.Contains(result.Diagnostics, d => d.Code == NetlistCodes.RenamedNode);
    }

    [Theory]
    [InlineData("+V", "+V")]
    [InlineData("-15", "-15")]
    [InlineData("$G_VDD", "$G_VDD")]
    [InlineData("bus/a.1", "bus/a.1")]
    [InlineData("V$", "V_")]
    [InlineData("V+ rail", "V__rail")]
    [InlineData("in*", "in_")]
    [InlineData("a:b", "a_b")]
    public void Net_names_that_LTspice_takes_stay_so_expressions_match(string name, string node)
    {
        var c = new Circuit();
        c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Part("ground", "G1", 0, 64);
        c.Label(name, 0, 0);
        c.Directive($"B1 x 0 V=V({name})");

        var result = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t", new Melange.Simulators.LTspice.LTspiceDialect());

        Assert.Equal(node, Assert.Single(result.Document.Elements).Nodes[0]);
        Assert.Equal(name, result.Document.SourceMap.NodeOf(node)!.DisplayName);
        Assert.Equal(node != name, result.Diagnostics.Any(d => d.Code is NetlistCodes.RenamedNode));
        Assert.Equal(node != name, result.Diagnostics.Any(d => d.Code is NetlistCodes.DirectiveUsesRenamedName));
    }

    [Fact]
    public void Directives_and_profile_problems_are_included()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var directive = circuit.Directive(".param R=1k");
        var badProfile = Circuit.Tran with { Analysis = new Melange.Analysis.Tran(new Melange.Core.Units.Time(0)) };

        var result = Elaborator.Elaborate(circuit.Document(), badProfile, "t");

        Assert.Equal(new RawDirective(".param R=1k", new Origin(directive.Id, circuit.Sheet.Id)), Assert.Single(result.Document.RawDirectives));
        Assert.Contains(result.Diagnostics, d => d.Code == Melange.Analysis.AnalysisCodes.TranStop);
    }

    [Fact]
    public void Empty_schematic_is_an_error()
    {
        var result = Elaborator.Elaborate(new Circuit().Document(), Circuit.Tran, "t");

        Assert.Equal(NetlistCodes.EmptyCircuit, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("R1", "R10", -1)]
    [InlineData("R2", "R10", -1)]
    [InlineData("r2", "R2", 1)]
    [InlineData("C1", "R1", -1)]
    [InlineData("R01", "R1", -1)]
    public void Natural_order(string a, string b, int sign)
    {
        Assert.Equal(sign, Math.Sign(NaturalComparer.Instance.Compare(a, b)));
    }
}
