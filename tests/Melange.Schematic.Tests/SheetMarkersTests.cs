using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Connectivity;

namespace Melange.Schematic.Tests;

public class SheetMarkersTests
{
    private static readonly ComponentRef Part = ComponentRef.Parse("test:two-pin");

    // A vertical two-pin part: pins at its origin and 64 below.
    private sealed class TwoPins : IPinResolver
    {
        public ResolvedPins? Resolve(ComponentInstance component) => new([new("1", GridPoint.Origin), new("2", new GridPoint(0, 64))]);
    }

    private static Wire W(int ax, int ay, int bx, int by) => new(ObjectId.NewId(), new GridPoint(ax, ay), new GridPoint(bx, by));

    private static SheetMarkers Compute(params SheetObject[] items) =>
        SheetMarkers.Compute(new Sheet(ObjectId.NewId(), "s").With(items), new TwoPins());

    [Fact]
    public void A_wire_ending_on_another_wire_makes_a_junction()
    {
        var markers = Compute(W(0, 0, 128, 0), W(64, 0, 64, 64));

        Assert.Equal([new GridPoint(64, 0)], markers.Junctions);
    }

    [Fact]
    public void Three_ends_meeting_make_a_junction_two_do_not()
    {
        Assert.Equal([new GridPoint(0, 0)], Compute(W(0, 0, 64, 0), W(0, 0, -64, 0), W(0, 0, 0, 64)).Junctions);
        Assert.Empty(Compute(W(0, 0, 64, 0), W(0, 0, 0, 64)).Junctions);
    }

    [Fact]
    public void Crossing_wires_get_no_dot()
    {
        Assert.Empty(Compute(W(-64, 0, 64, 0), W(0, -64, 0, 64)).Junctions);
    }

    [Fact]
    public void Dangling_ends_and_unconnected_pins_are_marked()
    {
        var part = new ComponentInstance(ObjectId.NewId(), Part, "R1", new GridPoint(0, 0));

        var markers = Compute(part, W(0, 64, 128, 64));

        Assert.Equal([new GridPoint(128, 64)], markers.DanglingEnds);
        Assert.Equal([new GridPoint(0, 0)], markers.UnconnectedPins);
    }

    [Fact]
    public void A_label_on_a_wire_end_connects_it()
    {
        var markers = Compute(W(0, 0, 64, 0), new NetLabel(ObjectId.NewId(), new GridPoint(64, 0), "OUT"), new NetLabel(ObjectId.NewId(), new GridPoint(0, 0), "IN"));

        Assert.Empty(markers.DanglingEnds);
    }

    [Fact]
    public void Turned_parts_put_their_pins_where_the_orientation_says()
    {
        var part = new ComponentInstance(ObjectId.NewId(), Part, "R1", new GridPoint(0, 0)) { Orientation = Orientation.R90 };

        var markers = Compute(part, W(-64, 0, -128, 0));

        // R90 maps (0, 64) to (-64, 0), where the wire starts.
        Assert.Equal([new GridPoint(0, 0)], markers.UnconnectedPins);
        Assert.Equal([new GridPoint(-128, 0)], markers.DanglingEnds);
    }
}
