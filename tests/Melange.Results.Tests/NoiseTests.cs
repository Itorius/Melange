using System.Globalization;
using System.Text;
using Melange.Results.Expressions;
using Melange.Results.LTspice;
using Melange.Results.Measurements;

namespace Melange.Results.Tests;

public sealed class NoiseTests : IDisposable
{
    private const double KT = 1.380649e-23 * 300.15;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"melange-noise-{Guid.NewGuid():N}.raw");

    public void Dispose() => File.Delete(_path);

    /// <summary>
    /// An RC low-pass as LTspice writes its noise: R1 and R2 in series, 1k together, into 1 nF. Written by hand, because its
    /// totals have a formula.
    /// </summary>
    private Dataset Open(string inputName = "V(inoise)", string inputType = "voltage")
    {
        var frequencies = Enumerable.Range(0, 161).Select(i => Math.Pow(10, 1 + (i / 20.0))).ToArray();
        var text = new StringBuilder($"Title: * rc\nPlotname: Noise Spectral Density - (V/Hz½ or A/Hz½)\nFlags: real forward log\nNo. Variables: 6\nNo. Points: {frequencies.Length}\nOffset: 0\nVariables:\n");
        text.Append($"\t0\tfrequency\tfrequency\n\t1\tgain\tvoltage\n\t2\tV(onoise)\tvoltage\n\t3\t{inputName}\t{inputType}\n\t4\tV(r1)\tvoltage\n\t5\tV(r2)\tvoltage\nValues:\n");
        for (var i = 0; i < frequencies.Length; i++)
        {
            var gain = 1 / Math.Sqrt(1 + Math.Pow(2 * Math.PI * frequencies[i] * 1e-6, 2));
            double Part(double ohms) => Math.Sqrt(4 * KT * ohms) * gain;
            double[] row = [frequencies[i], gain, Part(1e3), Part(1e3) / gain, Part(800), Part(200)];
            text.Append(CultureInfo.InvariantCulture, $"{i}\t{string.Join("\n\t", row.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))}\n");
        }

        File.WriteAllText(_path, text.ToString(), Encoding.Unicode);
        return LTspiceRawReader.Open(_path);
    }

    [Fact]
    public void The_total_of_an_rc_filter_is_kT_over_C()
    {
        using var data = Open();
        var plot = Assert.Single(data.Plots);

        var noise = Assert.Single(NoiseSummary.Measure(plot));

        // The band ends at 1 GHz, 6,300 times the cutoff: all but 1/6,300 * 2/pi of the power.
        Assert.Equal(Math.Sqrt(KT / 1e-9), noise.Output, Math.Sqrt(KT / 1e-9) * 1e-3);
        Assert.Equal(Math.Sqrt(4 * KT * 1e3 * 1e9), noise.Input!.Value, 1e-9);
        Assert.Equal(("V", 10.0), (noise.InputUnit, noise.Start));
        Assert.Equal(1e9, noise.Stop, 1);
        Assert.Equal(["V(r1)", "V(r2)"], noise.Shares.Select(s => s.Vector.Name));
        Assert.Equal(0.8, noise.Shares[0].Share, 9);
        Assert.Equal(0.2, noise.Shares[1].Share, 9);
    }

    /// <summary>
    /// LTspice's own file: it has the noise of a semiconductor by source as well as in total, also inside a block.
    /// </summary>
    [Fact]
    public void The_sources_inside_a_part_are_not_counted_beside_its_total()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("noise.raw"));
        var plot = Assert.Single(data.Plots);
        Assert.NotNull(plot.Find("V(Q1.rb)"));

        var noise = Assert.Single(NoiseSummary.Measure(plot));

        Assert.Equal(["D1", "J1", "M1", "Q1", "R1", "R2", "R3", "R4", "R5", "x1:Q1", "x1:R1"],
            noise.Shares.Select(s => s.Vector.Name[2..^1]).Order(StringComparer.Ordinal));
        Assert.Equal((10.0, 1e6), (noise.Start, Math.Round(noise.Stop)));

        // At every frequency the parts add up to the output. The totals join the points of each curve on its own,
        // so they add up to it only nearly.
        Assert.Equal(1, noise.Shares.Sum(s => s.Share), 2e-3);
        for (var i = 0; i < plot.Scale!.Length; i++)
        {
            var output = plot.Find("V(onoise)")!.ToArray(i, 1)[0];
            Assert.Equal(output, Math.Sqrt(noise.Shares.Sum(s => Math.Pow(s.Vector.ToArray(i, 1)[0], 2))), output * 1e-6);
        }
    }

    [Theory]
    [InlineData("q1.rb", "q1", "rb")]
    [InlineData("x2:x3:Q1.sic", "x2:x3:Q1", "sic")]
    [InlineData("q1", null, null)]
    [InlineData("x.1:r1", null, null)]
    [InlineData("q1.", null, null)]
    public void The_source_of_a_detail_follows_the_part(string element, string? part, string? source) =>
        Assert.Equal(part is null ? null : (part, source!), NoiseSummary.DetailOf(element));

    [Fact]
    public void Sources_count_when_their_total_was_not_saved()
    {
        var scale = new ResultVector("frequency", VectorKind.Frequency, TestVectors.Real("frequency", [10, 1000]).Storage);
        var plot = new Plot("Noise", AnalysisKind.Noise, scale,
            [TestVectors.Real("V(onoise)", [5, 5]), TestVectors.Real("V(q1.rb)", [3, 3]), TestVectors.Real("V(q1.sic)", [4, 4])],
            [new StepRange(0, 0, 2, new Dictionary<string, double>())], isComplex: false);

        Assert.Equal([0.64, 0.36], NoiseSummary.Measure(plot)[0].Shares.Select(s => Math.Round(s.Share, 9)));
    }

    /// <summary>One frequency is no band, and LTspice writes a stepped run of it over the stepped value.</summary>
    [Theory]
    [InlineData("frequency", VectorKind.Frequency, 1)]
    [InlineData("r", VectorKind.Other, 3)]
    public void One_frequency_has_no_total(string name, VectorKind kind, int points)
    {
        double[] values = [1000, 2000, 3000];
        var scale = new ResultVector(name, kind, TestVectors.Real(name, values[..points]).Storage);
        var plot = new Plot("Noise", AnalysisKind.Noise, scale, [TestVectors.Real("V(onoise)", values[..points])],
            [new StepRange(0, 0, points, new Dictionary<string, double>())], isComplex: false);

        Assert.NotNull(NoiseSummary.OutputOf(plot));
        Assert.Empty(NoiseSummary.Measure(plot));
    }

    [Fact]
    public void Densities_have_their_own_units_whatever_type_the_file_gives()
    {
        using (var data = Open())
        {
            var plot = data.Plots[0];
            Assert.Equal((AnalysisKind.Noise, true), (plot.Kind, plot.IsLogScale));
            Assert.Equal("Hz", plot.Scale!.Unit);
            Assert.Equal(["", "V/√Hz", "V/√Hz", "V/√Hz", "V/√Hz"], plot.Vectors.Select(v => v.Unit));
        }

        using (var data = Open("inoise", "current"))
        {
            Assert.Equal("A/√Hz", data.Plots[0].Find("inoise")!.Unit);
            Assert.Equal("A", NoiseSummary.Measure(data.Plots[0])[0].InputUnit);
        }
    }

    [Theory]
    [InlineData("V(onoise)", "V/√Hz")]
    [InlineData("V(onoise)^2", "V²/Hz")]
    [InlineData("sqrt(V(r1)**2+V(r2)**2)", "V/√Hz")]
    [InlineData("sqrt(integ(V(onoise)^2))", "V")]
    public void Expressions_of_densities_have_units(string text, string unit)
    {
        using var data = Open();
        Assert.True(TraceExpression.TryParse(text, data.Plots[0], out var expression, out _));
        Assert.Equal(unit, expression!.Vector.Unit);
    }

    [Fact]
    public void White_and_one_over_f_noise_are_exact_between_far_points()
    {
        Assert.Equal(990, NoiseSummary.Power([10, 1000], [1, 1]), 1e-9);
        Assert.Equal(Math.Log(100), NoiseSummary.Power([10, 1000], [Math.Sqrt(0.1), Math.Sqrt(0.001)]), 1e-9);
        Assert.Equal(0.099, NoiseSummary.Power([10, 1000], [0.1, 0.001]), 1e-9);
        Assert.Equal(5, NoiseSummary.Power([0, 10], [0, 1]), 1e-9);
    }

    [Fact]
    public void Other_results_have_no_noise()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("ac.raw"));
        Assert.Empty(NoiseSummary.Measure(data.Plots[0]));
    }
}
