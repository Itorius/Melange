using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class SchematicDiffTests
{
    private readonly TestDocument _t = new();

    private IReadOnlyList<ObjectChange> DiffAfter(SchematicEdit edit) => SchematicDiff.Compute(_t.Document, edit.Apply(_t.Document)).Objects;

    [Fact]
    public void Same_snapshot_has_no_changes()
    {
        Assert.True(SchematicDiff.Compute(_t.Document, _t.Document).IsEmpty);
    }

    [Fact]
    public void Diff_reports_added_removed_and_changed_objects()
    {
        var wire = new Wire(ObjectId.NewId(), new GridPoint(0, 0), new GridPoint(0, -64));
        var edit = new CompositeEdit("Mixed",
        [
            new AddObjects(_t.Sheet.Id, [wire]),
            new RemoveObjects(_t.Sheet.Id, [_t.Label.Id]),
            new MoveObjects(_t.Sheet.Id, [_t.R1.Id], new GridPoint(16, 0)),
        ]);

        var changes = DiffAfter(edit);

        Assert.Equal(3, changes.Count);
        Assert.Contains(new ObjectChange(_t.Sheet.Id, wire.Id, ChangeKind.Added), changes);
        Assert.Contains(new ObjectChange(_t.Sheet.Id, _t.Label.Id, ChangeKind.Removed), changes);
        Assert.Contains(new ObjectChange(_t.Sheet.Id, _t.R1.Id, ChangeKind.Changed), changes);
    }

    [Fact]
    public void Property_change_is_a_change_of_the_component()
    {
        Assert.Equal([new ObjectChange(_t.Sheet.Id, _t.R1.Id, ChangeKind.Changed)], DiffAfter(new SetProperty(_t.Sheet.Id, _t.R1.Id, "value", "2k")));
    }

    [Fact]
    public void Equal_but_rebuilt_objects_are_not_changes()
    {
        var rebuilt = _t.R1 with { Properties = PropertyBag.Create(("value", "1k")) };
        var after = _t.Document.UpdateSheet(_t.Sheet.Id, s => s.With(rebuilt));

        Assert.True(SchematicDiff.Compute(_t.Document, after).IsEmpty);
    }

    [Fact]
    public void Added_and_removed_sheets_report_their_objects()
    {
        var withoutSheet = _t.Document with { Sheets = [] };

        var removed = SchematicDiff.Compute(_t.Document, withoutSheet);
        Assert.Equal(3, removed.Objects.Count(c => c.Kind == ChangeKind.Removed));
        Assert.Equal([new SheetChange(_t.Sheet.Id, ChangeKind.Removed)], removed.Sheets);

        var added = SchematicDiff.Compute(withoutSheet, _t.Document);
        Assert.Equal(3, added.Objects.Count(c => c.Kind == ChangeKind.Added));
        Assert.Equal([new SheetChange(_t.Sheet.Id, ChangeKind.Added)], added.Sheets);
    }

    [Fact]
    public void Empty_new_sheet_rename_and_reorder_are_reported()
    {
        var power = new Sheet(ObjectId.NewId(), "Power");
        var withPower = new AddSheet(power).Apply(_t.Document);
        Assert.Equal([new SheetChange(power.Id, ChangeKind.Added)], SchematicDiff.Compute(_t.Document, withPower).Sheets);

        var renamed = withPower.ReplaceSheet(power with { Name = "Supply" });
        Assert.Equal([new SheetChange(power.Id, ChangeKind.Changed)], SchematicDiff.Compute(withPower, renamed).Sheets);

        var reordered = withPower with { Sheets = withPower.Sheets.Reverse() };
        var changes = SchematicDiff.Compute(withPower, reordered);
        Assert.True(changes.SheetOrderChanged);
        Assert.Empty(changes.Sheets);
        Assert.Empty(changes.Objects);
    }
}
