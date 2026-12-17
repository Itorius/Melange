using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class EditHistoryTests
{
    private readonly TestDocument _t = new();

    [Fact]
    public void Consecutive_moves_merge_into_one_drag()
    {
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.R1.Id, _t.Wire.Id], new GridPoint(16, 0)));
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.Wire.Id, _t.R1.Id], new GridPoint(16, 0)), mergeWithPrevious: true);
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.R1.Id, _t.Wire.Id], new GridPoint(0, 16)), mergeWithPrevious: true);

        Assert.Equal(new GridPoint(32, 16), _t.CurrentSheet.Get<ComponentInstance>(_t.R1.Id).Position);

        Assert.True(_t.History.Undo());
        Assert.Same(_t.Document, _t.History.Current);
        Assert.False(_t.History.CanUndo);

        Assert.True(_t.History.Redo());
        Assert.Equal(new GridPoint(32, 16), _t.CurrentSheet.Get<ComponentInstance>(_t.R1.Id).Position);
    }

    [Fact]
    public void Drag_back_to_the_start_leaves_no_undo_step()
    {
        _t.History.Execute(new SetDesignator(_t.Sheet.Id, _t.R1.Id, "R5"));
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.R1.Id], new GridPoint(16, 0)));
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.R1.Id], new GridPoint(-16, 0)), mergeWithPrevious: true);

        Assert.Equal("Rename to R5", _t.History.UndoLabel);
        Assert.Equal(GridPoint.Origin, _t.CurrentSheet.Get<ComponentInstance>(_t.R1.Id).Position);
    }

    [Fact]
    public void Moves_of_different_objects_do_not_merge()
    {
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.R1.Id], new GridPoint(16, 0)));
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.Wire.Id], new GridPoint(16, 0)), mergeWithPrevious: true);

        _t.History.Undo();
        Assert.True(_t.History.CanUndo);
    }

    [Fact]
    public void Merging_is_only_on_request()
    {
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.R1.Id], new GridPoint(16, 0)));
        _t.History.Execute(new MoveObjects(_t.Sheet.Id, [_t.R1.Id], new GridPoint(16, 0)));

        _t.History.Undo();
        Assert.True(_t.History.CanUndo);
    }

    [Fact]
    public void Typing_into_a_property_merges()
    {
        foreach (var text in new[] { "4", "4k", "4k7" })
        {
            _t.History.Execute(new SetProperty(_t.Sheet.Id, _t.R1.Id, "value", text), mergeWithPrevious: true);
        }

        Assert.Equal("4k7", _t.CurrentSheet.Get<ComponentInstance>(_t.R1.Id).Properties["value"]);
        _t.History.Undo();
        Assert.Equal("1k", _t.CurrentSheet.Get<ComponentInstance>(_t.R1.Id).Properties["value"]);
        Assert.False(_t.History.CanUndo);
    }

    [Fact]
    public void New_edit_clears_redo()
    {
        _t.History.Execute(new SetDesignator(_t.Sheet.Id, _t.R1.Id, "R2"));
        _t.History.Undo();
        Assert.True(_t.History.CanRedo);

        _t.History.Execute(new SetDesignator(_t.Sheet.Id, _t.R1.Id, "R3"));
        Assert.False(_t.History.CanRedo);
        Assert.False(_t.History.Redo());
    }

    [Fact]
    public void Undo_and_redo_on_empty_stacks_do_nothing()
    {
        Assert.False(_t.History.Undo());
        Assert.False(_t.History.Redo());
        Assert.Null(_t.History.UndoLabel);
        Assert.Same(_t.Document, _t.History.Current);
    }

    [Fact]
    public void Capacity_drops_the_oldest_steps()
    {
        var history = new EditHistory<SchematicDocument>(_t.Document, capacity: 2);
        for (var i = 1; i <= 3; i++)
        {
            history.Execute(new SetDesignator(_t.Sheet.Id, _t.R1.Id, $"R{i + 1}"));
        }

        Assert.True(history.Undo());
        Assert.True(history.Undo());
        Assert.False(history.Undo());
        Assert.Equal("R2", history.Current.GetSheet(_t.Sheet.Id).Get<ComponentInstance>(_t.R1.Id).Designator);
    }

    [Fact]
    public void Changed_reports_old_and_new_snapshots()
    {
        var events = new List<SnapshotChangedEventArgs<SchematicDocument>>();
        _t.History.Changed += (_, e) => events.Add(e);

        _t.History.Execute(new SetDesignator(_t.Sheet.Id, _t.R1.Id, "R2"));
        _t.History.Undo();
        _t.History.Reset(SchematicDocument.Empty);

        Assert.Equal(3, events.Count);
        Assert.Same(_t.Document, events[0].OldSnapshot);
        Assert.Same(_t.Document, events[1].NewSnapshot);
        Assert.Same(SchematicDocument.Empty, events[2].NewSnapshot);
        Assert.False(_t.History.CanRedo);
    }
}
