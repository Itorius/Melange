using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Melange.Controls.Plotting;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.Controls.Tests;

public class NyquistPlotTests
{
    /// <summary>1 / (1 + jf): a half circle below the real axis from 1 to 0, with f = 1 at 0.5 - 0.5j.</summary>
    private static Complex LowPass(double f) => 1 / new Complex(1, f);

    [Fact]
    public Task A_curve_is_drawn_with_its_mirror_image_and_both_axes_have_one_scale() => Headless.RunAsync(() =>
    {
        var (window, plot) = Show(Make(LowPass));

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        var at = At(plot, new Complex(0.5, -0.5));
        var mirrored = At(plot, new Complex(0.5, 0.5));
        Assert.True(Pixels.IsNear(frame, at.X, at.Y, Colors.Red));

        // Fainter at negative frequencies: red, but mixed with the background.
        var faint = Pixels.At(frame, mirrored.X, mirrored.Y);
        Assert.True(faint.R - faint.B > 50 && faint.B > 60, $"{faint}");

        var area = plot.PlotArea;
        Assert.Equal(plot.RealRange.Span / area.Width, plot.ImaginaryRange.Span / area.Height, 12);
        Assert.True(plot.RealRange.Contains(-1) && plot.RealRange.Contains(1), $"{plot.RealRange}");
        window.Close();
    });

    [Fact]
    public Task Small_signals_fill_the_plot_without_the_critical_point() => Headless.RunAsync(() =>
    {
        var (window, plot) = Show(Make(f => LowPass(f) * 1e-6));

        Assert.False(plot.RealRange.Contains(-1));
        Assert.InRange(plot.ImaginaryRange.Span, 1e-6, 2e-6);
        Assert.Null(plot.BuildFrame(plot.Bounds.Size).Nyquist!.Critical);
        window.Close();
    });

    [Fact]
    public Task A_large_loop_gain_is_drawn_exactly_around_the_critical_point() => Headless.RunAsync(() =>
    {
        // A gain of a million with three poles: at 100 it passes near -1 while it starts far outside the view.
        static Complex Loop(double f) => 1e6 / (new Complex(1, f * 1e3) * new Complex(1, f / 30) * new Complex(1, f / 300));
        var (window, plot) = Show(Make(Loop));
        Assert.True(plot.RealRange.Max > 1e6);

        plot.ZoomToCriticalPoint();
        Assert.True(plot.RealRange.Span < 10 && plot.RealRange.Contains(-1) && plot.RealRange.Contains(1), $"{plot.RealRange}");

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        var seen = Frequencies.Select(Loop).Where(v => plot.RealRange.Contains(v.Real) && plot.ImaginaryRange.Contains(v.Imaginary)).ToList();
        Assert.True(seen.Count > 20);
        Assert.All(seen, v => Assert.True(Pixels.IsNear(frame, At(plot, v).X, At(plot, v).Y, Colors.Red, 90), $"Nothing at {v}."));
        Assert.All(plot.BuildFrame(plot.Bounds.Size).Traces.SelectMany(t => t.Points).Where(p => !float.IsNaN(p)), p => Assert.InRange(p, -100, 1000));

        plot.AutoScale();
        Assert.True(plot.RealRange.Max > 1e6);
        window.Close();
    });

    [Fact]
    public Task Wheel_zooms_around_the_pointer_drag_pans_and_a_box_fits() => Headless.RunAsync(() =>
    {
        var (window, plot) = Show(Make(LowPass));
        var before = plot.RealRange;
        var at = At(plot, new Complex(0.5, 0.25));

        window.MouseWheel(at, new Avalonia.Vector(0, 1));
        Assert.Equal(before.Span / 1.2, plot.RealRange.Span, 9);
        Assert.Equal(at.X, At(plot, new Complex(0.5, 0.25)).X, 6);
        Assert.Equal(at.Y, At(plot, new Complex(0.5, 0.25)).Y, 6);

        window.MouseDown(at, MouseButton.Left);
        window.MouseMove(at + new Point(30, -20));
        window.MouseUp(at + new Point(30, -20), MouseButton.Left);
        Assert.Equal(at.X + 30, At(plot, new Complex(0.5, 0.25)).X, 6);
        Assert.Equal(at.Y - 20, At(plot, new Complex(0.5, 0.25)).Y, 6);

        plot.AutoScale();
        var (from, to) = (At(plot, new Complex(-0.2, 0.3)), At(plot, new Complex(0.4, -0.3)));
        window.MouseDown(from, MouseButton.Right);
        window.MouseMove(to);
        window.MouseUp(to, MouseButton.Right);
        Assert.Equal(0.1, (plot.RealRange.Min + plot.RealRange.Max) / 2, 6);
        Assert.Equal(0.6, Math.Min(plot.RealRange.Span, plot.ImaginaryRange.Span), 6);

        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Assert.Equal(before, plot.RealRange);
        window.Close();
    });

    [Fact]
    public Task Cursors_are_dragged_along_the_curve_and_read_its_values() => Headless.RunAsync(() =>
    {
        var (window, plot) = Show(Make(LowPass));
        Assert.Empty(plot.Readout);
        (plot.Cursor1, plot.Cursor2, plot.ShowCursors) = (0.1, 1, true);

        Assert.Equal("1Hz", plot.Readout[3].Value);
        Assert.Equal("500mV, -500mV", plot.Readout[4].Value);
        Assert.Equal("-3.0103dB, -45°", plot.Readout[5].Value);

        var start = At(plot, LowPass(0.1));
        var target = At(plot, LowPass(3));
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(target);
        window.MouseUp(target, MouseButton.Left);
        Assert.InRange(plot.Cursor1!.Value, 2.8, 3.2);
        Assert.Equal(1, plot.Cursor2);
        window.Close();
    });

    [Fact]
    public Task A_Smith_chart_has_impedances_as_its_grid_and_in_its_readout() => Headless.RunAsync(() =>
    {
        // 25 ohm and an inductor that is 50 ohm at f = 1, seen from 50 ohm: the circle of r = 0.5.
        static Complex Reflection(double f) => (new Complex(25, 50 * f) - 50) / (new Complex(25, 50 * f) + 50);
        var (window, plot) = Show(Make(Reflection, name: "S11"));
        plot.Smith = new SmithChart([50, 75]);

        Assert.True(plot.RealRange.Contains(-1) && plot.RealRange.Contains(1) && plot.ImaginaryRange.Contains(-1) && plot.ImaginaryRange.Contains(1));
        var frame = plot.BuildFrame(plot.Bounds.Size);
        Assert.Single(frame.Traces);
        Assert.Empty(frame.XTicks);
        Assert.Null(frame.Nyquist!.Critical);
        Assert.Equal(["0", "∞", "0.2", "j0.2", "-j0.2"], frame.Nyquist.Smith!.Labels.Take(5).Select(l => l.Text));

        // r = 1 goes through the middle, and the reactances end on the rim: j1 at the top.
        var middle = At(plot, Complex.Zero);
        Assert.Contains(frame.Nyquist.Smith.Lines, line => Enumerable.Range(0, line.Length / 2).Any(i => Math.Abs(line[2 * i] - middle.X) < 1 && Math.Abs(line[(2 * i) + 1] - middle.Y) < 1));
        var top = frame.Nyquist.Smith.Labels.Single(l => l.Text == "j1").At;
        Assert.True(Math.Abs(top.X - middle.X) < 1 && top.Y < At(plot, Complex.ImaginaryOne).Y);

        using (var picture = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            var at = At(plot, Reflection(1));
            Assert.True(Pixels.IsNear(picture, at.X, at.Y, Colors.Red));
        }

        (plot.Cursor1, plot.ShowCursors) = (1, true);
        Assert.Equal(["Cursor 1", "Re, Im at 1", "Impedance at 1", "SWR at 1", "Gain, phase at 1"], plot.Readout.Select(r => r.Label));
        Assert.Equal("25 + j50 Ω", plot.Readout[2].Value);
        Assert.Equal("4.26556", plot.Readout[3].Value);
        window.Close();
    });

    [Theory]
    [InlineData("S11", 50.0)]
    [InlineData("s22", 75.0)]
    [InlineData("S33", 50.0)]
    [InlineData("S10_10", 50.0)]
    [InlineData("Sopt", 50.0)]
    [InlineData("S21", null)]
    [InlineData("S1_2", null)]
    [InlineData("S11*2", null)]
    [InlineData("V(out)", null)]
    public void Only_reflections_have_an_impedance(string trace, double? reference) =>
        Assert.Equal(reference, new SmithChart([50, 75]).ReferenceOf(trace));

    [Fact]
    public void Impedances_are_written_with_their_sign()
    {
        Assert.Equal("50 + j0 Ω", SmithChart.Text(SmithChart.ImpedanceOf(Complex.Zero, 50)));
        Assert.Equal("0 - j50 Ω", SmithChart.Text(SmithChart.ImpedanceOf(-Complex.ImaginaryOne, 50)));
        Assert.Equal("open", SmithChart.Text(SmithChart.ImpedanceOf(Complex.One, 50)));
    }

    [Fact]
    public Task Pointing_at_a_curve_tells_the_trace_and_the_frequency() => Headless.RunAsync(() =>
    {
        var trace = Make(LowPass);
        var (window, plot) = Show(trace);

        window.MouseMove(At(plot, new Complex(0.5, -0.5)));
        Assert.Same(trace, plot.HoveredTrace);
        Assert.StartsWith("1", Assert.Single(plot.BuildFrame(plot.Bounds.Size).Nyquist!.Points).Label, StringComparison.Ordinal);

        window.MouseMove(At(plot, new Complex(0.5, 0.5)));
        Assert.StartsWith("-1", Assert.Single(plot.BuildFrame(plot.Bounds.Size).Nyquist!.Points).Label, StringComparison.Ordinal);

        window.MouseMove(At(plot, new Complex(0.5, 0)));
        Assert.Null(plot.HoveredTrace);
        window.Close();
    });

    [Fact]
    public Task Real_traces_are_left_out_and_said_so_when_there_is_nothing_else() => Headless.RunAsync(() =>
    {
        double[] x = [1, 2, 3];
        var (window, plot) = Show(Traces.Make(x, x));

        var frame = plot.BuildFrame(plot.Bounds.Size);
        Assert.Empty(frame.Traces);
        Assert.Contains("complex", frame.Message, StringComparison.Ordinal);

        plot.Traces = [Traces.Make(x, x), Make(LowPass)];
        frame = plot.BuildFrame(plot.Bounds.Size);
        Assert.Equal(2, frame.Traces.Count);
        Assert.Null(frame.Message);
        window.Close();
    });

    [Fact]
    public Task Runs_of_a_band_are_thin_lines_behind_the_trace() => Headless.RunAsync(() =>
    {
        // Three runs in one vector; the first is the trace itself.
        var all = Make(LowPass, 3);
        var (window, plot) = Show(new PlotTrace("V(out)", Colors.Red, all.Pyramid, 0, 601) { Band = [(0, 601), (601, 601), (1202, 601)] });

        var lines = plot.BuildFrame(plot.Bounds.Size).Traces;
        Assert.Equal(6, lines.Count);
        Assert.All(lines.Take(4), l => Assert.True(l.Thickness == 1 && l.Color.A < 100));
        Assert.Equal((1.5, (byte)255), (lines[5].Thickness, lines[5].Color.A));
        window.Close();
    });

    [Theory]
    [InlineData(-10, 5, 20, 5, 0, 5, 10, 5)]
    [InlineData(2, 2, 8, 8, 2, 2, 8, 8)]
    [InlineData(5, 5, 5, 1e9, 5, 5, 5, 10)]
    public void Lines_are_cut_at_the_edges(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy) =>
        Assert.Equal((new Point(cx, cy), new Point(dx, dy)), NyquistPath.Clip(new Point(ax, ay), new Point(bx, by), new Rect(0, 0, 10, 10)));

    [Fact]
    public void Lines_that_miss_the_view_are_not_drawn() =>
        Assert.Null(NyquistPath.Clip(new Point(-5, 8), new Point(8, 25), new Rect(0, 0, 10, 10)));

    private static double[] Frequencies { get; } = [.. Enumerable.Range(0, 601).Select(i => Math.Pow(10, -3 + (i / 100.0)))];

    private static PlotTrace Make(Func<double, Complex> response, int runs = 1, string name = "V(out)")
    {
        var frequencies = Enumerable.Repeat(Frequencies, runs).SelectMany(f => f).ToArray();
        var values = frequencies.Select(response).ToArray();
        var source = new TraceSamples(
            new ResultVector("frequency", VectorKind.Frequency, new CountingStorage(frequencies)),
            new ResultVector(name, name == "V(out)" ? VectorKind.Voltage : VectorKind.Other, new ComplexStorage(values)), TraceQuantity.MagnitudeDb);
        return new PlotTrace(name, Colors.Red, MinMaxPyramid.Build(source, TestContext.Current.CancellationToken));
    }

    private static Point At(NyquistPlot plot, Complex value) => new(
        new AxisMapping(plot.RealRange, plot.PlotArea.Left, plot.PlotArea.Right).ToPixel(value.Real),
        new AxisMapping(plot.ImaginaryRange, plot.PlotArea.Bottom, plot.PlotArea.Top).ToPixel(value.Imaginary));

    private static (Window Window, NyquistPlot Plot) Show(params PlotTrace[] traces)
    {
        var plot = new NyquistPlot { Traces = traces };
        var window = new Window { Width = 600, Height = 400, Content = plot };
        window.Show();
        window.UpdateLayout();
        return (window, plot);
    }

    private sealed class ComplexStorage(Complex[] values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => true;

        public double GetReal(int index) => values[index].Real;

        public Complex GetComplex(int index) => values[index];
    }
}
