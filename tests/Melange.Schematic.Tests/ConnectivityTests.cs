using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class ConnectivityTests
{
    // Two-pin parts have pin 1 at the origin and pin 2 64 units below (at R0).
    private static readonly ComponentRef Resistor = ComponentRef.Parse("test:resistor");
    private static readonly ComponentRef Ground = ComponentRef.Parse("test:ground");
    private static readonly ComponentRef Unknown = ComponentRef.Parse("test:missing");

    private readonly Sheet _sheet = new(ObjectId.NewId(), "Main");
    private readonly List<SheetObject> _objects = [];

    private sealed class Resolver : IPinResolver
    {
        public ResolvedPins? Resolve(ComponentInstance component) => component.Definition.Name switch
        {
            "resistor" => new([new("1", GridPoint.Origin), new("2", new GridPoint(0, 64))]),
            "ground" => new([new("0", GridPoint.Origin)], IsGround: true),
            "jumper" => new([new("1", GridPoint.Origin), new("2", new GridPoint(0, 64))], IsJumper: true),
            "nc2" => new([new("NC", GridPoint.Origin), new("NC", new GridPoint(0, 64))]),
            _ => null,
        };
    }

    private ComponentInstance Part(string designator, int x, int y, ComponentRef? kind = null, Orientation orientation = default)
    {
        var part = new ComponentInstance(ObjectId.NewId(), kind ?? Resistor, designator, new GridPoint(x, y)) { Orientation = orientation };
        _objects.Add(part);
        return part;
    }

    private Wire Wire(int x1, int y1, int x2, int y2)
    {
        var wire = new Wire(ObjectId.NewId(), new GridPoint(x1, y1), new GridPoint(x2, y2));
        _objects.Add(wire);
        return wire;
    }

    private NetLabel Label(string name, int x, int y, LabelScope scope = LabelScope.Local)
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(x, y), name, scope);
        _objects.Add(label);
        return label;
    }

    private SchematicDocument Document() =>
        new AddObjects(_sheet.Id, [.. _objects]).Apply(new AddSheet(_sheet).Apply(SchematicDocument.Empty));

    private static ConnectivityResult Extract(SchematicDocument document) => new NetExtractor(new Resolver()).Extract(document);

    [Theory]
    [InlineData("a", "b", "b")]
    [InlineData("b", "a", "a")]
    [InlineData("a", null, "a")]
    [InlineData("a", "0", "0")]
    [InlineData("0", "a", "0")]
    public void A_jumper_joins_two_nets_under_the_name_at_its_second_pin(string first, string? second, string name)
    {
        Part("J1", 0, 0, ComponentRef.Parse("test:jumper"));
        Part("R1", 0, 64);
        Label(first, 0, 0);
        if (second is not null)
        {
            Label(second, 0, 64);
        }

        var result = Extract(Document());

        Assert.Empty(result.Diagnostics);
        Assert.Equal(name, Assert.Single(result.Nets, n => n.Pins.Length > 1).Name);
        Assert.Equal(2, result.Nets.Length); // and the free end of R1
    }

    [Fact]
    public void Jumpers_in_a_row_keep_the_last_name()
    {
        Part("J1", 0, 0, ComponentRef.Parse("test:jumper"));
        Part("J2", 0, 64, ComponentRef.Parse("test:jumper"));
        Label("a", 0, 0);
        Label("c", 0, 64);
        Label("b", 0, 128);

        var result = Extract(Document());

        Assert.Empty(result.Diagnostics);
        Assert.Equal("b", Assert.Single(result.Nets).Name);
    }

    [Fact]
    public void Series_circuit_has_one_net_per_junction()
    {
        // R1 from (0,0) to (0,64), R2 from (0,64) to (0,128) by touching pins, R3 joined by a wire.
        var r1 = Part("R1", 0, 0);
        var r2 = Part("R2", 0, 64);
        var r3 = Part("R3", 100, 128);
        var wire = Wire(0, 128, 100, 128);

        var result = Extract(Document());

        Assert.Same(result.NetOf(r1.Id, 1), result.NetOf(r2.Id, 0));
        Assert.Same(result.NetOf(r2.Id, 1), result.NetOf(r3.Id, 0));
        Assert.NotSame(result.NetOf(r1.Id, 0), result.NetOf(r1.Id, 1));
        Assert.Contains(wire.Id, result.NetOf(r3.Id, 0)!.Objects);
        Assert.Equal(4, result.Nets.Length);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Wire_end_on_another_wire_forms_a_T_junction()
    {
        var r1 = Part("R1", 0, -64); // pin 2 at (0,0)
        var r2 = Part("R2", 50, 100); // pin 1 at (50,100)
        Wire(0, 0, 100, 0); // horizontal
        Wire(50, 0, 50, 100); // ends on the inside of the horizontal wire

        var result = Extract(Document());

        Assert.Same(result.NetOf(r1.Id, 1), result.NetOf(r2.Id, 0));
    }

    [Fact]
    public void Pin_on_the_inside_of_a_wire_connects()
    {
        var r1 = Part("R1", 50, -64); // pin 2 at (50,0)
        var r2 = Part("R2", 100, 0); // pin 1 at (100,0)
        Wire(0, 0, 100, 0);

        var result = Extract(Document());

        Assert.Same(result.NetOf(r1.Id, 1), result.NetOf(r2.Id, 0));
    }

    [Fact]
    public void Crossing_wires_do_not_connect()
    {
        var r1 = Part("R1", -50, -64); // pin 2 at (-50,0)
        var r2 = Part("R2", 0, -114); // pin 2 at (0,-50)
        Wire(-50, 0, 50, 0);
        Wire(0, -50, 0, 50);

        var result = Extract(Document());

        Assert.NotSame(result.NetOf(r1.Id, 1), result.NetOf(r2.Id, 1));
    }

    [Fact]
    public void Labels_with_the_same_name_join_and_name_the_net()
    {
        var r1 = Part("R1", 0, 0);
        var r2 = Part("R2", 200, 0);
        Label("out", 0, 64);
        Label("OUT", 200, 64);

        var result = Extract(Document());

        var net = result.NetOf(r1.Id, 1);
        Assert.Same(net, result.NetOf(r2.Id, 1));
        Assert.Equal(NetNameSource.Label, net!.NameSource);
        Assert.Equal("OUT", net.Name, ignoreCase: true);
    }

    [Theory]
    [InlineData("ground symbol")]
    [InlineData("0")]
    [InlineData("GND")]
    [InlineData("gnd")]
    public void Ground_is_node_0(string how)
    {
        var r1 = Part("R1", 0, 0);
        if (how == "ground symbol")
        {
            Part("G1", 0, 64, Ground);
        }
        else
        {
            Label(how, 0, 64);
        }

        var result = Extract(Document());

        var net = result.NetOf(r1.Id, 1)!;
        Assert.True(net.IsGround);
        Assert.Equal("0", net.Name);
        Assert.Same(net, result.Nets[0]);
    }

    [Fact]
    public void Several_grounds_are_one_net()
    {
        var r1 = Part("R1", 0, 0);
        Part("G1", 0, 64, Ground);
        Part("G2", 0, 0, Ground);
        Label("GND", 500, 500);

        var result = Extract(Document());

        Assert.Same(result.NetOf(r1.Id, 0), result.NetOf(r1.Id, 1));
        Assert.Single(result.Nets, n => n.IsGround);
    }

    [Fact]
    public void Unconnected_pin_is_a_net_of_its_own()
    {
        var r1 = Part("R1", 0, 0);
        Part("G1", 0, 64, Ground);

        var result = Extract(Document());

        var net = result.NetOf(r1.Id, 0)!;
        Assert.Equal([new PinRef(r1.Id, 0)], net.Pins);
        Assert.Empty(net.Objects);
        Assert.Equal(NetNameSource.Auto, net.NameSource);
    }

    [Fact]
    public void Orientation_moves_the_pins()
    {
        var r1 = Part("R1", 0, 0, orientation: Orientation.R90); // pin 2 at (-64,0)
        var r2 = Part("R2", -64, 0);

        var result = Extract(Document());

        Assert.Same(result.NetOf(r1.Id, 1), result.NetOf(r2.Id, 0));
    }

    [Fact]
    public void Auto_names_do_not_change_when_an_unrelated_part_is_added()
    {
        var r1 = Part("R1", 0, 0);
        var r2 = Part("R2", 0, 64);
        Part("G1", 0, 128, Ground);
        var before = Extract(Document());

        // A new part far away, made after the others, so it has the highest ObjectId.
        var r3 = new ComponentInstance(ObjectId.NewId(), Resistor, "R3", new GridPoint(1000, 1000));
        var after = Extract(new AddObjects(_sheet.Id, [r3]).Apply(Document()));

        foreach (var pin in new[] { new PinRef(r1.Id, 0), new PinRef(r1.Id, 1), new PinRef(r2.Id, 1) })
        {
            Assert.Equal(before.NetOf(pin)!.Name, after.NetOf(pin)!.Name);
        }

        Assert.Equal(["0", "N001", "N002", "N003", "N004"], after.Nets.Select(n => n.Name));
    }

    [Fact]
    public void Label_names_win_over_auto_names_and_stay_unique()
    {
        var r1 = Part("R1", 0, 0);
        Label("N001", 0, 0);
        Part("R2", 100, 0);

        var result = Extract(Document());

        Assert.Equal("N001", result.NetOf(r1.Id, 0)!.Name);
        Assert.Equal(result.Nets.Length, result.Nets.Select(n => n.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain(result.Nets.Where(n => n.NameSource == NetNameSource.Auto), n => n.Name == "N001");
    }

    [Fact]
    public void Repeated_pin_names_are_fine()
    {
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("test:nc2"), "U1", GridPoint.Origin);
        _objects.Add(part);

        var result = Extract(Document());

        Assert.NotSame(result.NetOf(part.Id, 0), result.NetOf(part.Id, 1));
    }

    [Theory]
    [InlineData("label")]
    [InlineData("port")]
    public void Name_shorted_to_ground_is_a_warning(string kind)
    {
        Part("R1", 0, 0);
        Part("G1", 0, 0, Ground);
        _objects.Add(kind == "label"
            ? new NetLabel(ObjectId.NewId(), GridPoint.Origin, "VCC")
            : new Port(ObjectId.NewId(), GridPoint.Origin, "VCC"));

        var result = Extract(Document());

        Assert.Equal(NetExtractor.MultipleNamesCode, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("GND")]
    public void Port_named_ground_is_node_0(string name)
    {
        var r1 = Part("R1", 0, 0);
        _objects.Add(new Port(ObjectId.NewId(), GridPoint.Origin, name));

        var result = Extract(Document());

        Assert.True(result.NetOf(r1.Id, 0)!.IsGround);
        Assert.DoesNotContain(result.Nets, n => n.Name.StartsWith("0_", StringComparison.Ordinal));
    }

    [Fact]
    public void Global_label_keeps_its_name_when_a_local_label_clashes()
    {
        var sheet2 = new Sheet(ObjectId.NewId(), "Second");
        var local = new NetLabel(ObjectId.NewId(), GridPoint.Origin, "VCC"); // made first: lower id
        var r1 = Part("R1", 0, 0);
        Label("VCC", 0, 0, LabelScope.Global);
        var r2 = new ComponentInstance(ObjectId.NewId(), Resistor, "R2", GridPoint.Origin);
        var document = new AddObjects(sheet2.Id, [r2, local]).Apply(new AddSheet(sheet2).Apply(Document()));

        var result = Extract(document);

        Assert.Equal("VCC", result.NetOf(r1.Id, 0)!.Name);
        Assert.Equal("VCC_2", result.NetOf(r2.Id, 0)!.Name);
        Assert.Equal(NetExtractor.NameClashCode, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Net_keys_do_not_depend_on_which_wire_was_redrawn()
    {
        var r1 = Part("R1", 0, 0);
        Wire(0, 0, -100, 0);
        var w2 = Wire(0, 64, -100, 64);
        var before = Extract(Document());

        // Redraw the first wire: it gets a newer id than the second one.
        _objects.RemoveAt(1);
        Wire(0, 0, -100, 0);
        var after = Extract(Document());

        Assert.Equal(new NetKey(w2.Id), after.NetOf(r1.Id, 1)!.Key);
        Assert.Equal(before.NetOf(r1.Id, 1)!.Key, after.NetOf(r1.Id, 1)!.Key);
        Assert.Equal(after.Nets.Length, after.Nets.Select(n => n.Key).Distinct().Count());
    }

    [Fact]
    public void ClearCache_recomputes()
    {
        Part("R1", 0, 0);
        var document = Document();
        var extractor = new NetExtractor(new Resolver());
        var first = extractor.Extract(document);

        extractor.ClearCache();

        Assert.NotSame(first, extractor.Extract(document));
    }

    [Fact]
    public void Two_names_on_one_net_are_a_warning()
    {
        Part("R1", 0, 0);
        Label("IN", 0, 0);
        Label("VIN", 0, 0);

        var result = Extract(Document());

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NetExtractor.MultipleNamesCode, diagnostic.Code);
        Assert.Equal(2, diagnostic.Objects.Count);
    }

    [Fact]
    public void Unknown_component_is_reported()
    {
        var part = Part("U1", 0, 0, Unknown);

        var result = Extract(Document());

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NetExtractor.UnknownComponentCode, diagnostic.Code);
        Assert.Equal([part.Id], diagnostic.Objects);
    }

    [Fact]
    public void Results_are_cached_per_snapshot()
    {
        Part("R1", 0, 0);
        var document = Document();
        var extractor = new NetExtractor(new Resolver());

        Assert.Same(extractor.Extract(document), extractor.Extract(document));
    }

    [Fact]
    public void Global_labels_join_across_sheets_and_local_ones_do_not()
    {
        var sheet2 = new Sheet(ObjectId.NewId(), "Second");
        var r1 = Part("R1", 0, 0);
        Label("VCC", 0, 0, LabelScope.Global);
        Label("LOCAL", 0, 64);
        var r2 = new ComponentInstance(ObjectId.NewId(), Resistor, "R2", GridPoint.Origin);
        var document = new AddObjects(sheet2.Id,
        [
            r2,
            new NetLabel(ObjectId.NewId(), GridPoint.Origin, "VCC", LabelScope.Global),
            new NetLabel(ObjectId.NewId(), new GridPoint(0, 64), "LOCAL"),
        ]).Apply(new AddSheet(sheet2).Apply(Document()));

        var result = Extract(document);

        Assert.Same(result.NetOf(r1.Id, 0), result.NetOf(r2.Id, 0));
        Assert.Equal(NetNameSource.GlobalLabel, result.NetOf(r1.Id, 0)!.NameSource);
        Assert.NotSame(result.NetOf(r1.Id, 1), result.NetOf(r2.Id, 1));
        Assert.NotEqual(result.NetOf(r1.Id, 1)!.Name, result.NetOf(r2.Id, 1)!.Name, StringComparer.OrdinalIgnoreCase);
    }
}
