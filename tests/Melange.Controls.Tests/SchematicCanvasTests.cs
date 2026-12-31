using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.Symbols;
using Melange.Schematic;
using TextAlignment = Melange.Library.Symbols.TextAlignment;

namespace Melange.Controls.Tests;

public class SchematicCanvasTests
{
    private const int Width = 640;
    private const int Height = 480;

    private static readonly LibraryCatalog Library = LibraryCatalog.CreateBasic();

    private static readonly ComponentRef Resistor = ComponentRef.Parse("melange-basic:resistor");

    [Fact]
    public void View_maps_between_screen_and_sheet()
    {
        var view = new SheetView(new Point(-100, 50), 2);

        Assert.Equal(new Point(0, 0), view.ToScreen(new Point(-100, 50)));
        Assert.Equal(new Point(10, 20), view.ToSheet(view.ToScreen(new Point(10, 20))));
        Assert.Equal(new GridPoint(-96, 48), view.Snap(new Point(7, -3), 16));
        Assert.Equal(new Point(-110, 45), view.Pan(new Vector(20, 10)).Origin);
    }

    [Fact]
    public void Zooming_keeps_the_point_under_the_pointer()
    {
        var view = new SheetView(new Point(0, 0), 1);
        var pointer = new Point(200, 100);
        var before = view.ToSheet(pointer);

        var zoomed = view.ZoomAround(pointer, 2.5);

        Assert.Equal(2.5, zoomed.Zoom);
        Assert.Equal(before.X, zoomed.ToSheet(pointer).X, 9);
        Assert.Equal(before.Y, zoomed.ToSheet(pointer).Y, 9);
        Assert.Equal(SheetView.MaxZoom, view.ZoomAround(pointer, 1e9).Zoom);
    }

    [Fact]
    public void Fit_shows_the_whole_rectangle()
    {
        var bounds = new GridRect(new GridPoint(-1000, 200), new GridPoint(3000, 900));
        var size = new Size(800, 600);

        var view = SheetView.Fit(bounds, size);
        var a = view.ToScreen(bounds.Min);
        var b = view.ToScreen(bounds.Max);

        Assert.True(a.X >= 0 && a.Y >= 0 && b.X <= size.Width && b.Y <= size.Height, $"{a} .. {b}");
        Assert.Equal(size.Width / 2, (a.X + b.X) / 2, 6);
    }

    [Theory]
    [InlineData(1.0, 16)]
    [InlineData(0.5, 16)]
    [InlineData(0.4, 64)]
    [InlineData(0.05, 256)]
    public void Grid_thins_out_when_zoomed_out(double zoom, int step) => Assert.Equal(step, SchematicFrame.GridStepFor(zoom));

    [Theory]
    [InlineData("R0", TextAlignment.Left, false, TextAlignment.Left, false)]
    [InlineData("R180", TextAlignment.Left, false, TextAlignment.Right, false)]
    [InlineData("M0", TextAlignment.Left, false, TextAlignment.Right, false)]
    [InlineData("R90", TextAlignment.Left, false, TextAlignment.Right, true)]
    [InlineData("R270", TextAlignment.Left, false, TextAlignment.Left, true)]
    [InlineData("R180", TextAlignment.Top, false, TextAlignment.Bottom, false)]
    [InlineData("R90", TextAlignment.Center, true, TextAlignment.Center, false)]
    public void Text_stays_upright_and_on_its_side(string orientation, TextAlignment alignment, bool vertical, TextAlignment expected, bool expectVertical)
    {
        Assert.Equal((expected, expectVertical), TextPlacement.Resolve(alignment, vertical, Orientation.Parse(orientation)));
    }

    [Fact]
    public void Arcs_sweep_counter_clockwise_on_screen()
    {
        // From the right (0°) counter-clockwise to the top (-90° in Skia): a quarter turn.
        using var path = SchematicPainter.ArcPath(new SymbolArc(new GridPoint(-8, -8), new GridPoint(8, 8), new GridPoint(8, 0), new GridPoint(0, -8)));

        var bounds = path.Bounds;
        Assert.InRange(bounds.Top, -8.01f, -7.99f);
        Assert.InRange(bounds.Bottom, -0.01f, 0.01f);
        Assert.InRange(bounds.Left, -0.01f, 0.01f);
    }

    [Fact]
    public Task A_sheet_draws_symbols_wires_and_junctions_in_theme_colours() => Headless.RunAsync(() =>
    {
        var (window, canvas) = Show(RcSheet(out _, out _), ThemeVariant.Light);
        canvas.View = new SheetView(new Point(-160, -80), 2);
        var theme = canvas.Colours;

        using var frame = Capture(window);
        Screenshots.Save(frame, "schematic-canvas-light");

        // The wire from the resistor's lower pin runs right at y = 64.
        var wire = canvas.View.ToScreen(new GridPoint(48, 64));
        Assert.True(Pixels.IsNear(frame, wire.X, wire.Y, theme.Wire), "wire");

        // The resistor's lead is at x = 0 between y = 0 and 12.
        var lead = canvas.View.ToScreen(new GridPoint(0, 6));
        Assert.True(Pixels.IsNear(frame, lead.X, lead.Y, theme.Body), "resistor body");

        // Far from everything is background.
        Assert.True(Pixels.IsNear(frame, 5, Height - 5, theme.Background, tolerance: 4), "background");
        window.Close();
    });

    [Fact]
    public void A_body_is_what_the_outlines_enclose_however_they_are_drawn()
    {
        // A box of four lines with a bubble and a clock mark, a gate of lines and an arc, and a resistor's zigzag, which encloses nothing.
        var box = Body(
            new SymbolLine(new(-80, 0), new(80, 0)), new SymbolLine(new(-80, 0), new(-80, 144)), new SymbolLine(new(-80, 144), new(80, 144)), new SymbolLine(new(80, 144), new(80, 0)),
            new SymbolLine(new(-80, 88), new(-72, 96)), new SymbolLine(new(-80, 104), new(-72, 96)), new SymbolEllipse(new(80, 88), new(96, 104)));
        Assert.True(box.Contains(0, 72) && box.Contains(-78, 96) && box.Contains(88, 96));
        Assert.False(box.Contains(88, 72) || box.Contains(0, -4));

        var gate = Body(
            new SymbolLine(new(0, 0), new(32, 0)), new SymbolLine(new(0, 0), new(0, 64)), new SymbolLine(new(0, 64), new(32, 64)),
            new SymbolArc(new(0, 0), new(64, 64), new(32, 64), new(32, 0)));
        Assert.True(gate.Contains(16, 32) && gate.Contains(60, 32));
        Assert.False(gate.Contains(62, 4));

        var zigzag = Body(new SymbolLine(new(0, 0), new(16, 8)), new SymbolLine(new(16, 8), new(-16, 24)), new SymbolLine(new(-16, 24), new(16, 40)));
        Assert.False(zigzag.Contains(0, 8) || zigzag.Contains(8, 24));

        static SkiaSharp.SKPath Body(params SymbolPrimitive[] graphics) => SchematicPainter.BodyPath(new SymbolDefinition("test", "part", [], [.. graphics]));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    public Task The_grid_does_not_show_through_a_part_but_a_wire_across_it_does(double zoom) => Headless.RunAsync(() =>
    {
        var symbol = new SymbolDefinition("test", "box", [], [new SymbolRect(new GridPoint(-40, -40), new GridPoint(40, 40))]);
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse(symbol.Reference), "U1", new GridPoint(0, 0));
        var wire = new Wire(ObjectId.NewId(), new GridPoint(-96, 16), new GridPoint(96, 16));
        var (window, canvas) = Show(new Sheet(ObjectId.NewId(), "s").With([part, wire]), ThemeVariant.Light);
        canvas.Library = new OneSymbol(symbol);
        canvas.View = new SheetView(new Point(-160, -160), zoom);

        foreach (var variant in (ThemeVariant[])[ThemeVariant.Light, ThemeVariant.Dark])
        {
            window.RequestedThemeVariant = variant;
            using var frame = Capture(window);
            Assert.True(IsColour(new(-64, -16), canvas.Colours.Grid), "grid beside the part");
            Assert.True(IsColour(new(-16, -16), canvas.Colours.Background), "body");
            Assert.False(IsColour(new(-16, -16), canvas.Colours.Grid), "grid in the part");

            // The same on the part as beside it; zoomed out, the wire is a thin line that blends with what is behind.
            var (across, beside) = (canvas.View.ToScreen(new GridPoint(-8, 16)), canvas.View.ToScreen(new GridPoint(-72, 16)));
            Assert.Equal(Pixels.At(frame, beside.X, beside.Y), Pixels.At(frame, across.X, across.Y));
            Assert.NotEqual(canvas.Colours.Background, Pixels.At(frame, across.X, across.Y));

            bool IsColour(GridPoint at, Avalonia.Media.Color colour)
            {
                var screen = canvas.View.ToScreen(at);
                return Pixels.IsNear(frame, screen.X, screen.Y, colour, tolerance: 12);
            }
        }

        window.Close();
    });

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    public Task A_part_being_placed_hides_the_pins_and_text_of_the_part_under_it(double zoom) => Headless.RunAsync(() =>
    {
        // Text and a pin at the right of a box, which the part being placed covers with its empty left half.
        var symbol = new SymbolDefinition("test", "chip", [new SymbolPin("OUT", new GridPoint(96, 0))],
            [new SymbolRect(new GridPoint(-96, -96), new GridPoint(96, 96)), new SymbolText(new GridPoint(88, 0), "HHHH", TextAlignment.Right)]);
        var reference = ComponentRef.Parse(symbol.Reference);
        var placed = new ComponentInstance(ObjectId.NewId(), reference, "U1", new GridPoint(0, 0));
        var (window, canvas) = Show(new Sheet(ObjectId.NewId(), "s").With(placed), ThemeVariant.Dark);
        canvas.Library = new OneSymbol(symbol);
        canvas.View = new SheetView(new Point(-160, -160), zoom);
        var (text, pin) = (new GridRect(new GridPoint(50, -6), new GridPoint(86, 6)), new GridRect(new GridPoint(92, -4), new GridPoint(100, 4)));
        Assert.True(HasInk(text) && HasInk(pin), "text and pin before");

        canvas.Tool = new PlaceTool(reference, "U", "chip");
        window.MouseMove(canvas.View.ToScreen(new GridPoint(96, 16)));

        // Twice, for the sprites of a still zoom; the part that is placed is newer than the tool, and still under the next one.
        Assert.False(HasInk(text) || HasInk(pin), "text or pin through the part being placed");
        Assert.False(HasInk(text) || HasInk(pin), "text or pin in the second frame");
        Assert.True(HasInk(new GridRect(new GridPoint(146, 10), new GridPoint(182, 22))), "text of the part being placed");
        using (var frame = Capture(window))
        {
            Screenshots.Save(frame, $"placing-over-a-part-{zoom * 100:0}");
        }

        // Placed, they look the same.
        canvas.Sheet = canvas.Sheet!.With(new ComponentInstance(ObjectId.NewId(), reference, "U2", new GridPoint(96, 16)));
        canvas.Tool = null;
        Assert.False(HasInk(text) || HasInk(pin), "text or pin through the placed part");
        window.Close();

        bool HasInk(GridRect area)
        {
            using var frame = Capture(window);
            var (a, b) = (canvas.View.ToScreen(area.Min), canvas.View.ToScreen(area.Max));
            for (var y = a.Y; y <= b.Y; y++)
            {
                for (var x = a.X; x <= b.X; x++)
                {
                    var (c, background) = (Pixels.At(frame, x, y), canvas.Colours.Background);
                    if (Math.Abs(c.R - background.R) + Math.Abs(c.G - background.G) + Math.Abs(c.B - background.B) > 60)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    });

    [Fact]
    public void Only_parts_that_overlap_are_stacked()
    {
        var ids = Enumerable.Range(0, 5).Select(_ => ObjectId.NewId()).ToArray();
        var stack = PartStack.Compute(
        [
            (ids[0], new(new(100, 0), new(200, 100))),
            (ids[1], new(new(0, 0), new(110, 100))), // over the first
            (ids[2], new(new(200, 0), new(300, 100))), // beside the first
            (ids[3], new(new(50, 50), new(150, 60))), // over the first two
            (ids[4], new(new(0, 100), new(100, 200))), // below the second
        ]);

        Assert.Equal([(0, true), (1, true), (0, false), (2, false), (0, false)], ids.Select(id => stack[id]));
    }

    [Fact]
    public Task Small_text_is_left_out_except_in_a_preview() => Headless.RunAsync(() =>
    {
        var symbol = new SymbolDefinition("test", "chip", [new SymbolPin("FAULT", new GridPoint(0, 0))], [new SymbolText(new GridPoint(8, 0), "FAULT")]);
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse(symbol.Reference), "", new GridPoint(0, 0));
        var (window, canvas) = Show(new Sheet(ObjectId.NewId(), "s").With(part), ThemeVariant.Light);
        canvas.Library = new OneSymbol(symbol);
        canvas.View = new SheetView(new Point(-200, -200), 0.2);

        Assert.False(HasText());
        Assert.Single(canvas.BuildFrame(canvas.Bounds.Size).Markers);
        canvas.IsPreview = true;
        Assert.True(HasText());
        Assert.Empty(canvas.BuildFrame(canvas.Bounds.Size).Markers);
        window.Close();

        bool HasText()
        {
            using var frame = Capture(window);
            var at = canvas.View.ToScreen(new GridPoint(8, 0));
            return Enumerable.Range(4, 20).Any(x => Pixels.IsNear(frame, at.X + x, at.Y, canvas.Colours.Body, tolerance: 100));
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_overlined_text_has_a_line_above_its_capitals(bool overline) => Headless.RunAsync(() =>
    {
        var symbol = new SymbolDefinition("test", "chip", [], [new SymbolText(new GridPoint(0, 0), "FAULT", Overline: overline)]);
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse(symbol.Reference), "U1", new GridPoint(0, 0));
        var (window, canvas) = Show(new Sheet(ObjectId.NewId(), "s").With(part), ThemeVariant.Light);
        canvas.Library = new OneSymbol(symbol);
        canvas.View = new SheetView(new Point(-20, -20), 8);

        using var frame = Capture(window);

        // Capitals 16 units high reach about 4.6 above the middle; the line is at about 6.5.
        var ink = Enumerable.Range(4, 24).Count(x =>
        {
            var at = canvas.View.ToScreen(new Point(x, -6.5));
            return Pixels.IsNear(frame, at.X, at.Y, canvas.Colours.Body);
        });
        Assert.Equal(overline ? 24 : 0, ink);
        window.Close();
    });

    [Fact]
    public Task The_dark_theme_changes_the_sheet() => Headless.RunAsync(() =>
    {
        var (window, canvas) = Show(RcSheet(out _, out _), ThemeVariant.Dark);
        canvas.ZoomToFit();

        using var frame = Capture(window);
        Screenshots.Save(frame, "schematic-canvas-dark");

        Assert.Equal(SchematicTheme.Dark, canvas.Colours);
        Assert.True(Pixels.IsNear(frame, 5, 5, SchematicTheme.Dark.Background, tolerance: 4));
        window.RequestedThemeVariant = ThemeVariant.Light;
        Assert.Equal(SchematicTheme.Light, canvas.Colours);
        window.Close();
    });

    [Fact]
    public Task Selected_objects_use_the_selection_colour() => Headless.RunAsync(() =>
    {
        var (window, canvas) = Show(RcSheet(out var r1, out var wire), ThemeVariant.Light);
        canvas.Selection = new HashSet<ObjectId> { wire.Id };

        var built = canvas.BuildFrame(canvas.Bounds.Size);

        Assert.Single(built.Junctions);
        Assert.Equal(canvas.Colours.Selection, Assert.Single(built.Wires, w => w.A == wire.A && w.B == wire.B).Color);
        Assert.Equal(canvas.Colours.Wire, Assert.Single(built.Wires, w => w.A != wire.A).Color);
        Assert.Equal(canvas.Colours.Body, Assert.Single(built.Symbols).Color);
        Assert.Contains(built.Texts, t => t.Text == "R1");
        Assert.Contains(built.Texts, t => t.Text == "1k");
        window.Close();
    });

    [Fact]
    public Task Zoom_to_fit_shows_every_object() => Headless.RunAsync(() =>
    {
        var sheet = RcSheet(out _, out _).With(new Wire(ObjectId.NewId(), new GridPoint(5000, 3000), new GridPoint(5200, 3000)));
        var (window, canvas) = Show(sheet, ThemeVariant.Light);

        canvas.ZoomToFit();

        var bounds = canvas.SheetBounds!.Value;
        var a = canvas.View.ToScreen(bounds.Min);
        var b = canvas.View.ToScreen(bounds.Max);
        Assert.True(a.X >= 0 && a.Y >= 0 && b.X <= Width && b.Y <= Height, $"{a} .. {b}");
        Assert.Equal(3, canvas.BuildFrame(canvas.Bounds.Size).Wires.Count);
        window.Close();
    });

    [Fact]
    public Task Coupled_inductors_have_a_dot_beside_their_first_pin() => Headless.RunAsync(() =>
    {
        ComponentInstance L(string name, int x, Orientation orientation) =>
            new(ObjectId.NewId(), ComponentRef.Parse("melange-basic:inductor"), name, new GridPoint(x, 100)) { Orientation = orientation };
        var (one, two, alone) = (L("L1", 100, Orientation.R0), L("L2", 200, Orientation.R180), L("L3", 300, Orientation.R0));
        var sheet = new Sheet(ObjectId.NewId(), "s").With([one, two, alone]);
        var (window, canvas) = Show(sheet, ThemeVariant.Light);
        canvas.View = SheetView.Default;
        Assert.Empty(canvas.BuildFrame(canvas.Bounds.Size).Dots);

        canvas.Sheet = sheet with { Couplings = [new InductorCoupling(ObjectId.NewId(), "K1", [one.Id, two.Id], "1")] };

        Assert.Equal([new GridPoint(90, 110), new GridPoint(210, 90)], canvas.BuildFrame(canvas.Bounds.Size).Dots.Select(d => d.At));
        window.Close();
    });

    [Fact]
    public Task Objects_off_screen_are_not_drawn() => Headless.RunAsync(() =>
    {
        var far = new Wire(ObjectId.NewId(), new GridPoint(100_000, 0), new GridPoint(100_064, 0));
        var (window, canvas) = Show(RcSheet(out _, out _).With(far), ThemeVariant.Light);
        canvas.View = SheetView.Default;

        var built = canvas.BuildFrame(canvas.Bounds.Size);

        Assert.Equal(2, built.Wires.Count);
        Assert.Single(built.Symbols);
        window.Close();
    });

    [Fact]
    public Task Middle_drag_pans_and_the_wheel_zooms_around_the_pointer() => Headless.RunAsync(() =>
    {
        var (window, canvas) = Show(RcSheet(out _, out _), ThemeVariant.Light);
        canvas.View = new SheetView(default, 1);

        window.MouseDown(new Point(100, 100), MouseButton.Middle);
        window.MouseMove(new Point(150, 120));
        window.MouseUp(new Point(150, 120), MouseButton.Middle);
        Assert.Equal(new Point(-50, -20), canvas.View.Origin);

        var under = canvas.View.ToSheet(new Point(300, 200));
        window.MouseWheel(new Point(300, 200), new Vector(0, 1));
        Assert.Equal(1.2, canvas.View.Zoom, 9);
        Assert.Equal(under.X, canvas.View.ToSheet(new Point(300, 200)).X, 6);
        Assert.Equal(new GridPoint(256, 176), canvas.PointerPosition);
        window.Close();
    });

    [Fact]
    public Task A_missing_symbol_draws_a_placeholder_box() => Headless.RunAsync(() =>
    {
        var unknown = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("ltspice:res"), "R9", new GridPoint(0, 0));
        var (window, canvas) = Show(new Sheet(ObjectId.NewId(), "s").With(unknown), ThemeVariant.Light);

        var built = canvas.BuildFrame(canvas.Bounds.Size);

        Assert.Single(built.Placeholders);
        Assert.Empty(built.Symbols);
        Assert.Contains(built.Texts, t => t.Text == "R9");
        window.Close();
    });

    [Fact]
    public Task A_placeholder_marks_its_definitions_pins_and_wires_connect_to_them() => Headless.RunAsync(() =>
    {
        var library = LibraryCatalog.CreateBasic();
        library.Add(new DefinitionsOnly());
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("bare:twopin"), "U1", new GridPoint(0, 0)) { Orientation = Orientation.R90 };
        var wire = new Wire(ObjectId.NewId(), new GridPoint(-64, 0), new GridPoint(-128, 0));
        var canvas = new SchematicCanvas { Library = library, Sheet = new Sheet(ObjectId.NewId(), "s").With([part, wire]) };
        var window = new Window { Width = Width, Height = Height, Content = canvas };
        window.Show();

        var placeholder = Assert.Single(canvas.BuildFrame(canvas.Bounds.Size).Placeholders);

        var pins = placeholder.Pins.ToHashSet();
        Assert.Equal(2, pins.Count);
        Assert.Contains(new GridPoint(0, 0), pins);
        Assert.Contains(Orientation.R90.Apply(new GridPoint(0, 64)), pins);
        Assert.All(pins, p => Assert.True(placeholder.Bounds.Contains(p)));

        // The wire ends on a pin of the placeholder, so it is not dangling.
        Assert.DoesNotContain(new GridPoint(-64, 0), canvas.BuildFrame(canvas.Bounds.Size).Markers);
        window.Close();
    });

    [Fact]
    public Task Highlighted_objects_use_the_highlight_colour_under_the_selection() => Headless.RunAsync(() =>
    {
        var (window, canvas) = Show(RcSheet(out _, out var wire), ThemeVariant.Light);
        var label = canvas.Sheet!.Objects.Values.OfType<NetLabel>().Single();
        canvas.Highlight = new HashSet<ObjectId> { wire.Id, label.Id };

        var built = canvas.BuildFrame(canvas.Bounds.Size);
        Assert.Equal(canvas.Colours.Highlight, Assert.Single(built.Wires, w => w.A == wire.A).Color);
        Assert.Equal(canvas.Colours.Highlight, Assert.Single(built.Texts, t => t.Text == "out").Color);

        canvas.Selection = new HashSet<ObjectId> { wire.Id };
        Assert.Equal(canvas.Colours.Selection, Assert.Single(canvas.BuildFrame(canvas.Bounds.Size).Wires, w => w.A == wire.A).Color);
        window.Close();
    });

    [Fact]
    public Task Reveal_centres_far_objects_and_zooms_out_for_wide_ones() => Headless.RunAsync(() =>
    {
        var far = new Wire(ObjectId.NewId(), new GridPoint(5000, 5000), new GridPoint(5064, 5000));
        var wide = new Wire(ObjectId.NewId(), new GridPoint(-20000, 0), new GridPoint(20000, 0));
        var (window, canvas) = Show(new Sheet(ObjectId.NewId(), "s").With([far, wide]), ThemeVariant.Light);
        var zoom = canvas.View.Zoom;

        canvas.Reveal([far.Id]);
        Assert.Equal(zoom, canvas.View.Zoom);
        var centre = canvas.View.ToScreen(new GridPoint(5032, 5000));
        Assert.Equal(canvas.Bounds.Width / 2, centre.X, 3);
        Assert.Equal(canvas.Bounds.Height / 2, centre.Y, 3);

        canvas.Reveal([wide.Id]);
        Assert.True(canvas.View.Zoom < zoom);
        Assert.True(canvas.View.Visible(canvas.Bounds.Size).Contains(new GridRect(wide.A, wide.B)));
        window.Close();
    });

    [Theory]
    [InlineData(0.3, 0.3535534)]
    [InlineData(0.25, 0.25)]
    [InlineData(0.5, 0.5)]
    public void Sprites_are_drawn_at_the_next_quarter_power_of_two(double zoom, float scale) =>
        Assert.Equal(scale, SchematicPainter.SpriteScale(zoom), 5);

    [Fact]
    public Task Zoomed_out_symbols_draw_from_sprites_where_the_paths_would_be() => Headless.RunAsync(() =>
    {
        var (window, canvas) = Show(RcSheet(out var r1, out _), ThemeVariant.Light);
        using var renderer = new SchematicFrameRenderer();
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(Width, Height));
        var background = canvas.Colours.Background;

        canvas.View = new SheetView(new Point(-200, -200), 1);
        renderer.Render(canvas, new Size(Width, Height), surface.Canvas);
        var near = Ink(surface, canvas.View, r1.Position, background);
        Assert.Equal(0, renderer.Painter.SpriteCount);

        canvas.View = new SheetView(new Point(-800, -800), 0.25);
        renderer.Render(canvas, new Size(Width, Height), surface.Canvas);
        var far = Ink(surface, canvas.View, r1.Position, background);

        Assert.True(renderer.Painter.SpriteCount > 0);
        Assert.True(near > 20 && far > 3, $"ink at 1: {near}, at 0.25: {far}");
        window.Close();
    });

    [Fact]
    public Task A_still_zoom_draws_sprites_at_exactly_that_zoom() => Headless.RunAsync(() =>
    {
        var (window, canvas) = Show(RcSheet(out var r1, out _), ThemeVariant.Light);
        using var renderer = new SchematicFrameRenderer();
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(Width, Height));
        var background = canvas.Colours.Background;

        // 0.3 is between sprite steps: the first frame filters the 0.354 sprites down, the second draws new ones.
        canvas.View = new SheetView(new Point(-700, -700), 0.3);
        renderer.Render(canvas, new Size(Width, Height), surface.Canvas);
        var moving = (Sprites: renderer.Painter.SpriteCount, Ink: Ink(surface, canvas.View, r1.Position, background));
        renderer.Render(canvas, new Size(Width, Height), surface.Canvas);
        var still = (Sprites: renderer.Painter.SpriteCount, Ink: Ink(surface, canvas.View, r1.Position, background));

        Assert.True(still.Sprites > moving.Sprites, $"sprites: {moving.Sprites}, then {still.Sprites}");
        Assert.True(moving.Ink > 3 && Math.Abs(still.Ink - moving.Ink) <= moving.Ink / 2, $"ink moving: {moving.Ink}, still: {still.Ink}");
        window.Close();
    });

    /// <summary>Pixels that are not background within a resistor's body (0..64 down from its pin) on screen.</summary>
    private static int Ink(SkiaSharp.SKSurface surface, SheetView view, GridPoint at, Avalonia.Media.Color background)
    {
        using var image = surface.Snapshot();
        using var pixels = image.PeekPixels();
        var top = view.ToScreen(at + new GridPoint(-12, 0));
        var bottom = view.ToScreen(at + new GridPoint(12, 64));
        var count = 0;
        for (var y = (int)top.Y; y <= (int)bottom.Y; y++)
        {
            for (var x = (int)top.X; x <= (int)bottom.X; x++)
            {
                var c = pixels.GetPixelColor(x, y);
                if (Math.Abs(c.Red - background.R) + Math.Abs(c.Green - background.G) + Math.Abs(c.Blue - background.B) > 60)
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>A library with a definition and no symbol, like LTspice's parts when LTspice is not installed.</summary>
    private sealed class DefinitionsOnly : ILibrarySource
    {
        public string Id => "bare";

        public string DisplayName => "Bare";

        public IReadOnlyList<PartInfo>? ImmediateParts => [];

        public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Melange.Library.ComponentDefinition? LoadDefinition(string name) =>
            new("bare", name, "X", [new("1", GridPoint.Origin), new("2", new GridPoint(0, 64))], [], "{name} {nodes}");

        public SymbolDefinition? LoadSymbol(string name) => null;
    }

    [Fact]
    public Task Built_in_sheet_colours_equal_the_tokens() => Headless.RunAsync(() =>
    {
        var window = new Window();
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://Melange.Controls/Theme/MelangeTheme.axaml")));

        Assert.Equal(SchematicTheme.Light, SchematicTheme.Resolve(window, ThemeVariant.Light));
        Assert.Equal(SchematicTheme.Dark, SchematicTheme.Resolve(window, ThemeVariant.Dark));
    });

    [Fact]
    public void Sheet_colours_stand_out_on_the_sheet()
    {
        foreach (var theme in new[] { SchematicTheme.Light, SchematicTheme.Dark })
        {
            foreach (var colour in new[] { theme.Wire, theme.Body, theme.Label, theme.Text, theme.Directive, theme.Selection, theme.Highlight, theme.Marker })
            {
                var ratio = ThemeTests.ContrastRatio(colour, theme.Background);
                Assert.True(ratio >= 3, $"{colour} has {ratio:F2}:1 on {theme.Background}; graphics need 3:1.");
            }
        }
    }

    /// <summary>A resistor at the origin with a wire from its lower pin, a T-branch and a label.</summary>
    internal static Sheet RcSheet(out ComponentInstance r1, out Wire wire)
    {
        r1 = new ComponentInstance(ObjectId.NewId(), Resistor, "R1", new GridPoint(0, 0)) { Properties = PropertyBag.Create(("value", "1k")) };
        wire = new Wire(ObjectId.NewId(), new GridPoint(0, 64), new GridPoint(128, 64));
        var branch = new Wire(ObjectId.NewId(), new GridPoint(64, 64), new GridPoint(64, 128));
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(128, 64), "out");
        return new Sheet(ObjectId.NewId(), "Main").With([r1, wire, branch, label]);
    }

    internal static (Window Window, SchematicCanvas Canvas) Show(Sheet sheet, ThemeVariant variant)
    {
        var canvas = new SchematicCanvas { Library = Library, Sheet = sheet };
        var window = new Window { Width = Width, Height = Height, Content = canvas, RequestedThemeVariant = variant };
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://Melange.Controls/Theme/MelangeTheme.axaml")));
        window.Show();
        window.UpdateLayout();
        return (window, canvas);
    }

    private sealed class OneSymbol(SymbolDefinition symbol) : ISymbolCatalog
    {
        public ComponentDefinition? Find(string reference) => null;

        public SymbolDefinition? FindSymbol(string reference) => reference == symbol.Reference ? symbol : null;
    }

    private static WriteableBitmap Capture(Window window) =>
        window.CaptureRenderedFrame() as WriteableBitmap ?? throw new InvalidOperationException("No frame was rendered.");
}
