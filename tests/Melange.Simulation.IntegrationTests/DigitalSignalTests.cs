using Melange.Analysis;
using Melange.Core.Units;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>The digital nets of a circuit in the results of the installed ngspice, with their own times and states.</summary>
[Trait("Requires", "ngspice")]
public sealed class DigitalSignalTests() : CircuitRunTests(new NgspiceBackend())
{
    private static Tran For(double nanoseconds, double from = 0) => new(new Time(nanoseconds * 1e-9)) { Start = new Time(from * 1e-9), MaxStep = new Time(0.2e-9) };

    private static (double Nanoseconds, LogicState State)[] Changes(Plot plot, string net, int run = 0)
    {
        var wave = Assert.Single(plot.Digital, d => d.Net == net).Runs[run];
        return [.. Enumerable.Range(0, wave.Count).Select(i => (wave.Times[i] * 1e9, wave.States[i]))];
    }

    /// <summary>The state at the start and the times of the changes, which go up and down in turn.</summary>
    private static void Toggles(Plot plot, string net, LogicState first, double[] nanoseconds, int run = 0)
    {
        var changes = Changes(plot, net, run);
        Assert.True(nanoseconds.Length + 1 == changes.Length, $"D({net}): {string.Join(", ", changes)}");
        Assert.All(changes.Index(), c => Assert.Equal((c.Index % 2 == 0) == (first == LogicState.High) ? LogicState.High : LogicState.Low, c.Item.State));
        Assert.All(changes.Skip(1).Zip(nanoseconds), c => Assert.Equal(c.Second, c.First.Nanoseconds, 0.3));
    }

    /// <summary>A clock of 10 MHz into a flip-flop that divides it by two; the divided clock also has a resistor.</summary>
    private void Divider(string delay = "10n")
    {
        Part("voltage", "V1", ["in", "0"], ("value", "PULSE(0 5 100n 1n 1n 49n 100n)"));
        Part("buffer", "A1", ["in", "clk"]);
        Part("dflipflop", "A2", ["qn", "clk", "", "", "q", "qn"], ("delay", delay));
        Part("inverter", "A3", ["q", "out"]);
        Part("resistor", "R1", ["out", "0"], ("value", "1k"));
    }

    [Fact]
    public async Task Digital_nets_are_signals_next_to_the_voltages()
    {
        Divider();

        var plot = await RunAsync(For(500));

        Assert.Equal(["clk", "q", "qn"], plot.Digital.Select(d => d.Net).Order());
        Toggles(plot, "clk", LogicState.Low, [110.5, 160.5, 210.5, 260.5, 310.5, 360.5, 410.5, 460.5]);
        Toggles(plot, "q", LogicState.Low, [120.5, 220.5, 320.5, 420.5]);
        Toggles(plot, "qn", LogicState.High, [120.5, 220.5, 320.5, 420.5]);
        Assert.Contains(plot.Vectors, v => v.Name == "V(out)");
        Assert.DoesNotContain(plot.Vectors, v => v.Name == "V(clk)");
        Assert.Equal(5, Near(plot, "V(q)", 200e-9));
    }

    [Fact]
    public async Task Measurements_see_the_changes_and_not_the_time_steps()
    {
        Divider();

        var result = await RunAsync(new SimulationProfile("p", For(500))
        {
            Measurements =
            [
                new IntervalMeasurement("delay", new Crossing("V(in)", 2.5), new Crossing("D(q)", 0.5)),
                new RangeMeasurement("duty", RangeStatistic.Average, "D(q)", 120.5e-9, 320.5e-9),
                new RangeMeasurement("level", RangeStatistic.Max, "V(q)"),
            ],
        });

        Assert.True(result.Outcome.Succeeded, result.Outcome.Message);
        Assert.Empty(result.Diagnostics);
        var values = result.Dataset!.Measurements.ToDictionary(m => m.Name, m => m.Value!.Value);
        Assert.Equal(20e-9, values["delay"], 0.3e-9);
        Assert.Equal(0.5, values["duty"], 0.005);
        Assert.Equal(5, values["level"]);
    }

    [Fact]
    public async Task Each_step_has_changes_of_its_own()
    {
        Divider("{td}");
        Directive(".param td=10n");

        var plot = await RunAsync(For(300), ParameterSweep.List(SweepTargetKind.Parameter, "td", [10e-9, 30e-9]));

        Assert.Equal(2, plot.Steps.Count);
        Toggles(plot, "q", LogicState.Low, [120.5, 220.5]);
        Toggles(plot, "q", LogicState.Low, [140.5, 240.5], run: 1);
    }

    [Fact]
    public async Task Results_that_are_saved_from_a_time_on_have_the_state_at_that_time()
    {
        Divider();

        var plot = await RunAsync(For(500, from: 200));

        Assert.Equal(0, plot.Scale![0], 1e-12);
        Toggles(plot, "q", LogicState.High, [20.5, 120.5, 220.5]);
    }

    /// <summary>ngspice takes 93 signals at once.</summary>
    [Fact]
    public async Task A_long_chain_of_gates_has_all_its_nets()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "PULSE(0 5 10n 1n 1n 1 2)"));
        Part("buffer", "A0", ["in", "n0"], ("delay", "1n"), ("edge", "1n"));
        for (var i = 1; i <= 100; i++)
        {
            Part("inverter", $"A{i}", [$"n{i - 1}", $"n{i}"], ("delay", "1n"), ("edge", "1n"));
        }

        var plot = await RunAsync(For(150));

        Assert.Equal(101, plot.Digital.Count);
        Toggles(plot, "n0", LogicState.Low, [11.5]);
        Toggles(plot, "n50", LogicState.Low, [61.5]);
        Toggles(plot, "n100", LogicState.Low, [111.5]);
    }

    [Theory]
    [InlineData(0, 5, 0.5, LogicState.Low)]
    [InlineData(5, 0, -0.5, LogicState.High)]
    public async Task A_sweep_has_the_state_at_each_point(double from, double to, double by, LogicState first)
    {
        Part("voltage", "V1", ["in", "0"], ("value", "0"));
        Part("buffer", "A1", ["in", "x"]);
        Part("buffer", "A2", ["x", "out"]);
        Part("resistor", "R1", ["out", "0"], ("value", "1k"));

        var plot = await RunAsync(new DcSweep("V1", from, to, by));

        var (x, v) = (plot.Find("D(x)")!, plot.Find("V(out)")!);
        Assert.Equal(first.ToNumber(), x[0]);
        Assert.Equal(11, plot.PointCount);
        Assert.All(Enumerable.Range(0, 11).Where(i => plot.Scale![i] != 2.5), i => Assert.Equal((plot.Scale![i] > 2.5 ? 1 : 0, x[i] * 5), (x[i], Math.Round(v[i], 3))));
    }

    [Fact]
    public async Task Saving_only_a_digital_signal_gives_that_one()
    {
        Divider();

        var result = await RunAsync(new SimulationProfile("p", For(200)) { Saves = ["D(q)", "V(out)"] });
        Assert.True(result.Outcome.Succeeded, result.Outcome.Message);
        Assert.Equal(["D(q)", "V(out)"], [.. result.Dataset!.Plots[0].Digital.Select(d => d.Name), .. result.Dataset.Plots[0].Vectors.Select(v => v.Name)]);

        result = await RunAsync(new SimulationProfile("p", For(200)) { Saves = ["D(q)"] });
        Assert.True(result.Outcome.Succeeded, result.Outcome.Message);
        Assert.Equal(["D(q)"], result.Dataset!.Plots[0].Digital.Select(d => d.Name));
    }

    [Fact]
    public async Task A_circuit_of_digital_nets_alone_runs()
    {
        Part("inverter", "A1", ["0", "a"]);
        Part("and", "A2", ["a", "loose", "b"]);

        var plot = await RunAsync(new OperatingPoint());

        Assert.Equal([1, 0, 0], new[] { "D(a)", "D(b)", "D(loose)" }.Select(n => plot.Find(n)![0]));
    }

    /// <summary>With the commands for the digital signals, ngspice ends with code 0 whatever happens.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_circuit_with_digital_nets_that_fails_says_why(bool stepped)
    {
        Divider();
        Directive(".param v=1");
        Part("voltage", "V2", ["x", "0"], ("value", "1"));
        Part("voltage", "V3", ["x", "0"], ("value", "{v}"));

        var result = await RunAsync(new SimulationProfile("p", For(200)) { Sweeps = stepped ? [ParameterSweep.List(SweepTargetKind.Parameter, "v", [2, 3])] : [] });

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        Assert.Contains(result.Diagnostics, d => d.IsError);
        Assert.DoesNotContain("exited with code 0", result.Outcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task In_an_AC_analysis_they_have_no_values_and_a_measurement_says_so()
    {
        Divider();
        Part("voltage", "V2", ["a", "0"], ("value", "0"), ("ac", "1"));

        var result = await RunAsync(new SimulationProfile("p", new Ac(AcSweepType.Decade, 5, new Frequency(1), new Frequency(1e3))) { Measurements = [new RangeMeasurement("m", RangeStatistic.Max, "D(q)")] });

        Assert.True(result.Outcome.Succeeded, result.Outcome.Message);
        Assert.Empty(result.Dataset!.Plots[0].Digital);
        Assert.Contains(result.Diagnostics, d => d.Code == NgspiceCodes.NoDigitalResults);
    }
}
