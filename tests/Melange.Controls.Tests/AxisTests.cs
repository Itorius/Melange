using Melange.Controls.Plotting;

namespace Melange.Controls.Tests;

public class AxisTests
{
    [Theory]
    [InlineData(0, 1, 6, 0.2)]
    [InlineData(0, 1, 11, 0.1)]
    [InlineData(0, 10, 3, 5)]
    [InlineData(-3, 7, 6, 2)]
    [InlineData(0, 0.0005, 6, 0.0001)]
    [InlineData(1e9, 3e9, 5, 5e8)]
    public void Tick_steps_are_1_2_or_5_times_a_power_of_ten(double min, double max, int maxTicks, double step)
    {
        Assert.Equal(step, Ticks.Step(new AxisRange(min, max), maxTicks), step * 1e-9);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-0.3, 0.7)]
    [InlineData(1e-3, 1e-3 + 1e-12)]
    [InlineData(-5e12, 3e12)]
    [InlineData(123.456, 123.457)]
    public void Ticks_lie_in_the_range_and_never_exceed_the_limit(double min, double max)
    {
        var range = new AxisRange(min, max);
        for (var maxTicks = 2; maxTicks <= 20; maxTicks++)
        {
            var step = Ticks.Step(range, maxTicks);
            var ticks = Ticks.Linear(range, step);
            Assert.InRange(ticks.Count, 1, maxTicks);
            Assert.All(ticks, t => Assert.InRange(t, min - (step * 1e-6), max + (step * 1e-6)));
            Assert.All(ticks.Zip(ticks.Skip(1)), p => Assert.Equal(step, p.Second - p.First, step * 1e-3));
        }
    }

    [Fact]
    public void Ticks_have_no_floating_point_noise()
    {
        var ticks = Ticks.Linear(new AxisRange(-0.25, 0.35), 0.1);

        Assert.Equal([-0.2, -0.1, 0, 0.1, 0.2, 0.3], ticks);
    }

    [Theory]
    [InlineData(0.0002, 0.0001, "s", "200µs")]
    [InlineData(1.25, 0.05, "V", "1.25V")]
    [InlineData(1.2, 0.2, "V", "1.2V")]
    [InlineData(-20, 10, "dB", "-20dB")]
    [InlineData(0, 0.5, "A", "0A")]
    [InlineData(1500, 500, "Hz", "1.5kHz")]
    [InlineData(0.0010000005, 0.0000000005, "s", "1.0000005ms")]
    public void Tick_labels_use_engineering_notation(double value, double step, string unit, string label)
    {
        Assert.Equal(label, Ticks.Label(value, step, unit));
    }

    [Fact]
    public void Mapping_converts_both_ways_and_y_runs_upwards()
    {
        var y = new AxisMapping(new AxisRange(-1, 1), 200, 0);

        Assert.Equal(200, y.ToPixel(-1));
        Assert.Equal(100, y.ToPixel(0));
        Assert.Equal(0.5, y.FromPixel(y.ToPixel(0.5)), 12);
    }

    [Fact]
    public void Zooming_keeps_the_anchor_in_place()
    {
        var range = new AxisRange(0, 10).Zoom(0.5, 8);

        Assert.Equal(new AxisRange(4, 9), range);
        Assert.Equal(new AxisRange(2, 12), new AxisRange(0, 10).Shift(2));
    }

    [Fact]
    public void A_flat_range_is_widened()
    {
        Assert.Equal(new AxisRange(4.5, 5.5), new AxisRange(5, 5));
        Assert.Equal(new AxisRange(-1, 1), new AxisRange(0, 0));
        Assert.Equal(new AxisRange(1, 2), new AxisRange(2, 1));
    }

    [Fact]
    public void A_log_mapping_spaces_decades_evenly()
    {
        var x = new AxisMapping(new AxisRange(10, 1e5), 0, 400, logarithmic: true);

        Assert.True(x.IsLogarithmic);
        Assert.Equal(0, x.ToPixel(10), 9);
        Assert.Equal(100, x.ToPixel(100), 9);
        Assert.Equal(400, x.ToPixel(1e5), 9);
        Assert.Equal(1000, x.FromPixel(200), 9);
        Assert.True(double.IsNaN(x.ToPixel(0)));
        Assert.False(new AxisMapping(new AxisRange(-1, 1), 0, 400, logarithmic: true).IsLogarithmic);
    }

    [Fact]
    public void Log_zoom_and_pan_work_in_decades()
    {
        var x = new AxisMapping(new AxisRange(10, 1e5), 0, 400, logarithmic: true);

        var zoomed = x.Zoom(0.5, 200);
        Assert.Equal(100, zoomed.Min, 9);
        Assert.Equal(1e4, zoomed.Max, 6);

        var panned = x.Pan(100);
        Assert.Equal(1, panned.Min, 9);
        Assert.Equal(1e4, panned.Max, 6);
    }

    [Fact]
    public void Zooming_a_log_axis_far_out_stays_finite()
    {
        var range = new AxisRange(1, 1e6);
        for (var i = 0; i < 200; i++)
        {
            range = new AxisMapping(range, 0, 400, logarithmic: true).Zoom(1.2, 200);
        }

        Assert.True(double.IsFinite(range.Max));
        Assert.True(range.Min > 0);
        Assert.True(double.IsFinite(new AxisMapping(range, 0, 400, logarithmic: true).Pan(-1e6).Max));
    }

    [Fact]
    public void Log_ticks_label_decades_and_grid_the_rest()
    {
        var ticks = Ticks.Logarithmic(new AxisRange(10, 1e5), 10);

        Assert.Equal([10, 100, 1000, 1e4, 1e5], ticks.Where(t => t.IsMajor).Select(t => t.Value));
        Assert.Equal(5 + (4 * 8), ticks.Count);
        Assert.Equal("1kHz", Ticks.Label(1000, ticks.First(t => t.Value == 1000).Step, "Hz"));

        // Many decades: only some are labelled.
        Assert.True(Ticks.Logarithmic(new AxisRange(1e-3, 1e12), 5).Count(t => t.IsMajor) <= 5);
    }

    [Fact]
    public void Narrow_log_ranges_label_the_minor_ticks_or_fall_back_to_linear()
    {
        Assert.Equal([200, 300, 400, 500], Ticks.Logarithmic(new AxisRange(150, 550), 10).Where(t => t.IsMajor).Select(t => t.Value));

        var linear = Ticks.Logarithmic(new AxisRange(1000, 1100), 6);
        Assert.All(linear, t => Assert.True(t.IsMajor));
        Assert.Equal(1000, linear[0].Value);
        Assert.True(linear.Count >= 2);
    }
}
