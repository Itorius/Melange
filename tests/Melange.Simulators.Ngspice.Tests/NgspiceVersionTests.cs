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
