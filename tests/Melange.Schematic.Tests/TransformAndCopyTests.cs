using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class TransformAndCopyTests
{
    private static readonly ComponentRef Resistor = ComponentRef.Parse("test:resistor");

    private static ComponentInstance R(string designator, int x, int y) => new(ObjectId.NewId(), Resistor, designator, new GridPoint(x, y));

    [Fact]
    public void Rotating_turns_positions_wires_and_orientations_about_the_pivot()
    {
        var r1 = R("R1", 64, 0);
        var wire = new Wire(ObjectId.NewId(), new GridPoint(0, 0), new GridPoint(64, 0));
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(32, 0), "A");
        var sheet = new Sheet(ObjectId.NewId(), "s").With([r1, wire, label]);

        // R270 is a quarter turn counter-clockwise on screen (y grows downwards).
        var after = new TransformObjects(sheet.Id, [r1.Id, wire.Id, label.Id], Orientation.R270, GridPoint.Origin).ApplyTo(sheet);

        Assert.Equal(new GridPoint(0, -64), after.Get<ComponentInstance>(r1.Id).Position);
        Assert.Equal(Orientation.R270, after.Get<ComponentInstance>(r1.Id).Orientation);
        Assert.Equal(new GridSegment(new GridPoint(0, 0), new GridPoint(0, -64)), after.Get<Wire>(wire.Id).Segment);
        Assert.Equal(new GridPoint(0, -32), after.Get<NetLabel>(label.Id).Anchor);
    }

    [Fact]
    public void A_label_turns_around_its_anchor_and_stays_readable()
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(32, 0), "A");
        var states = new List<(bool, LabelOrigin)>();
        for (var i = 0; i < 4; i++)
        {
            label = label.Turn(Orientation.R270);
            states.Add((label.Vertical, label.Origin));
        }

        // Counter-clockwise from above right: above left, below left, below right, and back.
        Assert.Equal([(true, LabelOrigin.BottomLeft), (false, LabelOrigin.TopRight), (true, LabelOrigin.TopRight), (false, LabelOrigin.BottomLeft)], states);
        Assert.Equal(LabelOrigin.BottomRight, label.Turn(Orientation.M0).Origin);
        Assert.Equal(LabelOrigin.TopLeft, label.Turn(Orientation.M180).Origin);
    }

    [Fact]
    public void Turning_a_label_back_gives_the_same_label()
    {
        foreach (var origin in Enum.GetValues<LabelOrigin>())
        {
            foreach (var vertical in new[] { false, true })
            {
                var label = new NetLabel(ObjectId.NewId(), GridPoint.Origin, "A") { Origin = origin, Vertical = vertical };
                Assert.All(Orientation.All, o => Assert.Equal(label, label.Turn(o).Turn(o.Inverse())));
            }
        }
    }

    [Fact]
    public void A_label_is_renamed_and_a_bad_name_is_refused()
    {
        var label = new NetLabel(ObjectId.NewId(), GridPoint.Origin, "A");
        var sheet = new Sheet(ObjectId.NewId(), "s").With([label]);
        var document = SchematicDocument.Empty.AddSheet(sheet);

        var after = new SetLabel(sheet.Id, label.Id, "B", LabelOrigin.TopCenter, true).Apply(document);

        Assert.Equal(label with { Name = "B", Origin = LabelOrigin.TopCenter, Vertical = true }, after.GetSheet(sheet.Id).Get<NetLabel>(label.Id));
        Assert.Throws<EditException>(() => new SetLabel(sheet.Id, label.Id, "a b", default, false).Apply(document));
        Assert.Throws<EditException>(() => new SetLabel(sheet.Id, label.Id, "", default, false).Apply(document));
    }

    [Fact]
    public void Mirroring_twice_gives_back_the_sheet()
    {
        var r1 = R("R1", 48, 16) with { Orientation = Orientation.R90 };
        var sheet = new Sheet(ObjectId.NewId(), "s").With(r1);
        var mirror = new TransformObjects(sheet.Id, [r1.Id], Orientation.M0, new GridPoint(16, 0));

        Assert.Equal(new GridPoint(-16, 16), mirror.ApplyTo(sheet).Get<ComponentInstance>(r1.Id).Position);
        Assert.Equal(sheet, mirror.ApplyTo(mirror.ApplyTo(sheet)));
        Assert.Equal("Mirror 1 item", mirror.Label);
    }

    [Fact]
    public void Undo_and_redo_round_trip_a_rotation()
    {
        var test = new TestDocument();
        var before = test.CurrentSheet;
        test.History.Execute(new TransformObjects(test.Sheet.Id, [test.R1.Id, test.Wire.Id], Orientation.R90, new GridPoint(0, 32)));
        var turned = test.CurrentSheet;

        test.History.Undo();
        Assert.Equal(before, test.CurrentSheet);
        test.History.Redo();
        Assert.Equal(turned, test.CurrentSheet);
        Assert.Equal("Rotate 2 items", test.History.UndoLabel);
    }

    [Fact]
    public void Copies_get_new_ids_and_free_designators()
    {
        var r1 = R("R1", 0, 0);
        var r2 = R("R2", 64, 0);
        var wire = new Wire(ObjectId.NewId(), new GridPoint(0, 64), new GridPoint(64, 64));

        var copies = ObjectCopies.Make([r1, r2, wire], new GridPoint(32, 32), ["R1", "R2", "R3"]);

        Assert.DoesNotContain(copies, c => c.Id == r1.Id || c.Id == r2.Id || c.Id == wire.Id);
        Assert.Equal(["R4", "R5"], copies.OfType<ComponentInstance>().Select(c => c.Designator));
        Assert.Equal(new GridPoint(32, 32), copies.OfType<ComponentInstance>().First().Position);
        Assert.Equal(new GridSegment(new GridPoint(32, 96), new GridPoint(96, 96)), copies.OfType<Wire>().Single().Segment);
    }

    [Fact]
    public void A_designator_that_is_still_free_is_kept()
    {
        var copies = ObjectCopies.Make([R("Rload", 0, 0), R("C7", 0, 0)], GridPoint.Origin, ["R1"]);

        Assert.Equal(["Rload", "C7"], copies.OfType<ComponentInstance>().Select(c => c.Designator));
    }

    [Fact]
    public void Pasting_twice_never_repeats_a_designator()
    {
        var test = new TestDocument();
        var clip = new[] { test.R1 };

        for (var i = 0; i < 3; i++)
        {
            var used = test.CurrentSheet.Components.Select(c => c.Designator);
            test.History.Execute(new AddObjects(test.Sheet.Id, ObjectCopies.Make(clip, new GridPoint(64 * (i + 1), 0), used)));
        }

        var designators = test.CurrentSheet.Components.Select(c => c.Designator).ToList();
        Assert.Equal(designators.Count, designators.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(["R1", "R2", "R3", "R4"], designators.Order());
    }

    [Fact]
    public void The_corner_is_the_top_left_of_all_key_points()
    {
        var corner = ObjectCopies.Corner([R("R1", 64, 32), new Wire(ObjectId.NewId(), new GridPoint(16, 96), new GridPoint(128, 96))]);

        Assert.Equal(new GridPoint(16, 32), corner);
        Assert.Null(ObjectCopies.Corner([]));
    }

    [Theory]
    [InlineData("R12", "R")]
    [InlineData("GND1", "GND")]
    [InlineData("42", "X")]
    [InlineData("Rload", "Rload")]
    public void Prefixes_drop_the_number(string designator, string prefix) => Assert.Equal(prefix, Designators.PrefixOf(designator));
}
