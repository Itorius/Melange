using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class SchematicDiffTests
{
    private readonly TestDocument _t = new();

    private IReadOnlyList<ObjectChange> DiffAfter(SchematicEdit edit) => SchematicDiff.Compute(_t.Document, edit.Apply(_t.Document));

    [Fact]
    public void Same_snapshot_has_no_changes()
    {
        Assert.Empty(SchematicDiff.Compute(_t.Document, _t.Document));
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

        Assert.Empty(SchematicDiff.Compute(_t.Document, after));
    }

    [Fact]
    public void Added_and_removed_sheets_report_their_objects()
    {
        var withoutSheet = _t.Document with { Sheets = [] };

        Assert.Equal(3, SchematicDiff.Compute(_t.Document, withoutSheet).Count(c => c.Kind == ChangeKind.Removed));
        Assert.Equal(3, SchematicDiff.Compute(withoutSheet, _t.Document).Count(c => c.Kind == ChangeKind.Added));
    }
}
