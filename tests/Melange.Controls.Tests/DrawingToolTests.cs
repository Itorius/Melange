using Avalonia;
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

public class DrawingToolTests
{
    private readonly ComponentInstance _part = new(ObjectId.NewId(), FakeToolHost.Part, "X1", new GridPoint(0, 0));
    private readonly Wire _bus = new(ObjectId.NewId(), new GridPoint(128, -64), new GridPoint(128, 192));
    private readonly FakeToolHost _host;

    public DrawingToolTests()
    {
        _host = new FakeToolHost(new Sheet(ObjectId.NewId(), "s").With([_part, _bus]));
    }

    private static ToolPointer At(int x, int y) => FakeToolHost.At(x, y);

    private static void Click(SchematicTool tool, int x, int y)
    {
        tool.PointerMoved(At(x, y));
        tool.PointerPressed(At(x, y));
        tool.PointerReleased(At(x, y));
    }

    private HashSet<GridSegment> Segments() => _host.Sheet!.Wires.Select(w => w.Segment).ToHashSet();

    private static GridSegment S(int ax, int ay, int bx, int by) => new(new GridPoint(ax, ay), new GridPoint(bx, by));

    [Fact]
    public void A_wire_from_a_pin_to_a_wire_finishes_there_with_a_corner()
    {
        var tool = new WireTool();
        tool.Activate(_host);

        Click(tool, 0, 64);           // Pin 2 of the part.
        tool.PointerMoved(At(128, 128));
        Assert.Equal(new GridPoint(128, 128), _host.Target);
        Assert.NotNull(_host.Preview);
        Click(tool, 128, 128);        // On the bus: finishes.

        var edit = Assert.IsType<PlaceWires>(Assert.Single(_host.Edits));
        Assert.Equal("Add wire", edit.Label);
        Assert.False(tool.IsDrawing);
        Assert.Null(_host.Preview);
        Assert.Contains(S(0, 64, 128, 64), Segments());
        Assert.Contains(S(128, 64, 128, 128), Segments());

        // The bus is split where the wire meets it.
        Assert.Equal(S(128, -64, 128, 64), _host.Sheet!.Get<Wire>(_bus.Id).Segment);
    }

    [Fact]
    public void Clicking_along_a_bus_taps_one_net_after_the_other()
    {
        _host.Execute(new AddObjects(_host.Sheet!.Id, [new NetLabel(ObjectId.NewId(), new GridPoint(128, -64), "D[2:0]")]));
        var tool = new BusTapTool();
        tool.Activate(_host);

        tool.PointerMoved(At(130, 0));
        Assert.Equal(new GridPoint(128, 0), _host.Target);
        Click(tool, 130, 0);
        tool.KeyDown(Key.R, KeyModifiers.None);
        Click(tool, 128, 64);
        Click(tool, 128, 128);

        var taps = _host.Sheet!.Taps.OrderBy(t => t.BusEnd.Y).ToList();
        Assert.Equal(["2", "1", "0"], taps.Select(t => t.Nets));
        Assert.Equal((new GridPoint(128, 0), new GridPoint(144, 16)), (taps[0].BusEnd, taps[0].NetEnd));
        Assert.Equal(new GridPoint(144, 48), taps[1].NetEnd); // turned a quarter
        tool.PointerMoved(At(300, 300));
        Assert.Null(_host.Target);
    }

    [Theory]
    [InlineData(0, 16, false)] // Down, then right: an L.
    [InlineData(16, 0, true)] // Right, then down: the opposite corner.
    [InlineData(-16, 0, true)]
    [InlineData(0, -16, false)]
    [InlineData(16, 32, false)] // Not quite straight down.
    public void A_wire_goes_the_way_it_is_dragged_first(int dx, int dy, bool isHorizontalFirst)
    {
        var tool = new WireTool();
        tool.Activate(_host);
        var (x, y, sx, sy) = (-512, 512, dx < 0 ? -1 : 1, dy < 0 ? -1 : 1);

        Click(tool, x, y);
        tool.PointerMoved(At(x + dx, y + dy));
        tool.PointerMoved(At(x + (dx * 6), y + (dy * 6)));
        tool.PointerMoved(At(x + (96 * sx), y + (128 * sy)));
        tool.PointerMoved(At(x + (192 * sx), y + (128 * sy))); // Further across than down does not turn it.
        Click(tool, x + (192 * sx), y + (128 * sy));
        Click(tool, x + (192 * sx), y + (128 * sy));

        var corner = isHorizontalFirst ? new GridPoint(x + (192 * sx), y) : new GridPoint(x, y + (128 * sy));
        Assert.Contains(_host.Sheet!.Wires, w => w.Segment.A == corner || w.Segment.B == corner);
        Assert.Equal(3, _host.Sheet.Wires.Count());
    }

    [Fact]
    public void Each_corner_starts_a_new_way_and_going_back_in_line_changes_it()
    {
        var tool = new WireTool();
        tool.Activate(_host);

        Click(tool, -512, 512);
        tool.PointerMoved(At(-512, 560));
        Assert.False(tool.HorizontalFirst);
        tool.PointerMoved(At(-400, 512)); // Straight across from the start.
        Assert.True(tool.HorizontalFirst);
        Click(tool, -400, 640);
        Assert.True(tool.HorizontalFirst);
        tool.PointerMoved(At(-400, 656));
        Assert.False(tool.HorizontalFirst);

        // What / says stays until the next corner.
        tool.KeyDown(Key.OemQuestion, KeyModifiers.None);
        tool.PointerMoved(At(-400, 720));
        Assert.True(tool.HorizontalFirst);
        Click(tool, -304, 720);
        tool.PointerMoved(At(-304, 736));
        Assert.False(tool.HorizontalFirst);
    }

    [Fact]
    public void Slash_turns_the_corner_the_other_way()
    {
        var tool = new WireTool();
        tool.Activate(_host);

        Click(tool, -64, -64);
        Assert.True(tool.KeyDown(Key.OemQuestion, KeyModifiers.None));
        Click(tool, -128, 0);
        Click(tool, -128, 0);

        Assert.Equal(new HashSet<GridSegment> { S(-64, -64, -64, 0), S(-64, 0, -128, 0) }, Segments().Where(s => s.A.X < 0).ToHashSet());
    }

    [Fact]
    public void Clicking_twice_finishes_and_straight_corners_merge()
    {
        var tool = new WireTool();
        tool.Activate(_host);

        Click(tool, -256, 256);
        Click(tool, -192, 256);
        Click(tool, -64, 256);
        Click(tool, -64, 256);

        Assert.Single(_host.Edits);
        Assert.Contains(S(-256, 256, -64, 256), Segments());
        Assert.Equal(2, _host.Sheet!.Wires.Count());
    }

    [Fact]
    public void Backspace_takes_back_a_corner_and_esc_drops_the_wire()
    {
        var tool = new WireTool();
        tool.Activate(_host);

        Click(tool, -256, 256);
        Click(tool, -192, 320);
        Assert.True(tool.KeyDown(Key.Back, KeyModifiers.None));
        Assert.True(tool.KeyDown(Key.Back, KeyModifiers.None));
        Assert.True(tool.IsDrawing);

        tool.Escape();
        Assert.False(tool.IsDrawing);
        Assert.Null(_host.Preview);
        Assert.Empty(_host.Edits);
        Assert.Equal(0, _host.Ended);

        tool.Escape();
        Assert.Equal(1, _host.Ended);
    }

    [Fact]
    public void Crossing_a_wire_does_not_connect_to_it()
    {
        var tool = new WireTool();
        tool.Activate(_host);

        Click(tool, 64, 0);
        Click(tool, 256, 0);
        Click(tool, 256, 0);

        Assert.Contains(S(64, 0, 256, 0), Segments());
        Assert.Equal(_bus, _host.Sheet!.Get<Wire>(_bus.Id));
    }

    [Fact]
    public void A_net_label_snaps_onto_the_wire_and_counts_up()
    {
        var tool = new NetLabelTool();
        tool.Activate(_host);
        _host.Answers.Enqueue("OUT1");

        Click(tool, 133, 44);
        Click(tool, 131, 100);

        var labels = _host.Sheet!.Labels.OrderBy(l => l.Anchor.Y).ToList();
        Assert.Equal([new GridPoint(128, 48), new GridPoint(128, 96)], labels.Select(l => l.Anchor));
        Assert.Equal(["OUT1", "OUT2"], labels.Select(l => l.Name));
        Assert.Equal("Add label OUT1", _host.Edits[0].Label);
    }

    [Fact]
    public void Cancelling_the_name_places_nothing()
    {
        var tool = new NetLabelTool();
        tool.Activate(_host);
        _host.Answers.Enqueue(null);
        _host.Answers.Enqueue("has space");

        Click(tool, 128, 48);
        Click(tool, 128, 48);

        Assert.Empty(_host.Edits);
    }

    [Fact]
    public void Grounds_get_free_designators_and_join_node_zero()
    {
        var tool = new GroundTool();
        tool.Activate(_host);

        tool.PointerMoved(At(0, 64));
        Assert.Equal(new GridPoint(0, 64), _host.Target);
        Assert.Contains(_host.Preview!.Components, c => c.Definition == GroundTool.Ground);
        Click(tool, 0, 64);
        Click(tool, 128, 192);

        Assert.Equal(["GND1", "GND2"], _host.Sheet!.Components.Where(c => c.Definition == GroundTool.Ground).Select(c => c.Designator).Order());
        Assert.Equal(2, _host.Edits.Count);
    }

    [Fact]
    public void Text_and_directives_are_asked_for_and_placed()
    {
        var text = new TextTool();
        text.Activate(_host);
        _host.Answers.Enqueue("Input stage\n");
        Click(text, 300, 300);
        text.Deactivate();

        var directive = new DirectiveTool();
        directive.Activate(_host);
        Click(directive, 300, 400);

        Assert.Equal("Input stage", Assert.Single(_host.Sheet!.Texts).Text);
        Assert.Equal(".tran 1m", Assert.Single(_host.Sheet.Directives).Text);
        Assert.Equal(new GridPoint(304, 400), _host.Sheet.Directives.Single().Anchor);
        Assert.All(_host.Requests, r => Assert.True(r.Multiline));
        Assert.Equal(["Add text", "Add directive"], _host.Edits.Select(e => e.Label));
    }

    [Fact]
    public Task Keys_pick_tools_on_the_canvas_and_a_drawn_wire_reaches_the_owner() => Headless.RunAsync(() =>
    {
        var (window, canvas) = SchematicCanvasTests.Show(SchematicCanvasTests.RcSheet(out _, out _), ThemeVariant.Light);
        canvas.View = new SheetView(new Point(-160, -80), 2);
        var edits = new List<SchematicEdit>();
        canvas.EditRequested += (_, e) =>
        {
            edits.Add(e.Edit);
            canvas.Sheet = e.Edit.Apply(SchematicDocument.Empty.AddSheet(canvas.Sheet!)).GetSheet(canvas.Sheet!.Id);
        };
        canvas.Focus();

        window.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.None);
        Assert.Same(canvas.WireTool, canvas.ActiveTool);
        Assert.Equal(WireTool.IdleHint, canvas.ToolHint);

        // From the resistor's top pin, up and across, ending with a second click.
        var start = canvas.View.ToScreen(new GridPoint(0, 0));
        var end = canvas.View.ToScreen(new GridPoint(-64, -32));
        window.MouseMove(start);
        Assert.Equal(new GridPoint(0, 0), canvas.Target);
        window.MouseDown(start, MouseButton.Left);
        window.MouseUp(start, MouseButton.Left);
        window.MouseMove(end);
        Assert.Contains(canvas.BuildFrame(canvas.Bounds.Size).Wires, w => w.B == new GridPoint(-64, -32) || w.A == new GridPoint(-64, -32));
        window.MouseDown(end, MouseButton.Left);
        window.MouseUp(end, MouseButton.Left);
        window.MouseDown(end, MouseButton.Left);
        window.MouseUp(end, MouseButton.Left);

        Assert.IsType<PlaceWires>(Assert.Single(edits));
        Assert.Equal(4, canvas.Sheet!.Wires.Count());

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Same(canvas.SelectTool, canvas.ActiveTool);
        window.Close();
    });
}

public class PlaceToolTests
{
    [Fact]
    public void Each_click_places_a_part_with_the_next_designator_in_one_step()
    {
        var existing = new ComponentInstance(ObjectId.NewId(), FakeToolHost.Part, "R1", new GridPoint(0, 0));
        var host = new FakeToolHost(new Sheet(ObjectId.NewId(), "s").With(existing));
        var tool = new PlaceTool(ComponentRef.Parse("melange-basic:resistor"), "R", "Resistor");
        tool.Activate(host);

        tool.PointerMoved(FakeToolHost.At(200, 100));
        Assert.Contains(host.Preview!.Components, c => c.Designator == "R?");
        tool.KeyDown(Key.R, KeyModifiers.None);
        tool.PointerPressed(FakeToolHost.At(200, 100));
        tool.PointerPressed(FakeToolHost.At(300, 100));

        Assert.Equal(["Add R2", "Add R3"], host.Edits.Select(e => e.Label));
        var placed = host.Sheet!.Components.Single(c => c.Designator == "R2");
        Assert.Equal(new GridPoint(192, 96), placed.Position);
        Assert.Equal(Orientation.R270, placed.Orientation);
        Assert.Equal("Place Resistor", tool.Name);
    }
}
