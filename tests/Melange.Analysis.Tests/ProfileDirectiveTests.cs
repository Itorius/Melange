namespace Melange.Analysis.Tests;

public sealed class ProfileDirectiveTests
{
    public static TheoryData<string, ParameterSweep> Sweeps => new()
    {
        { ".step param R 1k 10k 1k", ParameterSweep.Linear(SweepTargetKind.Parameter, "R", 1000, 10000, 1000) },
        { ".STEP lin param X 1 0 -100m", ParameterSweep.Linear(SweepTargetKind.Parameter, "X", 1, 0, -0.1) },
        { ".step V1 1 5 1M", ParameterSweep.Linear(SweepTargetKind.Source, "V1", 1, 5, 0.001) },
        { ".step dec param C 1n 1u 3", ParameterSweep.Logarithmic(SweepTargetKind.Parameter, "C", SweepSpacing.Decade, 1e-9, 1e-6, 3) },
        { ".step oct I2 1 8 2", ParameterSweep.Logarithmic(SweepTargetKind.Source, "I2", SweepSpacing.Octave, 1, 8, 2) },
        { ".step param Uce list 5V, -20V  30", ParameterSweep.List(SweepTargetKind.Parameter, "Uce", [5, -20, 30]) },
    };

    [Theory]
    [MemberData(nameof(Sweeps))]
    public void Sweeps_a_profile_can_hold_are_read(string line, ParameterSweep expected) => Assert.Equal(expected, SweepDirective.Parse(line));

    [Theory]
    [InlineData(".step temp 0 100 10")]
    [InlineData(".step NPN 2N2222(VAF) 50 100 25")]
    [InlineData(".step param R 1k {Rmax} 1k")]
    [InlineData(".step param R 1k 10k")]
    [InlineData(".step dec param R 1k 10k 1.5")]
    [InlineData(".step param R list")]
    [InlineData(".step")]
    [InlineData(".steps param R 1 2 1")]
    public void Other_sweeps_are_not(string line) => Assert.Null(SweepDirective.Parse(line));

    public static TheoryData<string, Measurement> Measurements => new()
    {
        { ".meas TRAN vavg AVG V(out)", new RangeMeasurement("vavg", RangeStatistic.Average, "V(out)") },
        { ".measure pp PP V(a,b) from = 1m TO=2m", new RangeMeasurement("pp", RangeStatistic.PeakToPeak, "V(a,b)", 0.001, 0.002) },
        { ".meas tran duty AVG D(x1:clk)", new RangeMeasurement("duty", RangeStatistic.Average, "D(x1:clk)") },
        { ".meas ac g FIND V(out) AT=1Meg", new ValueAtMeasurement("g", "V(out)", 1e6) },
        { ".meas op q find Ib(Q1)", new ValueAtMeasurement("q", "Ib(Q1)") },
        { ".meas dc Uoc FIND V(b) WHEN I(V1)=0", new ValueWhenMeasurement("Uoc", "V(b)", new Crossing("I(V1)", 0)) },
        { ".meas tran t FIND V(b) WHEN V(a) = 0.5 fall=last", new ValueWhenMeasurement("t", "V(b)", new Crossing("V(a)", 0.5, CrossingEdge.Fall, null)) },
        {
            ".meas tran rise TRIG V(out) VAL=0.1 RISE=1 TARG V(out)=0.9 RISE=2",
            new IntervalMeasurement("rise", new Crossing("V(out)", 0.1, CrossingEdge.Rise), new Crossing("V(out)", 0.9, CrossingEdge.Rise, 2))
        },
    };

    [Theory]
    [MemberData(nameof(Measurements))]
    public void Measurements_a_profile_can_hold_are_read(string line, Measurement expected) => Assert.Equal(expected, MeasurementDirective.Parse(line));

    [Theory]
    [InlineData(".meas dc Uoc find V(b)-V(a) when I(V1)=0")]
    [InlineData(".meas AC f find freq when mag(V(out))=1/sqrt(2)")]
    [InlineData(".meas tran x PARAM a*b")]
    [InlineData(".meas tran x AVG V(out) TRIG V(a)=1 TARG V(a)=2")]
    [InlineData(".meas tran x FIND V(a) WHEN V(a)=V(b)")]
    [InlineData(".meas tran x TRIG V(a)=1 TD=1m TARG V(a)=2")]
    [InlineData(".meas tran x")]
    [InlineData(".meas")]
    [InlineData(".model D D")]
    public void Other_measurements_are_not(string line) => Assert.Null(MeasurementDirective.Parse(line));

    [Fact]
    public void The_analysis_of_a_measurement_is_optional()
    {
        Assert.Equal("ac", MeasurementDirective.AnalysisOf(".meas AC x MAX V(a)"));
        Assert.Null(MeasurementDirective.AnalysisOf(".meas x MAX V(a)"));
    }
}
