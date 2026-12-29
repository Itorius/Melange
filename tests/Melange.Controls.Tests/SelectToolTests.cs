using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.Controls.Tests;

public class SelectToolTests
{
    private readonly ComponentInstance _part = new(ObjectId.NewId(), FakeToolHost.Part, "X1", new GridPoint(0, 0));
    private readonly Wire _wire = new(ObjectId.NewId(), new GridPoint(0, 64), new GridPoint(128, 64));
    private readonly NetLabel _label = new(ObjectId.NewId(), new GridPoint(256, 0), "OUT");
    private readonly FakeToolHost _host;
    private readonly SelectTool _tool = new();

    public SelectToolTests()
    {
        _host = new FakeToolHost(new Sheet(ObjectId.NewId(), "s").With([_part, _wire, _label]));
        _tool.Activate(_host);
    }

    private static ToolPointer At(int x, int y, KeyModifiers modifiers = KeyModifiers.None) => FakeToolHost.At(x, y, modifiers);

    private void Click(int x, int y, KeyModifiers modifiers = KeyModifiers.None)
    {
        _tool.PointerPressed(At(x, y, modifiers));
        _tool.PointerReleased(At(x, y, modifiers));
    }

    private void Drag(int fromX, int fromY, int toX, int toY, KeyModifiers modifiers = KeyModifiers.None)
    {
        _tool.PointerPressed(At(fromX, fromY, modifiers));
        _tool.PointerMoved(At((fromX + toX) / 2, (fromY + toY) / 2, modifiers));
        _tool.PointerMoved(At(toX, toY, modifiers));
        _tool.PointerReleased(At(toX, toY, modifiers));
    }

    [Fact]
    public void Alt_click_probes_what_is_under_it_and_keeps_the_selection()
    {
        Click(2, 30);
        Click(96, 65, KeyModifiers.Alt);
        Click(2, 30, KeyModifiers.Alt);
        Click(500, 500, KeyModifiers.Alt);

        Assert.Equal([_wire.Id, _part.Id], _host.Probes);
        Assert.Equal([_part.Id], _host.Selection);
        Assert.Empty(_host.Edits);
    }

    [Fact]
    public void The_probe_tool_probes_each_click()
    {
        var probe = new ProbeTool();
        probe.Activate(_host);
        Assert.Equal(ProbeTool.Help, probe.Hint);

        probe.PointerPressed(At(96, 65));
        probe.PointerReleased(At(96, 65));
        probe.PointerPressed(At(500, 500));
        probe.PointerPressed(At(2, 30));

        Assert.Equal([_wire.Id, _part.Id], _host.Probes);
        Assert.Empty(_host.Edits);
    }

    [Fact]
    public void A_click_selects_what_is_under_it_and_a_click_on_the_sheet_clears()
    {
        Click(2, 30);
        Assert.Equal([_part.Id], _host.Selection);

        Click(96, 65);
        Assert.Equal([_wire.Id], _host.Selection);

        Click(600, 600);
        Assert.Empty(_host.Selection);
        Assert.Empty(_host.Edits);
    }

    [Fact]
    public void Shift_adds_and_ctrl_toggles()
    {
        Click(2, 30);
        Click(96, 64, KeyModifiers.Shift);
        Assert.Equal(new HashSet<ObjectId> { _part.Id, _wire.Id }, _host.Selection);

        Click(2, 30, KeyModifiers.Control);
        Assert.Equal([_wire.Id], _host.Selection);

        Click(600, 600, KeyModifiers.Shift);
        Assert.Equal([_wire.Id], _host.Selection);
    }

    [Fact]
    public void A_box_left_to_right_selects_what_is_inside()
    {
        _tool.PointerPressed(At(-32, -16));
        _tool.PointerMoved(At(64, 100));
        Assert.Equal(new SelectionBox(new GridRect(new GridPoint(-32, -16), new GridPoint(64, 100)), false), _host.SelectionBox);
        _tool.PointerReleased(At(64, 100));

        Assert.Equal([_part.Id], _host.Selection);
        Assert.Null(_host.SelectionBox);
    }

    [Fact]
    public void A_box_right_to_left_selects_what_it_touches()
    {
        Drag(64, 100, -32, -16);

        Assert.Equal(new HashSet<ObjectId> { _part.Id, _wire.Id }, _host.Selection);
    }

    [Fact]
    public void Dragging_a_part_moves_it_with_its_wires_as_one_edit()
    {
        _tool.PointerPressed(At(2, 30));
        _tool.PointerMoved(At(20, 46));
        Assert.NotNull(_host.Preview);
        Assert.Equal(new GridPoint(16, 16), _host.Preview!.Get<ComponentInstance>(_part.Id).Position);
        _tool.PointerMoved(At(34, 62));
        _tool.PointerReleased(At(34, 62));

        var drag = Assert.IsType<DragObjects>(Assert.Single(_host.Edits));
        Assert.Equal(new GridPoint(32, 32), drag.Delta);
        Assert.Null(_host.Preview);
        var sheet = _host.Sheet!;
        Assert.Equal(new GridPoint(32, 32), sheet.Get<ComponentInstance>(_part.Id).Position);
        Assert.Contains(sheet.Wires, w => w.Segment.HasEndpoint(new GridPoint(32, 96)));
        Assert.All(sheet.Wires, w => Assert.True(w.Segment.IsHorizontal || w.Segment.IsVertical));
    }

    [Fact]
    public void Dragging_moves_the_whole_selection()
    {
        _host.Selection = new HashSet<ObjectId> { _part.Id, _label.Id };

        Drag(2, 30, 2, 62);

        var drag = Assert.IsType<DragObjects>(Assert.Single(_host.Edits));
        Assert.Equal(new HashSet<ObjectId> { _part.Id, _label.Id }, drag.Ids.ToHashSet());
        Assert.Equal(new GridPoint(256, 32), _host.Sheet!.Get<NetLabel>(_label.Id).Anchor);
    }

    [Fact]
    public void A_small_wobble_is_a_click_not_a_drag()
    {
        _tool.PointerPressed(At(2, 30));
        _tool.PointerMoved(At(4, 32));
        _tool.PointerReleased(At(4, 32));

        Assert.Empty(_host.Edits);
        Assert.Equal([_part.Id], _host.Selection);
    }

    [Fact]
    public void M_moves_free_of_wires_until_the_next_click()
    {
        Click(2, 30);
        _tool.PointerMoved(At(0, 32));

        Assert.True(_tool.KeyDown(Key.M, KeyModifiers.None));
        _tool.PointerMoved(At(0, 96));
        Assert.NotNull(_host.Preview);
        _tool.PointerPressed(At(0, 96));
        _tool.PointerReleased(At(0, 96));

        var move = Assert.IsType<MoveObjects>(Assert.Single(_host.Edits));
        Assert.Equal(new GridPoint(0, 64), move.Delta);
        Assert.Equal(_wire, _host.Sheet!.Get<Wire>(_wire.Id));
        Assert.Equal([_part.Id], _host.Selection);
    }

    [Fact]
    public void G_drags_with_wires_until_the_next_click()
    {
        Click(2, 30);
        _tool.PointerMoved(At(0, 32));

        Assert.True(_tool.KeyDown(Key.G, KeyModifiers.None));
        _tool.PointerMoved(At(-32, 32));
        _tool.PointerPressed(At(-32, 32));

        var drag = Assert.IsType<DragObjects>(Assert.Single(_host.Edits));
        Assert.Equal(new GridPoint(-32, 0), drag.Delta);
        Assert.Equal(new GridSegment(new GridPoint(-32, 64), new GridPoint(128, 64)), _host.Sheet!.Get<Wire>(_wire.Id).Segment);
    }

    [Fact]
    public void M_and_G_need_a_selection()
    {
        Assert.False(_tool.KeyDown(Key.M, KeyModifiers.None));
        Assert.False(_tool.KeyDown(Key.G, KeyModifiers.None));
    }

    [Fact]
    public void Esc_cancels_the_drag_then_clears_the_selection_then_leaves_the_tool()
    {
        _tool.PointerPressed(At(2, 30));
        _tool.PointerMoved(At(50, 80));
        Assert.NotNull(_host.Preview);

        _tool.Escape();
        Assert.Null(_host.Preview);
        _tool.PointerReleased(At(50, 80));
        Assert.Empty(_host.Edits);
        Assert.Equal([_part.Id], _host.Selection);

        _tool.Escape();
        Assert.Empty(_host.Selection);
        Assert.Equal(0, _host.Ended);

        _tool.Escape();
        Assert.Equal(1, _host.Ended);
    }

    [Fact]
    public void The_hint_follows_the_step()
    {
        Assert.Equal(SelectTool.IdleHint, _tool.Hint);
        Click(2, 30);
        _tool.KeyDown(Key.M, KeyModifiers.None);
        Assert.StartsWith("Moving free", _tool.Hint);
        _tool.Escape();
        Assert.Equal(SelectTool.IdleHint, _tool.Hint);
    }

    [Fact]
    public Task The_canvas_turns_a_mouse_drag_into_an_edit() => Headless.RunAsync(() =>
    {
        var (window, canvas) = SchematicCanvasTests.Show(SchematicCanvasTests.RcSheet(out var r1, out var wire), ThemeVariant.Light);
        canvas.View = new SheetView(new Point(-160, -80), 2);
        var edits = new List<SchematicEdit>();
        canvas.EditRequested += (_, e) =>
        {
            edits.Add(e.Edit);
            canvas.Sheet = e.Edit.Apply(SchematicDocument.Empty.AddSheet(canvas.Sheet!)).GetSheet(canvas.Sheet!.Id);
        };

        var body = canvas.View.ToScreen(new GridPoint(0, 32));
        window.MouseDown(body, MouseButton.Left);
        window.MouseMove(body + new Point(30, 10));
        Assert.NotNull(canvas.DisplayedSheet);
        Assert.NotSame(canvas.Sheet, canvas.DisplayedSheet);
        window.MouseMove(body + new Point(64, 0));
        window.MouseUp(body + new Point(64, 0), MouseButton.Left);

        Assert.IsType<DragObjects>(Assert.Single(edits));
        Assert.Equal([r1.Id], canvas.Selection);
        Assert.Equal(new GridPoint(32, 0), canvas.Sheet!.Get<ComponentInstance>(r1.Id).Position);
        Assert.Equal(new GridPoint(32, 64), canvas.Sheet.Get<Wire>(wire.Id).A);
        Assert.Same(canvas.Sheet, canvas.DisplayedSheet);
        window.Close();
    });

    /// <summary>A canvas at twice the size with a wire to the right from (0, 0) and <paramref name="item"/>.</summary>
    private static (Window Window, SchematicCanvas Canvas) ShowOnWire(SheetObject item)
    {
        var (window, canvas) = SchematicCanvasTests.Show(
            new Sheet(ObjectId.NewId(), "s").With([new Wire(ObjectId.NewId(), new GridPoint(0, 0), new GridPoint(256, 0)), item]), ThemeVariant.Light);
        canvas.View = new SheetView(new Point(-80, -80), 2);
        canvas.EditRequested += (_, e) => canvas.Sheet = e.Edit.Apply(SchematicDocument.Empty.AddSheet(canvas.Sheet!)).GetSheet(canvas.Sheet!.Id);
        return (window, canvas);
    }

    private static void Drag(Window window, SchematicCanvas canvas, GridPoint from, GridPoint to)
    {
        var (start, end) = (canvas.View.ToScreen(from), canvas.View.ToScreen(to));
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + ((end - start) / 2));
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
    }

    [Fact]
    public Task A_net_label_is_selected_and_dragged_by_its_name() => Headless.RunAsync(() =>
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(64, 0), "OUTPUT");
        var (window, canvas) = ShowOnWire(label);

        // On the last letters, well away from the point that touches the wire.
        Drag(window, canvas, new GridPoint(112, -8), new GridPoint(112, -8));
        Assert.Equal([label.Id], canvas.Selection);

        Drag(window, canvas, new GridPoint(112, -8), new GridPoint(160, 2));
        Assert.Equal(new GridPoint(160, 0), canvas.Sheet!.Get<NetLabel>(label.Id).Anchor);
        Assert.Equal(new GridSegment(new GridPoint(0, 0), new GridPoint(256, 0)), Assert.Single(canvas.Sheet.Wires).Segment);
        window.Close();
    });

    [Theory]
    [InlineData(Key.M)]
    [InlineData(Key.G)]
    public void M_and_G_carry_a_net_label_by_its_origin(Key key)
    {
        Click(256, 0);
        _tool.PointerMoved(At(320, 32));
        _tool.KeyDown(key, KeyModifiers.None);
        _tool.PointerMoved(At(400, 48));
        Click(400, 48);

        Assert.Equal(new GridPoint(400, 48), _host.Sheet!.Get<NetLabel>(_label.Id).Anchor);
    }

    [Fact]
    public Task What_is_selected_with_a_label_keeps_its_place_to_it() => Headless.RunAsync(() =>
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(64, 0), "OUTPUT");
        var (window, canvas) = ShowOnWire(label);
        var wire = Assert.Single(canvas.Sheet!.Wires);
        canvas.Selection = new HashSet<ObjectId> { label.Id, wire.Id };

        Drag(window, canvas, new GridPoint(112, -8), new GridPoint(96, 32));

        Assert.Equal(new GridPoint(96, 32), canvas.Sheet!.Get<NetLabel>(label.Id).Anchor);
        Assert.Equal(new GridSegment(new GridPoint(32, 32), new GridPoint(288, 32)), Assert.Single(canvas.Sheet.Wires).Segment);
        window.Close();
    });

    [Fact]
    public Task The_wire_under_a_net_label_can_still_be_clicked() => Headless.RunAsync(() =>
    {
        var (window, canvas) = ShowOnWire(new NetLabel(ObjectId.NewId(), new GridPoint(64, 0), "OUTPUT"));

        Drag(window, canvas, new GridPoint(100, 0), new GridPoint(100, 0));

        Assert.Equal([Assert.Single(canvas.Sheet!.Wires).Id], canvas.Selection);
        window.Close();
    });

    [Fact]
    public Task Text_and_directives_are_selected_by_any_line() => Headless.RunAsync(() =>
    {
        var directive = new Directive(ObjectId.NewId(), new GridPoint(32, 64), ".param a=1\n.param b=2");
        var (window, canvas) = ShowOnWire(directive);

        Drag(window, canvas, new GridPoint(80, 88), new GridPoint(80, 88));
        Assert.Equal([directive.Id], canvas.Selection);

        Drag(window, canvas, new GridPoint(80, 88), new GridPoint(80, 120));
        Assert.Equal(new GridPoint(32, 96), canvas.Sheet!.Get<Directive>(directive.Id).Anchor);
        window.Close();
    });

    /// <summary>Every origin, both ways up: the words are where they are drawn, on the right side of the anchor.</summary>
    [Fact]
    public Task A_net_label_is_clicked_where_its_name_is_drawn() => Headless.RunAsync(() =>
    {
        using var painter = new SchematicPainter();
        foreach (var origin in Enum.GetValues<LabelOrigin>())
        {
            foreach (var vertical in new[] { false, true })
            {
                var label = new NetLabel(ObjectId.NewId(), new GridPoint(64, 64), "OUTPUT") { Origin = origin, Vertical = vertical };
                var (window, canvas) = SchematicCanvasTests.Show(new Sheet(ObjectId.NewId(), "s").With([label]), ThemeVariant.Light);
                var drawn = painter.BoundsOf(canvas.BuildFrame(new Size(800, 600)));
                var middle = new GridPoint((int)drawn.MidX, (int)drawn.MidY);

                Assert.Equal([label.Id], canvas.Index!.HitTest(middle, 0));
                var words = canvas.Index.ShapeOf(label.Id)!.Value.Words!.Value;
                Assert.InRange(words.Min.X, drawn.Left - 2, drawn.Left + 6);
                Assert.InRange(words.Max.X, drawn.Right - 6, drawn.Right + 2);
                Assert.InRange(words.Min.Y, drawn.Top - 2, drawn.Top + 6);
                Assert.InRange(words.Max.Y, drawn.Bottom - 6, drawn.Bottom + 2);
                window.Close();
            }
        }
    });

    [Fact]
    public Task R_turns_a_label_while_it_is_dragged_about_its_anchor() => Headless.RunAsync(() =>
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(64, 0), "OUTPUT");
        var (window, canvas) = ShowOnWire(label);
        var (start, end) = (canvas.View.ToScreen(new GridPoint(112, -8)), canvas.View.ToScreen(new GridPoint(160, 2)));

        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        canvas.PressToolKey(Key.R, KeyModifiers.None);
        window.MouseUp(end, MouseButton.Left);

        Assert.Equal(label with { Anchor = new GridPoint(160, 0), Vertical = true }, canvas.Sheet!.Get<NetLabel>(label.Id));
        window.Close();
    });

    [Fact]
    public Task Turning_a_net_label_leaves_it_on_its_wire() => Headless.RunAsync(() =>
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(64, 0), "OUTPUT");
        var (window, canvas) = ShowOnWire(label);
        canvas.Selection = new HashSet<ObjectId> { label.Id };

        canvas.PressToolKey(Key.R, KeyModifiers.None);

        Assert.Equal(label.Anchor, canvas.Sheet!.Get<NetLabel>(label.Id).Anchor);
        window.Close();
    });

    [Fact]
    public Task The_canvas_draws_the_selection_box_and_esc_goes_back_to_select() => Headless.RunAsync(() =>
    {
        var (window, canvas) = SchematicCanvasTests.Show(SchematicCanvasTests.RcSheet(out _, out _), ThemeVariant.Light);
        canvas.View = new SheetView(new Point(-160, -80), 2);

        window.MouseDown(new Point(600, 400), MouseButton.Left);
        window.MouseMove(new Point(500, 300));
        var box = Assert.IsType<SelectionBox>(canvas.BuildFrame(canvas.Bounds.Size).SelectionBox);
        Assert.True(box.Crossing);
        window.MouseUp(new Point(500, 300), MouseButton.Left);
        Assert.Null(canvas.SelectionBox);

        var other = new OtherTool();
        canvas.Tool = other;
        Assert.Same(other, canvas.ActiveTool);
        Assert.Equal("Other", canvas.ToolHint);
        canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(canvas.Tool);
        Assert.Same(canvas.SelectTool, canvas.ActiveTool);
        Assert.Equal(SelectTool.IdleHint, canvas.ToolHint);
        window.Close();
    });

    private sealed class OtherTool : SchematicTool
    {
        public OtherTool()
        {
            Hint = "Other";
        }

        public override string Name => "Other";
    }
}
