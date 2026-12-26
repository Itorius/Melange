using System.Numerics;
using System.Runtime.CompilerServices;

namespace Melange.Results.Spectra;

/// <summary>
/// A transient result seen as spectra: a <see cref="Plot"/> with a frequency scale and, for every vector of the
/// transient, its level in dB relative to 1 V or 1 A RMS. A spectrum is worked out when it is first read, so making the
/// plot costs nothing.
/// </summary>
public sealed class SpectrumPlot
{
    /// <summary>What <see cref="Plot"/> is called.</summary>
    public const string Name = "Spectrum";

    /// <summary>Levels below this are shown as this; the noise of the simulator's numbers is far above it.</summary>
    public const double FloorDb = -240;

    private readonly int _size;
    private readonly (double Start, double Stop)[] _ranges;
    private readonly ConditionalWeakTable<ResultVector, ResultVector> _sources = [];

    private SpectrumPlot(Plot source, SpectrumSettings settings, (double Start, double Stop)[] ranges, int size)
    {
        Source = source;
        Settings = settings;
        _ranges = ranges;
        _size = size;
        Bins = size / 2;
        var scale = new double[Bins * ranges.Length];
        for (var s = 0; s < ranges.Length; s++)
        {
            for (var k = 1; k <= Bins; k++)
            {
                scale[(s * Bins) + k - 1] = k / (ranges[s].Stop - ranges[s].Start);
            }
        }

        Plot = new Plot(Name, AnalysisKind.Spectrum, new ResultVector("frequency", VectorKind.Frequency, new Values(scale.Length, () => scale)),
            [.. source.Vectors.Select(Transform)],
            [.. source.Steps.Select((s, i) => new StepRange(s.Index, i * Bins, Bins, s.Parameters))], isComplex: false, isLogScale: true);
    }

    /// <summary>The transient result.</summary>
    public Plot Source { get; }

    public SpectrumSettings Settings { get; }

    /// <summary>The spectra, one frequency range per step. 0 Hz is left out, as it has no place on a logarithmic axis.</summary>
    public Plot Plot { get; }

    /// <summary>The number of frequencies per step.</summary>
    public int Bins { get; }

    /// <summary>Whether spectra can be taken of a result: a transient one with some length.</summary>
    public static bool IsPossible(Plot plot)
    {
        ArgumentNullException.ThrowIfNull(plot);
        return plot is { Kind: AnalysisKind.Transient, Scale: not null, IsComplex: false } && plot.Steps.Count > 0 &&
            plot.Steps.All(s => s.Count >= 4 && plot.Scale[s.Start + s.Count - 1] > plot.Scale[s.Start]);
    }

    /// <summary>
    /// The spectra of a transient result; null with the reason when the settings leave no time range in one of its steps.
    /// </summary>
    public static SpectrumPlot? Of(Plot transient, SpectrumSettings settings, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!IsPossible(transient))
        {
            problem = "Only a transient result has a spectrum.";
            return null;
        }

        var time = transient.Scale!;
        var ranges = new (double Start, double Stop)[transient.Steps.Count];
        var points = 0;
        for (var i = 0; i < ranges.Length; i++)
        {
            var step = transient.Steps[i];
            double first = time[step.Start], last = time[step.Start + step.Count - 1];
            ranges[i] = (Math.Max(first, settings.Start ?? first), Math.Min(last, settings.Stop ?? last));
            if (!(ranges[i].Stop > ranges[i].Start))
            {
                problem = "There are no results in this time range.";
                return null;
            }

            // A share of the points is close enough here; reading every time only to count would be slow for large files.
            var share = (ranges[i].Stop - ranges[i].Start) / (last - first);
            points = Math.Max(points, (int)Math.Ceiling(step.Count * share));
        }

        problem = null;
        return new SpectrumPlot(transient, settings, ranges, EvenSamples.SizeFor(points));
    }

    /// <summary>The spectrum of a vector against the time scale of <see cref="Source"/>, such as an expression.</summary>
    public ResultVector Transform(ResultVector vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        var spectrum = new ResultVector(vector.Name, VectorKind.Other, new Values(Bins * _ranges.Length, () => Levels(vector)), "dB");
        _sources.Add(spectrum, vector);
        return spectrum;
    }

    /// <summary>The waveform a spectrum made here was taken of.</summary>
    public ResultVector? WaveformOf(ResultVector spectrum) => _sources.TryGetValue(spectrum, out var vector) ? vector : null;

    /// <summary>The time range used for a step.</summary>
    public (double Start, double Stop) RangeOf(int step) => _ranges[step];

    private double[] Levels(ResultVector vector)
    {
        var levels = new double[Bins * _ranges.Length];
        var weights = Fourier.Weights(Settings.Window, _size);
        for (var s = 0; s < _ranges.Length; s++)
        {
            var target = levels.AsSpan(s * Bins, Bins);
            if (EvenSamples.Read(Source.Scale!, vector, Source.Steps[s]) is not { } waveform)
            {
                target.Fill(double.NaN);
                continue;
            }

            var samples = EvenSamples.Resample(waveform, _ranges[s].Start, _ranges[s].Stop, _size);
            var (bins, gain, _) = Weighted(samples, weights);
            for (var k = 1; k <= Bins; k++)
            {
                // The last bin is its own mirror image; every other one has half of its amplitude in the mirror.
                var amplitude = bins[k].Magnitude * (k == Bins ? 1 : 2) / gain;
                target[k - 1] = Math.Max(FloorDb, 20 * Math.Log10(amplitude / Math.Sqrt(2)));
            }
        }

        return levels;
    }

    /// <summary>The transform of weighted samples without their mean, whose peak would cover the lowest frequencies; the weights' sum, and the mean.</summary>
    internal static (Complex[] Bins, double Gain, double Mean) Weighted(double[] samples, double[] weights)
    {
        double sum = 0, gain = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            sum += samples[i] * weights[i];
            gain += weights[i];
        }

        var mean = sum / gain;
        var weighted = new double[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            weighted[i] = (samples[i] - mean) * weights[i];
        }

        return (Fourier.Transform(weighted), gain, mean);
    }

    /// <summary>Values worked out as a whole when the first of them is read.</summary>
    private sealed class Values(int length, Func<double[]> make) : IVectorStorage
    {
        // Not kept when it fails (the file was unreadable then), so a later read tries again.
        private readonly Lock _lock = new();
        private double[]? _values;

        public int Length => length;

        public bool IsComplex => false;

        public double GetReal(int index) => All()[index];

        public Complex GetComplex(int index) => new(All()[index], 0);

        public void ReadReal(int start, Span<double> destination) => All().AsSpan(start, destination.Length).CopyTo(destination);

        private double[] All()
        {
            if (Volatile.Read(ref _values) is { } values)
            {
                return values;
            }

            lock (_lock)
            {
                return _values ??= make();
            }
        }
    }
}
