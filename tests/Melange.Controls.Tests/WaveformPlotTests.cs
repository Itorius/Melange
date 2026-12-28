using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Melange.Controls.Plotting;

namespace Melange.Controls.Tests;

public class WaveformPlotTests
{
    private const int Width = 600;
    private const int Height = 400;

    [Fact]
    public Task A_trace_is_drawn_where_its_values_are() => Headless.RunAsync(() =>
    {
        // y = 0.25 for the first half, 0.75 for the second.
        var x = Enumerable.Range(0, 1001).Select(i => i / 1000.0).ToArray();
        var y = x.Select(v => v < 0.5 ? 0.25 : 0.75).ToArray();
        var (window, plot) = Show(Traces.Make(x, y, Colors.Red));
        plot.XRange = new AxisRange(0, 1);
        plot.YRange = new AxisRange(0, 1);

        using var frame = Capture(window);
        var area = plot.PlotArea;
        var mapX = new AxisMapping(plot.XRange, area.Left, area.Right);
        var mapY = new AxisMapping(plot.YRange, area.Bottom, area.Top);

        Assert.True(IsRed(frame, mapX.ToPixel(0.25), mapY.ToPixel(0.25)));
        Assert.True(IsRed(frame, mapX.ToPixel(0.75), mapY.ToPixel(0.75)));
        Assert.False(IsRed(frame, mapX.ToPixel(0.25), mapY.ToPixel(0.75)));
        Assert.False(IsRed(frame, mapX.ToPixel(0.75), mapY.ToPixel(0.25)));
        window.Close();
    });

    [Fact]
    public Task New_traces_are_autoscaled() => Headless.RunAsync(() =>
    {
        var x = Enumerable.Range(0, 1001).Select(i => i * 1e-6).ToArray();
        var y = x.Select(v => Math.Sin(v * 1e4) * 3).ToArray();
        var (window, plot) = Show(Traces.Make(x, y));

        Assert.Equal(0, plot.XRange.Min);
        Assert.Equal(1e-3, plot.XRange.Max, 15);
        Assert.InRange(plot.YRange.Min, -3.4, -3);
        Assert.InRange(plot.YRange.Max, 3, 3.4);
        window.Close();
    });

    [Fact]
    public Task Wheel_zooms_around_the_pointer_and_drag_pans() => Headless.RunAsync(() =>
    {
        var x = Enumerable.Range(0, 1001).Select(i => i / 100.0).ToArray();
        var (window, plot) = Show(Traces.Make(x, x));
        plot.SetView(new AxisRange(0, 10), new AxisRange(0, 10));
        var area = plot.PlotArea;
        var mapX = new AxisMapping(plot.XRange, area.Left, area.Right);
        var at = new Point(mapX.ToPixel(8), area.Center.Y);

        window.MouseWheel(at, new Vector(0, 1));
        Assert.Equal(10 / 1.2, plot.XRange.Span, 9);
        Assert.Equal(8, new AxisMapping(plot.XRange, area.Left, area.Right).FromPixel(at.X), 9);

        window.MouseWheel(at, new Vector(0, -1), RawInputModifiers.Control);
        Assert.Equal(10, plot.XRange.Span, 9);
        Assert.Equal(10 / 1.2, plot.YRange.Span, 9);

        var before = plot.XRange;
        var start = area.Center;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Point(area.Width / 10, 0));
        window.MouseUp(start + new Point(area.Width / 10, 0), MouseButton.Left);
        Assert.Equal(before.Min - (before.Span / 10), plot.XRange.Min, 9);

        window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
        Assert.Equal(new AxisRange(0, 10), plot.XRange);
        window.Close();
    });

    [Fact]
    public Task Right_drag_zooms_to_a_box() => Headless.RunAsync(() =>
    {
        var x = Enumerable.Range(0, 1001).Select(i => i / 100.0).ToArray();
        var (window, plot) = Show(Traces.Make(x, x));
        plot.SetView(new AxisRange(0, 10), new AxisRange(0, 10));
        var area = plot.PlotArea;
        var mapX = new AxisMapping(plot.XRange, area.Left, area.Right);
        var mapY = new AxisMapping(plot.YRange, area.Bottom, area.Top);

        var from = new Point(mapX.ToPixel(2), mapY.ToPixel(6));
        var to = new Point(mapX.ToPixel(4), mapY.ToPixel(3));
        window.MouseDown(from, MouseButton.Right);
        window.MouseMove(to);
        window.MouseUp(to, MouseButton.Right);

        Assert.Equal(2, plot.XRange.Min, 6);
        Assert.Equal(4, plot.XRange.Max, 6);
        Assert.Equal(3, plot.YRange.Min, 6);
        Assert.Equal(6, plot.YRange.Max, 6);
        window.Close();
    });

    [Fact]
    public Task Frames_read_only_a_small_part_of_a_large_trace() => Headless.RunAsync(() =>
    {
        const int Count = 1_000_000;
        var x = Enumerable.Range(0, Count).Select(i => (double)i).ToArray();
        var y = x.Select(v => Math.Sin(v / 1000)).ToArray();
        var trace = Traces.Make(x, y);
        var (window, plot) = Show(trace);

        var view = plot.XRange;
        for (var frame = 0; frame < 20; frame++)
        {
            view = frame % 2 == 0 ? view.Zoom(0.7, Count / 3.0) : view.Shift(view.Span / 20);
            plot.SetView(view, plot.YRange);
            var before = Traces.Reads(trace);
            plot.BuildFrame(new Size(Width, Height), 2);
            Assert.True(Traces.Reads(trace) - before < Count / 10, $"Frame {frame} read {Traces.Reads(trace) - before} values.");
        }

        window.Close();
    });

    private static (Window Window, WaveformPlot Plot) Show(PlotTrace trace)
    {
        var plot = new WaveformPlot { Traces = [trace], XUnit = "s", YUnit = "V" };
        var window = new Window { Width = Width, Height = Height, Content = plot };
        window.Show();
        window.UpdateLayout();
        plot.AutoScale();
        return (window, plot);
    }
    [Fact]
    public Task The_trace_under_the_pointer_is_hovered() => Headless.RunAsync(() =>
    {
        // Two flat lines, and the pointer moving from one to the other, then off the plot.
        var x = Enumerable.Range(0, 101).Select(i => i / 100.0).ToArray();
        var low = Traces.Make(x, [.. x.Select(_ => 0.25)], Colors.Red);
        var high = new PlotTrace("V(in)", Colors.Blue, Traces.Make(x, [.. x.Select(_ => 0.75)]).Pyramid);
        var (window, plot) = Show(low);
        plot.Traces = [low, high];
        plot.SetView(new AxisRange(0, 1), new AxisRange(0, 1));
        var area = plot.PlotArea;
        var mapX = new AxisMapping(plot.XRange, area.Left, area.Right);
        var mapY = new AxisMapping(plot.YRange, area.Bottom, area.Top);

        window.MouseMove(new Point(mapX.ToPixel(0.5), mapY.ToPixel(0.25) + 3));
        Assert.Same(low, plot.HoveredTrace);
        window.MouseMove(new Point(mapX.ToPixel(0.3), mapY.ToPixel(0.75) - 2));
        Assert.Same(high, plot.HoveredTrace);
        window.MouseMove(new Point(mapX.ToPixel(0.3), mapY.ToPixel(0.5)));
        Assert.Null(plot.HoveredTrace);

        window.MouseMove(new Point(mapX.ToPixel(0.5), mapY.ToPixel(0.25)));
        Assert.Same(low, plot.HoveredTrace);
        plot.Traces = [high];
        Assert.Null(plot.HoveredTrace);
        window.Close();
    });


    [Fact]
    public Task A_third_unit_has_a_plot_of_its_own_below_with_the_same_x_axis() => Headless.RunAsync(() =>
    {
        var x = Enumerable.Range(0, 101).Select(i => i / 100.0).ToArray();
        var volts = Traces.Make(x, [.. x.Select(v => v * 5)], Colors.Blue);
        var amps = new PlotTrace("I", Colors.Green, Traces.Make(x, [.. x.Select(v => v * 1e-3)]).Pyramid) { Axis = PlotAxis.Right };
        var watts = new PlotTrace("P", Colors.Red, Traces.Make(x, [.. x.Select(_ => 2.0)]).Pyramid) { Axis = PlotAxis.Below };
        var (window, plot) = Show(volts);
        plot.Traces = [volts, amps];
        Assert.Null(plot.BelowPlotArea);
        plot.Traces = [volts, amps, watts];

        // Each axis fits its own traces.
        Assert.InRange(plot.YRange.Max, 5, 6);
        Assert.InRange(plot.Y2Range.Max, 1e-3, 1.2e-3);
        var below = Assert.NotNull(plot.BelowPlotArea);
        Assert.Null(plot.LowerPlotArea);
        Assert.True(below.Top > plot.PlotArea.Bottom);
        Assert.Equal((plot.PlotArea.Left, plot.PlotArea.Right), (below.Left, below.Right));
        plot.SetView(plot.XRange, plot.YRange, plot.Y2Range, new AxisRange(0, 4));
        using (var frame = Capture(window))
        {
            Assert.True(IsRed(frame, below.Center.X, below.Center.Y));
        }

        window.MouseMove(below.Center);
        Assert.Same(watts, plot.HoveredTrace);
        var (y, y2) = (plot.YRange, plot.Y2Range);
        window.MouseWheel(below.Center, new Vector(0, 1), RawInputModifiers.None);
        Assert.Equal((y, y2), (plot.YRange, plot.Y2Range));
        Assert.True(plot.Y3Range.Span < 4);

        plot.CursorTrace = watts;
        plot.Y3Unit = "W";
        plot.ShowCursors = true;
        Assert.Contains(plot.Readout!.Rows, r => r.Value.EndsWith("2W", StringComparison.Ordinal));
        window.Close();
    });

    [Fact]
    public Task Stacked_axes_draw_the_right_axis_in_a_pane_below() => Headless.RunAsync(() =>
    {
        var x = Enumerable.Range(0, 101).Select(i => i / 100.0).ToArray();
        var gain = Traces.Make(x, [.. x.Select(_ => 0.5)], Colors.Blue);
        var phase = new PlotTrace("V(out)", Colors.Red, Traces.Make(x, [.. x.Select(_ => -45.0)]).Pyramid) { Axis = PlotAxis.Right };
        var (window, plot) = Show(gain);
        plot.Traces = [gain, phase];
        plot.StackedAxes = true;
        plot.SetView(new AxisRange(0, 1), new AxisRange(0, 1), new AxisRange(-90, 0));

        var lower = Assert.NotNull(plot.LowerPlotArea);
        Assert.True(lower.Top > plot.PlotArea.Bottom);
        Assert.Equal((plot.PlotArea.Left, plot.PlotArea.Right), (lower.Left, lower.Right));
        var middle = new Point(lower.Center.X, new AxisMapping(plot.Y2Range, lower.Bottom, lower.Top).ToPixel(-45));
        using (var frame = Capture(window))
        {
            Assert.True(IsRed(frame, middle.X, middle.Y));
        }

        window.MouseMove(middle);
        Assert.Same(phase, plot.HoveredTrace);

        // Panning and zooming in a pane moves the shared x axis and that pane's y axis only.
        window.MouseDown(middle, MouseButton.Left);
        window.MouseMove(middle + new Point(-40, 20));
        window.MouseUp(middle + new Point(-40, 20), MouseButton.Left);
        Assert.True(plot.XRange.Min > 0);
        Assert.Equal(new AxisRange(0, 1), plot.YRange);
        Assert.True(plot.Y2Range.Min > -90);
        var y2 = plot.Y2Range;
        window.MouseWheel(plot.PlotArea.Center, new Vector(0, 1), RawInputModifiers.None);
        Assert.True(plot.YRange.Span < 1);
        Assert.Equal(y2, plot.Y2Range);

        window.MouseDown(lower.TopLeft + new Point(10, 10), MouseButton.Right);
        window.MouseMove(new Point(lower.Left + 100, plot.PlotArea.Top));
        window.MouseMove(lower.TopLeft + new Point(100, 60));
        var y = plot.YRange;
        window.MouseUp(lower.TopLeft + new Point(100, 60), MouseButton.Right);
        Assert.Equal(y, plot.YRange);
        Assert.True(plot.Y2Range.Span < y2.Span);

        // Nothing for the lower pane: one pane.
        plot.Traces = [gain];
        Assert.Null(plot.LowerPlotArea);
        window.Close();
    });

    [Fact]
    public Task A_band_fills_the_area_between_its_runs() => Headless.RunAsync(() =>
    {
        // Three runs of the same vector, constant at 0.5, 0.2 and 0.8.
        double[] x = [0, 1, 0, 1, 0, 1], y = [0.5, 0.5, 0.2, 0.2, 0.8, 0.8];
        var all = Traces.Make(x, y, Colors.Red);
        var trace = new PlotTrace("V(out)", Colors.Red, all.Pyramid, 0, 2) { Band = [(0, 2), (2, 2), (4, 2)] };
        var (window, plot) = Show(trace);
        Assert.True(plot.YRange.Min < 0.2 && plot.YRange.Max > 0.8);
        plot.XRange = new AxisRange(0, 1);
        plot.YRange = new AxisRange(0, 1);

        var area = plot.PlotArea;
        var band = Assert.Single(plot.BuildFrame(plot.Bounds.Size, 1).Bands!);
        var mapY = new AxisMapping(plot.YRange, area.Bottom, area.Top);
        var ys = band.Points.Where((_, i) => i % 2 == 1).ToList();
        var xs = band.Points.Where((_, i) => i % 2 == 0).ToList();
        Assert.Equal(mapY.ToPixel(0.8), ys.Min(), 1);
        Assert.Equal(mapY.ToPixel(0.2), ys.Max(), 1);
        Assert.Equal(area.Left, xs.Min(), 1);
        Assert.Equal(area.Right, xs.Max(), 1);

        using var frame = Capture(window);
        var inside = Red(frame, area.Left + (area.Width * 0.53), mapY.ToPixel(0.33));
        var outside = Red(frame, area.Left + (area.Width * 0.53), mapY.ToPixel(0.93));
        Assert.True(Math.Abs(inside - outside) > 10, $"{inside} inside, {outside} outside");
        window.Close();
    });

    /// <summary>How much redder than green a pixel is.</summary>
    private static unsafe int Red(WriteableBitmap bitmap, double x, double y)
    {
        using var buffer = bitmap.Lock();
        var pixel = ((uint*)buffer.Address)[((int)y * buffer.RowBytes / 4) + (int)x];
        byte first = (byte)(pixel >> 16), last = (byte)pixel;
        return (buffer.Format == PixelFormat.Rgba8888 ? last : first) - (byte)(pixel >> 8);
    }

    private static WriteableBitmap Capture(Window window) =>
        window.CaptureRenderedFrame() as WriteableBitmap ?? throw new InvalidOperationException("No frame was rendered.");

    /// <summary>Whether the 3x3 pixels around (x, y) contain the trace's red.</summary>
    private static unsafe bool IsRed(WriteableBitmap bitmap, double x, double y)
    {
        using var buffer = bitmap.Lock();
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                int px = (int)x + dx, py = (int)y + dy;
                var pixel = ((uint*)buffer.Address)[(py * buffer.RowBytes / 4) + px];
                byte r = (byte)(pixel >> 16), g = (byte)(pixel >> 8), b = (byte)pixel;
                if (buffer.Format == PixelFormat.Rgba8888)
                {
                    (r, b) = (b, r);
                }

                if (r > 200 && g < 80 && b < 80)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
