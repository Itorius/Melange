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
