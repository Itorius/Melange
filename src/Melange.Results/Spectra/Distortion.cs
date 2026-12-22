using System.Numerics;

namespace Melange.Results.Spectra;

/// <summary>One harmonic: its number (1 is the fundamental), its frequency in Hz and its amplitude (peak).</summary>
public sealed record Harmonic(int Order, double Frequency, double Amplitude);

/// <summary>How far one run of a waveform is from a sine.</summary>
/// <param name="Step">The run.</param>
/// <param name="Mean">The DC part.</param>
/// <param name="Harmonics">The fundamental and the harmonics after it.</param>
/// <param name="Periods">The number of whole periods measured, the last ones of the time range.</param>
public sealed record Distortion(StepRange Step, double Mean, IReadOnlyList<Harmonic> Harmonics, int Periods)
{
    /// <summary>The highest harmonic measured.</summary>
    public const int HighestOrder = 10;

    /// <summary>The fundamental's frequency in Hz.</summary>
    public double Fundamental => Harmonics[0].Frequency;

    /// <summary>Total harmonic distortion: the harmonics together relative to the fundamental (0.01 is 1%).</summary>
    public double Thd => Math.Sqrt(Harmonics.Skip(1).Sum(h => h.Amplitude * h.Amplitude)) / Harmonics[0].Amplitude;

    /// <summary>Below this many periods a window would mix neighbouring harmonics.</summary>
    private const int PeriodsForWindow = 4;

    /// <summary>
    /// Measures a waveform per step; an entry is null when there is no fundamental: nothing alternates, or the time range
    /// is shorter than a period.
    /// </summary>
    public static IReadOnlyList<Distortion?> Measure(SpectrumPlot spectrum, ResultVector waveform)
    {
        ArgumentNullException.ThrowIfNull(spectrum);
        ArgumentNullException.ThrowIfNull(waveform);
        return [.. spectrum.Source.Steps.Select((step, i) => Measure(spectrum.Source.Scale!, waveform, step, spectrum.RangeOf(i), spectrum.Settings.Fundamental))];
    }

    private static Distortion? Measure(ResultVector time, ResultVector vector, StepRange step, (double Start, double Stop) range, double? given)
    {
        if (EvenSamples.Read(time, vector, step) is not { } waveform)
        {
            return null;
        }

        var fundamental = given ?? Find(waveform, range);
        if (fundamental is not { } f || !(f > 0) || !double.IsFinite(f))
        {
            return null;
        }

        // Whole periods only, so that every harmonic falls on a frequency of the transform. The last ones, because a
        // circuit settles first. A little slack for a range that is a whole number of periods but for rounding.
        var periods = Math.Floor(((range.Stop - range.Start) * f) + 1e-6);
        if (periods < 1 || periods > EvenSamples.MaxSize / 4)
        {
            return null;
        }

        var count = (int)periods;
        var start = Math.Max(range.Start, range.Stop - (count / f));
        var size = Math.Max(EvenSamples.SizeFor(waveform.CountIn(start, range.Stop)), EvenSamples.SizeFor(count * 2));
        var samples = EvenSamples.Resample(waveform, start, range.Stop, size);
        var weights = Fourier.Weights(count >= PeriodsForWindow ? SpectrumWindow.Hann : SpectrumWindow.None, size);
        var (bins, gain, mean) = SpectrumPlot.Weighted(samples, weights);
        var harmonics = new List<Harmonic>();
        for (var order = 1; order <= HighestOrder && (long)order * count < size / 2; order++)
        {
            harmonics.Add(new Harmonic(order, order * f, 2 * bins[order * count].Magnitude / gain));
        }

        // Rounding noise on a constant is not a fundamental.
        var scale = Math.Max(Math.Abs(mean), samples.Max(Math.Abs));
        return harmonics.Count > 0 && harmonics[0].Amplitude > 1e-9 * scale ? new Distortion(step, mean, harmonics, count) : null;
    }

    /// <summary>The strongest frequency, far more exactly than the spacing of the transform's points.</summary>
    private static double? Find(EvenSamples.Waveform waveform, (double Start, double Stop) range)
    {
        var length = range.Stop - range.Start;
        var size = EvenSamples.SizeFor(waveform.CountIn(range.Start, range.Stop));
        var samples = EvenSamples.Resample(waveform, range.Start, range.Stop, size);
        var (bins, _, mean) = SpectrumPlot.Weighted(samples, Fourier.Weights(SpectrumWindow.Hann, size));
        var peak = 1;
        for (var k = 2; k < bins.Length; k++)
        {
            if (bins[k].Magnitude > bins[peak].Magnitude)
            {
                peak = k;
            }
        }

        if (bins[peak].Magnitude == 0)
        {
            return null;
        }

        // A parabola through the peak and its neighbours, in dB, lands within a few hundredths of a point.
        var place = (double)peak;
        if (peak > 1 && peak < bins.Length - 1)
        {
            double a = Math.Log(bins[peak - 1].Magnitude), b = Math.Log(bins[peak].Magnitude), c = Math.Log(bins[peak + 1].Magnitude);
            var bend = a - (2 * b) + c;
            if (double.IsFinite(bend) && bend < 0)
            {
                place += Math.Clamp((a - c) / (2 * bend), -0.5, 0.5);
            }
        }

        // The phase moves between the two halves of the range by exactly what the frequency is off.
        if (place >= 2 * PeriodsForWindow)
        {
            var half = size / 2;
            var weights = Fourier.Weights(SpectrumWindow.Hann, half);
            for (var pass = 0; pass < 3; pass++)
            {
                var turn = (At(samples, weights, mean, 0, place / size) / At(samples, weights, mean, half, place / size)).Phase;
                place -= turn / Math.PI;
            }
        }

        return place / length;
    }

    /// <summary>The weighted transform of half of the samples at one frequency, in periods per sample, with time counted from the first sample.</summary>
    private static Complex At(double[] samples, double[] weights, double mean, int first, double frequency)
    {
        double re = 0, im = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            var (sin, cos) = Math.SinCos(-2 * Math.PI * frequency * (first + i));
            var value = (samples[first + i] - mean) * weights[i];
            re += value * cos;
            im += value * sin;
        }

        return new Complex(re, im);
    }
}
