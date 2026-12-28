using Melange.Core.Units;

namespace Melange.Analysis.Tests;

public class AnalysisDirectiveTests
{
    public static TheoryData<string, SimulationAnalysis> Readable => new()
    {
        { ".op", new OperatingPoint() },
        { ".OP", new OperatingPoint() },
        { ".tran 5m", new Tran(new Time(5e-3)) },
        { ".tran 1u 5m", new Tran(new Time(5e-3), new Time(1e-6)) },
        { ".tran 0 5m 1m 10n uic", new Tran(new Time(5e-3), null, new Time(1e-3), new Time(1e-8), true) },
        { ".tran 5m startup", new Tran(new Time(5e-3), Startup: true) },
        { ".tran 0 5m 0 1u STARTUP uic", new Tran(new Time(5e-3), null, null, new Time(1e-6), UseInitialConditions: true, Startup: true) },
        { "  .tran 1M  ", new Tran(new Time(1e-3)) },
        { ".ac dec 100 1 1Meg", new Ac(AcSweepType.Decade, 100, new Frequency(1), new Frequency(1e6)) },
        { ".ac oct 10 10 10k", new Ac(AcSweepType.Octave, 10, new Frequency(10), new Frequency(1e4)) },
        { ".ac LIN 11 0 1k", new Ac(AcSweepType.Linear, 11, new Frequency(0), new Frequency(1e3)) },
        { ".dc V1 0 5 0.1", new DcSweep("V1", 0, 5, 0.1) },
    };

    [Theory]
    [MemberData(nameof(Readable))]
    public void Analysis_cards_are_read_with_spice_scale_factors(string line, SimulationAnalysis expected)
    {
        Assert.True(AnalysisDirective.IsAnalysisCard(line));
        Assert.Equal(expected, AnalysisDirective.Parse(line, out var reason));
        Assert.Null(reason);
    }

    [Theory]
    [InlineData(".op 1")]
    [InlineData(".dc V1 0 5 0.1 V2 0 1 0.5")]
    [InlineData(".dc V1 0 5")]
    [InlineData(".ac log 10 1 1k")]
    [InlineData(".ac dec 1.5 1 1k")]
    [InlineData(".tran 0 5m 0 1u steady")]
    [InlineData(".tran")]
    [InlineData(".tran 1 2 3 4 5")]
    [InlineData(".tran 1..2")]
    [InlineData(".param R=1k")]
    [InlineData(".noise V(out) V1 dec 10 1")]
    [InlineData(".noise I(R1) V1 dec 10 1 1k")]
    [InlineData(".noise V(a,b,c) V1 dec 10 1 1k")]
    [InlineData(".noise V(out) V1 log 10 1 1k")]
    public void Other_forms_give_a_reason(string line)
    {
        Assert.Null(AnalysisDirective.Parse(line, out var reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Theory]
    [InlineData(".noise V(out) V1 dec 10 1 1k", "V(out)")]
    [InlineData(".NOISE V(a, b) V1 dec 10 1 1k", "V(a,b)")]
    [InlineData("  .noise V( out ) V1 dec 10 1 1k", "V(out)")]
    public void Noise(string line, string output)
    {
        Assert.Equal(new Noise(output, "V1", AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e3)), AnalysisDirective.Parse(line, out var reason));
        Assert.Null(reason);
    }

    [Theory]
    [InlineData(".tf V(out) V1")]
    [InlineData(".model D1 D")]
    [InlineData("* .tran 1m")]
    public void Only_op_dc_ac_tran_and_noise_are_analysis_cards(string line)
    {
        Assert.False(AnalysisDirective.IsAnalysisCard(line));
    }
}
