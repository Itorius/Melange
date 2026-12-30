using Melange.Netlist;

namespace Melange.Simulators.Ngspice.Tests;

/// <summary>The comments that describe the steps of a netlist, and the netlist of each step.</summary>
public class NgspiceStepsTests
{
    private static string Netlist(params IEnumerable<string>[] steps) => string.Join('\n', ["* t", "R1 a 0 {R}", .. steps.SelectMany(s => s), ".end", ""]);

    [Fact]
    public void Sweeps_are_nested_with_the_first_one_changing_fastest_as_in_LTspice()
    {
        var steps = NgspiceSteps.Parse(Netlist(NgspiceSteps.Stepped("R", ".param R=", [1000, 2200]), NgspiceSteps.Stepped("temp", ".temp ", [0, 27, 50])))!;

        Assert.Equal(6, steps.Count);
        Assert.Equal([(1000, 0), (2200, 0), (1000, 27), (2200, 27), (1000, 50), (2200, 50)], Enumerable.Range(0, 6).Select(steps.ParametersOf).Select(p => (p["r"], p["temp"])));
        Assert.Equal("* t (step 4 of 6)\nR1 a 0 {R}\n* stepped by Melange: R 1000 2200\n.param R=2200\n* stepped by Melange: temp 0 27 50\n.temp 27\n.end\n", steps.NetlistOf(3));
        Assert.Equal("step 4 (R=2200, temp=27)", steps.NameOf(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => steps.NetlistOf(6));
    }

    [Fact]
    public void Parts_vary_with_the_run()
    {
        var runs = Enumerable.Range(0, 30).Select(i => (double)i).ToList();
        var steps = NgspiceSteps.Parse(Netlist(
            NgspiceSteps.Stepped(ToleranceRuns.RunParameter, ".param melange_run=", runs),
            NgspiceSteps.Varied(".param melange_tol_R1=", [.. runs.Select(r => r / 1000)]),
            NgspiceSteps.Varied(".param melange_tol_R2=", [.. runs.Select(r => -r / 1000)])))!;

        Assert.Equal(30, steps.Count);
        var last = steps.NetlistOf(29).Split('\n');
        Assert.Contains(".param melange_run=29", last);
        Assert.Contains(".param melange_tol_R1=0.029", last);
        Assert.Contains(".param melange_tol_R2=-0.029", last);
        Assert.Equal(["melange_run"], steps.ParametersOf(29).Keys);
        Assert.Equal("step 30 (run=29)", steps.NameOf(29));
    }

    [Theory]
    [InlineData("V1 a 0 5 AC 1", "V1 a 0 DC {x} AC 1")]
    [InlineData("V1 a 0 dc 5 AC 1", "V1 a 0 DC {x} AC 1")]
    [InlineData("V1 a 0 {2 * k}", "V1 a 0 DC {x}")]
    [InlineData("V1 a 0 AC 1", "V1 a 0 DC {x} AC 1")]
    [InlineData("V1 a 0 PULSE (0 1 0)", "V1 a 0 DC {x} PULSE (0 1 0)")]
    [InlineData("V1 a 0", "V1 a 0 DC {x}")]
    public void The_DC_value_of_a_source_is_replaced(string line, string expected) => Assert.Equal(expected, NgspiceElements.WithDcValue(line, "{x}"));

    [Fact]
    public void A_netlist_without_steps_runs_once() => Assert.Null(NgspiceSteps.Parse(Netlist()));

    [Theory]
    [InlineData("* stepped by Melange: R\n.param R=1")]
    [InlineData("* stepped by Melange: R 1 x\n.param R=1")]
    [InlineData("* stepped by Melange: melange_run 0 1\n.param melange_run=0\n* varied by Melange: 0\n.param a=0")]
    public void Damaged_comments_are_reported(string text) => Assert.Throws<FormatException>(() => NgspiceSteps.Parse(Netlist([text])));
}
