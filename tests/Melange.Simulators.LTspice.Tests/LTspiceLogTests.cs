using System.Text;
using Melange.Core;
using Melange.Netlist;
using Melange.Simulation;

namespace Melange.Simulators.LTspice.Tests;

public class LTspiceLogTests
{
    private const string Text = "LTspice 26.2.1 for Windows\nCircuit: netlist.net\n";

    [Fact]
    public void Decodes_UTF8_UTF16_with_and_without_BOM()
    {
        Assert.Equal(Text, LTspiceLog.Decode(Encoding.UTF8.GetBytes(Text)));
        Assert.Equal(Text, LTspiceLog.Decode([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Text)]));
        Assert.Equal(Text, LTspiceLog.Decode(Encoding.Unicode.GetBytes(Text)));
        Assert.Equal(Text, LTspiceLog.Decode([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Text)]));
        Assert.Equal("", LTspiceLog.Decode([]));
    }

    [Fact]
    public void Windows_paths_match_on_every_system_and_located_warnings_stay_warnings()
    {
        var map = SourceMap.Empty.WithLines([null, null, new Origin(ObjectId.NewId(), ObjectId.NewId())]);

        var diagnostic = Assert.Single(LTspiceLog.Diagnostics(@"C:\runs\netlist.net(3): WARNING: Less than two connections", "netlist.net", map));

        Assert.False(diagnostic.IsError);
    }

    [Fact]
    public void Adjustments_of_a_finished_run_are_warnings()
    {
        const string Log = "C:\\runs\\netlist.net(3): Limiting rise time to 0.0001.\n";

        Assert.True(Assert.Single(LTspiceLog.Diagnostics(Log, "netlist.net", SourceMap.Empty)).IsError);
        Assert.False(Assert.Single(LTspiceLog.Diagnostics(Log + "Total elapsed time: 0.073 seconds.\n", "netlist.net", SourceMap.Empty)).IsError);
    }

    [Fact]
    public void Located_errors_map_to_the_component_through_the_source_map()
    {
        var r1 = ObjectId.NewId();
        var map = SourceMap.Empty.WithLines([null, null, new Origin(r1, ObjectId.NewId())]);
        var log = """
            LTspice 26.2.1 for Windows
            C:\runs\x\netlist.net(3): Expected resistor parameter(s) here.
            R1 in out
                     ^
            other.lib(7): Unknown parameter
            """;

        var diagnostic = Assert.Single(LTspiceLog.Diagnostics(log, "netlist.net", map));

        Assert.Equal(LTspiceLog.SimulatorErrorCode, diagnostic.Code);
        Assert.Equal([r1], diagnostic.Objects);
        Assert.Equal(3, diagnostic.Location!.Value.Line);
        Assert.Contains("Expected resistor parameter", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("C:\\x\\netlist.net(3): Expected resistor parameter(s) here.", LogLevel.Error)]
    [InlineData("Error: node out has no DC path to ground", LogLevel.Error)]
    [InlineData("WARNING: Less than two connections to node N001.", LogLevel.Warning)]
    [InlineData("Total elapsed time: 0.044 seconds.", LogLevel.Info)]
    [InlineData(".meas tran err_max MAX V(error)", LogLevel.Info)]
    [InlineData("relative error tolerance: 0.001", LogLevel.Info)]
    [InlineData("vout(peak): 1.2 at 3m", LogLevel.Info)]
    [InlineData("Analysis: Time step too small; initial timepoint: 1e-9", LogLevel.Error)]
    [InlineData("C:\\x\\netlist.net(5): WARNING: something odd", LogLevel.Warning)]
    public void Classifies_log_lines(string line, LogLevel level)
    {
        Assert.Equal(level, LTspiceLog.LevelOf(line));
    }
}
