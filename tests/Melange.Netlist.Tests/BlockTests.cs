using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Schematic.Hierarchy;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

/// <summary>Sheets used as blocks: subcircuits, scopes, the source map and the checks.</summary>
public class BlockTests
{
    private static ElaborationResult Elaborate(params Circuit[] circuits) =>
        new Elaborator(ComponentCatalog.Basic).Elaborate(Circuit.Document(circuits), Circuit.Tran, "Blocks");

    private static string Netlist(ElaborationResult elaborated)
    {
        Assert.Empty(elaborated.Diagnostics);
        var artifact = new LTspiceDialect().Write(elaborated.Document);
        Assert.Empty(artifact.Diagnostics);
        return artifact.Text;
    }

    private static void Verify(string caseName, ElaborationResult elaborated)
    {
        Golden.Verify(caseName, "ltspice.net", Netlist(elaborated));
        var ngspice = new NgspiceDialect().Write(elaborated.Document);
        Assert.Empty(ngspice.Diagnostics);
        Golden.Verify(caseName, "ngspice.cir", ngspice.Text);
    }

    private static IReadOnlyList<Diagnostic> Check(params Circuit[] circuits) =>
        DesignChecks.Run(Circuit.Document(circuits), ComponentCatalog.Basic, r => ComponentCatalog.Basic.Find(r) is not null).Diagnostics;

    /// <summary>An RC low-pass between the ports in and out: R1 (in to out), C1 (out to ground).</summary>
    private static (Circuit Sheet, ComponentInstance R1, Port In, Port Out) Filter(string name = "Filter", string resistance = "1k", string? directive = null)
    {
        var c = new Circuit(name);
        var r1 = c.Part("resistor", "R1", 0, 0, ("value", resistance));
        c.Part("capacitor", "C1", 0, 64, ("value", "1u"));
        c.Part("ground", "G1", 0, 128);
        var input = c.Port("in", 0, 0);
        var output = c.Port("out", 0, 64, PortDirection.Output);
        if (directive is not null)
        {
            c.Directive(directive);
        }

        return (c, r1, input, output);
    }

    /// <summary>A top sheet with V1 driving net "a".</summary>
    private static Circuit Driven()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "1"));
        c.Part("ground", "G1", 0, 64);
        c.Label("a", 0, 0);
        return c;
    }

    /// <summary>A 1k load from (x, y) to ground.</summary>
    private static void Load(Circuit c, string designator, int x, int y)
    {
        c.Part("resistor", designator, x, y, ("value", "1k"));
        c.Part("ground", "G" + designator, x, y + 64);
    }

    [Fact]
    public void One_block()
    {
        var (filter, _, _, _) = Filter();
        var top = Driven();
        top.Block(filter.Sheet, "X1", 200, 0);
        top.Label("a", 200, 0);
        top.Label("b", 360, 0);
        Load(top, "R1", 360, 0);

        Verify("block-one", Elaborate(top, filter));
    }

    [Fact]
    public void The_same_block_twice_is_one_subcircuit()
    {
        var (filter, _, _, _) = Filter();
        var top = Driven();
        top.Block(filter.Sheet, "X1", 200, 0);
        top.Block(filter.Sheet, "X2", 360, 0); // its input is on the output of X1
        top.Label("a", 200, 0);
        top.Label("out", 520, 0);
        Load(top, "R1", 520, 0);

        Verify("block-twice", Elaborate(filter, top));
    }

    [Fact]
    public void Blocks_can_be_nested_and_share_global_nets()
    {
        var (filter, _, _, _) = Filter();
        var stage = new Circuit("Two stages");
        stage.Block(filter.Sheet, "X1", 0, 0);
        stage.Block(filter.Sheet, "X2", 160, 0);
        stage.Port("in", 0, 0);
        stage.Port("out", 320, 0, PortDirection.Output);
        stage.Part("resistor", "R1", 320, 0, ("value", "10k"));
        stage.Global("VCC", 320, 64);

        var top = Driven();
        top.Global("VCC", 0, 0);
        top.Block(stage.Sheet, "X1", 200, 0);
        top.Label("a", 200, 0);
        top.Label("b", 360, 0);
        Load(top, "R1", 360, 0);

        var result = Elaborate(top, stage, filter);

        // V1's net has a local and a global name; the global one is used, since every sheet has to agree.
        Assert.Contains(result.Diagnostics, d => d.Code == Melange.Schematic.Connectivity.NetExtractor.MultipleNamesCode);
        Verify("block-nested", result with { Diagnostics = [.. result.Diagnostics.Where(d => d.Code != Melange.Schematic.Connectivity.NetExtractor.MultipleNamesCode)] });
    }

    [Fact]
    public void Blocks_have_parameters()
    {
        var (filter, _, _, _) = Filter(resistance: "{R}", directive: ".param R=1k gain = 2, tau={R*1u}\n.model D1 D");
        filter.Directive(".options reltol=1e-4");
        var top = Driven();
        top.Block(filter.Sheet, "X1", 200, 0, ("R", "1M"));
        top.Block(filter.Sheet, "X2", 360, 0, ("gain", "{2*k}"));
        top.Label("a", 200, 0);
        top.Label("b", 520, 0);
        top.Directive(".param k=3");
        Load(top, "R1", 520, 0);

        Verify("block-parameters", Elaborate(top, filter));
    }

    [Fact]
    public void Source_map_has_the_contents_of_a_sheet_once_per_block()
    {
        var (filter, r1, input, _) = Filter();
        var mid = filter.Part("resistor", "Rx", 200, 0, ("value", "1"));
        var inner = filter.Label("mid", 200, 0);
        filter.Label("mid", 200, 64);
        var top = Driven();
        var x1 = top.Block(filter.Sheet, "X1", 200, 0);
        var x2 = top.Block(filter.Sheet, "2nd", 360, 0);
        top.Label("a", 200, 0);
        top.Label("b", 360, 0);
        top.Label("c", 520, 0);
        Load(top, "R1", 520, 0);

        var result = Elaborate(top, filter);
        var map = result.Document.SourceMap;
        var first = BlockPath.Root.Enter(x1.Id);
        var second = BlockPath.Root.Enter(x2.Id);

        Assert.Equal(new ElementInfo("X1:R1", r1.Id, "X1:R1", first), map.ElementOf("x1:r1"));
        Assert.Equal(new ElementInfo("X2nd:R1", r1.Id, "2nd:R1", second), map.ElementOf(second, r1.Id));
        Assert.NotEqual(r1.Id, map.ComponentOf("R1"));

        var net = map.NodeOf("X1:mid")!;
        Assert.Equal(first, net.Path);
        Assert.Equal("X1:mid", map.NodeOf(first, net.Net)!.Node);
        Assert.Equal("2nd:mid", map.NodeOf(second, net.Net)!.DisplayName);

        // A net at a port is the net outside: that is the only node the simulator has.
        var connectivity = DesignChecks.Run(Circuit.Document(top, filter), ComponentCatalog.Basic);
        var inKey = connectivity.NetOf(input.Id)!.Key;
        Assert.Equal("a", map.NodeOf(first, inKey)!.Node);
        Assert.Equal("b", map.NodeOf(second, inKey)!.Node);
        Assert.Null(map.NodeOf("X1:in"));
        Assert.NotNull(mid);
        Assert.NotNull(inner);
    }

    [Fact]
    public void Lines_of_a_subcircuit_point_at_the_part_on_its_sheet()
    {
        var (filter, r1, _, _) = Filter();
        var top = Driven();
        top.Block(filter.Sheet, "X1", 200, 0);
        top.Label("a", 200, 0);
        Load(top, "R1", 360, 0);

        var artifact = new LTspiceDialect().Write(Elaborate(top, filter).Document);

        var lines = artifact.Text.Split('\n');
        var line = Array.IndexOf(lines, "R1 in out 1k") + 1;
        Assert.Equal(new Origin(r1.Id, filter.Sheet.Id), artifact.SourceMap.OriginOfLine(line));
        Assert.Equal(lines.Length - 1, artifact.SourceMap.Lines.Length);
    }

    [Fact]
    public void Sheets_no_block_uses_stay_at_the_top_level()
    {
        var (filter, _, _, _) = Filter();
        var top = Driven();
        Load(top, "R2", 0, 0);

        var document = Elaborate(top, filter).Document;

        Assert.Empty(document.Subcircuits);
        Assert.Equal(["C1", "R1", "R2", "V1"], document.Elements.Select(e => e.Name));
    }

    [Fact]
    public void A_missing_sheet_is_an_error()
    {
        var top = Driven();
        var x1 = top.Block(new Sheet(ObjectId.NewId(), "Gone"), "X1", 200, 0);
        Load(top, "R1", 0, 0);

        var problem = Assert.Single(Elaborate(top).Diagnostics);
        Assert.Equal(BlockChecks.MissingSheet, problem.Code);
        Assert.Equal([x1.Id], problem.Objects);
        Assert.Equal([BlockChecks.MissingSheet], Check(top).Select(d => d.Code));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sheet_that_contains_itself_is_an_error(bool throughAnother)
    {
        var top = Driven();
        Load(top, "R1", 0, 0);
        var a = new Circuit("A");
        var b = new Circuit("B");
        if (throughAnother)
        {
            a.Block(b.Sheet, "X1", 0, 0);
            b.Block(a.Sheet, "X1", 0, 0);
        }
        else
        {
            a.Block(a.Sheet, "X1", 0, 0);
            Load(b, "R9", 0, 0);
            b.Label("a", 0, 0);
        }

        top.Block(a.Sheet, "X1", 200, 0);

        Assert.Equal(throughAnother ? 2 : 1, Elaborate(top, a, b).Diagnostics.Count(d => d.Code == BlockChecks.Recursive && d.IsError));
        Assert.Contains(Check(top, a, b), d => d.Code == BlockChecks.Recursive);
        Assert.Contains(Elaborate(a, b).Diagnostics, d => d.Code == BlockChecks.Recursive); // also with no way in
        Assert.True(SheetHierarchy.WouldRecurse(Circuit.Document(top, a, b), a.Sheet.Id, a.Sheet.Id));
        Assert.True(SheetHierarchy.WouldRecurse(Circuit.Document(top, a, b), top.Sheet.Id, a.Sheet.Id));
        Assert.False(SheetHierarchy.WouldRecurse(Circuit.Document(top, a, b), a.Sheet.Id, top.Sheet.Id));
    }

    [Fact]
    public void A_wire_that_ends_where_a_pin_was_is_reported()
    {
        var (filter, _, _, _) = Filter();
        var top = Driven();
        var x1 = top.Block(filter.Sheet, "X1", 200, 0);
        top.Wire(0, 0, 200, 0);
        top.Wire(360, 0, 500, 0);
        Load(top, "R1", 500, 0);
        var lost = top.Wire(100, 32, 200, 32); // "in2" was here
        top.Label("b", 100, 32);

        var problem = Assert.Single(Check(top, filter), d => d.Code == BlockChecks.PinMismatch);

        Assert.Equal([x1.Id, lost.Id], problem.Objects);
        Assert.Contains("ports of sheet Filter", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_or_adding_a_port_does_not_move_the_other_pins()
    {
        Port PortAt(string name, PortDirection direction, GridPoint? pin) => new(ObjectId.NewId(), GridPoint.Origin, name, direction) { Pin = pin };
        var sheet = new Sheet(ObjectId.NewId(), "S").With([
            PortAt("a", PortDirection.Input, new(0, 0)),
            PortAt("c", PortDirection.Input, new(0, 64)), // b, at (0, 32), was removed
            PortAt("q", PortDirection.Output, new(160, 0)),
            PortAt("d", PortDirection.Input, null),
            PortAt("D", PortDirection.Input, null),
            PortAt("n", PortDirection.Output, null)]);

        Assert.Equal(
            [("a", new GridPoint(0, 0)), ("c", new(0, 64)), ("q", new(160, 0)), ("d", new(0, 96)), ("n", new(160, 32))],
            BlockPins.Of(sheet).Select(p => (p.Name, p.Position)));
    }

    /// <summary>What a project has as directives simulates the same once it moved off the sheets.</summary>
    [Fact]
    public void Parameters_and_models_off_the_sheet_give_the_same_statements()
    {
        var (filter, _, _, _) = Filter(directive: ".param R=1k Rb={R*2}");
        filter.Directive(".model DX D(IS=1f)");
        var top = Driven();
        top.Directive(".param Rtop=1Meg\n.param Cs=1M");
        top.Block(filter.Sheet, "X1", 0, 0, ("R", "{Rtop}"));
        Load(top, "R1", 160, 0);
        var before = Circuit.Document(top, filter);
        var after = new MoveDefinitions().Apply(before);

        Assert.Empty(after.Sheets.SelectMany(s => s.Directives));
        foreach (var dialect in new INetlistDialect[] { new LTspiceDialect(), new NgspiceDialect() })
        {
            string[] Statements(SchematicDocument document)
            {
                var written = dialect.Write(new Elaborator(ComponentCatalog.Basic).Elaborate(document, Circuit.Tran, "Blocks").Document);
                Assert.Empty(written.Diagnostics);
                return [.. written.Text.Split('\n').Select(l => l.Trim().ToUpperInvariant()).Where(l => l.Length > 0).Order(StringComparer.Ordinal)];
            }

            Assert.Equal(Statements(before), Statements(after));
        }
    }

    [Fact]
    public void A_value_for_a_parameter_the_sheet_does_not_have_is_reported()
    {
        var (filter, _, _, _) = Filter();
        var top = Driven();
        top.Block(filter.Sheet, "X1", 200, 0, ("Q", "2"));

        Assert.Contains(Check(top, filter), d => d.Code == BlockChecks.UnknownParameter && d.Message.Contains("has no parameter Q", StringComparison.Ordinal));
    }

    [Fact]
    public void Pins_joined_inside_a_block_must_be_joined_outside()
    {
        var c = new Circuit("Short");
        c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Port("a", 0, 0);
        c.Port("b", 0, 0);
        c.Port("gnd", 0, 64);
        var top = Driven();
        top.Block(c.Sheet, "X1", 200, 0);
        top.Block(c.Sheet, "X2", 600, 0);
        top.Label("a", 200, 0);
        top.Label("other", 200, 32);
        top.Label("other", 200, 64);
        top.Label("a", 600, 0);
        top.Label("a", 600, 32);
        top.Label("0", 600, 64);

        var result = Elaborate(top, c);

        Assert.Equal(["Pin b of X1", "Pin gnd of X1"],
            result.Diagnostics.Where(d => d.Code == NetlistCodes.PortsShorted).Select(d => d.Message[..d.Message.IndexOf(" is", StringComparison.Ordinal)]));
        Assert.Equal(["a", "port_b", "port_gnd"], Assert.Single(result.Document.Subcircuits).Ports);
    }

    [Fact]
    public void Designators_and_net_names_belong_to_their_block()
    {
        var (filter, _, _, _) = Filter();
        var top = Driven();
        top.Block(filter.Sheet, "X1", 200, 0);
        top.Label("a", 200, 0);
        top.Label("out", 360, 0); // also a net of the filter
        Load(top, "R1", 360, 0);  // also a part of the filter

        Assert.Empty(Elaborate(top, filter).Diagnostics);
        Assert.Empty(Check(top, filter));
    }

    [Fact]
    public void A_block_without_ports_still_has_a_node()
    {
        var bias = new Circuit("Bias");
        bias.Global("a", 0, 0);
        Load(bias, "R1", 0, 0);
        var top = Driven();
        top.Global("a", 0, 0);
        top.Block(bias.Sheet, "X1", 200, 0);

        var text = Netlist(Elaborate(top, bias));

        Assert.Contains("\nX1 0 Bias\n", text, StringComparison.Ordinal);
        Assert.Contains("\n.subckt Bias port_none\nR1 a 0 1k\n.ends Bias\n.global a\n", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".param R=1k", "R=1k", "")]
    [InlineData(".PARAM a=1, b = -2.5e-3 c=4k7", "a=1 b=-2.5e-3 c=4k7", "")]
    [InlineData(".param a=1\n+ b=2", "a=1 b=2", "")]
    [InlineData(".param t={if(a==1, 2, 3)} a=1", "a=1", ".param t={if(a==1, 2, 3)}")]
    [InlineData(".param x = 2*y + 1", "", ".param x = 2*y + 1")]
    [InlineData(".param R=1k\n.model D D(Is=1f)", "R=1k", ".model D D(Is=1f)")]
    [InlineData("* a comment with R=1k", "", "* a comment with R=1k")]
    public void Parameters_are_the_plain_numbers_of_param_directives(string text, string parameters, string rest)
    {
        var split = BlockParameters.Split(text);

        Assert.Equal(parameters, string.Join(' ', split.Parameters.Select(p => $"{p.Name}={p.Default}")));
        Assert.Equal(rest, split.Remaining);
    }

    [Fact]
    public void The_symbol_is_a_box_with_the_pins()
    {
        var (filter, _, _, _) = Filter();
        var catalog = new BlockCatalog(ComponentCatalog.Basic, Circuit.Document(filter));
        var reference = ComponentRef.ForSheet(filter.Sheet.Id).ToString();

        var symbol = catalog.FindSymbol(reference)!;

        Assert.Equal([("in", new GridPoint(0, 0)), ("out", new(160, 0))], symbol.Pins.Select(p => (p.Name, p.Position)));
        Assert.Equal(new GridRect(new(0, -28), new(160, 28)), symbol.Bounds);
        Assert.Equal("Filter", catalog.Find(reference)!.Description);
        Assert.NotNull(catalog.Find("melange-basic:resistor"));
    }

    [Fact]
    public void Everything_inside_blocks_is_saved_unless_the_user_chooses()
    {
        var (filter, _, _, _) = Filter();
        filter.Part("npn", "Q1", 300, 0, ("model", "NPN"));
        var top = Driven();
        top.Block(filter.Sheet, "X1", 200, 0);
        top.Block(filter.Sheet, "2nd", 600, 0);
        var document = Circuit.Document(top, filter);
        string[] Saves(SchematicDocument schematic, Analysis.SimulationProfile profile) =>
            [.. new LTspiceDialect().Write(new Elaborator(ComponentCatalog.Basic).Elaborate(schematic, profile, "t").Document).Text.Split('\n').Where(l => l.StartsWith(".save", StringComparison.Ordinal))];

        Assert.Equal(
            [".save V(*) I(*) Ix(*) Ic(*) Ib(*) Ie(*)", ".save V(X1:*) I(X1:*) Ix(X1:*) Ic(X1:*) Ib(X1:*) Ie(X1:*)", ".save V(X2nd:*) I(X2nd:*) Ix(X2nd:*) Ic(X2nd:*) Ib(X2nd:*) Ie(X2nd:*)"],
            Saves(document, Circuit.Tran));

        // The user's own names of what is inside a block work in the profile.
        Assert.Equal([".save V(a) I(X2nd:R1)"], Saves(document, Circuit.Tran with { Saves = ["V(a)", "I(2nd:R1)"] }));

        top.Directive(".save V(a)");
        Assert.Equal([".save V(a)"], Saves(Circuit.Document(top, filter), Circuit.Tran));
    }

    /// <summary>A sheet with a divider from each net of in[1:0] to the one of out[1:0].</summary>
    private static Circuit Pair()
    {
        var c = new Circuit("Pair");
        c.Port("in[1:0]", 0, 0);
        c.Wire(0, 0, 400, 0);
        c.Port("out[1:0]", 0, 300, PortDirection.Output);
        c.Wire(0, 300, 400, 300);
        for (var i = 0; i < 2; i++)
        {
            c.Add(new BusTap(ObjectId.NewId(), new GridPoint(100 * (i + 1), 0), new GridPoint((100 * (i + 1)) + 16, 16), $"{i}"));
            c.Part("resistor", $"R{i}", (100 * (i + 1)) + 16, 16, ("value", $"{i + 1}k"));
            c.Label($"out[{i}]", (100 * (i + 1)) + 16, 80);
        }

        return c;
    }

    [Fact]
    public void A_port_that_is_a_bus_has_a_node_for_each_net()
    {
        var pair = Pair();
        var top = Driven();
        top.Block(pair.Sheet, "X1", 200, 0);
        top.Label("b[1:0]", 200, 0);
        top.Label("c[0:1]", 360, 0); // joined by place: c[0] is out[1]
        top.Part("resistor", "R8", 0, 200, ("value", "1"));
        top.Label("a", 0, 200);
        top.Label("b[1]", 0, 264);
        top.Part("resistor", "R9", 100, 200, ("value", "1"));
        top.Label("a", 100, 200);
        top.Label("b[0]", 100, 264);
        Load(top, "R1", 500, 0);
        top.Label("c[0]", 500, 0);
        Load(top, "R2", 600, 0);
        top.Label("c[1]", 600, 0);

        var result = Elaborate(top, pair);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity > DiagnosticSeverity.Info);
        var ltspice = new LTspiceDialect();
        Golden.Verify("block-bus", "ltspice.net", ltspice.Write(new Elaborator(ComponentCatalog.Basic).Elaborate(Circuit.Document(top, pair), Circuit.Tran, "Blocks", ltspice).Document).Text);
        Golden.Verify("block-bus", "ngspice.cir", new NgspiceDialect().Write(result.Document).Text);
        Assert.Equal(["in[1:0]", "out[1:0]"], new BlockCatalog(ComponentCatalog.Basic, Circuit.Document(top, pair)).FindSymbol(ComponentRef.ForSheet(pair.Sheet.Id).ToString())!.Pins.Select(p => p.Name));
    }

    [Fact]
    public void A_bus_of_another_width_at_a_block_is_an_error()
    {
        var pair = Pair();
        var top = Driven();
        var block = top.Block(pair.Sheet, "X1", 200, 0);
        top.Label("b[3:0]", 200, 0);

        var problem = Assert.Single(Check(top, pair), d => d.Objects.Contains(block.Id));
        Assert.Equal("Pin in[1:0] of X1 has 2 nets, but the bus b[3:0] there has 4.", problem.Message);
        Assert.Equal([block.Id], problem.Objects);
    }

    [Fact]
    public void A_bus_with_nothing_on_it_is_one_warning()
    {
        var pair = Pair();
        var top = Driven();
        var block = top.Block(pair.Sheet, "X1", 200, 0);

        Assert.Equal(["X1 pin in[1:0] is not connected.", "X1 pin out[1:0] is not connected."], Check(top, pair).Where(d => d.Objects.Contains(block.Id)).Select(d => d.Message).Order(StringComparer.Ordinal));
        Assert.Equal(["Pin in[1:0] of X1 is not connected.", "Pin out[1:0] of X1 is not connected."], Elaborate(top, pair).Diagnostics.Where(d => d.Objects.Contains(block.Id)).Select(d => d.Message));
    }
}
