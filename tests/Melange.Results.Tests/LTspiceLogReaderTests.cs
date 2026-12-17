using System.Text;
using Melange.Results.LTspice;

namespace Melange.Results.Tests;

public class LTspiceLogReaderTests
{
    [Fact]
    public void Single_measurements_and_failures()
    {
        var log = LTspiceLogReader.Read(Fixtures.LTspice("meas.log"));

        Assert.Equal(3, log.Measurements.Count);
        Assert.Equal(0.99386292696, log.Measurements.Single(m => m.Name == "vmax").Value);
        Assert.Equal(7.03359638176e-05, log.Measurements.Single(m => m.Name == "t50").Value); // the AT value
        Assert.True(log.Measurements.Single(m => m.Name == "never").Failed);
        Assert.Empty(log.Errors);
        Assert.Equal(TimeSpan.FromSeconds(0.027), log.Elapsed);
    }

    [Fact]
    public void Stepped_measurements_and_step_values()
    {
        var log = LTspiceLogReader.Read(Fixtures.LTspice("stepped.log"));

        Assert.Equal([1000.0, 2000, 4000], log.Steps.Select(s => s["r"]));
        Assert.Equal([1, 2, 3], log.Measurements.Select(m => m.Step!.Value));
        Assert.Equal([0.868460893631, 0.633392989635, 0.393729895353], log.Measurements.Select(m => m.Value!.Value));
        Assert.All(log.Measurements, m => Assert.Equal("vmax", m.Name));
    }

    [Fact]
    public void Located_errors_carry_file_and_line()
    {
        var log = LTspiceLogReader.Read(Fixtures.LTspice("error.log"));

        var error = Assert.Single(log.Errors);
        Assert.Equal(3, error.Line);
        Assert.EndsWith("error.net", error.File, StringComparison.Ordinal);
        Assert.Equal("Expected resistor parameter(s) here.", error.Text);
    }

    [Fact]
    public void Utf16_logs_from_older_versions_are_decoded()
    {
        var text = File.ReadAllText(Fixtures.LTspice("meas.log"));

        var withoutBom = LTspiceLogReader.Parse(LTspiceLogReader.Decode(Encoding.Unicode.GetBytes(text)));
        var withBom = LTspiceLogReader.Parse(LTspiceLogReader.Decode([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]));

        Assert.Equal(3, withoutBom.Measurements.Count);
        Assert.Equal(3, withBom.Measurements.Count);
    }

    [Fact]
    public void Located_error_in_a_path_with_parentheses()
    {
        var error = Assert.Single(LTspiceLogReader.Parse(@"C:\Program Files (x86)\LT\Draft1 (2).net(3): Expected resistor parameter(s) here.").Errors);

        Assert.Equal(3, error.Line);
        Assert.Equal(@"C:\Program Files (x86)\LT\Draft1 (2).net", error.File);
    }

    [Fact]
    public void Finished_follows_the_run_time_line()
    {
        Assert.True(LTspiceLogReader.Read(Fixtures.LTspice("tran.log")).Finished);
        Assert.False(LTspiceLogReader.Parse("LTspice 26.2.1 for Windows\nAnalysis: Time step too small; initial timepoint: 1e-9").Finished);
    }

    [Theory]
    [InlineData("WARNING: Less than two connections to node N001.", false)]
    [InlineData("Error: node out has no DC path to ground", true)]
    [InlineData("Analysis: Time step too small; initial timepoint: 1.2e-6", true)]
    [InlineData("Singular matrix: check node out", true)]
    public void Warnings_and_errors(string line, bool isError)
    {
        var message = Assert.Single(LTspiceLogReader.Parse(line).Messages);
        Assert.Equal(isError, message.IsError);
    }
}
