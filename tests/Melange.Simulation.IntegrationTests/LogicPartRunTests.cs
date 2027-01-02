using Melange.Analysis;
using Melange.Core.Units;
using Melange.Results;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>Runs the logic parts in the installed simulators and compares them with what they should do, with the same times in both.</summary>
public abstract class LogicPartRunTests(ISimulatorBackend backend) : CircuitRunTests(backend)
{
    private static readonly (string Gate, Func<bool, bool, bool> Output)[] Gates =
    [
        ("and", (a, b) => a && b), ("or", (a, b) => a || b), ("nand", (a, b) => !(a && b)), ("nor", (a, b) => !(a || b)), ("xor", (a, b) => a != b),
    ];

    private static Tran For(double nanoseconds) => new(new Time(nanoseconds * 1e-9)) { MaxStep = new Time(0.1e-9) };

    private static void Is(Plot plot, string signal, double nanoseconds, double expected) =>
        Assert.True(Math.Abs(Near(plot, $"V({signal})", nanoseconds * 1e-9) - expected) < 0.05, $"V({signal}) at {nanoseconds} ns is {Near(plot, $"V({signal})", nanoseconds * 1e-9)}, not {expected}");

    /// <summary>When a signal goes through a voltage, in ns.</summary>
    private static List<double> Crossings(Plot plot, string signal, double level)
    {
        var (t, v) = (plot.Scale!, plot.Find($"V({signal})")!);
        return [.. Enumerable.Range(1, plot.PointCount - 1).Where(i => v[i - 1] < level != v[i] < level).Select(i => 1e9 * (t[i - 1] + ((t[i] - t[i - 1]) * (level - v[i - 1]) / (v[i] - v[i - 1]))))];
    }

    /// <summary>ngspice sees a voltage at the threshold at the end of a time step, so the steps add up in a chain.</summary>
    private static void Crosses(Plot plot, string signal, double level, params double[] nanoseconds)
    {
        var found = Crossings(plot, signal, level);
        Assert.True(found.Count == nanoseconds.Length && found.Zip(nanoseconds).All(p => Math.Abs(p.First - p.Second) < 0.8),
            $"V({signal}) goes through {level} V at {string.Join(", ", found.Select(f => f.ToString("0.0")))} ns, not {string.Join(", ", nanoseconds)}");
    }

    /// <summary>Each gate twice: after voltage sources and with a resistor on its output, and among logic parts only.</summary>
    [Fact]
    public async Task Gates_have_their_truth_tables_on_voltages_and_on_digital_nets()
    {
        Part("voltage", "V1", ["a", "0"], ("value", "PULSE(0 5 100n 1n 1n 199n 400n)"));
        Part("voltage", "V2", ["b", "0"], ("value", "PULSE(0 5 200n 1n 1n 399n 800n)"));
        Part("buffer", "A1", ["a", "da"]);
        Part("inverter", "A2", ["b", "nb"]);
        Part("inverter", "A3", ["nb", "db"]);
        foreach (var (i, (gate, _)) in Gates.Index())
        {
            Part(gate, $"A{10 + i}", ["a", "b", gate]);
            Part("resistor", $"R{i}", [gate, "0"], ("value", "10k"));
            Part(gate, $"A{20 + i}", ["da", "db", "d" + gate]);
            Part(gate, $"A{30 + i}", ["a", "0", "g" + gate]);
        }

        var plot = await RunAsync(For(500));

        foreach (var (t, a, b) in new[] { (90, false, false), (190, true, false), (290, true, true), (390, false, true) })
        {
            foreach (var (gate, output) in Gates)
            {
                Is(plot, gate, t, output(a, b) ? 5 : 0);
                Is(plot, "d" + gate, t, output(a, b) ? 5 : 0);
                Is(plot, "g" + gate, t, output(a, false) ? 5 : 0);
            }
        }
    }

    /// <summary>The bus d[1:0] through a block with the ports in[1:0] and out[1:0], and out on q[0:1], which is joined by place.</summary>
    [Fact]
    public async Task A_bus_goes_through_a_block()
    {
        Block("Pair", [("in[1:0]", PortDirection.Input), ("out[1:0]", PortDirection.Output)], () =>
        {
            Part("inverter", "A1", ["in[1]", "out[1]"]);
            Part("buffer", "A2", ["in[0]", "m"]);
            Part("buffer", "A3", ["m", "out[0]"]);
        });
        Part("voltage", "V1", ["d[1]", "0"], ("value", "0"));
        Part("voltage", "V2", ["d[0]", "0"], ("value", "PULSE(0 5 50n 1n 1n 1u 2u)"));
        Use("Pair", "X1", ["d[1:0]", "q[0:1]"]);
        Part("resistor", "R1", ["q[0]", "0"], ("value", "1k"));
        Part("resistor", "R2", ["q[1]", "0"], ("value", "1k"));

        var plot = await RunAsync(For(200));

        Is(plot, "q[0]", 40, 5);
        Is(plot, "q[1]", 40, 0);
        Is(plot, "q[0]", 190, 5);
        Is(plot, "q[1]", 190, 5);
        Assert.Equal(-5e-3, Near(plot, "Ix(X1:out[1])", 190e-9), 1e-4);
    }

    [Fact]
    public async Task The_delay_is_from_the_threshold_to_halfway_on_any_net()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "PULSE(0 5 100n 10n 10n 90n 1u)"));
        Part("inverter", "A1", ["in", "x"]);
        Part("inverter", "A2", ["x", "y"], ("delay", "20n"), ("edge", "8n"));
        Part("buffer", "A3", ["y", "z"], ("delay", "{td}"), ("edge", "{td}"));
        Part("resistor", "R1", ["z", "0"], ("value", "1k"));
        Part("buffer", "A4", ["in", "low"], ("supply", "3.3"), ("threshold", "1"));
        Part("resistor", "R2", ["low", "0"], ("value", "1k"));
        Part("buffer", "A5", ["in", "fast"], ("delay", "0"));
        Part("capacitor", "C1", ["fast", "0"], ("value", "1p"));
        Directive(".param td=30n");

        var plot = await RunAsync(For(400));

        // The input is halfway at 105 and 205 ns, and at 1 V at 102 and 208 ns.
        Crosses(plot, "x", 2.5, 115, 215);
        Crosses(plot, "y", 2.5, 135, 235);
        Crosses(plot, "z", 2.5, 165, 265);
        Crosses(plot, "z", 0.5, 153, 277);
        Crosses(plot, "low", 1.65, 112, 218);
        Is(plot, "low", 180, 3.3);

        // An edge cannot start before the input is at its threshold.
        Crosses(plot, "fast", 2.5, 107.5, 207.5);
    }

    [Fact]
    public async Task A_pulse_shorter_than_the_delay_does_not_get_through()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "PULSE(0 5 50n 0.1n 0.1n 5n 1u)"));
        Part("voltage", "V2", ["long", "0"], ("value", "PULSE(0 5 50n 0.1n 0.1n 15n 1u)"));
        Part("buffer", "A1", ["in", "out"]);
        Part("resistor", "R1", ["out", "0"], ("value", "1k"));
        Part("and", "A2", ["long", "long", "through"]);
        Part("resistor", "R2", ["through", "0"], ("value", "1k"));

        var plot = await RunAsync(For(150));

        Crosses(plot, "out", 1);
        Crosses(plot, "through", 2.5, 60, 75);
    }

    /// <summary>A counter, whose first output also drives a resistor, and flip-flops with preset and clear.</summary>
    [Fact]
    public async Task D_flip_flops_divide_a_clock_and_take_preset_and_clear()
    {
        Part("voltage", "V1", ["clk", "0"], ("value", "PULSE(0 5 100n 1n 1n 49n 100n)"));
        Part("dflipflop", "A1", ["n1", "clk", "", "", "q1", "n1"]);
        Part("dflipflop", "A2", ["n2", "n1", "", "", "q2", "n2"]);
        Part("resistor", "R1", ["q1", "0"], ("value", "1k"));
        Part("voltage", "V2", ["set", "0"], ("value", "PULSE(0 5 120n 1n 1n 29n 1u)"));
        Part("voltage", "V3", ["clear", "0"], ("value", "PULSE(0 5 230n 1n 1n 229n 1u)"));
        Part("dflipflop", "A3", ["0", "0", "set", "clear", "q3", ""]);
        Part("dflipflop", "A4", ["0", "clk", "set", "", "q4", ""]);
        Part("dflipflop", "A5", ["q1", "clk", "", "clear", "q5", "n5"]);
        Part("resistor", "R5", ["n5", "0"], ("value", "1k"));

        var plot = await RunAsync(For(750));

        Crosses(plot, "q1", 2.5, 110.5, 210.5, 310.5, 410.5, 510.5, 610.5, 710.5);
        Crosses(plot, "n1", 2.5, 110.5, 210.5, 310.5, 410.5, 510.5, 610.5, 710.5);
        Is(plot, "q1", 150, 5);
        Is(plot, "n1", 150, 0);
        Crosses(plot, "q2", 2.5, 220.5, 420.5, 620.5);
        Crosses(plot, "q3", 2.5, 130.5, 240.5);
        Crosses(plot, "q4", 2.5, 130.5, 210.5);
        Crosses(plot, "q5", 2.5, 210.5, 240.5, 610.5, 710.5);
        Crosses(plot, "n5", 2.5, 210.5, 240.5, 610.5, 710.5);
    }

    [Fact]
    public async Task Preset_and_clear_together_change_nothing()
    {
        Part("voltage", "V1", ["set", "0"], ("value", "PULSE(0 5 100n 1n 1n 199n 1u)"));
        Part("voltage", "V2", ["clear", "0"], ("value", "PULSE(0 5 200n 1n 1n 199n 1u)"));
        Part("dflipflop", "A1", ["0", "0", "set", "clear", "q", ""]);

        var plot = await RunAsync(For(500));

        Crosses(plot, "q", 2.5, 110.5, 310.5);
    }

    [Fact]
    public async Task An_SR_flip_flop_keeps_its_state_and_reset_wins()
    {
        Part("voltage", "V1", ["s", "0"], ("value", "PWL(0 0 50n 0 51n 5 70n 5 71n 0 200n 0 201n 5 300n 5 301n 0)"));
        Part("voltage", "V2", ["r", "0"], ("value", "PWL(0 0 120n 0 121n 5 140n 5 141n 0 230n 0 231n 5 260n 5 261n 0)"));
        Part("srflipflop", "A1", ["s", "r", "q", "qn"]);
        Part("buffer", "A2", ["s", "ds"]);
        Part("buffer", "A3", ["r", "dr"]);
        Part("srflipflop", "A4", ["ds", "dr", "dq", ""]);

        var plot = await RunAsync(For(400));

        Crosses(plot, "q", 2.5, 60.5, 130.5, 210.5, 240.5, 270.5);
        Crosses(plot, "qn", 2.5, 60.5, 130.5, 210.5, 240.5, 270.5);
        Is(plot, "qn", 30, 5);
        Crosses(plot, "dq", 2.5, 70.5, 140.5, 220.5, 250.5, 280.5);
    }

    /// <summary>A triangle, and the oscillator that a Schmitt trigger and an inverter make with a resistor and a capacitor.</summary>
    [Fact]
    public async Task A_Schmitt_trigger_has_two_thresholds_and_oscillates_with_an_inverter()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "PWL(0 0 500n 5 1u 0)"));
        Part("schmitt", "A1", ["in", "out"], ("lower", "1"), ("upper", "{top}"));
        Part("schmitt", "A2", ["in", "thirds"]);
        Part("resistor", "R1", ["thirds", "0"], ("value", "1k"));
        Part("schmitt", "A3", ["ramp", "switched"]);
        Part("inverter", "A4", ["switched", "drive"]);
        Part("resistor", "R2", ["drive", "ramp"], ("value", "1k"));
        Part("capacitor", "C1", ["ramp", "0"], ("value", "1n"));
        Directive(".param top=4");

        // ngspice needs a place to start, since the oscillator has no state to rest in.
        Directive(".ic V(ramp)=0");

        var plot = await RunAsync(new Tran(new Time(6e-6)) { MaxStep = new Time(0.5e-9) });

        Crosses(plot, "out", 2.5, 410, 910);
        Crosses(plot, "thirds", 2.5, 343.3, 843.3);

        // From one third to two thirds of the supply takes RC ln 2, and after the threshold it goes on for the delays of the two parts.
        var edges = Crossings(plot, "drive", 2.5);
        var overshoot = (10.0 / 3) + ((5 - (10.0 / 3)) * (1 - Math.Exp(-0.020)));
        var half = (1000 * Math.Log(overshoot / (5.0 / 3))) + 20;
        Assert.Equal(half, (edges[^1] - edges[1]) / (edges.Count - 2), 2.0);
    }

    /// <summary>The block's output is a digital net on the sheet, and its input is one in one use only.</summary>
    [Fact]
    public async Task Logic_in_a_block_takes_its_parameters_and_meets_logic_outside()
    {
        Block("Delay", [("in", PortDirection.Input), ("out", PortDirection.Output)], () =>
        {
            Part("inverter", "A1", ["in", "x"], ("delay", "{T}"));
            Part("inverter", "A2", ["x", "out"], ("delay", "{T}"));
            Directive(".param T=10n");
        });
        Block("Levels", [("in", PortDirection.Input), ("out", PortDirection.Output)], () =>
        {
            Part("buffer", "A1", ["in", "out"], ("supply", "{V}"));
            Directive(".param V=5");
        });
        Part("voltage", "V1", ["a", "0"], ("value", "PULSE(0 5 100n 1n 1n 199n 1u)"));
        Use("Delay", "X1", ["a", "b"], ("T", "20n"));
        Use("Delay", "X2", ["b", "c"]);
        Use("Levels", "X3", ["c", "d"], ("V", "3"));
        Part("inverter", "A1", ["d", "e"], ("supply", "3"));

        var plot = await RunAsync(For(500));

        Crosses(plot, "b", 2.5, 140.5, 340.5);
        Crosses(plot, "c", 2.5, 160.5, 360.5);

        // The voltage of "c" is at the threshold of 1.5 V before it is halfway when it rises, and after that when it falls.
        Crosses(plot, "d", 1.5, 169.5, 371.5);
        Is(plot, "d", 250, 3);
        Crosses(plot, "e", 1.5, 179.5, 381.5);
    }

    /// <summary>Parts of 1.8 V do not reach the threshold of one of 5 V, and a net nothing drives is low.</summary>
    [Fact]
    public async Task Levels_that_do_not_fit_and_loose_inputs_are_low()
    {
        Part("voltage", "V1", ["a", "0"], ("value", "PULSE(0 5 100n 1n 1n 199n 1u)"));
        Part("buffer", "A1", ["a", "small"], ("supply", "1.8"));
        Part("buffer", "A2", ["small", "never"]);
        Part("buffer", "A3", ["small", "adapted"], ("threshold", "0.9"));
        Part("inverter", "A4", ["loose", "high"]);
        Part("or", "A5", ["loose", "a", "or"]);

        var plot = await RunAsync(For(300));

        foreach (var t in new[] { 50, 250 })
        {
            Is(plot, "never", t, 0);
            Is(plot, "high", t, 5);
            Is(plot, "loose", t, 0);
            Is(plot, "adapted", t, t > 100 ? 5 : 0);
            Is(plot, "or", t, t > 100 ? 5 : 0);
        }
    }

    [Fact]
    public async Task Logic_has_an_operating_point_and_a_sweep()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "{v}"));
        Part("inverter", "A1", ["in", "x"]);
        Part("inverter", "A2", ["x", "out"]);
        Part("resistor", "R1", ["out", "0"], ("value", "1k"));
        Directive(".param v=0");

        var plot = await RunAsync(new OperatingPoint(), ParameterSweep.List(SweepTargetKind.Parameter, "v", [0, 4]));

        Assert.Equal([0, 5], Enumerable.Range(0, 2).Select(i => Math.Round(plot.Find("V(out)")![i], 3)));
        Assert.Equal([5, 0], Enumerable.Range(0, 2).Select(i => Math.Round(plot.Find("V(x)")![i], 3)));
    }
}

[Trait("Requires", "ltspice")]
public sealed class LogicPartsInLTspiceTests() : LogicPartRunTests(new LTspiceBackend());

[Trait("Requires", "ngspice")]
public sealed class LogicPartsInNgspiceTests() : LogicPartRunTests(new NgspiceBackend());
