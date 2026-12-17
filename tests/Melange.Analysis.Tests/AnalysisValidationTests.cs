using Melange.Core.Units;

namespace Melange.Analysis.Tests;

public class AnalysisValidationTests
{
    private static IEnumerable<string> Codes(SimulationAnalysis analysis) => analysis.Validate().Select(d => d.Code);

    [Fact]
    public void Operating_point_is_always_valid()
    {
        Assert.Empty(new OperatingPoint().Validate());
    }

    public static TheoryData<Tran> ValidTrans => new(
        new Tran(new Time(1e-3)),
        new Tran(new Time(1e-3), Step: new Time(1e-6)),
        new Tran(new Time(1e-3), Start: new Time(0)),
        new Tran(new Time(1e-3), new Time(1e-6), new Time(0.5e-3), new Time(1e-7), UseInitialConditions: true));

    [Theory]
    [MemberData(nameof(ValidTrans))]
    public void Valid_transients_have_no_diagnostics(Tran tran)
    {
        Assert.Empty(tran.Validate());
    }

    public static TheoryData<Tran, string> InvalidTrans => new()
    {
        { new Tran(new Time(0)), AnalysisCodes.TranStop },
        { new Tran(new Time(-1)), AnalysisCodes.TranStop },
        { new Tran(new Time(double.NaN)), AnalysisCodes.TranStop },
        { new Tran(new Time(double.PositiveInfinity)), AnalysisCodes.TranStop },
        { new Tran(new Time(1e-3), Step: new Time(0)), AnalysisCodes.TranStep },
        { new Tran(new Time(1e-3), Start: new Time(-1e-6)), AnalysisCodes.TranStart },
        { new Tran(new Time(1e-3), Start: new Time(1e-3)), AnalysisCodes.TranStart },
        { new Tran(new Time(1e-3), Start: new Time(2e-3)), AnalysisCodes.TranStart },
        { new Tran(new Time(1e-3), MaxStep: new Time(-1e-9)), AnalysisCodes.TranMaxStep },
    };

    [Theory]
    [MemberData(nameof(InvalidTrans))]
    public void Invalid_transients_report_the_setting(Tran tran, string code)
    {
        Assert.Equal([code], Codes(tran));
    }

    [Fact]
    public void Diagnostics_show_values_with_units()
    {
        var diagnostic = Assert.Single(new Tran(new Time(1e-3), Start: new Time(2e-3)).Validate());

        Assert.Contains("2 ms", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("1 ms", diagnostic.Message, StringComparison.Ordinal);
    }

    public static TheoryData<Ac> ValidAcs => new(
        new Ac(AcSweepType.Decade, 100, new Frequency(1), new Frequency(10e6)),
        new Ac(AcSweepType.Octave, 10, new Frequency(10), new Frequency(10)),
        new Ac(AcSweepType.Linear, 1001, new Frequency(0), new Frequency(1e3)));

    [Theory]
    [MemberData(nameof(ValidAcs))]
    public void Valid_ac_sweeps_have_no_diagnostics(Ac ac)
    {
        Assert.Empty(ac.Validate());
    }

    public static TheoryData<Ac, string> InvalidAcs => new()
    {
        { new Ac(AcSweepType.Decade, 0, new Frequency(1), new Frequency(1e6)), AnalysisCodes.AcPoints },
        { new Ac(AcSweepType.Decade, 100, new Frequency(0), new Frequency(1e6)), AnalysisCodes.AcStart },
        { new Ac(AcSweepType.Octave, 100, new Frequency(-1), new Frequency(1e6)), AnalysisCodes.AcStart },
        { new Ac(AcSweepType.Linear, 100, new Frequency(-1), new Frequency(1e6)), AnalysisCodes.AcStart },
        { new Ac(AcSweepType.Decade, 100, new Frequency(1e6), new Frequency(1)), AnalysisCodes.AcStop },
        { new Ac(AcSweepType.Decade, 100, new Frequency(1), new Frequency(double.PositiveInfinity)), AnalysisCodes.AcStop },
        { new Ac((AcSweepType)42, 100, new Frequency(1), new Frequency(1e6)), AnalysisCodes.AcSweep },
        { new Ac(AcSweepType.Linear, int.MaxValue, new Frequency(0), new Frequency(1e3)), AnalysisCodes.AcPoints },
        { new Ac(AcSweepType.Decade, 100, new Frequency(double.NaN), new Frequency(1e6)), AnalysisCodes.AcStart },
    };

    [Theory]
    [MemberData(nameof(InvalidAcs))]
    public void Invalid_ac_sweeps_report_the_setting(Ac ac, string code)
    {
        Assert.Equal([code], Codes(ac));
    }

    [Theory]
    [InlineData(0, 5, 0.1, 51)]
    [InlineData(0, 1, 0.1, 11)] // rounding in (1 - 0) / 0.1 must not lose the last point
    [InlineData(5, 0, -0.5, 11)]
    [InlineData(0, 1, 0.3, 4)] // 0, 0.3, 0.6, 0.9
    [InlineData(2, 2, 1, 1)]
    [InlineData(0, 9_999_999, 1, 10_000_000)] // exactly the limit
    [InlineData(0, 0.3, 0.1, 4)] // (0.3 - 0) / 0.1 is 2.9999999999999996
    public void Valid_dc_sweeps_count_their_points(double start, double stop, double increment, long points)
    {
        var sweep = new DcSweep("V1", start, stop, increment);

        Assert.Empty(sweep.Validate());
        Assert.Equal(points, sweep.PointCount);
    }

    [Theory]
    [InlineData("", 0, 1, 0.1, AnalysisCodes.DcSource)]
    [InlineData("V1", 0, 1, 0, AnalysisCodes.DcIncrement)]
    [InlineData("V1", 0, 1, -0.1, AnalysisCodes.DcIncrement)]
    [InlineData("V1", 1, 0, 0.1, AnalysisCodes.DcIncrement)]
    [InlineData("V1", 0, double.NaN, 0.1, AnalysisCodes.DcRange)]
    [InlineData("V1", 0, 1, 1e-12, AnalysisCodes.DcPoints)]
    [InlineData("V1", 0, 10_000_000, 1, AnalysisCodes.DcPoints)] // 10,000,001 points
    public void Invalid_dc_sweeps_report_the_setting(string source, double start, double stop, double increment, string code)
    {
        Assert.Equal([code], Codes(new DcSweep(source, start, stop, increment)));
    }
}
