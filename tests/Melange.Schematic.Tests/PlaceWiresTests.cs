using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class PlaceWiresTests
{
    private static readonly ComponentRef Resistor = ComponentRef.Parse("test:resistor");

    private sealed class Resolver : IPinResolver
    {
        public ResolvedPins? Resolve(ComponentInstance component) => new([new("1", GridPoint.Origin), new("2", new GridPoint(0, 64))]);
    }

    private static GridSegment S(int ax, int ay, int bx, int by) => new(new GridPoint(ax, ay), new GridPoint(bx, by));

    private static Wire W(int ax, int ay, int bx, int by) => new(ObjectId.NewId(), new GridPoint(ax, ay), new GridPoint(bx, by));

    private static Sheet SheetWith(params SheetObject[] items) => new Sheet(ObjectId.NewId(), "Main").With(items);

    private static ConnectivityResult Nets(Sheet sheet) =>
        new NetExtractor(new Resolver()).Extract(SchematicDocument.Empty.AddSheet(new Sheet(sheet.Id, sheet.Name)).ReplaceSheet(sheet));

    private static HashSet<GridSegment> Segments(Sheet sheet) => sheet.Wires.Select(w => w.Segment).ToHashSet();

    [Fact]
    public void Ending_on_a_wire_splits_it_and_joins_the_net()
    {
        var bus = W(0, 0, 128, 0);
        var r1 = new ComponentInstance(ObjectId.NewId(), Resistor, "R1", new GridPoint(64, 64));
        var sheet = SheetWith(bus, r1);

        var after = PlaceWires.Plan(sheet, [S(64, 64, 64, 0)]).ApplyTo(sheet);

        Assert.Equal(new HashSet<GridSegment> { S(0, 0, 64, 0), S(64, 0, 128, 0), S(64, 64, 64, 0) }, Segments(after));
        Assert.Equal(S(0, 0, 64, 0), after.Get<Wire>(bus.Id).Segment);
        Assert.Single(Nets(after).Nets, n => n.Pins.Contains(new PinRef(r1.Id, 0)) && n.Objects.Contains(bus.Id));
    }

    [Fact]
    public void A_new_wire_through_an_existing_end_is_split_there()
    {
        var stub = W(64, -64, 64, 0);
        var sheet = SheetWith(stub);

        var after = PlaceWires.Plan(sheet, [S(0, 0, 128, 0)]).ApplyTo(sheet);

        Assert.Equal(new HashSet<GridSegment> { S(64, -64, 64, 0), S(0, 0, 64, 0), S(64, 0, 128, 0) }, Segments(after));
        Assert.Single(Nets(after).Nets);
    }

    [Fact]
    public void Crossing_wires_stay_whole_and_apart()
    {
        var across = W(-64, 0, 64, 0);
        var sheet = SheetWith(across);

        var after = PlaceWires.Plan(sheet, [S(0, -64, 0, 64)]).ApplyTo(sheet);

        Assert.Equal(new HashSet<GridSegment> { S(-64, 0, 64, 0), S(0, -64, 0, 64) }, Segments(after));
        Assert.Equal(2, Nets(after).Nets.Length);
    }

    [Fact]
    public void A_wire_with_corners_is_one_undo_step()
    {
        var test = new TestDocument();
        var sheet = test.CurrentSheet;
        var edit = PlaceWires.Plan(sheet, [S(0, 128, 64, 128), S(64, 128, 64, 192), S(64, 192, 64, 192)]);

        test.History.Execute(edit);

        Assert.Equal("Add wire", test.History.UndoLabel);
        Assert.Equal(3, test.CurrentSheet.Wires.Count());
        test.History.Undo();
        Assert.Single(test.CurrentSheet.Wires);
    }

    [Fact]
    public void Several_ends_on_one_wire_cut_it_in_order()
    {
        var bus = W(256, 0, 0, 0); // Stored right to left.
        var sheet = SheetWith(bus);

        var after = PlaceWires.Plan(sheet, [S(64, 0, 64, 64), S(192, 0, 192, 64)]).ApplyTo(sheet);

        Assert.Equal(S(256, 0, 192, 0), after.Get<Wire>(bus.Id).Segment);
        Assert.Contains(S(192, 0, 64, 0), Segments(after));
        Assert.Contains(S(64, 0, 0, 0), Segments(after));
        Assert.Equal(5, after.Wires.Count());
    }

    [Fact]
    public void Nothing_to_add_is_rejected()
    {
        var sheet = SheetWith();

        Assert.Throws<EditException>(() => PlaceWires.Plan(sheet, [S(0, 0, 0, 0)]).ApplyTo(sheet));
    }

    [Theory]
    [InlineData("OUT1", "OUT2")]
    [InlineData("D9", "D10")]
    [InlineData("VCC", "VCC")]
    [InlineData("N099", "N100")]
    public void Names_count_up(string name, string next) => Assert.Equal(next, Designators.Increment(name));

    [Fact]
    public void Designators_take_the_lowest_free_number() =>
        Assert.Equal("R3", Designators.Next("R", ["R1", "r2", "R4", "C3"]));
}
