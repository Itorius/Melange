using System.Numerics;
using Melange.Results.Measurements;

namespace Melange.Results.Tests;

public sealed class FrequencyResponseTests
{
    private const double Fc = 1000;

    /// <summary>100 points per decade, as <paramref name="h"/> of j·f gives them.</summary>
    private static FrequencyResponse Measure(Func<Complex, Complex> h, double from = 1, int decades = 7)
    {
        double[] f = [.. Enumerable.Range(0, (decades * 100) + 1).Select(i => from * Math.Pow(10, i / 100.0))];
        return Assert.Single(FrequencyResponse.Measure(Frequency(f), Response([.. f.Select(x => h(new Complex(0, x)))]),
            [new StepRange(0, 0, f.Length, new Dictionary<string, double>())]));
    }

    private static ResultVector Frequency(double[] f) => new("frequency", VectorKind.Frequency, new CountingStorage([.. f.Select(x => new Complex(x, 0))], true));

    private static ResultVector Response(Complex[] h) => new("V(out)", VectorKind.Voltage, new CountingStorage(h, true));

    private static Complex Pole(Complex s, double f) => 1 / (1 + (s / f));

    /// <summary>Within 0.05 %: what interpolating between 100 points per decade costs.</summary>
    private static void Close(double expected, double? actual) =>
        Assert.InRange(Assert.NotNull(actual), expected - (Math.Abs(expected) * 5e-4), expected + (Math.Abs(expected) * 5e-4));

    [Fact]
    public void One_pole_has_a_bandwidth_and_phase_margin_but_never_reaches_half_a_turn()
    {
        var r = Measure(s => 100 * Pole(s, Fc));

        Assert.Null(r.LowerCutoff);
        Close(Fc, r.UpperCutoff);
        var unity = Fc * Math.Sqrt((100 * 100) - 1);
        Close(unity, r.UnityGain);
        Close(180 - (Math.Atan(unity / Fc) * 180 / Math.PI), r.PhaseMargin);
        Assert.Null(r.PhaseCrossover);
        Assert.Null(r.GainMargin);
        Assert.False(r.IsInverted);
    }

    [Fact]
    public void Two_equal_poles()
    {
        var r = Measure(s => 10 * Pole(s, Fc) * Pole(s, Fc));

        Close(Fc * Math.Sqrt(Math.Sqrt(2) - 1), r.UpperCutoff);
        Close(Fc * 3, r.UnityGain);
        Close(180 - (2 * Math.Atan(3) * 180 / Math.PI), r.PhaseMargin);
        Assert.Null(r.GainMargin);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(20)]
    public void Three_equal_poles_have_a_gain_margin_that_goes_negative_when_unstable(double gain)
    {
        var r = Measure(s => gain * Pole(s, Fc) * Pole(s, Fc) * Pole(s, Fc));

        // Each pole gives 60° at √3 fc, where the gain is an eighth.
        Close(Fc * Math.Sqrt(3), r.PhaseCrossover);
        Close(-20 * Math.Log10(gain / 8), r.GainMargin);
        var unity = Math.Sqrt(Math.Pow(gain, 2.0 / 3) - 1);
        Close(Fc * unity, r.UnityGain);
        Close(180 - (3 * Math.Atan(unity) * 180 / Math.PI), r.PhaseMargin);
        Assert.Equal(gain > 8, r.PhaseMargin < 0);
    }

    [Fact]
    public void A_loop_gain_measured_inverted_has_the_same_margins()
    {
        var r = Measure(s => -4 * Pole(s, Fc) * Pole(s, Fc) * Pole(s, Fc));
        var plain = Measure(s => 4 * Pole(s, Fc) * Pole(s, Fc) * Pole(s, Fc));

        Assert.True(r.IsInverted);
        Close(plain.PhaseMargin!.Value, r.PhaseMargin);
        Close(plain.GainMargin!.Value, r.GainMargin);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Integrators_set_the_phase_the_margins_count_from(int sign)
    {
        // Two integrators and a zero a decade below unity gain: a type 2 loop.
        var r = Measure(s => sign * Complex.Pow(Fc / s, 2) * (1 + (s / Fc)));

        Assert.Equal(sign < 0, r.IsInverted);
        var unity = Math.Sqrt((1 + Math.Sqrt(5)) / 2);
        Close(Fc * unity, r.UnityGain);
        Close(Math.Atan(unity) * 180 / Math.PI, r.PhaseMargin);
        Assert.Null(r.UpperCutoff);

        var single = Measure(s => sign * Fc / s);
        Close(90, single.PhaseMargin);
    }

    [Fact]
    public void High_pass_and_band_pass_have_a_lower_cutoff()
    {
        var high = Measure(s => (s / Fc) * Pole(s, Fc));
        Close(Fc, high.LowerCutoff);
        Assert.Null(high.UpperCutoff);

        // Q = 2: the cutoffs are fc/Q apart around fc.
        var band = Measure(s => (s / Fc / 2) / (1 + (s / Fc / 2) + ((s / Fc) * (s / Fc))));
        Assert.InRange(band.UpperCutoff!.Value - band.LowerCutoff!.Value, Fc / 2 * 0.998, Fc / 2 * 1.002);
        Close(Fc * Fc, band.UpperCutoff * band.LowerCutoff);
    }

    [Fact]
    public void A_peak_before_the_fall_does_not_move_the_reference()
    {
        // Q = 5, 14 dB of peaking; |H|² = 1/2 at x² = u.
        var r = Measure(s => 1 / (1 + (s / Fc / 5) + ((s / Fc) * (s / Fc))));
        var b = 2 - (1 / 25.0);
        Close(Fc * Math.Sqrt((b + Math.Sqrt((b * b) + 4)) / 2), r.UpperCutoff);
        Assert.Null(r.LowerCutoff);
    }

    [Fact]
    public void A_flat_or_empty_response_has_no_numbers_and_steps_are_measured_apart()
    {
        double[] f = [0, 10, 100, 1000, 0, 10, 100, 1000];
        var one = Complex.One;
        var results = FrequencyResponse.Measure(Frequency(f), Response([one, one, one, one, 0, 0, 0, 0]),
            [new StepRange(0, 0, 4, new Dictionary<string, double>()), new StepRange(1, 4, 4, new Dictionary<string, double>())]);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(new FrequencyResponse(r.Step, null, null, null, null, null, null, false), r));
        Assert.Equal([0, 1], results.Select(r => r.Step.Index));
    }
}
