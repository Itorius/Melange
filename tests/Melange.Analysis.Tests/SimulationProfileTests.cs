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
}
