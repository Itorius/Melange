using System.Globalization;
using Melange.Analysis;
using Melange.Core.Units;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

internal static class InstallationVersion
{
    /// <summary>Whether an ngspice is older than a version.</summary>
    public static bool IsBefore(this SimulatorInstallation installation, int major) =>
        int.Parse(installation.Version!.Split('.', '+', '-')[0], CultureInfo.InvariantCulture) < major;
}

/// <summary>Runs the ADC and the DAC in the installed ngspice. One before 47 cannot, and then the tests check that it is said.</summary>
[Trait("Requires", "ngspice")]
public sealed class ConverterRunTests() : CircuitRunTests(new NgspiceBackend())
{
    /// <summary>The results, or null when this ngspice is too old and the run was refused for that.</summary>
    private async Task<Plot?> TryRunAsync(SimulationAnalysis analysis)
    {
        var installation = (await new NgspiceBackend().DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        if (installation?.IsBefore(47) != true)
        {
            return await RunAsync(analysis);
        }

        var result = await RunAsync(new SimulationProfile("p", analysis));
        Assert.False(result.Outcome.Succeeded);
        Assert.Contains("needs ngspice 47 or later", result.Outcome.Message, StringComparison.Ordinal);
        Assert.Equal(NgspiceCodes.VersionProblem, Assert.Single(result.Diagnostics, d => d.IsError).Code);
        return null;
    }

    /// <summary>The number on a digital bus at a time.</summary>
    private static int NumberAt(Plot plot, string bus, int bits, double time) => Enumerable.Range(0, bits).Sum(bit =>
    {
        var wave = Assert.Single(plot.Digital, d => d.Net.Replace('[', '_').Replace(']', '_') == $"{bus}_{bit}_").Runs[0];
        return wave.States[Enumerable.Range(0, wave.Count).Last(i => wave.Times[i] <= time)] == LogicState.High ? 1 << bit : 0;
    });

    /// <summary>A ramp from 0.5 V below the range of 1 to 3 V to 0.5 V above it, in 3 µs.</summary>
    private void Ramp() => Part("voltage", "V1", ["in", "0"], ("value", "PWL(0 0.5 3u 3.5)"));

    private static readonly Tran Slow = new(new Time(3e-6)) { MaxStep = new Time(1e-9) };

    /// <summary>The time in the middle of a step of the ramp, by its number.</summary>
    private static double Middle(int number, int steps) => 0.5e-6 + ((number + 0.5) * 2e-6 / steps);

    [Fact]
    public async Task A_ramp_comes_back_as_a_staircase_and_stays_in_the_range()
    {
        Ramp();
        Part("adc", "A1", ["in", "n[2]", "n[1]", "n[0]"], ("bits", "3"), ("low", "1"), ("high", "3"));
        Part("dac", "A2", ["n[2]", "n[1]", "n[0]", "out"], ("bits", "3"), ("low", "1"), ("high", "3"));

        if (await TryRunAsync(Slow) is not { } plot)
        {
            return;
        }

        foreach (var number in Enumerable.Range(0, 8))
        {
            Assert.Equal(number, NumberAt(plot, "n", 3, Middle(number, 8)));
            Assert.Equal(1 + (number * 0.25), Near(plot, "V(out)", Middle(number, 8)), 3);
        }

        Assert.Equal((0, 7), (NumberAt(plot, "n", 3, 0.2e-6), NumberAt(plot, "n", 3, 2.9e-6)));
        Assert.Equal(1, Near(plot, "V(out)", 0.2e-6), 3);
        Assert.Equal(2.75, Near(plot, "V(out)", 2.9e-6), 3);
    }

    /// <summary>The bits have resistors, so they are voltages with the supply of the ADC, and the DAC reads them with its threshold.</summary>
    [Fact]
    public async Task Bits_can_be_voltages()
    {
        Ramp();
        Part("adc", "A1", ["in", "a", "b"], ("bits", "2"), ("low", "1"), ("high", "3"), ("supply", "1.8"));
        Part("resistor", "R1", ["a", "0"], ("value", "1k"));
        Part("resistor", "R2", ["b", "0"], ("value", "1k"));
        Part("dac", "A2", ["a", "b", "out"], ("bits", "2"), ("low", "{bottom}"), ("high", "4"), ("threshold", "0.9"));
        Directive(".param bottom=-4");

        if (await TryRunAsync(Slow) is not { } plot)
        {
            return;
        }

        foreach (var number in Enumerable.Range(0, 4))
        {
            Assert.Equal(number >= 2 ? 1.8 : 0, Near(plot, "V(a)", Middle(number, 4)), 3);
            Assert.Equal(number % 2 == 1 ? 1.8 : 0, Near(plot, "V(b)", Middle(number, 4)), 3);
            Assert.Equal(-4 + (number * 2), Near(plot, "V(out)", Middle(number, 4)), 3);
        }
    }

    [Fact]
    public async Task A_sweep_of_the_voltage_gives_the_same_steps()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "0"));
        Part("adc", "A1", ["in", "a", "b"], ("bits", "2"), ("high", "4"));
        Part("dac", "A2", ["a", "b", "out"], ("bits", "2"), ("high", "4"));

        if (await TryRunAsync(new DcSweep("V1", -1, 5, 0.1)) is not { } plot)
        {
            return;
        }

        foreach (var (input, output) in new[] { (-0.75, 0), (0.55, 0), (1.55, 1), (2.55, 2), (3.55, 3), (4.75, 3) })
        {
            Assert.Equal(output, Near(plot, "V(out)", input), 3);
        }
    }

    [Fact]
    public async Task The_delay_and_the_settling_time_are_as_given()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "PULSE(0 5 100n 1n 1n 1u 2u)"));
        Part("adc", "A1", ["in", "a", "b"], ("bits", "2"), ("delay", "50n"));
        Part("dac", "A2", ["a", "b", "out"], ("bits", "2"), ("high", "4"), ("settling", "400n"));

        if (await TryRunAsync(new Tran(new Time(1e-6)) { MaxStep = new Time(1e-9) }) is not { } plot)
        {
            return;
        }

        // The number is there after 50 ns, and then the output takes 300 ns for three quarters of the range.
        Assert.Equal((0, 3), (NumberOf(145e-9), NumberOf(155e-9)));
        Assert.Equal(1.5, Near(plot, "V(out)", 301e-9), 0.05);
        Assert.Equal(3, Near(plot, "V(out)", 460e-9), 3);

        int NumberOf(double time) => new[] { "b", "a" }.Index().Sum(n =>
        {
            var wave = Assert.Single(plot.Digital, d => d.Net == n.Item).Runs[0];
            return wave.States[Enumerable.Range(0, wave.Count).Last(i => wave.Times[i] <= time)] == LogicState.High ? 1 << n.Index : 0;
        });
    }
}
