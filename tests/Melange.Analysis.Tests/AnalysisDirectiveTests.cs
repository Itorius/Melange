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
        { ".ac list 10k 1Meg, 100 10K", Ac.List([new Frequency(100), new Frequency(1e4), new Frequency(1e6)]) },
        { ".noise V(a, b) V1 LIST 10K", Analysis.Noise.List("V(a,b)", "V1", [new Frequency(1e4)]) },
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
    [InlineData(".ac list")]
    [InlineData(".ac list 1k x")]
    [InlineData(".noise V(out) V1 list")]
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

    [Fact]
    public void The_outer_sources_of_a_nested_DC_sweep_are_sweeps()
    {
        var analysis = AnalysisDirective.Parse(".dc V1 0 15 10m I1 20u 100u 20u temp list -40 25", out var sweeps, out var reason);

        Assert.Equal(new DcSweep("V1", 0, 15, 0.01), analysis);
        Assert.Equal(
            [ParameterSweep.Linear(SweepTargetKind.Source, "I1", 20e-6, 100e-6, 20e-6), ParameterSweep.List(SweepTargetKind.Source, "temp", [-40, 25])], sweeps);
        Assert.Null(reason);

        AnalysisDirective.Parse(".dc V1 0 5 1 dec I1 1u 1m 3", out sweeps, out _);
        Assert.Equal([ParameterSweep.Logarithmic(SweepTargetKind.Source, "I1", SweepSpacing.Decade, 1e-6, 1e-3, 3)], sweeps);
    }

    [Theory]
    [InlineData(".dc V1 0 5 1 I1 0 5")]
    [InlineData(".dc V1 0 5 1 dec")]
    [InlineData(".dc V1 0 5 1 I1")]
    [InlineData(".dc V1 0 5 1 R1 1 2 1")]
    [InlineData(".dc V1 0 5 1 param I1 1 2 1")]
    [InlineData(".dc V1 0 5 1 7")]
    public void An_outer_DC_sweep_that_does_not_read_gives_a_reason(string line)
    {
        Assert.Null(AnalysisDirective.Parse(line, out var sweeps, out var reason));
        Assert.Empty(sweeps);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void Listed_frequencies_are_greater_than_zero(double frequency)
    {
        Assert.Contains(Ac.List([new Frequency(1), new Frequency(frequency)]).Validate(), d => d.Code == AnalysisCodes.AcList);
        Assert.Contains(Analysis.Noise.List("V(out)", "V1", []).Validate(), d => d.Code == AnalysisCodes.AcList);
        Assert.Empty(Ac.List([new Frequency(1)]).Validate());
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
    [InlineData(".tf V(out) V1", "V(out)")]
    [InlineData(" .TF V( a, b ) V1", "V(a,b)")]
    [InlineData(".tf I(V2) V1", "I(V2)")]
    public void Transfer_function(string line, string output)
    {
        Assert.True(AnalysisDirective.IsAnalysisCard(line));
        Assert.Equal(new TransferFunction(output, "V1"), AnalysisDirective.Parse(line, out var reason));
        Assert.Null(reason);
    }

    [Theory]
    [InlineData(".tf V(out)")]
    [InlineData(".tf out V1")]
    [InlineData(".tf I(V1,V2) V1")]
    [InlineData(".tf V(out) V1 V2")]
    public void A_transfer_function_that_does_not_read_gives_a_reason(string line)
    {
        Assert.Null(AnalysisDirective.Parse(line, out var reason));
        Assert.Contains(".tf needs", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_transfer_function_needs_an_output_and_a_source_and_has_nothing_to_measure()
    {
        Assert.Empty(new TransferFunction("V(a,b)", "I1").Validate());
        Assert.Equal([AnalysisCodes.TransferFunctionOutput, AnalysisCodes.TransferFunctionSource], new TransferFunction("Ic(Q1)", " ").Validate().Select(d => d.Code));
        var profile = new SimulationProfile("p", new TransferFunction("V(out)", "V1")) { Measurements = [new ValueAtMeasurement("m", "V(out)")] };
        Assert.Equal(AnalysisCodes.MeasurementAnalysis, Assert.Single(profile.Validate()).Code);
    }

    [Fact]
    public void S_parameters()
    {
        Assert.Equal(new SParameters(AcSweepType.Decade, 20, new Frequency(1e6), new Frequency(1e9)), AnalysisDirective.Parse(".sp dec 20 1Meg 1G", out _));
        Assert.Equal(new SParameters(AcSweepType.Linear, 101, new Frequency(1e6), new Frequency(2e6), Noise: true), AnalysisDirective.Parse(".sp lin 101 1Meg 2Meg 1", out _));
        Assert.Null(AnalysisDirective.Parse(".sp dec 20 1Meg", out var reason));
        Assert.Contains(".sp needs", reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".meas sp worst MAX S11 FROM=1Meg TO=2Meg")]
    [InlineData(".meas sp cut FIND dB(S21) WHEN dB(S21)=-3 FALL=1")]
    [InlineData(".meas sp nf FIND NF AT=1Meg")]
    [InlineData(".meas sp far MIN S10_1")]
    public void Measurements_of_S_parameters(string line)
    {
        Assert.NotNull(MeasurementDirective.Parse(line));
        Assert.Equal("sp", MeasurementDirective.AnalysisOf(line));
        Assert.Null(MeasurementDirective.Parse(line.Replace("S", "Q", StringComparison.Ordinal).Replace("FIND NF", "FIND Nothing", StringComparison.Ordinal)));
    }

    [Fact]
    public void S_parameters_take_no_list_but_measurements_and_goals()
    {
        Assert.Equal(AnalysisCodes.AcSweep, Assert.Single(new SParameters(AcSweepType.List, 1, new Frequency(1), new Frequency(2)).Validate()).Code);
        Assert.Equal(AnalysisCodes.AcStart, Assert.Single(new SParameters(AcSweepType.Decade, 1, new Frequency(0), new Frequency(2)).Validate()).Code);
        var profile = new SimulationProfile("p", new SParameters(AcSweepType.Decade, 10, new Frequency(1), new Frequency(2))) { Measurements = [new ValueAtMeasurement("m", "S21", 1)] };
        Assert.Empty(profile.Validate());
        Assert.Equal(AnalysisCodes.MeasurementValue, Assert.Single((profile with { Measurements = [new ValueAtMeasurement("m", "S21")] }).Validate()).Code);

        var goals = new OptimizationSettings { Variables = [new OptimizationVariable("C1")], Goals = [new OptimizationGoal(GoalQuantity.GainAt, "S11", GoalComparison.AtMost, -20) { At = 1e6 }, new OptimizationGoal(GoalQuantity.Measurement, "m", GoalComparison.AtLeast, -3)] };
        Assert.Empty(goals.Validate(profile));
    }

    [Theory]
    [InlineData(".pz in 0 out 0 vol pz")]
    [InlineData(".model D1 D")]
    [InlineData("* .tran 1m")]
    public void Other_lines_are_no_analysis_cards(string line)
    {
        Assert.False(AnalysisDirective.IsAnalysisCard(line));
    }
}
