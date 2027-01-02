using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

/// <summary>Buses: wires that are several nets, and the taps that take single ones off them.</summary>
public class BusTests
{
    private readonly Sheet _sheet = new(ObjectId.NewId(), "Main");
    private readonly List<SheetObject> _objects = [];

    /// <summary>A resistor has pin 1 at its origin and pin 2 64 below; "bus4" has the pin Q[3:0] at its origin and EN 64 below.</summary>
    private sealed class Resolver : IPinResolver
    {
        private static readonly BusName _q = new("Q", 3, 0);

        public ResolvedPins? Resolve(ComponentInstance component) => component.Definition.Name == "bus4"
            ? new([.. _q.Nets.Select((n, i) => new ResolvedPin(n, GridPoint.Origin, new BusBit(_q, i))), new("EN", new GridPoint(0, 64))])
            : new([new("1", GridPoint.Origin), new("2", new GridPoint(0, 64))]);
    }

    private T Add<T>(T item) where T : SheetObject
    {
        _objects.Add(item);
        return item;
    }

    private ComponentInstance Part(string name, int x, int y, string kind = "resistor") => Add(new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("test:" + kind), name, new GridPoint(x, y)));

    private Wire Wire(int x1, int y1, int x2, int y2) => Add(new Wire(ObjectId.NewId(), new GridPoint(x1, y1), new GridPoint(x2, y2)));

    private NetLabel Label(string name, int x, int y) => Add(new NetLabel(ObjectId.NewId(), new GridPoint(x, y), name));

    private BusTap Tap(string? nets, int x, int y) => Add(new BusTap(ObjectId.NewId(), new GridPoint(x, y), new GridPoint(x + 16, y + 16), nets));

    private SchematicDocument Document() => new AddObjects(_sheet.Id, [.. _objects]).Apply(new AddSheet(_sheet).Apply(SchematicDocument.Empty));

    private ConnectivityResult Extract() => new NetExtractor(new Resolver()).Extract(Document());

    private static string Names(ConnectivityResult result, ComponentInstance part) => string.Join(' ', Enumerable.Range(0, 5).Select(i => result.NetOf(part.Id, i)?.Name).OfType<string>());

    [Fact]
    public void A_bus_and_its_single_nets_are_the_same_nets()
    {
        var bus = Wire(0, 0, 0, 320);
        Label("D[3:0]", 0, 0);
        var tap = Tap("2", 0, 64);
        var (r1, r2, r3) = (Part("R1", 16, 80), Part("R2", 500, 0), Part("R3", 600, 0));
        Label("D[2]", 500, 0);
        Label("d[1]", 600, 0);

        var result = Extract();

        Assert.Empty(result.Diagnostics);
        Assert.Equal("D[2]", result.NetOf(r1.Id, 0)!.Name);
        Assert.Same(result.NetOf(r1.Id, 0), result.NetOf(r2.Id, 0));
        Assert.Equal("D[1]", result.NetOf(r3.Id, 0)!.Name, ignoreCase: true);
        Assert.Equal(["D[3]", "D[2]", "D[1]", "D[0]"], result.BusOf(bus.Id)!.Nets.Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("D[3:0]", result.BusOf(bus.Id)!.Title);
        Assert.Null(result.NetAt(bus.Id));
        Assert.Same(result.NetOf(r1.Id, 0), result.NetAt(tap.Id));
    }

    [Fact]
    public void Buses_join_net_by_net_in_their_order()
    {
        Wire(0, 0, 320, 0);
        Label("A[0:3]", 0, 0);
        var x = Part("X1", 320, 0, "bus4");

        var result = Extract();

        Assert.Empty(result.Diagnostics);
        Assert.Equal("A[0] A[1] A[2] A[3]", Names(result, x)[..^5]);
    }

    [Fact]
    public void A_pin_makes_its_wire_a_bus_and_a_tap_goes_by_its_numbers()
    {
        var wire = Wire(0, 0, 320, 0);
        var x = Part("X1", 0, 0, "bus4");
        Tap("3", 160, 0);
        var r = Part("R1", 176, 16);

        var result = Extract();

        Assert.Empty(result.Diagnostics);
        Assert.Same(result.NetOf(x.Id, 0), result.NetOf(r.Id, 0));
        Assert.False(result.BusOf(wire.Id)!.IsNamed);
        Assert.Equal(4, result.BusOf(wire.Id)!.Nets.Distinct().Count());
    }

    [Fact]
    public void A_tap_can_take_several_nets()
    {
        Wire(0, 0, 0, 320);
        Label("D[7:0]", 0, 0);
        Tap("7:4", 0, 64);
        var wire = Wire(16, 80, 320, 80);
        var x = Part("X1", 320, 80, "bus4");

        var result = Extract();

        Assert.Empty(result.Diagnostics);
        Assert.Equal("D[7] D[6] D[5] D[4]", string.Join(' ', result.BusOf(wire.Id)!.Nets.Select(n => n.Name)));
        Assert.StartsWith("D[7] D[6] D[5] D[4]", Names(result, x), StringComparison.Ordinal);
    }

    [Fact]
    public void A_tap_without_a_number_goes_by_the_label_of_its_wire()
    {
        Wire(0, 0, 0, 320);
        Label("D[3:0]", 0, 0);
        Tap(null, 0, 64);
        Wire(16, 80, 160, 80);
        Label("D[1]", 160, 80);
        var wrong = Tap(null, 0, 128);
        Wire(16, 144, 160, 144);
        Label("E", 160, 144);

        var problem = Assert.Single(Extract().Diagnostics);

        Assert.Equal((NetExtractor.BusTapCode, DiagnosticSeverity.Warning), (problem.Code, problem.Severity));
        Assert.Equal([wrong.Id], problem.Objects);
    }

    [Theory]
    [InlineData("label", "E[7:0] has 8 nets, but its wire is the bus D[3:0], which has 4.")]
    [InlineData("single label", "E is a single net, but its wire is the bus D[3:0], which has 4 nets. Take one off with a bus tap.")]
    [InlineData("pin", "Pin 1 of R1 is a single net, but the bus D[3:0] is on it, which has 4 nets. Take one off with a bus tap.")]
    [InlineData("bus pin", "Pin Q[3:0] of X1 has 4 nets, but the bus D[1:0] there has 2.")]
    [InlineData("missing net", "The bus D[3:0] has no net 9.")]
    [InlineData("no bus", "The tap for net 1 is not on a bus. Put it on a wire with a label such as D[7:0].")]
    [InlineData("tap", "The tap takes 2 nets off the bus D[3:0], but its wire is the bus E[3:0], which has 4 nets.")]
    public void What_does_not_match_is_reported_where_it_is(string kind, string message)
    {
        Wire(0, 0, 0, 320);
        if (kind != "no bus")
        {
            Label(kind == "bus pin" ? "D[1:0]" : "D[3:0]", 0, 0);
        }

        SheetObject culprit = kind switch
        {
            "label" => Label("E[7:0]", 0, 320),
            "single label" => Label("E", 0, 320),
            "pin" => Part("R1", 0, 320),
            "bus pin" => Part("X1", 0, 320, "bus4"),
            "missing net" => Tap("9", 0, 64),
            "no bus" => Tap("1", 0, 64),
            _ => Tap("1:0", 0, 64),
        };
        if (kind == "tap")
        {
            Label("E[3:0]", 16, 80);
        }

        var problem = Assert.Single(Extract().Diagnostics);

        Assert.Equal(message, problem.Message);
        Assert.True(problem.IsError);
        Assert.Equal([culprit.Id], problem.Objects);
    }

    [Fact]
    public void A_net_of_a_bus_is_found_again_after_its_bus_was_renamed()
    {
        Wire(0, 0, 0, 320);
        var label = Label("D[3:0]", 0, 0);
        Wire(500, 0, 600, 0);
        Label("D[2]", 500, 0);
        var before = Document();
        var nets = new NetExtractor(new Resolver());

        var after = new RenameNet(_sheet.Id, label.Id, "Q[3:0]").Apply(before);

        Assert.Equal(["Q[2]", "Q[3:0]"], after.Sheets[0].Labels.Select(l => l.Name).Order(StringComparer.Ordinal));
        foreach (var net in nets.Extract(before).Nets)
        {
            Assert.Equal(net.Name.Replace('D', 'Q'), nets.Extract(after).NetOf(net.Key)!.Name);
        }
    }

    [Fact]
    public void Wires_know_which_of_them_are_buses()
    {
        var bus = Wire(0, 0, 0, 320);
        var onward = Wire(0, 320, 320, 320);
        Label("D[3:0]", 0, 0);
        Tap("1", 0, 64);
        var single = Wire(16, 80, 160, 80);
        Tap("1:0", 0, 128);
        var part = Wire(16, 144, 160, 144);

        var buses = SheetBuses.Compute(Document().Sheets[0], new Resolver());

        Assert.Equal((true, true, false, true), (buses.IsBus(bus.Id), buses.IsBus(onward.Id), buses.IsBus(single.Id), buses.IsBus(part.Id)));
        Assert.Equal(new BusName("D", 3, 0), buses.NameOf(onward.Id));
    }

    [Fact]
    public void Taps_go_along_with_their_bus_and_pull_their_wires()
    {
        var bus = Wire(0, 0, 0, 320);
        var tap = Tap("1", 0, 64);
        var wire = Wire(16, 80, 160, 80);
        Part("R1", 160, 80);

        var sheet = DragObjects.Plan(Document().Sheets[0], [bus.Id], new GridPoint(-32, 0), new Resolver()).ApplyTo(Document().Sheets[0]);

        Assert.Equal((new GridPoint(-32, 64), new GridPoint(-16, 80)), (sheet.Get<BusTap>(tap.Id).BusEnd, sheet.Get<BusTap>(tap.Id).NetEnd));
        Assert.True(sheet.Get<Wire>(wire.Id).Segment.HasEndpoint(new GridPoint(-16, 80)));
        Assert.True(sheet.Get<Wire>(wire.Id).Segment.HasEndpoint(new GridPoint(160, 80)));
    }

    [Fact]
    public void The_nets_of_a_tap_are_checked_when_they_change()
    {
        var tap = Tap("1", 0, 0);
        var document = Document();

        Assert.Equal("7:4", new SetBusTap(_sheet.Id, tap.Id, "7:4").Apply(document).Sheets[0].Get<BusTap>(tap.Id).Nets);
        Assert.Null(new SetBusTap(_sheet.Id, tap.Id, null).Apply(document).Sheets[0].Get<BusTap>(tap.Id).Nets);
        Assert.Throws<EditException>(() => new SetBusTap(_sheet.Id, tap.Id, "a").Apply(document));
    }
}
