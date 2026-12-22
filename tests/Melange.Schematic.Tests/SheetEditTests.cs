using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;
using Melange.Schematic.Hierarchy;

namespace Melange.Schematic.Tests;

/// <summary>Edits of sheets, blocks and ports.</summary>
public class SheetEditTests
{
    private readonly Sheet _main = new(ObjectId.NewId(), "Main");
    private readonly Sheet _filter = new(ObjectId.NewId(), "Filter");

    private SchematicDocument Document(params SheetObject[] onMain) =>
        SchematicDocument.Empty.AddSheet(_main.With(onMain)).AddSheet(_filter);

    private static Port PortNamed(string name, PortDirection direction = PortDirection.Input) => new(ObjectId.NewId(), GridPoint.Origin, name, direction);

    private ComponentInstance Block(string designator, int x = 0) => new(ObjectId.NewId(), ComponentRef.ForSheet(_filter.Id), designator, new GridPoint(x, 0));

    private Dictionary<string, GridPoint?> Pins(SchematicDocument document) => document.GetSheet(_filter.Id).Ports.ToDictionary(p => p.Name, p => p.Pin);

    [Fact]
    public void A_sheet_can_be_renamed_and_removed()
    {
        var document = new RenameSheet(_filter.Id, "Low-pass").Apply(Document());
        Assert.Equal("Low-pass", document.GetSheet(_filter.Id).Name);
        Assert.Equal(["Main"], new RemoveSheet(_filter.Id, "Low-pass").Apply(document).Sheets.Select(s => s.Name));
    }

    [Fact]
    public void Names_must_differ_and_the_last_or_a_used_sheet_stays()
    {
        Assert.Throws<EditException>(() => new RenameSheet(_filter.Id, "main").Apply(Document()));
        Assert.Throws<EditException>(() => new RenameSheet(_filter.Id, " ").Apply(Document()));
        Assert.Contains("X1 on Main", Assert.Throws<EditException>(() => new RemoveSheet(_filter.Id, "").Apply(Document(Block("X1")))).Message, StringComparison.Ordinal);
        Assert.Throws<EditException>(() => new RemoveSheet(_main.Id, "").Apply(SchematicDocument.Empty.AddSheet(_main)));
    }

    [Fact]
    public void A_block_cannot_be_placed_inside_itself()
    {
        var document = Document(Block("X1"));
        var main = new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(_main.Id), "X1", GridPoint.Origin);

        Assert.Throws<EditException>(() => new AddObjects(_filter.Id, [Block("X1")]).Apply(document));
        Assert.Throws<EditException>(() => new AddObjects(_filter.Id, [main]).Apply(document));
    }

    [Fact]
    public void Two_sheets_can_use_the_same_designator()
    {
        var r = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), "R1", GridPoint.Origin);
        var document = new AddObjects(_filter.Id, [r with { Id = ObjectId.NewId() }]).Apply(Document(r));

        Assert.All(document.Sheets, s => Assert.Equal("R1", Assert.Single(s.Components).Designator));
        Assert.Throws<EditException>(() => new AddObjects(_filter.Id, [r with { Id = ObjectId.NewId() }]).Apply(document));
    }

    [Fact]
    public void Adding_and_removing_ports_keeps_the_pins_of_the_others()
    {
        var a = PortNamed("a");
        var b = PortNamed("b");
        var c = PortNamed("c");
        var document = new AddObjects(_filter.Id, [a, b, c, PortNamed("q", PortDirection.Output)]).Apply(Document());
        Assert.Equal(new GridPoint(0, 64), Pins(document)["c"]);
        Assert.Equal(new GridPoint(160, 0), Pins(document)["q"]);

        document = new RemoveObjects(_filter.Id, [b.Id]).Apply(document);
        Assert.Equal(new GridPoint(0, 64), Pins(document)["c"]);

        // A copy of a port brings the place along; it gets its own once it has a name of its own.
        document = new AddObjects(_filter.Id, [c with { Id = ObjectId.NewId(), Name = "d", Pin = Pins(document)["c"] }]).Apply(document);
        Assert.Equal(new GridPoint(0, 64), Pins(document)["c"]);
        Assert.Equal(new GridPoint(0, 96), Pins(document)["d"]);
    }

    [Fact]
    public void A_new_direction_moves_a_pin_only_while_nothing_is_connected_to_it()
    {
        var a = PortNamed("a");
        var document = new AddObjects(_filter.Id, [a]).Apply(Document(Block("X1", 320)));

        var moved = new SetPort(_filter.Id, a.Id, "out", PortDirection.Output).Apply(document);
        Assert.Equal(new GridPoint(160, 0), Pins(moved)["out"]);

        document = new AddObjects(_main.Id, [new Wire(ObjectId.NewId(), new GridPoint(200, 0), new GridPoint(320, 0))]).Apply(document);
        var kept = new SetPort(_filter.Id, a.Id, "out", PortDirection.Output).Apply(document);
        Assert.Equal(new GridPoint(0, 0), Pins(kept)["out"]);
        Assert.Throws<EditException>(() => new SetPort(_filter.Id, a.Id, "a b", PortDirection.Input).Apply(document));
    }

    [Fact]
    public void The_shortest_way_to_a_sheet_is_found()
    {
        var x1 = Block("X1");
        var hierarchy = SheetHierarchy.Of(Document(x1, Block("X2", 400)));

        Assert.Equal(BlockPath.Root, hierarchy.PathTo(_main.Id));
        Assert.Equal(BlockPath.Root.Enter(x1.Id), hierarchy.PathTo(_filter.Id));
        Assert.Null(hierarchy.PathTo(ObjectId.NewId()));
    }
}
