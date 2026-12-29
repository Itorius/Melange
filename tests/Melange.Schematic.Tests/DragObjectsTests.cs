using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class DragObjectsTests
{
    private static readonly ComponentRef Part = ComponentRef.Parse("test:two-pin");

    // A vertical two-pin part: pins at its origin and 64 below.
    private sealed class TwoPins : IPinResolver
    {
        public ResolvedPins? Resolve(ComponentInstance component) => new([new("1", GridPoint.Origin), new("2", new GridPoint(0, 64))]);
    }

    private static Wire W(int ax, int ay, int bx, int by) => new(ObjectId.NewId(), new GridPoint(ax, ay), new GridPoint(bx, by));

    private static ComponentInstance Part1(int x, int y) => new(ObjectId.NewId(), Part, "X1", new GridPoint(x, y));

    private static Sheet SheetWith(params SheetObject[] items) => new Sheet(ObjectId.NewId(), "s").With(items);

    private static Sheet Drag(Sheet sheet, GridPoint delta, params SheetObject[] dragged) =>
        DragObjects.Plan(sheet, dragged.Select(d => d.Id), delta, new TwoPins()).ApplyTo(sheet);

    private static IEnumerable<GridSegment> Segments(Sheet sheet) => sheet.Wires.Select(w => w.Segment);

    [Fact]
    public void A_wire_on_a_pin_slides_along_its_own_direction()
    {
        var part = Part1(0, 0);
        var wire = W(-128, 0, 0, 0);

        var after = Drag(SheetWith(part, wire), new GridPoint(32, 0), part);

        Assert.Equal(new GridPoint(32, 0), after.Get<ComponentInstance>(part.Id).Position);
        Assert.Equal(new GridSegment(new GridPoint(-128, 0), new GridPoint(32, 0)), after.Get<Wire>(wire.Id).Segment);
        Assert.Single(after.Wires);
    }

    [Fact]
    public void A_sideways_drag_adds_a_bend_so_wires_stay_orthogonal()
    {
        var part = Part1(0, 0);
        var wire = W(-128, 0, 0, 0);

        var after = Drag(SheetWith(part, wire), new GridPoint(32, 48), part);

        Assert.Equal(new GridSegment(new GridPoint(-128, 0), new GridPoint(32, 0)), after.Get<Wire>(wire.Id).Segment);
        Assert.Contains(new GridSegment(new GridPoint(32, 0), new GridPoint(32, 48)), Segments(after));
        Assert.All(after.Wires, w => Assert.True(w.Segment.IsHorizontal || w.Segment.IsVertical));
    }

    [Fact]
    public void The_moved_end_keeps_its_place_when_the_wire_was_stored_backwards()
    {
        var part = Part1(0, 0);
        var wire = W(0, 0, -128, 0); // A is on the pin.

        var after = Drag(SheetWith(part, wire), new GridPoint(32, 0), part);

        var moved = after.Get<Wire>(wire.Id);
        Assert.Equal(new GridPoint(32, 0), moved.A);
        Assert.Equal(new GridPoint(-128, 0), moved.B);
    }

    [Fact]
    public void A_wire_between_two_dragged_parts_moves_whole()
    {
        var top = Part1(0, 0);
        var bottom = Part1(128, 0);
        var wire = W(0, 64, 128, 64); // From top's pin 2 to bottom's pin 2.

        var after = Drag(SheetWith(top, bottom, wire), new GridPoint(16, 16), top, bottom);

        Assert.Equal(new GridSegment(new GridPoint(16, 80), new GridPoint(144, 80)), after.Get<Wire>(wire.Id).Segment);
        Assert.Single(after.Wires);
    }

    [Fact]
    public void Wires_not_touching_the_selection_stay()
    {
        var part = Part1(0, 0);
        var other = W(256, 256, 512, 256);

        var after = Drag(SheetWith(part, other), new GridPoint(64, 64), part);

        Assert.Equal(other, after.Get<Wire>(other.Id));
    }

    [Fact]
    public void A_diagonal_wire_just_follows()
    {
        var part = Part1(0, 0);
        var wire = W(-64, -64, 0, 0);

        var after = Drag(SheetWith(part, wire), new GridPoint(16, 32), part);

        Assert.Equal(new GridSegment(new GridPoint(-64, -64), new GridPoint(16, 32)), after.Get<Wire>(wire.Id).Segment);
        Assert.Single(after.Wires);
    }

    [Fact]
    public void Dragged_wires_and_labels_pull_attached_wires_too()
    {
        var dragged = W(0, 0, 0, 64);
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(256, 0), "OUT");
        var fromWire = W(0, 64, 128, 64);
        var fromLabel = W(256, 0, 256, 128);

        var after = Drag(SheetWith(dragged, label, fromWire, fromLabel), new GridPoint(0, 16), dragged, label);

        Assert.Equal(fromWire, after.Get<Wire>(fromWire.Id));
        Assert.Contains(new GridSegment(new GridPoint(0, 64), new GridPoint(0, 80)), Segments(after));
        Assert.Equal(new GridSegment(new GridPoint(256, 16), new GridPoint(256, 128)), after.Get<Wire>(fromLabel.Id).Segment);
    }

    [Theory]
    [InlineData("pin")]
    [InlineData("wire end")]
    [InlineData("middle of a wire")]
    [InlineData("port")]
    [InlineData("inside")]
    public void A_dragged_label_leaves_a_wire_that_is_connected_there(string there)
    {
        var at = new GridPoint(0, 0);
        var label = new NetLabel(ObjectId.NewId(), at, "OUT");
        var wire = there == "inside" ? W(-128, 0, 128, 0) : W(-128, 0, 0, 0);
        SheetObject[] other = there switch
        {
            "pin" => [Part1(0, 0)],
            "wire end" => [W(0, 0, 0, 64)],
            "middle of a wire" => [W(0, -64, 0, 64)],
            "port" => [new Port(ObjectId.NewId(), at, "P")],
            _ => [],
        };
        var sheet = SheetWith([label, wire, .. other]);

        var after = Drag(sheet, new GridPoint(-32, 0), label);

        Assert.Equal(new GridPoint(-32, 0), after.Get<NetLabel>(label.Id).Anchor);
        Assert.Equal(sheet.With([label with { Anchor = new GridPoint(-32, 0) }]), after);
    }

    [Fact]
    public void A_label_dragged_with_its_part_keeps_the_wire_on_the_pin()
    {
        var part = Part1(0, 0);
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(0, 0), "OUT");
        var wire = W(-128, 0, 0, 0);

        var after = Drag(SheetWith(part, label, wire), new GridPoint(32, 0), part, label);

        Assert.Equal(new GridPoint(32, 0), after.Get<Wire>(wire.Id).B);
        Assert.Equal(new GridPoint(32, 0), after.Get<NetLabel>(label.Id).Anchor);
    }

    [Theory]
    [InlineData(0, 0, 32, 48, 32, 48)] // On the pin: goes with it.
    [InlineData(-64, 0, 32, 48, -64, 0)] // Along the wire, which still reaches it.
    [InlineData(-32, 0, -64, 48, -64, 0)] // The wire got too short: to its new corner.
    [InlineData(-128, 0, 32, 48, -128, 0)] // At the end that stays.
    [InlineData(0, 64, 32, 48, 32, 112)] // On a pin without a wire.
    public void A_label_stays_on_what_it_names_when_a_part_is_dragged(int x, int y, int dx, int dy, int afterX, int afterY)
    {
        var part = Part1(0, 0);
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(x, y), "OUT");

        var after = Drag(SheetWith(part, W(-128, 0, 0, 0), label), new GridPoint(dx, dy), part);

        Assert.Equal(new GridPoint(afterX, afterY), after.Get<NetLabel>(label.Id).Anchor);
    }

    [Fact]
    public void A_label_goes_with_a_dragged_wire_but_stays_with_a_part_that_stays()
    {
        var wire = W(-128, 0, 0, 0);
        var middle = new NetLabel(ObjectId.NewId(), new GridPoint(-64, 0), "MID");
        var onPart = new NetLabel(ObjectId.NewId(), new GridPoint(0, 0), "PIN");

        var after = Drag(SheetWith(Part1(0, 0), wire, middle, onPart), new GridPoint(0, 32), wire);

        Assert.Equal(new GridPoint(-64, 32), after.Get<NetLabel>(middle.Id).Anchor);
        Assert.Equal(onPart, after.Get<NetLabel>(onPart.Id));
    }

    [Fact]
    public void Plan_is_stored_so_redo_gives_the_same_wires()
    {
        var test = new TestDocument();
        var sheet = test.Document.GetSheet(test.Sheet.Id);
        var ids = new Queue<ObjectId>([ObjectId.NewId()]);
        var drag = DragObjects.Plan(sheet, [test.R1.Id], new GridPoint(0, 32), new TwoPins(), ids.Dequeue);

        test.History.Execute(drag);
        var first = test.CurrentSheet;
        test.History.Undo();
        Assert.Equal(sheet, test.CurrentSheet);
        test.History.Redo();

        Assert.Equal(first, test.CurrentSheet);
        Assert.Equal("Move 1 item", drag.Label);
    }

    [Fact]
    public void A_zero_drag_changes_nothing()
    {
        var part = Part1(0, 0);
        var sheet = SheetWith(part, W(-128, 0, 0, 0));

        Assert.Equal(sheet, Drag(sheet, GridPoint.Origin, part));
    }

    [Fact]
    public void Dragging_a_missing_object_is_rejected()
    {
        var sheet = SheetWith(Part1(0, 0));
        var drag = new DragObjects(sheet.Id, [ObjectId.NewId()], new GridPoint(16, 0), [], []);

        Assert.Throws<EditException>(() => drag.ApplyTo(sheet));
    }
}
