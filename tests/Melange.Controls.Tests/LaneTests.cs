using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Melange.Controls.Plotting;
using Melange.Results.Digital;
using static Melange.Results.Digital.LogicState;

namespace Melange.Controls.Tests;

/// <summary>Digital signals below the traces of a plot.</summary>
public class LaneTests
{
    private static LogicWave Wave(params (double, LogicState)[] changes)
    {
        var wave = new LogicWave.Builder();
        foreach (var (time, state) in changes)
        {
            wave.Add(time, state);
        }

        return wave.Build();
    }

    private static PlotLane Lane(string name, params (double, LogicState)[] changes) => new(name, Colors.Blue, new BusWave([Wave(changes)], null), 10);

    private static PlotTrace Ramp()
    {
        var x = Enumerable.Range(0, 101).Select(i => i / 10.0).ToArray();
        return Traces.Make(x, x);
    }

    private static List<LaneSegment> Segments(PlotLane lane, double from, double to) => LaneDrawing.Segments(lane.Wave, lane.End, new AxisMapping(new AxisRange(from, to), 0, 100), 1);

    [Fact]
    public void A_lane_shows_each_value_from_its_change_to_the_next()
    {
        var lane = Lane("D(a)", (0, Low), (2, High), (5, Unknown));

        Assert.Equal([new(0, 20, 0), new(20, 50, 1), new(50, 100, 2)], Segments(lane, 0, 10));
        Assert.Equal([new(0, 50, 0), new(50, 100, 1)], Segments(lane, 1, 3));

        // Before the run and after it there is nothing.
        Assert.Equal([new(50, 60, 0), new(60, 75, 1), new(75, 100, 2)], Segments(lane, -10, 10));
        Assert.Empty(Segments(lane, 11, 12));
        Assert.Empty(Segments(Lane("D(a)"), 0, 10));
    }

    [Fact]
    public void A_pulse_narrower_than_a_pixel_is_still_seen()
    {
        var segments = Segments(Lane("D(a)", (0, Low), (5, High), (5.000001, Low)), 0, 10);

        Assert.Equal([0, -1, 2], segments.Select(s => s.Value));
        Assert.Equal((50, 51), (segments[1].From, segments[1].To));
    }

    [Fact]
    public void A_million_changes_take_as_many_parts_as_there_are_pixels_at_most()
    {
        // Slow at first, and then far faster than can be drawn.
        var changes = Enumerable.Range(0, 1_000_000).Select(i => (i < 5 ? i : 5 + (i * 4e-6), i % 2 == 0 ? Low : High)).ToArray();
        var lane = Lane("D(clk)", changes);

        var all = Segments(lane, 0, 10);
        Assert.Equal([0, 1, 2, 3, 4, -1, 999_999], all.Select(s => s.Value));
        Assert.Equal((0, 100), (all[0].From, all[^1].To));
        Assert.All(all.Zip(all.Skip(1)), p => Assert.Equal(p.First.To, p.Second.From));

        // About one change for each pixel, and a few.
        Assert.InRange(Segments(lane, 6, 6.0004).Count, 2, 200);
        Assert.Equal(11, Segments(lane, 6.000001, 6.000041).Count);
    }

    [Fact]
    public void A_logarithmic_axis_has_the_changes_in_their_decades()
    {
        var wave = new BusWave([Wave((0, Low), (1, High), (10, Low))], null);

        var segments = LaneDrawing.Segments(wave, 100, new AxisMapping(new AxisRange(0.1, 100), 0, 90, logarithmic: true), 1);

        Assert.Equal([30, 60, 90], segments.Select(s => Math.Round(s.To, 6)));
    }

    [Fact]
    public void Unknown_and_undriven_states_are_drawn_differently_from_levels()
    {
        var area = new Rect(0, 0, 100, 20);
        var x = new AxisMapping(new AxisRange(0, 10), 0, 100);

        var levels = Draw(Low, High);
        Assert.Equal([0, 17.5f, 50, 17.5f, 50, 2.5f, 100, 2.5f], levels.Line);
        Assert.Empty(levels.Undriven);
        Assert.Empty(levels.Undefined);

        var undriven = Draw(Low, HighImpedance);
        Assert.Equal([50, 10, 100, 10, float.NaN, float.NaN], undriven.Undriven);
        Assert.Empty(undriven.Undefined);

        var unknown = Draw(Low, Unknown);
        Assert.NotEmpty(unknown.Undefined);
        Assert.All(unknown.Undefined.Where((_, i) => i % 2 == 0), v => Assert.True(float.IsNaN(v) || v is >= 50 and <= 100));
        Assert.Equal(new Rect(50, 2.5, 50, 15), Assert.Single(unknown.Blocks).Area);

        LaneFrame Draw(LogicState first, LogicState second) => LaneDrawing.Draw(Lane("D(a)", (0, first), (5, second)), area, x, 1, Colors.Red);
    }

    [Theory]
    [InlineData(BusFormat.Hexadecimal, "2", "3", "x")]
    [InlineData(BusFormat.Binary, "10", "11", "1x")]
    public void A_bus_has_its_values_written_in_it(BusFormat format, string first, string second, string third)
    {
        var bus = new PlotLane("count", Colors.Blue, new BusWave([Wave((0, High)), Wave((0, Low), (3, High), (6, Unknown), (9.95, High))], format), 10);

        var frame = LaneDrawing.Draw(bus, new Rect(0, 0, 100, 20), new AxisMapping(new AxisRange(0, 10), 0, 100), 1, Colors.Red);

        // The last value is too short for a text.
        Assert.Equal([(first, false), (second, false), (third, true)], frame.Texts.Select(t => (t.Text, t.IsUndefined)));
        Assert.Equal(format == BusFormat.Binary ? "1x" : "x", bus.TextAt(7));
        Assert.Null(bus.TextAt(11));
    }

    [Fact]
    public Task Lanes_share_the_x_axis_and_the_cursors_with_the_traces() => Headless.RunAsync(() =>
    {
        var (window, plot) = Show([Ramp()], [Lane("D(a)", (0, Low), (2, High)), Lane("D(b)", (0, Unknown), (7, HighImpedance))]);
        var lanes = Assert.NotNull(plot.LanesArea);
        Assert.Equal((plot.PlotArea.Left, plot.PlotArea.Right, 48), (lanes.Left, lanes.Right, lanes.Height));
        Assert.True(lanes.Top > plot.PlotArea.Bottom);

        (plot.Cursor1, plot.Cursor2, plot.ShowCursors) = (1, 8, true);
        Assert.Equal([("Cursor 1", "1s, 1V"), ("Cursor 2", "8s, 8V")], plot.Readout!.Rows.Take(2).Select(r => (r.Label, r.Value)));
        Assert.Equal([("D(a)", "0 → 1"), ("D(b)", "x → z")], plot.Readout.Rows.TakeLast(2).Select(r => (r.Label, r.Value)));

        // Over a lane a cursor is pulled to its changes, and not to the samples of the trace.
        var map = new AxisMapping(plot.XRange, lanes.Left, lanes.Right);
        Drag(window, new Point(map.ToPixel(1), lanes.Top + 5), new Point(map.ToPixel(2) + 4, lanes.Top + 5));
        Assert.Equal(2, plot.Cursor1);
        Drag(window, new Point(map.ToPixel(2), lanes.Top + 5), new Point(map.ToPixel(4.04), lanes.Top + 5));
        Assert.Equal(4.04, plot.Cursor1!.Value, 1e-9);

        // Zooming and panning there leave the y axis alone.
        var y = plot.YRange;
        window.MouseWheel(lanes.Center, new Vector(0, 1));
        Assert.Equal(10 / 1.2, plot.XRange.Span, 1e-9);
        Drag(window, lanes.Center, lanes.Center + new Point(-20, 15));
        Assert.Equal(y, plot.YRange);
        window.MouseDown(lanes.TopLeft + new Point(100, 5), MouseButton.Right);
        window.MouseMove(lanes.TopLeft + new Point(200, 6));
        window.MouseUp(lanes.TopLeft + new Point(200, 6), MouseButton.Right);
        Assert.Equal((y, true), (plot.YRange, plot.XRange.Span < 3));

        window.MouseMove(new Point(lanes.Center.X, lanes.Bottom - 5));
        Assert.Equal("D(b)", plot.HoveredLane?.Name);
        window.Close();
    });

    [Fact]
    public Task Lanes_alone_have_the_plot() => Headless.RunAsync(() =>
    {
        var (window, plot) = Show([], [Lane("D(a)", (0, Low), (2, High))]);

        Assert.Equal(new AxisRange(0, 10), plot.XRange);
        Assert.Equal(0, plot.PlotArea.Height);
        (plot.Cursor1, plot.Cursor2, plot.ShowCursors) = (1, 3, true);
        Assert.Equal([("Cursor 1", "1s"), ("Cursor 2", "3s"), ("Δx", "2s"), ("1/Δx", "500mHz"), ("D(a)", "0 → 1")], plot.Readout!.Rows.Select(r => (r.Label, r.Value)));
        Assert.Equal(2, plot.BuildFrame(plot.Bounds.Size, 1).Cursors.Count);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);

        // During a run they are empty.
        plot.ExpectedXRange = new AxisRange(0, 4);
        plot.Lanes = [Lane("D(a)")];
        Assert.Equal(new AxisRange(0, 4), plot.XRange);
        window.Close();
    });

    [Fact]
    public Task Many_lanes_leave_half_of_the_plot_to_the_traces() => Headless.RunAsync(() =>
    {
        var (window, plot) = Show([Ramp()], [.. Enumerable.Range(0, 40).Select(i => Lane($"D(d{i})", (0, Low), (2, High)))]);

        Assert.True(plot.PlotArea.Height >= plot.LanesArea!.Value.Height);
        Assert.Equal(40, plot.BuildFrame(plot.Bounds.Size, 1).Lanes!.Lanes.Count);
        window.Close();
    });

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task Screenshot(string theme) => Headless.RunAsync(() =>
    {
        var clock = Wave([.. Enumerable.Range(0, 41).Select(i => (i * 0.25, i % 2 == 0 ? Low : High))]);
        LogicWave[] bits = [.. Enumerable.Range(0, 4).Select(b => Wave([.. Enumerable.Range(0, 20).Select(i => (i * 0.5, i < 2 ? Unknown : (((i - 2) >> (3 - b)) & 1) == 1 ? High : Low))]))];
        var fast = Wave([(0, Low), .. Enumerable.Range(0, 20_000).Select(i => (4 + (i * 1e-4), i % 2 == 0 ? High : Low))]);
        var (window, plot) = Show([Ramp()],
        [
            new PlotLane("D(clk)", TracePaletteColor(1), new BusWave([clock], null), 10),
            new PlotLane("D(fast)", TracePaletteColor(2), new BusWave([fast], null), 10),
            new PlotLane("D(data_enable)", TracePaletteColor(3), new BusWave([Wave((0, HighImpedance), (3, High), (6, Low), (8, Unknown))], null), 10),
            new PlotLane("hex", TracePaletteColor(4), new BusWave(bits, BusFormat.Hexadecimal), 10),
            new PlotLane("bin", TracePaletteColor(5), new BusWave(bits, BusFormat.Binary), 10) { Detail = "R=1k" },
        ]);
        window.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        (plot.Cursor1, plot.Cursor2, plot.ShowCursors) = (1.4, 6.6, true);
        using var frame = window.CaptureRenderedFrame() as WriteableBitmap;
        Screenshots.Save(frame!, $"lanes-{theme}");
        window.Close();
    });

    private static Color TracePaletteColor(int index) => Melange.Controls.Theme.TracePalette.Colors[index];

    private static void Drag(Window window, Point from, Point to)
    {
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(to);
        window.MouseUp(to, MouseButton.Left);
    }

    private static (Window Window, WaveformPlot Plot) Show(IReadOnlyList<PlotTrace> traces, IReadOnlyList<PlotLane> lanes)
    {
        var plot = new WaveformPlot { Traces = traces, Lanes = lanes, XUnit = "s", YUnit = "V" };
        var window = new Window { Width = 800, Height = 460, Content = plot };
        window.Show();
        window.UpdateLayout();
        return (window, plot);
    }
}
