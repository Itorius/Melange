using System.Numerics;
using Melange.Analysis;
using Melange.Application;
using Melange.Core;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library.Basic;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Results;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>Runs the function blocks in the installed simulators and compares them with what they calculate.</summary>
public abstract class FunctionBlockRunTests(ISimulatorBackend backend) : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-blocks", Guid.NewGuid().ToString("N"));
    private List<SheetObject> _objects = [];
    private Sheet? _inner;
    private Dataset? _data;
    private int _x;

    public void Dispose()
    {
        _data?.Dispose();
        for (var tries = 1; Directory.Exists(_folder); tries++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (Exception e) when (tries < 40 && e is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50);
            }
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>A part with a net at each pin, in the order of its pins; "0" is ground.</summary>
    protected void Part(string kind, string name, string[] nets, params (string, string)[] properties)
    {
        _x += 320;
        _objects.Add(New(ComponentRef.Parse("melange-basic:" + kind), name, _x, 0, properties));
        foreach (var (pin, net) in BasicLibrary.Find(kind)!.Pins.Zip(nets))
        {
            Net(net, _x + pin.Position.X, pin.Position.Y);
        }
    }

    private static ComponentInstance New(ComponentRef kind, string name, int x, int y, params (string, string)[] properties) =>
        new(ObjectId.NewId(), kind, name, new(x, y)) { Properties = PropertyBag.Create(properties) };

    private void Net(string net, int x, int y) =>
        _objects.Add(net == "0" ? New(ComponentRef.Parse("melange-basic:ground"), $"G{_objects.Count}", x, y) : new NetLabel(ObjectId.NewId(), new(x, y), net));

    protected void Directive(string text) => _objects.Add(new Directive(ObjectId.NewId(), new(0, 500), text));

    protected async Task<Plot> RunAsync(SimulationAnalysis analysis, params ParameterSweep[] sweeps)
    {
        var installation = (await backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, $"{backend.DisplayName} is not installed.");
        var schematic = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With(_objects));
        schematic = _inner is null ? schematic : schematic.AddSheet(_inner);
        var session = DocumentSession.New(new Project("test") { Schematic = schematic, Profiles = [new SimulationProfile("p", analysis) { Sweeps = [.. sweeps] }] });
        session.Save(Path.Combine(_folder, "test.mproj"));
        var result = await new SimulationService(new NetlistService(LibraryCatalog.CreateBasic()))
            .RunAsync(session, "p", backend, installation!, new SimulationRunOptions(TimeSpan.FromMinutes(1)), cancellationToken: TestContext.Current.CancellationToken);
        _data = result.Dataset;
        Assert.True(result.Outcome.Succeeded, $"{result.Outcome.Message}\n{result.Netlist.Artifact.Text}");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code != NetlistCodes.UnconnectedPin);
        var plot = _data!.Plots[0];

        // Only the user's signals: none of what stands for a block, and no current of one.
        Assert.DoesNotContain(plot.Vectors, v => v.Name.Contains("melange", StringComparison.OrdinalIgnoreCase) || v.Name.StartsWith("I(A", StringComparison.OrdinalIgnoreCase));
        return plot;
    }

    protected static double Near(Plot plot, string signal, double x)
    {
        var scale = plot.Scale!;
        var i = Enumerable.Range(1, plot.PointCount - 1).First(p => scale[p] >= x || p == plot.PointCount - 1);
        var v = plot.Find(signal)!;
        return v[i - 1] + ((v[i] - v[i - 1]) * (x - scale[i - 1]) / (scale[i] - scale[i - 1]));
    }

    [Fact]
    public async Task Blocks_calculate_at_the_operating_point()
    {
        Part("voltage", "V1", ["a", "0"], ("value", "3"));
        Part("voltage", "V2", ["b", "0"], ("value", "-2"));
        Part("gain", "A1", ["a", "gain"], ("gain", "{k}"), ("in_offset", "1"), ("out_offset", "-0.5"));
        Part("sum", "A2", ["a", "b", "diff"], ("gain2", "-1"));
        Part("sum3", "A3", ["a", "b", "0", "sum"], ("gain1", "2"), ("gain2", "{k}"), ("gain3", "7"));
        Part("multiplier", "A4", ["a", "b", "product"], ("gain", "0.5"));
        Part("divider", "A5", ["a", "b", "quotient"]);
        Part("limiter", "A6", ["a", "high"]);
        Part("limiter", "A7", ["b", "low"], ("min", "-1.5"));
        Part("integrator", "A8", ["a", "integral"], ("ic", "0.25"));
        Part("differentiator", "A9", ["a", "slope"]);
        Part("transfer", "A10", ["a", "filtered"], ("gain", "{k}"), ("num", "1m 4"), ("den", "{1m * 1m} 1m 2"));
        Part("table", "A11", ["a", "above"], ("x", "-1 0 2"), ("y", "5 0 8"));
        Part("table", "A12", ["b", "below"], ("x", "-1 0 2"), ("y", "5 0 8"));
        Directive(".param k=2");

        var plot = await RunAsync(new OperatingPoint());

        foreach (var (signal, expected) in new[]
        {
            ("gain", 7.5), ("diff", 5), ("sum", 2), ("product", -3), ("quotient", -1.5), ("high", 1), ("low", -1.5), ("integral", 0.25),
            ("slope", 0), ("filtered", 12), ("above", 8), ("below", 5),
        })
        {
            Assert.True(Math.Abs(plot.Find($"V({signal})")![0] - expected) < 1e-4, $"V({signal}) is {plot.Find($"V({signal})")![0]}, not {expected}");
        }
    }

    [Fact]
    public async Task Blocks_have_the_frequency_responses_of_their_formulas()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "0.5"), ("ac", "1"));
        Part("integrator", "A1", ["in", "integral"], ("gain", "1k"));
        Part("differentiator", "A2", ["in", "slope"], ("gain", "1m"));
        Part("transfer", "A3", ["in", "second"], ("gain", "2"), ("num", "1m 1"), ("den", "1u 0.5m 1"));
        Part("transfer", "A4", ["in", "named"], ("num", "1"), ("den", "{1/(w*w)} {2*z/w} 1"));
        Part("transfer", "A5", ["in", "third"], ("num", "1 0 0 0"), ("den", "1 2k 2Meg 1G"));
        Part("table", "A6", ["in", "curve"], ("x", "0 1 2"), ("y", "0 3 4"));
        Directive(".param w=1k z=0.25");

        var plot = await RunAsync(new Ac(AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e5)));

        for (var p = 0; p < plot.PointCount; p++)
        {
            var s = new Complex(0, 2 * Math.PI * plot.Scale![p]);
            Is("integral", 1000 / s);
            Is("slope", s / 1000);
            Is("second", 2 * ((1e-3 * s) + 1) / ((1e-6 * s * s) + (0.5e-3 * s) + 1));
            Is("named", 1 / ((1e-6 * s * s) + (0.5e-3 * s) + 1));
            Is("third", s * s * s / ((s * s * s) + (2e3 * s * s) + (2e6 * s) + 1e9));
            Is("curve", 3);

            void Is(string signal, Complex expected) =>
                Assert.True(Complex.Abs(plot.Find($"V({signal})")!.GetComplex(p) - expected) <= 1e-4 * Complex.Abs(expected), $"V({signal}) at {plot.Scale[p]} Hz is {plot.Find($"V({signal})")!.GetComplex(p)}, not {expected}");
        }
    }

    [Fact]
    public async Task A_coefficient_may_be_a_parameter_that_is_0_in_one_step()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "0"), ("ac", "1"));
        Part("transfer", "A1", ["in", "out"], ("den", "1m {a}"));
        Part("transfer", "A2", ["in", "second"], ("den", "{b} 1m {a}"));
        Directive(".param a=1 b=1u");

        var plot = await RunAsync(new Ac(AcSweepType.Decade, 5, new Frequency(1), new Frequency(1e4)), new ParameterSweep(SweepTargetKind.Parameter, "a", SweepSpacing.List) { Values = [0, 1, 100] });

        Assert.Equal(3, plot.Steps.Count);
        foreach (var step in plot.Steps)
        {
            for (var p = step.Start; p < step.Start + step.Count; p++)
            {
                var (s, a) = (new Complex(0, 2 * Math.PI * plot.Scale![p]), step.Parameters["a"]);
                Is("out", 1 / ((1e-3 * s) + a));
                Is("second", 1 / ((1e-6 * s * s) + (1e-3 * s) + a));

                void Is(string signal, Complex expected) =>
                    Assert.True(Complex.Abs(plot.Find($"V({signal})")!.GetComplex(p) - expected) <= 1e-4 * Complex.Abs(expected), $"V({signal}) at {plot.Scale[p]} Hz with a={a} is {plot.Find($"V({signal})")!.GetComplex(p)}, not {expected}");
            }
        }
    }

    [Fact]
    public async Task Blocks_follow_a_step_in_time()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "PULSE(0 1 1m 1u 1u 1 2)"));
        Part("integrator", "A1", ["in", "integral"], ("gain", "1k"), ("ic", "-1"));
        Part("transfer", "A2", ["in", "lag"]);
        Part("transfer", "A3", ["in", "ringing"], ("den", "1u 0.4m 1"));
        Part("transfer", "A4", ["in", "integrating"], ("num", "1k"), ("den", "1 0"));

        var plot = await RunAsync(new Tran(new Time(6e-3)) { MaxStep = new Time(5e-6) });

        foreach (var t in new[] { 0.5e-3, 1.5e-3, 2e-3, 4e-3, 5.9e-3 })
        {
            var since = Math.Max(0, t - 1.0005e-3);
            var wave = 1000 * Math.Sqrt(1 - 0.04);
            Is("integral", -1 + (1000 * since));
            Is("lag", 1 - Math.Exp(-since / 1e-3));
            Is("ringing", 1 - (Math.Exp(-200 * since) * (Math.Cos(wave * since) + (200 / wave * Math.Sin(wave * since)))));
            Is("integrating", 1000 * since);

            void Is(string signal, double expected) =>
                Assert.True(Math.Abs(Near(plot, $"V({signal})", t) - expected) < 5e-3, $"V({signal}) at {t} s is {Near(plot, $"V({signal})", t)}, not {expected}");
        }
    }

    /// <summary>The criterion of issue 232: integrator and lag with a loop gain of 2000/(s(1 + 0.5m s)).</summary>
    [Fact]
    public async Task A_control_loop_has_the_calculated_loop_gain_and_closed_loop()
    {
        Part("voltage", "V1", ["ref", "0"], ("value", "1"), ("ac", "1"));
        Part("sum", "A1", ["ref", "out", "error"], ("gain2", "-1"));
        Part("gain", "A2", ["error", "scaled"], ("gain", "{k}"));
        Part("transfer", "A3", ["scaled", "drive"], ("num", "1k"), ("den", "1 0"));
        Part("limiter", "A4", ["drive", "limited"], ("min", "-10"), ("max", "10"));
        Part("transfer", "A5", ["limited", "out"], ("den", "0.5m 1"));
        Directive(".param k=2");

        var plot = await RunAsync(new Ac(AcSweepType.Decade, 20, new Frequency(1), new Frequency(1e5)));

        for (var p = 0; p < plot.PointCount; p++)
        {
            var s = new Complex(0, 2 * Math.PI * plot.Scale![p]);
            var gain = 2000 / (s * ((0.5e-3 * s) + 1));
            var (found, closed) = (plot.Find("V(out)")!.GetComplex(p) / plot.Find("V(error)")!.GetComplex(p), plot.Find("V(out)")!.GetComplex(p));
            Assert.True(Complex.Abs(found - gain) <= 1e-3 * Complex.Abs(gain), $"The loop gain at {plot.Scale[p]} Hz is {found}, not {gain}");
            Assert.True(Complex.Abs(closed - (gain / (1 + gain))) <= 1e-3 * Complex.Abs(closed), $"The closed loop at {plot.Scale[p]} Hz is {closed}");
        }
    }

    [Fact]
    public async Task A_block_on_a_sheet_used_as_a_block_takes_its_parameters()
    {
        var outer = _objects;
        _objects = [];
        Part("transfer", "A1", ["in", "x"], ("num", "{K}"), ("den", "{1/W} 1"));
        Part("gain", "A2", ["x", "out"], ("gain", "{K}"));
        _objects.Add(new Port(ObjectId.NewId(), new(0, 1000), "in", PortDirection.Input));
        _objects.Add(new Port(ObjectId.NewId(), new(0, 1100), "out", PortDirection.Output));
        _objects.Add(new Directive(ObjectId.NewId(), new(0, 500), ".param K=1 W=1k"));
        _inner = new Sheet(ObjectId.NewId(), "Inner").With(_objects);
        _objects = outer;
        Part("voltage", "V1", ["in", "0"], ("value", "1"), ("ac", "1"));
        _objects.Add(New(ComponentRef.ForSheet(_inner.Id), "X1", 2000, 2000, ("K", "{k0}")));
        foreach (var pin in Melange.Schematic.Hierarchy.BlockPins.Of(_inner))
        {
            Net(pin.Name, 2000 + pin.Position.X, 2000 + pin.Position.Y);
        }

        Directive(".param k0=1");

        var plot = await RunAsync(new Ac(AcSweepType.Decade, 1, new Frequency(1000 / (2 * Math.PI)), new Frequency(2000)), ParameterSweep.List(SweepTargetKind.Parameter, "k0", [1, 3]));

        Assert.Equal(2, plot.Steps.Count);
        Assert.Equal(1 / Math.Sqrt(2), Complex.Abs(plot.Find("V(out)")!.GetComplex(plot.Steps[0].Start)), 1e-3);
        Assert.Equal(9 / Math.Sqrt(2), Complex.Abs(plot.Find("V(out)")!.GetComplex(plot.Steps[1].Start)), 1e-3);
    }

    [Fact]
    public async Task Blocks_make_no_noise()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "0"));
        Part("resistor", "R1", ["in", "a"], ("value", "1k"));
        Part("gain", "A1", ["a", "c"], ("gain", "10"));
        Part("resistor", "R2", ["c", "d"], ("value", "1"));
        Part("limiter", "A3", ["d", "b"]);
        Part("transfer", "A2", ["b", "out"], ("num", "1k"), ("den", "1 0"));

        var plot = await RunAsync(new Noise("V(out)", "V1", AcSweepType.Decade, 2, new Frequency(1), new Frequency(1e3)));

        for (var p = 0; p < plot.PointCount; p++)
        {
            var expected = Math.Sqrt(4 * 1.380649e-23 * 300.15 * 1000) * 1e4 / (2 * Math.PI * plot.Scale![p]);
            Assert.Equal(1, plot.Find("V(onoise)")![p] / expected, 1e-3);
        }
    }
}

[Trait("Requires", "ltspice")]
public sealed class FunctionBlocksInLTspiceTests() : FunctionBlockRunTests(new LTspiceBackend());

[Trait("Requires", "ngspice")]
public sealed class FunctionBlocksInNgspiceTests() : FunctionBlockRunTests(new NgspiceBackend())
{
    /// <summary>A triangle from -2 V to 2 V and back.</summary>
    [Fact]
    public async Task Hysteresis_slew_rate_and_limits_work_as_described()
    {
        Part("voltage", "V1", ["in", "0"], ("value", "PWL(0 -2 4m 2 8m -2)"));
        Part("hysteresis", "A1", ["in", "switched"], ("lower", "-1"), ("upper", "{top}"), ("min", "1"), ("max", "5"));
        Part("slewrate", "A2", ["switched", "slow"], ("rise", "8k"), ("fall", "4k"));
        Part("voltage", "V2", ["one", "0"], ("value", "1"));
        Part("integrator", "A3", ["in", "held"], ("gain", "1k"), ("min", "-0.5"), ("max", "0.5"));
        Part("resistor", "R1", ["one", "0"], ("value", "1k"));
        Directive(".param top=1");

        var plot = await RunAsync(new Tran(new Time(8e-3)) { MaxStep = new Time(5e-6) });

        // Up through 1 V at 3 ms, and down through -1 V at 7 ms.
        foreach (var (signal, t, expected) in new[]
        {
            ("switched", 2.9e-3, 1.0), ("switched", 3.1e-3, 5), ("switched", 5.5e-3, 5), ("switched", 6.9e-3, 5), ("switched", 7.1e-3, 1),
            ("slow", 2.9e-3, 1), ("slow", 3.25e-3, 3), ("slow", 4e-3, 5), ("slow", 7.5e-3, 3),
            ("held", 1.5e-3, -0.5), ("held", 3e-3, 0), ("held", 5e-3, 0.5), ("held", 7e-3, 0),
        })
        {
            Assert.True(Math.Abs(Near(plot, $"V({signal})", t) - expected) < 0.15, $"V({signal}) at {t} s is {Near(plot, $"V({signal})", t)}, not {expected}");
        }
    }
}
