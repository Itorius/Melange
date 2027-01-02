using Melange.Results.Ngspice;

namespace Melange.Simulators.Ngspice.Tests;

public class NgspiceCommandsTests
{
    [Fact]
    public void Nets_go_through_the_netlist_as_comments()
    {
        var nets = NgspiceCommands.NetsOf(["* t", NgspiceCommands.CommentFor("Clk", 3.3), NgspiceCommands.CommentFor("X1:X2:clk", 5), ".end"]);

        Assert.Equal([new NgspiceDigitalNet("clk", "melange_d_clk", 3.3), new("x1:x2:clk", "x1.x2.melange_d_clk", 5)], nets);
    }

    /// <summary>Anyone can write such a comment in a directive or a model, and its net goes into commands.</summary>
    [Theory]
    [InlineData("a;shell 5")]
    [InlineData("a>file 5")]
    [InlineData("`date` 5")]
    [InlineData("$home 5")]
    [InlineData("a b 5")]
    [InlineData("a 5V")]
    [InlineData("a")]
    [InlineData("a: 5")]
    [InlineData("../a 5")]
    public void Names_that_could_be_more_than_names_are_left_out(string text) =>
        Assert.Empty(NgspiceCommands.NetsOf(["* digital net by Melange: " + text]));

    [Fact]
    public void Signals_are_written_93_at_a_time_into_one_file()
    {
        var nets = Enumerable.Range(0, 200).Select(i => new NgspiceDigitalNet($"n{i}", $"melange_d_n{i}", 5)).ToList();

        var lines = NgspiceCommands.Text("netlist.cir", "netlist.raw", "netlist.vcd", nets).Split('\n').Where(l => l.StartsWith("eprvcd", StringComparison.Ordinal)).ToList();

        Assert.Equal([93, 93, 14], lines.Select(l => l.Split(' ').Count(w => w.StartsWith("melange", StringComparison.Ordinal))));
        Assert.Equal([" > netlist.vcd", ">> netlist.vcd", ">> netlist.vcd"], lines.Select(l => l[^14..]));
    }

    [Fact]
    public void A_log_without_the_last_line_is_that_of_a_run_that_did_not_finish()
    {
        Assert.True(NgspiceCommands.HasFinished(["No. of Data Rows : 3", "Finished for Melange "]));
        Assert.False(NgspiceCommands.HasFinished(["No. of Data Rows : 3"]));
    }
}
