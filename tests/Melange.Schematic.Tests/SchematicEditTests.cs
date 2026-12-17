using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class SchematicEditTests
{
    private readonly TestDocument _t = new();

    /// <summary>Runs an edit, checks it, then checks that undo restores the exact snapshot and redo the result.</summary>
    private void AssertUndoable(SchematicEdit edit, Action<Sheet> check)
    {
        var before = _t.History.Current;

        _t.History.Execute(edit);
        var after = _t.History.Current;
        check(_t.CurrentSheet);
        Assert.Equal(edit.Label, _t.History.UndoLabel);

        Assert.True(_t.History.Undo());
        Assert.Same(before, _t.History.Current);
        Assert.Equal(edit.Label, _t.History.RedoLabel);

        Assert.True(_t.History.Redo());
        Assert.Same(after, _t.History.Current);
        check(_t.CurrentSheet);
    }

    [Fact]
    public void Add_component()
    {
        var r2 = new ComponentInstance(ObjectId.NewId(), TestDocument.Resistor, "R2", new GridPoint(128, 0));
        var edit = new AddObjects(_t.Sheet.Id, [r2]);

        Assert.Equal("Add R2", edit.Label);
        AssertUndoable(edit, sheet => Assert.Equal(["R1", "R2"], sheet.Components.Select(c => c.Designator).Order()));
    }

    [Fact]
    public void Add_wire_and_label()
    {
        var wire = new Wire(ObjectId.NewId(), new GridPoint(64, 64), new GridPoint(64, 128));
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(64, 128), "VCC", LabelScope.Global);

        AssertUndoable(new AddObjects(_t.Sheet.Id, [wire]), sheet => Assert.Equal(2, sheet.Wires.Count()));
        AssertUndoable(new AddObjects(_t.Sheet.Id, [label]), sheet => Assert.Contains(sheet.Labels, l => l.Name == "VCC" && l.Scope == LabelScope.Global));
    }

    [Fact]
    public void Remove_objects()
    {
        var edit = new RemoveObjects(_t.Sheet.Id, [_t.R1.Id, _t.Wire.Id]);

        Assert.Equal("Delete 2 items", edit.Label);
        AssertUndoable(edit, sheet => Assert.Equal([_t.Label.Id], sheet.Objects.Keys));
    }

    [Fact]
    public void Move_objects()
    {
        var delta = new GridPoint(16, -32);

        AssertUndoable(new MoveObjects(_t.Sheet.Id, [_t.R1.Id, _t.Wire.Id, _t.Label.Id], delta), sheet =>
        {
            Assert.Equal(new GridPoint(16, -32), sheet.Get<ComponentInstance>(_t.R1.Id).Position);
            Assert.Equal(new Wire(_t.Wire.Id, new(16, 32), new(80, 32)), sheet.Get<Wire>(_t.Wire.Id));
            Assert.Equal(new GridPoint(80, 32), sheet.Get<NetLabel>(_t.Label.Id).Anchor);
        });
    }

    [Fact]
    public void Set_and_remove_property()
    {
        AssertUndoable(new SetProperty(_t.Sheet.Id, _t.R1.Id, "Value", "4k7"), sheet =>
        {
            var properties = sheet.Get<ComponentInstance>(_t.R1.Id).Properties;
            Assert.Equal("4k7", properties["value"]);
            Assert.Equal(["value"], properties.Keys); // keeps the first spelling
        });

        AssertUndoable(new SetProperty(_t.Sheet.Id, _t.R1.Id, "value", null), sheet =>
            Assert.Empty(sheet.Get<ComponentInstance>(_t.R1.Id).Properties));
    }

    [Fact]
    public void Set_designator()
    {
        AssertUndoable(new SetDesignator(_t.Sheet.Id, _t.R1.Id, "Rload"), sheet =>
            Assert.Equal("Rload", sheet.Get<ComponentInstance>(_t.R1.Id).Designator));
    }

    [Fact]
    public void Reorient_components()
    {
        var edit = new ReorientComponents(_t.Sheet.Id, [_t.R1.Id], Orientation.R90);

        Assert.Equal("Rotate 1 item", edit.Label);
        AssertUndoable(edit, sheet => Assert.Equal(Orientation.R90, sheet.Get<ComponentInstance>(_t.R1.Id).Orientation));
    }

    [Fact]
    public void Add_sheet()
    {
        var sheet2 = new Sheet(ObjectId.NewId(), "Filter");

        _t.History.Execute(new AddSheet(sheet2));
        Assert.Equal(["Main", "Filter"], _t.History.Current.Sheets.Select(s => s.Name));

        _t.History.Undo();
        Assert.Single(_t.History.Current.Sheets);
    }

    [Fact]
    public void Composite_edit_is_one_undo_step()
    {
        var r2 = new ComponentInstance(ObjectId.NewId(), TestDocument.Resistor, "R2", new GridPoint(128, 0));
        var edit = new CompositeEdit("Paste", [new AddObjects(_t.Sheet.Id, [r2]), new SetProperty(_t.Sheet.Id, r2.Id, "value", "10k")]);

        AssertUndoable(edit, sheet => Assert.Equal("10k", sheet.Get<ComponentInstance>(r2.Id).Properties["value"]));
    }

    public static TheoryData<string> InvalidEdits => new([
        "unknown sheet", "unknown object", "duplicate id", "wrong kind", "empty id", "nothing",
        "duplicate designator", "duplicate designator on add", "empty designator", "empty property name", "null object"]);

    [Theory]
    [MemberData(nameof(InvalidEdits))]
    public void Invalid_edits_throw_and_change_nothing(string which)
    {
        SchematicEdit edit = which switch
        {
            "unknown sheet" => new MoveObjects(ObjectId.NewId(), [_t.R1.Id], new GridPoint(1, 0)),
            "unknown object" => new RemoveObjects(_t.Sheet.Id, [ObjectId.NewId()]),
            "duplicate id" => new AddObjects(_t.Sheet.Id, [_t.R1 with { Designator = "R9" }]),
            "wrong kind" => new SetProperty(_t.Sheet.Id, _t.Wire.Id, "value", "1"),
            "empty id" => new AddObjects(_t.Sheet.Id, [new Wire(ObjectId.Empty, default, new GridPoint(1, 0))]),
            "duplicate designator" => new CompositeEdit("Rename", [
                new AddObjects(_t.Sheet.Id, [new ComponentInstance(ObjectId.NewId(), TestDocument.Resistor, "R2", default)]),
                new SetDesignator(_t.Sheet.Id, _t.R1.Id, "r2")]),
            "duplicate designator on add" => new AddObjects(_t.Sheet.Id, [new ComponentInstance(ObjectId.NewId(), TestDocument.Resistor, "R1", default)]),
            "empty designator" => new SetDesignator(_t.Sheet.Id, _t.R1.Id, " "),
            "empty property name" => new SetProperty(_t.Sheet.Id, _t.R1.Id, "", "1"),
            "null object" => new AddObjects(_t.Sheet.Id, [null!]),
            _ => new RemoveObjects(_t.Sheet.Id, ImmutableArray<ObjectId>.Empty),
        };
        var before = _t.History.Current;

        Assert.Throws<EditException>(() => _t.History.Execute(edit));
        Assert.Same(before, _t.History.Current);
        Assert.False(_t.History.CanUndo);
    }

    [Fact]
    public void Edit_that_changes_nothing_adds_no_undo_step()
    {
        _t.History.Execute(new SetProperty(_t.Sheet.Id, _t.R1.Id, "value", "1k"));
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.R1.Id], GridPoint.Origin));
        _t.History.Execute(new SetDesignator(_t.Sheet.Id, _t.R1.Id, "R1"));
        _t.History.Execute(new ReorientComponents(_t.Sheet.Id, [_t.R1.Id], Orientation.R0));

        Assert.False(_t.History.CanUndo);
    }

    [Fact]
    public void Labels_of_default_arrays_do_not_throw()
    {
        Assert.Equal("Delete 0 items", new RemoveObjects(_t.Sheet.Id, default).Label);
        Assert.Equal("Add 0 items", new AddObjects(_t.Sheet.Id, default).Label);
    }
}
