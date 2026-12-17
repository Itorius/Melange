using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Melange.Controls.Plotting;

namespace Melange.Controls.Tests;

public class CursorTests
{
    [Fact]
    public void Readout_differences_slope_and_frequency()
    {
        var readout = new CursorReadout("V(out)", "s", "V", 1e-3, 1, 3e-3, 2);

        Assert.Equal(2e-3, readout.Dx, 15);
        Assert.Equal(1, readout.Dy);
        Assert.Equal(500, readout.Slope!.Value, 9);
        Assert.Equal(500, readout.InverseDx!.Value, 9);
        Assert.Equal(
            [("Cursor 1", "1ms, 1V"), ("Cursor 2", "3ms, 2V"), ("Δx", "2ms"), ("Δy", "1V"), ("Slope", "500V/s"), ("1/Δx", "500Hz")],
            readout.Rows.Select(r => (r.Label, r.Value)));
    }

    [Fact]
    public void Readout_with_a_paired_trace_shows_both_values()
    {
        var readout = new CursorReadout("V(out)", "Hz", "dB", 100, -1, 1000, -21) { Paired = (-10, -80, "°") };

        Assert.Equal("100Hz, -1dB, -10°", readout.Rows[0].Value);
        Assert.Contains(readout.Rows, r => r is { Label: "Δphase", Value: "-70°" });
        Assert.Equal("1.11111ms", readout.Rows.Single(r => r.Label == "1/Δx").Value);
    }

    [Fact]
    public void Readout_outside_the_trace_has_no_values()
    {
        var readout = new CursorReadout("V(out)", "s", "V", 1, null, 1, 2);

        Assert.Null(readout.Dy);
        Assert.Null(readout.Slope);
        Assert.Null(readout.InverseDx);
        Assert.Equal("—", readout.Rows[0].Value.Split(", ")[1]);
    }

    [Fact]
    public void Readout_reads_the_trace_between_samples()
    {
        var x = Enumerable.Range(0, 11).Select(i => (double)i).ToArray();
        var trace = Traces.Make(x, x.Select(v => 2 * v).ToArray());

        var readout = CursorReadout.Compute(trace, 2.5, 7, "s", "V");

        Assert.Equal(5, readout.Y1);
        Assert.Equal(14, readout.Y2);
        Assert.Equal(2, readout.Slope);
    }

    [Fact]
    public Task Showing_cursors_places_them_on_samples_inside_the_view() => Headless.RunAsync(() =>
    {
        var x = Enumerable.Range(0, 101).Select(i => i / 10.0).ToArray();
        var (window, plot) = Show(Traces.Make(x, x));
        Assert.Null(plot.Readout);

        plot.ShowCursors = true;

        Assert.Equal(3.3, plot.Cursor1!.Value, 9);
        Assert.Equal(6.7, plot.Cursor2!.Value, 9);
        Assert.NotNull(plot.Readout);
        Assert.Equal(3.4, plot.Readout.Dx, 9);
        Assert.Equal(3.4, plot.Readout.Dy!.Value, 6);

        plot.ShowCursors = false;
        Assert.Null(plot.Readout);
        plot.Focus();
        window.KeyPress(Key.C, RawInputModifiers.None, PhysicalKey.C, "c");
        Assert.True(plot.ShowCursors);
        window.Close();
    });

    [Fact]
    public Task Dragging_a_cursor_moves_it_to_the_nearest_sample() => Headless.RunAsync(() =>
    {
        var x = Enumerable.Range(0, 11).Select(i => (double)i).ToArray();
        var (window, plot) = Show(Traces.Make(x, x));
        plot.SetView(new AxisRange(0, 10), new AxisRange(0, 10));
        plot.Cursor1 = 2;
        plot.Cursor2 = 8;
        plot.ShowCursors = true;
        var area = plot.PlotArea;
        var map = new AxisMapping(plot.XRange, area.Left, area.Right);

        var grab = new Point(map.ToPixel(2), area.Center.Y);
        var drop = new Point(map.ToPixel(4.4), area.Center.Y);
        window.MouseDown(grab, MouseButton.Left);
        window.MouseMove(drop);
        window.MouseUp(drop, MouseButton.Left);

        Assert.Equal(4, plot.Cursor1);
        Assert.Equal(8, plot.Cursor2);
        Assert.Equal(new AxisRange(0, 10), plot.XRange);
        Assert.Equal(4, plot.Readout!.Dx);

        // Zooming keeps the cursors where they are in data units.
        plot.SetView(new AxisRange(3, 9), plot.YRange);
        Assert.Equal(4, plot.Cursor1);
        Assert.Equal(8, plot.Cursor2);
        window.Close();
    });

    [Fact]
    public Task The_cursor_trace_can_be_chosen() => Headless.RunAsync(() =>
    {
        var x = Enumerable.Range(0, 11).Select(i => (double)i).ToArray();
        var first = Traces.Make(x, x);
        var second = Traces.Make(x, x.Select(v => -v).ToArray());
        var plot = new WaveformPlot { Traces = [first, second], ShowCursors = true, Cursor1 = 1, Cursor2 = 3 };

        Assert.Same(first, plot.EffectiveCursorTrace);
        Assert.Equal(2, plot.Readout!.Dy);

        plot.CursorTrace = second;
        Assert.Equal(-2, plot.Readout!.Dy);

        plot.Traces = [first];
        Assert.Same(first, plot.EffectiveCursorTrace);
        Assert.Equal(2, plot.Readout!.Dy);
    });

    private static (Window Window, WaveformPlot Plot) Show(PlotTrace trace)
    {
        var plot = new WaveformPlot { Traces = [trace], XUnit = "s", YUnit = "V" };
        var window = new Window { Width = 600, Height = 400, Content = plot };
        window.Show();
        window.UpdateLayout();
        return (window, plot);
    }
}
