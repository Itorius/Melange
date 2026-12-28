using Melange.Core.Units;

namespace Melange.Library.Tests;

public sealed class SourceWaveformTests
{
    private static WaveformSamples Sample(string text)
    {
        var samples = SourceWaveform.Parse(text)!.Sample(out var problem);
        Assert.Null(problem);
        Assert.Equal(samples!.Times.Order(), samples.Times);
        return samples;
    }

    /// <summary>The value at a time, on the straight line between the samples around it.</summary>
    private static double At(WaveformSamples samples, double time)
    {
        var i = Enumerable.Range(1, samples.Times.Count - 1).First(k => samples.Times[k] >= time && samples.Times[k] > samples.Times[k - 1]);
        var part = (time - samples.Times[i - 1]) / (samples.Times[i] - samples.Times[i - 1]);
        return samples.Values[i - 1] + (part * (samples.Values[i] - samples.Values[i - 1]));
    }

    [Theory]
    [InlineData("5", WaveformKind.Dc)]
    [InlineData("4k7", WaveformKind.Dc)]
    [InlineData("{Vin}", WaveformKind.Dc)]
    [InlineData("PULSE(0 1 0 1n 1n 5u 10u)", WaveformKind.Pulse)]
    [InlineData("SINE(0 {A} 1k)", WaveformKind.Sine)]
    [InlineData("EXP(0 1 0 1u 5u 1u)", WaveformKind.Exponential)]
    [InlineData("SFFM(0 1 10k 5 1k)", WaveformKind.FrequencyModulated)]
    [InlineData("PWL(0 0 +1n {max(a, b)})", WaveformKind.Points)]
    public void Text_that_is_taken_apart_comes_back_the_same(string text, WaveformKind kind)
    {
        var waveform = SourceWaveform.Parse(text)!;
        Assert.Equal(kind, waveform.Kind);
        Assert.Equal(text, waveform.ToString());
    }

    [Theory]
    [InlineData("PWL file=\"in.txt\"")]
    [InlineData("PWL repeat for 5 (0 0 1m 1) endrepeat")]
    [InlineData("wavefile=in.wav")]
    [InlineData("PWL(0 0 1m)")]
    [InlineData("SFFM(1 2 3 4 5 6)")]
    [InlineData("PULSE(0 1) + PULSE(0 2)")]
    [InlineData("abc")]
    public void Other_text_is_left_alone(string text) => Assert.Null(SourceWaveform.Parse(text));

    [Fact]
    public void Empty_arguments_are_zero_in_the_middle_and_left_out_at_the_end() =>
        Assert.Equal("PULSE(0 1 0 0 0 5u)", new SourceWaveform(WaveformKind.Pulse, ["0", "1", "", " ", "", "5u", "", ""]).ToString());

    [Fact]
    public void A_pulse_is_shown_for_two_periods()
    {
        var pulse = Sample("PULSE(1 5 1m 1m 2m 3m 10m)");
        Assert.Equal((0, 21e-3), (pulse.Times[0], pulse.Times[^1]));
        Assert.Equal(1, At(pulse, 0.5e-3), 9);
        Assert.Equal(3, At(pulse, 1.5e-3), 9);
        Assert.Equal(5, At(pulse, 4e-3), 9);
        Assert.Equal(3, At(pulse, 6e-3), 9);
        Assert.Equal(1, At(pulse, 9e-3), 9);
        Assert.Equal(5, At(pulse, 14e-3), 9);

        Assert.Equal(1, At(Sample("PULSE(1 5 1m 1m 2m 3m 10m 1)"), 10.9e-3), 9);
        Assert.Equal(5, Sample("PULSE(0 5)").Values[^1]);
        Assert.Equal(0, Sample("PULSE(0 5 0 0 0 1m)").Values[^1]);
        Assert.Equal(1, At(Sample("PULSE(0 1 0 1m 1m 0 2m)"), 3e-3), 9);
    }

    [Fact]
    public void A_sine_starts_late_decays_and_stops()
    {
        var sine = Sample("SINE(1 2 1k 1m 0 90 1)");
        Assert.Equal(3, At(sine, 0.5e-3), 4);
        Assert.Equal(-1, At(sine, 1.5e-3), 4);
        Assert.Equal(3, At(sine, 3e-3), 4);
        Assert.Equal(1 + (2 * Math.Exp(-0.25)), At(Sample("SINE(1 2 1k 0 1k)"), 0.25e-3), 4);
    }

    [Fact]
    public void An_exponential_rises_and_falls_and_a_modulated_sine_changes_its_frequency()
    {
        var exp = Sample("EXP(1 5 0 1m 10m 1m)");
        Assert.Equal(1 + (4 * (1 - Math.Exp(-1))), At(exp, 1e-3), 3);
        Assert.Equal(1 + (4 * Math.Exp(-1)), At(exp, 11e-3), 2);
        var fm = Sample("SFFM(1 2 10k 5 1k)");
        Assert.Equal(2e-3, fm.Times[^1], 9);
        Assert.Equal(1 + (2 * Math.Sin((2 * Math.PI * 1.25) + 5 * Math.Sin(2 * Math.PI * 0.125))), At(fm, 0.125e-3), 2);
    }

    [Fact]
    public void Points_hold_their_first_and_last_value_and_can_be_relative()
    {
        var points = Sample("PWL(1m 2 +1m 4 3m 0)");
        Assert.Equal([0, 1e-3, 2e-3, 3e-3], points.Times.Take(4).Select(t => Math.Round(t, 9)));
        Assert.Equal([2, 2, 4, 0, 0], points.Values);
    }

    [Theory]
    [InlineData("PULSE(0 1 0 1m 1m 9m 10m)", "The period is shorter than the rise, on and fall times together.")]
    [InlineData("PULSE(0)", "High is missing.")]
    [InlineData("SINE(0 1)", "Frequency is missing.")]
    [InlineData("SINE(0 1 0)", "Frequency must be more than 0.")]
    [InlineData("PWL()", "Add at least one point.")]
    [InlineData("PULSE(0 1 -1m)", "Delay cannot be negative.")]
    [InlineData("PWL(1m 0 0 1)", "Point 2 is earlier than the point before it.")]
    [InlineData("PULSE(0 {A})", "No preview: {A} gets its value when the simulation runs.")]
    public void What_cannot_be_drawn_says_why(string text, string why)
    {
        Assert.Null(SourceWaveform.Parse(text)!.Sample(out var problem));
        Assert.Equal(why, problem);
    }

    [Fact]
    public void Levels_have_the_unit_of_the_source() =>
        Assert.Equal("A", SourceWaveform.FieldsOf(WaveformKind.Sine, Unit.Ampere)[1].Unit!.Symbol);
}
