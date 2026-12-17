using Melange.Application;
using Melange.Simulators.LTspice;

namespace Melange.Cli.Tests;

/// <summary>The M1 acceptance test: the sample RC project simulates in LTspice from the CLI.</summary>
[Trait("Requires", "ltspice")]
public class EndToEndTests
{
    [Fact]
    public async Task Rc_low_pass_runs_and_V_out_at_five_tau_matches_theory()
    {
        var installed = await new LTspiceBackend().DetectAsync(TestContext.Current.CancellationToken);
        Assert.SkipWhen(installed.Count == 0, "LTspice is not installed.");
        var folder = Repo.CopySample("rc-lowpass");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await CliApp.RunAsync(["run", folder, "--profile", "Transient"], output, error, TestContext.Current.CancellationToken);

        Assert.True(exit == CliApp.Success, $"{output}\n{error}");
        Assert.Contains("Outcome: succeeded", output.ToString(), StringComparison.Ordinal);
        var raw = Directory.GetFiles(Path.Combine(folder, ".melange", "runs"), "netlist.raw", SearchOption.AllDirectories).Single();

        using var dataset = ResultsService.Open(raw, new SimulatorRegistry([new LTspiceBackend()]))!;
        var plot = dataset.Plots[0];
        const double tau = 1e3 * 1e-6;
        var vout = ResultsService.ValueAt(plot, plot.Find("V(out)")!, 5 * tau)!.Value;
        var expected = 1 - Math.Exp(-5);
        Assert.True(Math.Abs(vout - expected) / expected < 0.01, $"V(out) at 5 tau is {vout}, expected {expected} within 1%.");
    }
}
