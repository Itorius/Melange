using System.Collections.Immutable;
using Melange.Core.Units;

namespace Melange.Analysis.Tests;

public class SimulationProfileTests
{
    private static readonly SimulationProfile Startup = new("Startup transient", new Tran(new Time(1e-3)));

    [Fact]
    public void Defaults_are_exact_waveforms_with_no_options_or_saves()
    {
        Assert.False(Startup.CompressWaveforms);
        Assert.Empty(Startup.Options);
        Assert.Empty(Startup.Saves);
        Assert.Empty(Startup.Validate());
    }

    [Fact]
    public void Profile_validation_includes_the_analysis()
    {
        var profile = Startup with { Analysis = new Tran(new Time(0)) };

        Assert.Equal([AnalysisCodes.TranStop], profile.Validate().Select(d => d.Code));
    }

    [Theory]
    [InlineData("", AnalysisCodes.ProfileName)]
    [InlineData("  ", AnalysisCodes.ProfileName)]
    public void Profile_needs_a_name(string name, string code)
    {
        Assert.Equal([code], (Startup with { Name = name }).Validate().Select(d => d.Code));
    }

    [Fact]
    public void Options_and_saves_are_validated()
    {
        var profile = Startup.WithOption("reltol", "1e-4").WithOption("bad name", "1") with { Saves = ["V(out)", " "] };

        Assert.Equal([AnalysisCodes.ProfileOption, AnalysisCodes.ProfileSave], profile.Validate().Select(d => d.Code));
    }

    [Theory]
    [InlineData("1e-4\n.tran 1 100")]
    [InlineData("")]
    [InlineData("1 2")]
    public void Option_values_cannot_inject_netlist_lines(string value)
    {
        Assert.Equal([AnalysisCodes.ProfileOption], Startup.WithOption("reltol", value).Validate().Select(d => d.Code));
    }

    [Theory]
    [InlineData("V(out)\n.op")]
    [InlineData("V(out) V(in)")]
    public void Saves_cannot_contain_whitespace(string save)
    {
        Assert.Equal([AnalysisCodes.ProfileSave], (Startup with { Saves = [save] }).Validate().Select(d => d.Code));
    }

    [Fact]
    public void Plotwinsize_option_is_a_warning()
    {
        var diagnostic = Assert.Single(Startup.WithOption("plotwinsize", "300").Validate());
        Assert.False(diagnostic.IsError);
    }

    [Fact]
    public void Missing_analysis_has_its_own_code()
    {
        Assert.Equal([AnalysisCodes.ProfileAnalysis], new SimulationProfile("p", null!).Validate().Select(d => d.Code));
    }

    [Fact]
    public void Default_saves_are_treated_as_empty()
    {
        var profile = Startup with { Saves = default };

        Assert.Empty(profile.Saves);
        Assert.Empty(profile.Validate());
        Assert.Equal(Startup, profile);
    }

    [Fact]
    public void Assigned_options_are_normalised_to_lower_case()
    {
        var mixed = ImmutableSortedDictionary.Create<string, string>().Add("Reltol", "1");
        var a = Startup with { Options = mixed };
        var b = Startup.WithOption("reltol", "1");

        Assert.Equal(["reltol"], a.Options.Keys);
        Assert.True(a.Equals(b));
        Assert.True(b.Equals(a));
        Assert.Equal(["reltol"], a.WithOption("RELTOL", "2").Options.Keys);
    }

    [Fact]
    public void Options_are_sorted_and_case_insensitive()
    {
        var profile = Startup.WithOption("reltol", "1e-4").WithOption("abstol", "1e-12").WithOption("RELTOL", "1e-3");

        Assert.Equal(["abstol", "reltol"], profile.Options.Keys);
        Assert.Equal("1e-3", profile.Options["reltol"]);
    }

    [Fact]
    public void Equal_profiles_compare_equal()
    {
        var a = Startup.WithOption("reltol", "1e-4") with { Saves = ["V(out)"] };
        var b = Startup.WithOption("reltol", "1e-4") with { Saves = ["V(out)"] };

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, b with { Saves = ["V(in)"] });
        Assert.NotEqual(a, b.WithOption("reltol", "1e-3"));
        Assert.NotEqual(a, b with { CompressWaveforms = true });
    }

    [Fact]
    public void Valid_sweeps_and_measurements_pass()
    {
        var profile = Startup with
        {
            Sweeps =
            [
                ParameterSweep.List(SweepTargetKind.Parameter, "R", [1e3, 2e3]),
                ParameterSweep.Linear(SweepTargetKind.Source, "V1", 5, 1, -1),
                ParameterSweep.Logarithmic(SweepTargetKind.Parameter, "C", SweepSpacing.Decade, 1e-9, 1e-6, 10),
            ],
            Measurements =
            [
                new RangeMeasurement("vmax", RangeStatistic.Max, "V(out)", 1e-4, 2e-4),
                new ValueAtMeasurement("v1", "V(out)", 1e-4),
                new ValueWhenMeasurement("vw", "V(in)", new Crossing("V(out)", 0.5)),
                new IntervalMeasurement("trise", new Crossing("V(out)", 0.1, CrossingEdge.Rise), new Crossing("V(out)", 0.9, CrossingEdge.Rise, null)),
            ],
        };

        Assert.Empty(profile.Validate());
    }

    [Theory]
    [InlineData(0.0, 1.0, 0.1, 11L)]
    [InlineData(5.0, 1.0, -1.0, 5L)]
    [InlineData(1.0, 1.0, 1.0, 1L)]
    [InlineData(0.0, 1.0, -1.0, null)]
    [InlineData(0.0, 1.0, 0.0, null)]
    public void Linear_sweeps_count_their_runs(double start, double stop, double increment, long? runs)
    {
        Assert.Equal(runs, ParameterSweep.Linear(SweepTargetKind.Parameter, "x", start, stop, increment).RunCount);
    }

    [Theory]
    [InlineData(SweepSpacing.Decade, 1.0, 1000.0, 10, 31L)]
    [InlineData(SweepSpacing.Octave, 1.0, 8.0, 1, 4L)]
    [InlineData(SweepSpacing.Decade, 0.0, 1000.0, 10, null)]
    public void Logarithmic_sweeps_count_their_runs(SweepSpacing spacing, double start, double stop, int points, long? runs)
    {
        Assert.Equal(runs, ParameterSweep.Logarithmic(SweepTargetKind.Parameter, "x", spacing, start, stop, points).RunCount);
    }

    public static TheoryData<ParameterSweep, string> BadSweeps => new()
    {
        { ParameterSweep.Linear(SweepTargetKind.Parameter, "", 1, 2, 1), AnalysisCodes.SweepTarget },
        { ParameterSweep.Linear(SweepTargetKind.Parameter, "R 1", 1, 2, 1), AnalysisCodes.SweepTarget },
        { ParameterSweep.Linear(SweepTargetKind.Parameter, "R", 1, 2, 0), AnalysisCodes.SweepIncrement },
        { ParameterSweep.Linear(SweepTargetKind.Parameter, "R", 1, 2, -1), AnalysisCodes.SweepIncrement },
        { ParameterSweep.Linear(SweepTargetKind.Parameter, "R", double.NaN, 2, 1), AnalysisCodes.SweepRange },
        { ParameterSweep.Linear(SweepTargetKind.Parameter, "R", 0, 1, 1e-9), AnalysisCodes.SweepRuns },
        { ParameterSweep.Logarithmic(SweepTargetKind.Parameter, "R", SweepSpacing.Decade, 0, 10, 5), AnalysisCodes.SweepRange },
        { ParameterSweep.Logarithmic(SweepTargetKind.Parameter, "R", SweepSpacing.Decade, 10, 1, 5), AnalysisCodes.SweepRange },
        { ParameterSweep.Logarithmic(SweepTargetKind.Parameter, "R", SweepSpacing.Octave, 1, 10, 0), AnalysisCodes.SweepIncrement },
        { ParameterSweep.List(SweepTargetKind.Parameter, "R", []), AnalysisCodes.SweepValues },
        { ParameterSweep.List(SweepTargetKind.Parameter, "R", [1, double.PositiveInfinity]), AnalysisCodes.SweepValues },
    };

    [Theory]
    [MemberData(nameof(BadSweeps))]
    public void Bad_sweeps_are_reported(ParameterSweep sweep, string code)
    {
        Assert.Equal([code], (Startup with { Sweeps = [sweep] }).Validate().Select(d => d.Code));
    }

    [Fact]
    public void At_most_three_sweeps_and_each_target_once()
    {
        var sweep = ParameterSweep.List(SweepTargetKind.Parameter, "R", [1]);
        var four = Startup with { Sweeps = [sweep, sweep with { Target = "a" }, sweep with { Target = "b" }, sweep with { Target = "c" }] };
        var twice = Startup with { Sweeps = [sweep, sweep with { Target = "r" }] };

        Assert.Equal([AnalysisCodes.ProfileSweeps], four.Validate().Select(d => d.Code));
        Assert.Equal([AnalysisCodes.SweepTarget], twice.Validate().Select(d => d.Code));
    }

    public static TheoryData<Measurement, string> BadMeasurements => new()
    {
        { new RangeMeasurement("", RangeStatistic.Max, "V(out)"), AnalysisCodes.MeasurementName },
        { new RangeMeasurement("1max", RangeStatistic.Max, "V(out)"), AnalysisCodes.MeasurementName },
        { new RangeMeasurement("vmax", RangeStatistic.Max, ""), AnalysisCodes.MeasurementVector },
        { new RangeMeasurement("vmax", RangeStatistic.Max, "V(out) x"), AnalysisCodes.MeasurementVector },
        { new RangeMeasurement("vmax", RangeStatistic.Max, "V(out)", 2e-4, 1e-4), AnalysisCodes.MeasurementValue },
        { new RangeMeasurement("vmax", RangeStatistic.Max, "V(out)", double.NaN), AnalysisCodes.MeasurementValue },
        { new ValueAtMeasurement("v1", "V(out)"), AnalysisCodes.MeasurementValue },
        { new ValueWhenMeasurement("vw", "V(in)", new Crossing("V(out)", double.NaN)), AnalysisCodes.MeasurementValue },
        { new IntervalMeasurement("t", new Crossing("V(out)", 0.1, CrossingEdge.Rise, 0), new Crossing("V(out)", 0.9)), AnalysisCodes.MeasurementValue },
        { new IntervalMeasurement("t", new Crossing("V(out)", 0.1), new Crossing("", 0.9)), AnalysisCodes.MeasurementVector },
    };

    [Theory]
    [MemberData(nameof(BadMeasurements))]
    public void Bad_measurements_are_reported(Measurement measurement, string code)
    {
        Assert.Equal([code], (Startup with { Measurements = [measurement] }).Validate().Select(d => d.Code));
    }

    [Fact]
    public void An_operating_point_can_only_measure_a_value()
    {
        var bias = new SimulationProfile("Bias", new OperatingPoint());

        Assert.Empty((bias with { Measurements = [new ValueAtMeasurement("vout", "V(out)")] }).Validate());
        Assert.Equal([AnalysisCodes.MeasurementAnalysis], (bias with { Measurements = [new RangeMeasurement("vmax", RangeStatistic.Max, "V(out)")] }).Validate().Select(d => d.Code));
    }

    [Fact]
    public void Measurement_names_are_unique_ignoring_case()
    {
        var profile = Startup with { Measurements = [new RangeMeasurement("vmax", RangeStatistic.Max, "V(out)"), new RangeMeasurement("VMAX", RangeStatistic.Max, "V(in)")] };

        Assert.Equal([AnalysisCodes.MeasurementName], profile.Validate().Select(d => d.Code));
    }

    [Fact]
    public void Sweeps_and_measurements_take_part_in_equality()
    {
        var stepped = Startup with { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "R", [1, 2])] };

        Assert.Equal(stepped, Startup with { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "R", [1, 2])] });
        Assert.NotEqual(stepped, Startup with { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "R", [1, 3])] });
        Assert.NotEqual(Startup, Startup with { Measurements = [new RangeMeasurement("vmax", RangeStatistic.Max, "V(out)")] });
        Assert.Equal(new Crossing("V(out)", 1), new Crossing("V(out)", 1, CrossingEdge.Cross, 1));
    }

    [Fact]
    public void A_sweep_gives_the_value_of_each_run()
    {
        const SweepTargetKind Kind = SweepTargetKind.Parameter;
        Assert.Equal([0, 0.1, 0.2, 0.3], ParameterSweep.Linear(Kind, "x", 0, 0.3, 0.1).RunValues());
        Assert.Equal([3, 1, -1], ParameterSweep.Linear(Kind, "x", 3, -1.5, -2).RunValues());
        Assert.Equal([1, 10, 100], ParameterSweep.Logarithmic(Kind, "x", SweepSpacing.Decade, 1, 100, 1).RunValues());
        Assert.Equal([1e-9, 2e-9, 4e-9], ParameterSweep.Logarithmic(Kind, "x", SweepSpacing.Octave, 1e-9, 5e-9, 1).RunValues());
        Assert.Equal([5, 1, 5], ParameterSweep.List(Kind, "x", [5, 1, 5]).RunValues());
        Assert.Empty(ParameterSweep.Linear(Kind, "x", 0, 1, 0).RunValues());
    }
}
