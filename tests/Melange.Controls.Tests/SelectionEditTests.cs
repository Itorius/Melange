using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Melange.Controls.Schematic.Tools;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.Controls.Tests;

public class SelectionEditTests
{
    private readonly ComponentInstance _part = new(ObjectId.NewId(), FakeToolHost.Part, "R1", new GridPoint(0, 0));
    private readonly Wire _wire = new(ObjectId.NewId(), new GridPoint(0, 64), new GridPoint(128, 64));
    private readonly FakeToolHost _host;
    private readonly SelectTool _tool = new();

    public SelectionEditTests()
    {
        _host = new FakeToolHost(new Sheet(ObjectId.NewId(), "s").With([_part, _wire]));
        _tool.Activate(_host);
    }

    private void Select(params SheetObject[] items) => _host.Selection = items.Select(i => i.Id).ToHashSet();

    private void Key(Key key, KeyModifiers modifiers = KeyModifiers.None) => Assert.True(_tool.KeyDown(key, modifiers), key.ToString());

    [Fact]
    public void R_turns_a_part_about_its_origin_and_shift_r_turns_it_back()
    {
        Select(_part);

        Key(Avalonia.Input.Key.R);
        Assert.Equal(Orientation.R270, _host.Sheet!.Get<ComponentInstance>(_part.Id).Orientation);
        Assert.Equal(_part.Position, _host.Sheet.Get<ComponentInstance>(_part.Id).Position);
        Key(Avalonia.Input.Key.R, KeyModifiers.Shift);

        Assert.Equal(Orientation.R0, _host.Sheet!.Get<ComponentInstance>(_part.Id).Orientation);
        Assert.Equal(["Rotate 1 item", "Rotate 1 item"], _host.Edits.Select(e => e.Label));
    }

    [Fact]
    public void X_and_y_mirror_a_selection_about_its_middle()
    {
        Select(_part, _wire);

        Key(Avalonia.Input.Key.X);

        // Bounds run from x = -8 to 128, so the middle snaps to x = 64.
        Assert.Equal(new GridPoint(128, 0), _host.Sheet!.Get<ComponentInstance>(_part.Id).Position);
        Assert.Equal(Orientation.M0, _host.Sheet.Get<ComponentInstance>(_part.Id).Orientation);
        Assert.Equal(new GridSegment(new GridPoint(128, 64), new GridPoint(0, 64)), _host.Sheet.Get<Wire>(_wire.Id).Segment);
        Assert.Equal("Mirror 2 items", _host.Edits[0].Label);

        Key(Avalonia.Input.Key.Y);
        Assert.Equal(Orientation.M0.Then(Orientation.M180), _host.Sheet!.Get<ComponentInstance>(_part.Id).Orientation);
    }

    [Fact]
    public void Delete_leaves_the_wires_of_a_deleted_part()
    {
        Select(_part);

        Key(Avalonia.Input.Key.Delete);

        Assert.Empty(_host.Sheet!.Components);
        Assert.Single(_host.Sheet.Wires);
        Assert.Empty(_host.Selection);
        Assert.Equal("Delete 1 item", _host.Edits[0].Label);
    }

    [Fact]
    public void Ctrl_d_duplicates_with_the_next_designator_and_selects_the_copy()
    {
        Select(_part, _wire);

        Key(Avalonia.Input.Key.D, KeyModifiers.Control);

        var copy = _host.Sheet!.Components.Single(c => c.Id != _part.Id);
        Assert.Equal("R2", copy.Designator);
        Assert.Equal(new GridPoint(32, 32), copy.Position);
        Assert.Equal(2, _host.Sheet.Wires.Count());
        Assert.Equal(2, _host.Selection.Count);
        Assert.DoesNotContain(_part.Id, _host.Selection);
        Assert.Equal("Duplicate 2 items", _host.Edits[0].Label);
    }

    [Fact]
    public void Copy_and_paste_land_at_the_pointer_with_free_designators()
    {
        Select(_part);
        Key(Avalonia.Input.Key.C, KeyModifiers.Control);
        _tool.PointerMoved(FakeToolHost.At(320, 160));

        Key(Avalonia.Input.Key.V, KeyModifiers.Control);
        Key(Avalonia.Input.Key.V, KeyModifiers.Control);

        var designators = _host.Sheet!.Components.Select(c => c.Designator).Order().ToList();
        Assert.Equal(["R1", "R2", "R3"], designators);
        Assert.All(_host.Sheet.Components.Where(c => c.Id != _part.Id), c => Assert.Equal(new GridPoint(320, 160), c.Position));
        Assert.Equal(["Paste R2", "Paste R3"], _host.Edits.Select(e => e.Label));
    }

    [Fact]
    public void Cut_removes_and_paste_brings_back_the_same_designator()
    {
        Select(_part);

        Key(Avalonia.Input.Key.X, KeyModifiers.Control);
        Assert.Empty(_host.Sheet!.Components);
        Key(Avalonia.Input.Key.V, KeyModifiers.Control);

        Assert.Equal("R1", Assert.Single(_host.Sheet!.Components).Designator);
        Assert.NotEqual(_part.Id, _host.Sheet.Components.Single().Id);
        Assert.Equal(["Cut 1 item", "Paste R1"], _host.Edits.Select(e => e.Label));
    }

    [Fact]
    public void R_while_moving_turns_about_the_pointer_in_the_same_step()
    {
        Select(_part);
        _tool.PointerMoved(FakeToolHost.At(0, 0));
        Key(Avalonia.Input.Key.M);
        _tool.PointerMoved(FakeToolHost.At(64, 0));
        Key(Avalonia.Input.Key.R);
        Assert.Equal(Orientation.R270, _host.Preview!.Get<ComponentInstance>(_part.Id).Orientation);

        _tool.PointerPressed(FakeToolHost.At(64, 0));

        var edit = Assert.Single(_host.Edits);
        Assert.Equal("Move 1 item", edit.Label);
        var moved = _host.Sheet!.Get<ComponentInstance>(_part.Id);
        Assert.Equal(new GridPoint(64, 0), moved.Position);
        Assert.Equal(Orientation.R270, moved.Orientation);
    }

    [Fact]
    public void Nothing_selected_leaves_the_keys_alone()
    {
        Assert.False(_tool.KeyDown(Avalonia.Input.Key.R, KeyModifiers.None));
        Assert.False(_tool.KeyDown(Avalonia.Input.Key.Delete, KeyModifiers.None));
        Assert.False(_tool.KeyDown(Avalonia.Input.Key.D, KeyModifiers.Control));
    }

    [Fact]
    public void Each_edit_undoes_and_redoes()
    {
        var history = new EditHistory<SchematicDocument>(SchematicDocument.Empty.AddSheet(_host.Sheet!));
        Select(_part, _wire);
        Key(Avalonia.Input.Key.R);
        Key(Avalonia.Input.Key.D, KeyModifiers.Control);
        Key(Avalonia.Input.Key.Delete);

        foreach (var edit in _host.Edits)
        {
            history.Execute(edit);
        }

        var end = history.Current;
        while (history.CanUndo)
        {
            history.Undo();
        }

        while (history.CanRedo)
        {
            history.Redo();
        }

        Assert.Equal(end, history.Current);
        Assert.Equal(end.GetSheet(_host.Sheet!.Id), _host.Sheet);
    }

    [Fact]
    public void Placing_ground_can_be_turned_first()
    {
        var tool = new GroundTool();
        tool.Activate(_host);
        tool.PointerMoved(FakeToolHost.At(256, 256));

        Assert.True(tool.KeyDown(Avalonia.Input.Key.R, KeyModifiers.None));
        Assert.Equal(Orientation.R270, _host.Preview!.Components.Single(c => c.Definition == GroundTool.Ground).Orientation);
        tool.PointerPressed(FakeToolHost.At(256, 256));

        Assert.Equal(Orientation.R270, _host.Sheet!.Components.Single(c => c.Definition == GroundTool.Ground).Orientation);
    }

    [Fact]
    public Task Space_without_a_drag_rotates_on_the_canvas() => Headless.RunAsync(() =>
    {
        var (window, canvas) = SchematicCanvasTests.Show(SchematicCanvasTests.RcSheet(out var r1, out _), ThemeVariant.Light);
        canvas.EditRequested += (_, e) => canvas.Sheet = e.Edit.Apply(SchematicDocument.Empty.AddSheet(canvas.Sheet!)).GetSheet(canvas.Sheet!.Id);
        canvas.Selection = new HashSet<ObjectId> { r1.Id };
        canvas.Focus();

        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);

        Assert.Equal(Orientation.R270, canvas.Sheet!.Get<ComponentInstance>(r1.Id).Orientation);
        window.Close();
    });
}

public class ValueEditTests
{
    [Fact]
    public void V_asks_for_the_value_and_sets_it_in_one_step()
    {
        var r1 = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), "R1", GridPoint.Origin)
        {
            Properties = PropertyBag.Create(("value", "1k")),
        };
        var d1 = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:diode"), "D1", new GridPoint(128, 0));
        var host = new FakeToolHost(new Sheet(ObjectId.NewId(), "s").With([r1, d1])) { Library = Melange.Library.ComponentCatalog.Basic };
        var tool = new SelectTool();
        tool.Activate(host);
        host.Answers.Enqueue("4k7");
        host.Answers.Enqueue("1N4148");

        host.Selection = new HashSet<ObjectId> { r1.Id };
        Assert.True(tool.KeyDown(Avalonia.Input.Key.V, KeyModifiers.None));
        host.Selection = new HashSet<ObjectId> { d1.Id };
        Assert.True(tool.KeyDown(Avalonia.Input.Key.V, KeyModifiers.None));

        Assert.Equal("1k", host.Requests[0].Initial);
        Assert.Equal("R1 resistance", host.Requests[0].Title);
        Assert.Equal("D", host.Requests[1].Initial);
        Assert.Equal("4k7", host.Sheet!.Get<ComponentInstance>(r1.Id).Properties["value"]);
        Assert.Equal("1N4148", host.Sheet.Get<ComponentInstance>(d1.Id).Properties["model"]);
        Assert.Equal(["Set resistance", "Set model"], host.Edits.Select(e => e.Label));
    }
}
