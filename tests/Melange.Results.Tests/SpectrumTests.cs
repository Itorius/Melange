using Melange.Results.Spectra;

namespace Melange.Results.Tests;

public sealed class SpectrumTests
{
    /// <summary>A transient of one signal on uneven time steps, a step per signal.</summary>
    private static Plot Transient(double stop, int points, params Func<double, double>[] signals)
    {
        var random = new Random(1);
        var times = new List<double>();
        var values = new List<double>();
        var steps = new List<StepRange>();
        foreach (var signal in signals)
        {
            // Steps between half and one and a half times the average, as a simulator with a step limit takes.
            var raw = new double[points];
            for (var i = 1; i < points; i++)
            {
                raw[i] = raw[i - 1] + 0.5 + random.NextDouble();
            }

            steps.Add(new StepRange(steps.Count, times.Count, points, new Dictionary<string, double>()));
            var own = raw.Select(r => r * stop / raw[^1]).ToList();
            times.AddRange(own);
            values.AddRange(own.Select(signal));
        }

        var time = new ResultVector("time", VectorKind.Time, TestVectors.Real("time", times).Storage);
        var output = new ResultVector("V(out)", VectorKind.Voltage, TestVectors.Real("V(out)", values).Storage);
        return new Plot("Transient Analysis", AnalysisKind.Transient, time, [output], steps, isComplex: false);
    }

    private static SpectrumPlot Spectrum(Plot plot, SpectrumSettings? settings = null)
    {
        var spectrum = SpectrumPlot.Of(plot, settings ?? SpectrumSettings.Default, out var problem);
        Assert.Null(problem);
        return spectrum!;
    }

    private static Distortion?[] Measure(Plot plot, SpectrumSettings? settings = null) =>
        [.. Distortion.Measure(Spectrum(plot, settings), plot.Vectors[0])];

    private static double Sine(double t, double frequency, double amplitude = 1, double phase = 0) =>
        amplitude * Math.Sin((2 * Math.PI * frequency * t) + phase);

    [Fact]
    public void The_transform_matches_its_definition()
    {
        var random = new Random(3);
        var samples = Enumerable.Range(0, 64).Select(_ => random.NextDouble() - 0.5).ToArray();
        var bins = Fourier.Transform(samples);
        Assert.Equal(33, bins.Length);
        for (var k = 0; k < bins.Length; k++)
        {
            var expected = samples.Select((x, i) => System.Numerics.Complex.FromPolarCoordinates(x, -2 * Math.PI * k * i / 64)).Aggregate((a, b) => a + b);
            Assert.True((expected - bins[k]).Magnitude < 1e-12);
        }

        Assert.Throws<ArgumentException>(() => Fourier.Transform(new double[12]));
    }

    [Theory]
    [InlineData(SpectrumWindow.Hann)]
    [InlineData(SpectrumWindow.FlatTop)]
    [InlineData(SpectrumWindow.BlackmanHarris)]
    [InlineData(SpectrumWindow.None)]
    public void A_sine_of_one_volt_reads_minus_3_dB_at_its_frequency(SpectrumWindow window)
    {
        var plot = Transient(20e-3, 4000, t => 2 + Sine(t, 1000));
        var spectrum = Spectrum(plot, new SpectrumSettings(window));
        var result = spectrum.Plot;

        Assert.Equal(AnalysisKind.Spectrum, result.Kind);
        Assert.Equal("V(out)", result.Vectors[0].Name);
        Assert.Equal("dB", result.Vectors[0].Unit);
        Assert.True(result.Scale![0] > 0);
        var levels = result.Vectors[0].ToArray();
        var peak = Array.IndexOf(levels, levels.Max());
        Assert.Equal(1000, result.Scale[peak], 1e-6);
        Assert.Equal(-3.0103, levels[peak], 0.001);

        // The 2 V of DC does not reach into the spectrum, and there is nothing at the harmonics.
        Assert.True(levels[0] < -90, $"{levels[0]}");
        Assert.True(levels[(3 * (peak + 1)) - 1] < -90, $"{levels[(3 * (peak + 1)) - 1]}");
    }

    [Fact]
    public void A_flat_top_window_reads_the_level_between_two_frequencies()
    {
        var plot = Transient(20.5e-3, 4000, t => Sine(t, 1000));
        Assert.Equal(-3.0103, Spectrum(plot, new SpectrumSettings(SpectrumWindow.FlatTop)).Plot.Vectors[0].ToArray().Max(), 0.02);
        Assert.True(Spectrum(plot).Plot.Vectors[0].ToArray().Max() < -4);
    }

    [Theory]
    [InlineData(20e-3)]
    [InlineData(20.37e-3)] // not a whole number of periods
    public void Distortion_of_known_harmonics(double stop)
    {
        var plot = Transient(stop, 8000, t => 0.5 + Sine(t, 1000) + Sine(t, 2000, 0.03, 1) + Sine(t, 3000, 0.04, 2));
        var distortion = Measure(plot).Single()!;

        Assert.Equal(1000, distortion.Fundamental, 0.001);
        Assert.Equal(20, distortion.Periods);
        Assert.Equal(0.5, distortion.Mean, 1e-4);
        Assert.Equal(10, distortion.Harmonics.Count);
        Assert.Equal(1, distortion.Harmonics[0].Amplitude, 1e-4);
        Assert.Equal(0.03, distortion.Harmonics[1].Amplitude, 1e-5);
        Assert.Equal(0.04, distortion.Harmonics[2].Amplitude, 1e-5);
        Assert.Equal(0.05, distortion.Thd, 1e-5);
    }

    [Fact]
    public void A_sine_has_almost_no_distortion_in_spite_of_uneven_time_steps()
    {
        // 100 points a period: joined with straight lines the THD would be some 0.01%.
        var thd = Measure(Transient(10.3e-3, 1030, t => Sine(t, 1000))).Single()!.Thd;
        Assert.True(thd < 2e-5, $"{thd}");
    }

    [Fact]
    public void A_square_wave_has_the_harmonics_of_a_square_wave()
    {
        // As a simulator writes it: points only around the edges.
        var times = new List<double>();
        var values = new List<double>();
        for (var i = 0; i < 20; i++)
        {
            var t = i * 0.5e-3;
            var level = i % 2;
            times.AddRange([t, t + 1e-9, t + 0.2e-3]);
            values.AddRange([1 - level, level, level]);
        }

        times.Add(10e-3);
        values.Add(1);
        var plot = new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, TestVectors.Real("time", times).Storage),
            [TestVectors.Real("V(out)", values)], [new StepRange(0, 0, times.Count, new Dictionary<string, double>())], isComplex: false);
        var distortion = Measure(plot, new SpectrumSettings(Fundamental: 1000)).Single()!;
        Assert.Equal(2 / Math.PI, distortion.Harmonics[0].Amplitude, 1e-3);
        Assert.Equal(2 / Math.PI / 3, distortion.Harmonics[2].Amplitude, 1e-3);
        Assert.Equal(0, distortion.Harmonics[1].Amplitude, 1e-3);
    }

    [Fact]
    public void The_time_range_leaves_out_the_settling()
    {
        var plot = Transient(20e-3, 20000, t => Sine(t, 1000) + (5 * Math.Exp(-t / 0.5e-3)));
        Assert.True(Measure(plot, new SpectrumSettings(Stop: 3e-3, Fundamental: 1000)).Single()!.Thd > 0.1);
        Assert.True(Measure(plot, new SpectrumSettings(Start: 10e-3)).Single()!.Thd < 1e-5);

        Assert.Null(SpectrumPlot.Of(plot, new SpectrumSettings(Start: 1), out var problem));
        Assert.Equal("There are no results in this time range.", problem);
        Assert.Null(SpectrumPlot.Of(plot, new SpectrumSettings(Start: 5e-3, Stop: 5e-3), out _));
    }

    [Fact]
    public void Each_step_has_its_own_spectrum()
    {
        var plot = Transient(10e-3, 2000, t => Sine(t, 1000), t => Sine(t, 2000, 0.1), _ => 5);
        var spectrum = Spectrum(plot);
        Assert.Equal(3, spectrum.Plot.Steps.Count);
        Assert.All(spectrum.Plot.Steps, s => Assert.Equal(spectrum.Bins, s.Count));

        var measured = Distortion.Measure(spectrum, plot.Vectors[0]);
        Assert.Equal(1000, measured[0]!.Fundamental, 0.01);
        Assert.Equal(2000, measured[1]!.Fundamental, 0.01);
        Assert.Null(measured[2]); // a constant has no fundamental
    }

    [Fact]
    public void A_given_fundamental_is_used_and_must_fit_the_range()
    {
        var plot = Transient(10e-3, 4000, t => Sine(t, 1000, 0.5) + Sine(t, 2000));
        Assert.Equal(2000, Measure(plot).Single()!.Fundamental, 0.01);
        var given = Measure(plot, new SpectrumSettings(Fundamental: 1000)).Single()!;
        Assert.Equal(2, given.Thd, 1e-3);
        Assert.Null(Measure(plot, new SpectrumSettings(Fundamental: 50)).Single());
    }

    [Fact]
    public void Nothing_is_read_until_a_spectrum_is()
    {
        var plot = Transient(10e-3, 2000, t => Sine(t, 1000));
        var spectrum = Spectrum(plot);
        Assert.Equal(0, TestVectors.Reads(plot.Vectors[0]));
        Assert.Same(plot.Vectors[0], spectrum.WaveformOf(spectrum.Plot.Vectors[0]));
        _ = spectrum.Plot.Vectors[0][0];
        Assert.Equal(2000, TestVectors.Reads(plot.Vectors[0]));
    }

    [Fact]
    public void Only_a_transient_has_a_spectrum()
    {
        var x = TestVectors.Real("frequency", [1, 2, 3, 4, 5]);
        var plot = new Plot("AC Analysis", AnalysisKind.Ac, x, [], [new StepRange(0, 0, 5, new Dictionary<string, double>())], isComplex: true);
        Assert.False(SpectrumPlot.IsPossible(plot));
        Assert.Null(SpectrumPlot.Of(plot, SpectrumSettings.Default, out _));
    }
}
