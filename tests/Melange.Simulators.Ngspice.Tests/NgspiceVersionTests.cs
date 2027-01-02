namespace Melange.Simulators.Ngspice.Tests;

public sealed class NgspiceVersionTests
{
    private const string Fm = "* t\nV1 a 0 SFFM(0 1 10k 3 1k)\n.end\n";

    [Theory]
    [InlineData("42", Fm, false)]
    [InlineData("43", Fm, true)]
    [InlineData("44.2", Fm, true)]
    [InlineData("45.2", Fm, true)]
    [InlineData("45+", Fm, true)]
    [InlineData("46", Fm, false)]
    [InlineData("47", Fm, false)]
    [InlineData(null, Fm, false)]
    [InlineData("45.2", "* t\nV1 a 0 SINE(0 1 10k)\n* V2 a 0 SFFM(0 1 10k 3 1k)\n.end\n", false)]
    public void Versions_that_swap_the_frequencies_of_an_fm_source_are_told(string? version, string netlist, bool isWrong)
    {
        var problem = NgspiceVersions.ProblemWith(version, netlist);

        Assert.Equal(isWrong, problem is { IsError: false, Code: NgspiceCodes.VersionProblem });
        Assert.Equal(isWrong, problem is not null);
    }

    [Theory]
    [InlineData("42", "0.3", null)]
    [InlineData("38", "0.3", "is compiled for OSDI 0.3, which needs ngspice 39 or later, and this is ngspice 38")]
    [InlineData("42", "0.4", "is compiled for OSDI 0.4, which needs ngspice 44 or later, and this is ngspice 42. Use a newer ngspice, or an OpenVAF that compiles for OSDI 0.3")]
    [InlineData("44.2", "0.4", null)]
    [InlineData("47", "0.5", "is compiled for OSDI 0.5, which needs ngspice 48 or later, and this is ngspice 47. Use a newer ngspice, or an OpenVAF that compiles for OSDI 0.4")]
    [InlineData("47", "1.0", "is compiled for OSDI 1.0, which Melange does not know")]
    [InlineData(null, "0.4", null)]
    public void A_compiled_model_needs_a_version_that_can_load_it(string? version, string osdi, string? problem) =>
        Assert.Equal(problem, NgspiceVersions.ProblemWithOsdi(version, Version.Parse(osdi)));

    [Theory]
    [InlineData("42", true)]
    [InlineData("45+", true)]
    [InlineData("46", true)]
    [InlineData("47", false)]
    [InlineData("48.1", false)]
    [InlineData(null, false)]
    public void An_adc_or_a_dac_needs_ngspice_47(string? version, bool isRefused)
    {
        const string Converter = ".model melange_lgbits_a1 dac_bridge(out_low=0)\n";

        Assert.Equal(isRefused ? $"The circuit has an ADC or a DAC, which needs ngspice 47 or later, and this is ngspice {version}." : null, NgspiceVersions.Refusal(version, $"* t\n{Converter}.end\n"));
        Assert.Null(NgspiceVersions.Refusal(version, "* t\nR1 a 0 1k\n.end\n"));
    }

    [Fact]
    public void A_log_is_read_while_someone_still_has_it_open_for_writing()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".log");
        using (var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            writer.Write("Done\n"u8);
            writer.Flush();
            Assert.Equal("Done\n", NgspiceFiles.ReadText(path));
        }

        NgspiceFiles.Delete(path);
        Assert.Null(NgspiceFiles.ReadText(path));
    }
}
