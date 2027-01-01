using System.Globalization;
using System.Numerics;
using Melange.Analysis;
using Melange.Application;
using Melange.Core;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Results;
using Melange.Results.Measurements;
using Melange.Schematic;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>Runs the installed ngspice and compares with circuit theory. Skipped where ngspice is not installed.</summary>
[Trait("Requires", "ngspice")]
public sealed class NgspiceRunTests : IDisposable
{
    private const double Boltzmann = 1.380649e-23;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-integration", Guid.NewGuid().ToString("N"));
    private readonly NgspiceBackend _backend = new();
    private readonly List<SheetObject> _objects = [];
    private readonly List<Sheet> _blocks = [];
    private readonly List<InductorCoupling> _couplings = [];
    private int _x;

    public void Dispose()
    {
        // On Windows something may have the files of a stopped run open for a moment longer, as in NgspiceFiles.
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
    }

    private static ComponentInstance NewPart(ComponentRef kind, string name, int x, int y, params (string, string)[] properties) =>
        new(ObjectId.NewId(), kind, name, new(x, y)) { Properties = PropertyBag.Create(properties) };

    /// <summary>A two-pin part between two nets; "0" is ground.</summary>
    private ComponentInstance Part(string kind, string name, string from, string to, params (string, string)[] properties)
    {
        var part = NewPart(ComponentRef.Parse("melange-basic:" + kind), name, _x += 200, 0, properties);
        _objects.Add(part);
        Net(from, _x, 0);
        Net(to, _x, 64);
        return part;
    }

    private void Net(string net, int x, int y) =>
        _objects.Add(net == "0" ? NewPart(ComponentRef.Parse("melange-basic:ground"), $"G{_objects.Count}", x, y) : new NetLabel(ObjectId.NewId(), new(x, y), net));

    private void Directive(string text) => _objects.Add(new Directive(ObjectId.NewId(), new(0, 500), text));

    private DocumentSession Session(SimulationProfile profile)
    {
        var top = new Sheet(ObjectId.NewId(), "Main") { Couplings = [.. _couplings] }.With(_objects);
        var session = DocumentSession.New(new Project("test") { Schematic = _blocks.Aggregate(SchematicDocument.Empty.AddSheet(top), (d, b) => d.AddSheet(b)), Profiles = [profile] });
        session.Save(Path.Combine(_folder, "test.mproj"));
        return session;
    }

    private async Task<SimulatorInstallation> InstallationAsync()
    {
        var installation = (await _backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "ngspice is not installed.");
        Assert.NotNull(installation!.Version);
        return installation;
    }

    private async Task<RunResult> RunAsync(SimulationAnalysis analysis, TimeSpan? timeout = null, params Measurement[] measurements)
    {
        return await RunAsync(new SimulationProfile("p", analysis) { Measurements = [.. measurements] }, timeout);
    }

    private async Task<RunResult> RunAsync(SimulationProfile profile, TimeSpan? timeout = null, Func<SimulationEvent, ValueTask>? onEvent = null, CancellationToken? cancellationToken = null, bool isLive = false)
    {
        var installation = await InstallationAsync();
        return await new SimulationService(new NetlistService(LibraryCatalog.CreateBasic()))
            .RunAsync(Session(profile), "p", _backend, installation, new SimulationRunOptions(timeout ?? TimeSpan.FromMinutes(1)) { LiveResults = isLive }, onEvent, cancellationToken ?? TestContext.Current.CancellationToken);
    }

    private async Task<Dataset> ResultsAsync(SimulationAnalysis analysis, params Measurement[] measurements)
    {
        return Results(await RunAsync(analysis, measurements: measurements));
    }

    private static Dataset Results(RunResult result)
    {
        Assert.True(result.Outcome.Succeeded, $"{result.Outcome.Message}\n{result.Netlist.Artifact.Text}");
        Assert.Empty(result.Diagnostics);
        return result.Dataset!;
    }

    [Fact]
    public async Task Capacitor_charges_through_a_resistor()
    {
        Part("voltage", "V1", "in", "0", ("value", "PULSE(0 1 0 1n 1n 5m 10m)"));
        Part("resistor", "R1", "in", "Out", ("value", "1k"));
        Part("capacitor", "C1", "Out", "0", ("value", "1u"));

        using var data = await ResultsAsync(new Tran(new Time(5e-3)), new ValueWhenMeasurement("half", "V(Out)", new Crossing("V(Out)", 0.5, CrossingEdge.Rise)));

        var plot = data.Plots[0];
        var (v, i) = (plot.Find("V(out)")!, plot.Find("I(C1)")!);
        Assert.True(plot.PointCount > 500);
        for (var p = 0; p < plot.PointCount; p++)
        {
            var expected = 1 - Math.Exp(-plot.Scale![p] / 1e-3);
            Assert.Equal(expected, v[p], 1e-3);
            if (plot.Scale[p] > 1e-8)
            {
                Assert.Equal((1 - expected) / 1e3, i[p], 1e-6);
            }
        }

        Assert.Equal(1e-3 * Math.Log(2), Assert.Single(data.Measurements).At!.Value, 1e-6);
    }

    [Fact]
    public async Task Resonance_of_an_inductor_with_its_resistance()
    {
        Part("voltage", "V1", "in", "0", ("value", "0"), ("ac", "1"));
        Part("inductor", "L1", "in", "out", ("value", "1m"), ("rser", "10"));
        Part("capacitor", "C1", "out", "0", ("value", "1u"));

        using var data = await ResultsAsync(new Ac(AcSweepType.Decade, 20, new Frequency(100), new Frequency(1e5)));

        var plot = data.Plots[0];
        for (var p = 0; p < plot.PointCount; p++)
        {
            var s = new Complex(0, 2 * Math.PI * plot.Scale![p]);
            var current = 1 / (10 + (s * 1e-3) + (1 / (s * 1e-6)));
            Assert.True((current - plot.Find("I(L1)")!.GetComplex(p)).Magnitude < 1e-6 * current.Magnitude);
            Assert.True((current - plot.Find("I(C1)")!.GetComplex(p)).Magnitude < 1e-6 * current.Magnitude);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Parasitics_change_the_impedance(bool isSaved)
    {
        Part("voltage", "V1", "in", "0", ("value", "0"), ("ac", "1"));
        Part("resistor", "R1", "in", "0", ("value", "100"), ("lser", "50n"), ("cpar", "20p"));
        Part("capacitor", "C1", "in", "0", ("value", "10n"), ("rser", "0.5"), ("lser", "2n"), ("rpar", "10k"), ("cpar", "5p"));
        Part("inductor", "L1", "in", "0", ("value", "1u"), ("rser", "0.2"), ("rpar", "5k"), ("cpar", "10p"));
        if (isSaved)
        {
            Directive(".save I(R1) I(C1) I(L1)");
        }

        using var data = await ResultsAsync(new Ac(AcSweepType.Decade, 10, new Frequency(1e3), new Frequency(1e9)));

        var plot = data.Plots[0];
        Assert.DoesNotContain(plot.Vectors, v => v.Name.Contains("melange", StringComparison.OrdinalIgnoreCase));
        for (var p = 0; p < plot.PointCount; p++)
        {
            var s = new Complex(0, 2 * Math.PI * plot.Scale![p]);
            Check("I(R1)", 1 / (100 + (s * 50e-9)));
            Check("I(C1)", (1 / (0.5 + (s * 2e-9) + (1 / (s * 10e-9)))) + 1e-4 + (s * 5e-12));
            Check("I(L1)", (1 / (0.2 + (s * 1e-6))) + 2e-4 + (s * 10e-12));

            void Check(string name, Complex expected) =>
                Assert.True((expected - plot.Find(name)!.GetComplex(p)).Magnitude < 1e-5 * expected.Magnitude, $"{name} at {plot.Scale![p]}: {plot.Find(name)!.GetComplex(p)}, not {expected}");
        }
    }

    [Fact]
    public async Task Coupled_inductors_can_have_parasitics()
    {
        Part("voltage", "V1", "in", "0", ("value", "0"), ("ac", "1"));
        var first = Part("inductor", "L1", "in", "0", ("value", "1m"), ("rser", "1"), ("cpar", "1n"));
        var second = Part("inductor", "L2", "out", "0", ("value", "4m"), ("rser", "2"), ("rpar", "1k"));
        Part("resistor", "R1", "out", "0", ("value", "1k"));
        _couplings.Add(new InductorCoupling(ObjectId.NewId(), "K1", [first.Id, second.Id], "0.9"));

        using var data = await ResultsAsync(new Ac(AcSweepType.Decade, 5, new Frequency(100), new Frequency(1e6)));

        var plot = data.Plots[0];
        for (var p = 0; p < plot.PointCount; p++)
        {
            // 1 kΩ and the parallel resistance of L2 load it; the output is in phase with the input, so the dots are at the first pins.
            var s = new Complex(0, 2 * Math.PI * plot.Scale![p]);
            var (z1, z2, m) = (1 + (s * 1e-3), 502 + (s * 4e-3), s * 0.9 * 2e-3);
            var expected = 500 * m / ((z1 * z2) - (m * m));
            Assert.True((expected - plot.Find("V(out)")!.GetComplex(p)).Magnitude < 1e-5 * expected.Magnitude);
        }
    }

    [Fact]
    public async Task An_initial_voltage_reaches_a_capacitor_through_its_parasitics()
    {
        Part("capacitor", "C1", "out", "0", ("value", "1u"), ("rser", "1"), ("lser", "1n"));
        Part("resistor", "R1", "out", "0", ("value", "999"));
        Directive(".ic V(out)=5");

        using var data = await ResultsAsync(new Tran(new Time(1e-3)) { UseInitialConditions = true });

        var plot = data.Plots[0];
        Assert.Equal(5 * 0.999 * Math.Exp(-1), plot.Find("V(out)")![plot.PointCount - 1], 1e-2);
    }

    [Fact]
    public async Task Parasitic_resistances_make_no_noise()
    {
        Part("voltage", "V1", "in", "0", ("value", "0"), ("ac", "1"));
        Part("resistor", "R1", "in", "out", ("value", "1k"), ("lser", "1n"));
        Part("capacitor", "C1", "out", "0", ("value", "1p"), ("rpar", "1k"), ("rser", "10"));

        using var data = await ResultsAsync(new Noise("V(out)", "V1", AcSweepType.Decade, 1, new Frequency(10), new Frequency(1000)));

        var plot = data.Plots[0];
        Assert.DoesNotContain(plot.Vectors, v => v.Name.Contains("melange", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Math.Sqrt(4 * Boltzmann * 300.15 * 1e3) / 2, plot.Find("V(onoise)")![0], 1e-11);
    }

    [Fact]
    public async Task Coupled_inductors_are_a_transformer()
    {
        // An open secondary has k√(L2/L1) times the voltage of the primary, the dotted ends alike; the last winding is upside down.
        Part("voltage", "V1", "in", "0", ("value", "0"), ("ac", "1"));
        Part("resistor", "R1", "in", "p", ("value", "1u"));
        var primary = Part("inductor", "L1", "p", "0", ("value", "1m"));
        var second = Part("inductor", "Second", "s", "0", ("value", "4m"));
        var third = Part("inductor", "L3", "0", "t", ("value", "9m"));
        Part("resistor", "R2", "s", "0", ("value", "1g"));
        Part("resistor", "R3", "t", "0", ("value", "1g"));
        _couplings.Add(new InductorCoupling(ObjectId.NewId(), "K1", [primary.Id, second.Id, third.Id], "0.5"));

        using var data = await ResultsAsync(new Ac(AcSweepType.Linear, 2, new Frequency(1e4), new Frequency(2e4)));

        Assert.Equal(1.0, data.Plots[0].Find("V(s)")!.GetComplex(0).Real, 1e-4);
        Assert.Equal(-1.5, data.Plots[0].Find("V(t)")!.GetComplex(0).Real, 1e-4);
    }

    [Fact]
    public async Task Currents_flow_into_the_first_pin()
    {
        Part("current", "I1", "0", "a", ("value", "1m"));
        Part("resistor", "R1", "a", "b", ("value", "1k"));
        Part("resistor", "R2", "0", "b", ("value", "1k"));
        Part("diode", "D1", "c", "0");
        Part("voltage", "V1", "c", "0", ("value", "0.6"));

        using var data = await ResultsAsync(new OperatingPoint(), new ValueAtMeasurement("drop", "V(a,b)"));

        double Value(string name) => data.Plots[0].Find(name)![0];
        Assert.Equal(1e-3, Value("I(I1)"), 1e-9);
        Assert.Equal(1e-3, Value("I(R1)"), 1e-9);
        Assert.Equal(-1e-3, Value("I(R2)"), 1e-9);
        Assert.Equal(-Value("I(V1)"), Value("I(D1)"), 1e-9);
        Assert.InRange(Value("I(D1)"), 1e-5, 1e-3);
        Assert.Equal(1, Assert.Single(data.Measurements).Value!.Value, 1e-6);
    }

    [Fact]
    public async Task Noise_of_a_divider_is_that_of_its_resistors()
    {
        Part("voltage", "V1", "in", "0", ("value", "1"));
        Part("resistor", "R1", "in", "out", ("value", "1k"));
        Part("resistor", "R2", "out", "0", ("value", "1k"));

        using var data = await ResultsAsync(
            new Noise("V(out)", "V1", AcSweepType.Decade, 10, new Frequency(10), new Frequency(10010)),
            new RangeMeasurement("total", RangeStatistic.Integral, "V(onoise)"), new RangeMeasurement("part", RangeStatistic.Integral, "V(R1)"));

        // 500 ohms at 27 degrees C.
        var density = Math.Sqrt(4 * Boltzmann * 300.15 * 500);
        Assert.Equal(density, data.Plots[0].Find("V(onoise)")![0], density * 1e-3);
        Assert.Equal(2 * density, data.Plots[0].Find("V(inoise)")![0], density * 1e-3);
        Assert.Equal(density * 100, data.Measurements[0].Value!.Value, density);
        Assert.Equal(density * 100 / Math.Sqrt(2), data.Measurements[1].Value!.Value, density);
        Assert.All(NoiseSummary.Measure(data.Plots[0])[0].Shares, s => Assert.Equal(0.5, s.Share, 1e-6));
    }

    [Fact]
    public async Task A_transfer_function_gives_the_gain_and_the_resistances_of_a_divider()
    {
        Part("voltage", "V1", "in", "0", ("value", "10"));
        Part("resistor", "R1", "in", "out", ("value", "1k"));
        Part("resistor", "R2", "out", "0", ("value", "3k"));

        using var data = await ResultsAsync(new TransferFunction("V(out)", "V1"));

        var plot = Assert.Single(data.Plots);
        Assert.Null(plot.Scale);
        Assert.Equal([0.75, 4000, 750], plot.Vectors.Select(v => Math.Round(v[0], 6)));
    }

    [Fact]
    public async Task A_transfer_function_to_a_current_is_a_conductance_for_each_step()
    {
        Part("voltage", "V1", "in", "0", ("value", "1"));
        Part("resistor", "R1", "in", "out", ("value", "{R}"));
        Part("voltage", "V2", "out", "0", ("value", "0"));

        using var data = Results(await RunAsync(new SimulationProfile("p", new TransferFunction("I(V2)", "V1")) { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "R", [1e3, 2e3])] }));

        var plot = Assert.Single(data.Plots);
        Assert.Equal([1e3, 2e3], plot.Steps.Select(s => s.Parameters["R"]));
        Assert.Equal("S", plot.Find("gain")!.Unit);
        Assert.Equal([1e-3, 0.5e-3], plot.Find("gain")!.ToArray().Select(v => Math.Round(v, 9)));
        Assert.Equal([1e3, 2e3], plot.Find("Rin")!.ToArray().Select(v => Math.Round(v, 3)));
    }

    private static SParameters Rf(int points, double start, double stop, bool noise = false) => new(AcSweepType.Linear, points, new Frequency(start), new Frequency(stop), noise);

    [Fact]
    public async Task A_matched_attenuator_has_no_reflection_and_its_loss_as_noise_figure()
    {
        // 6 dB in a T: 50 (k - 1) / (k + 1) in series, twice, and 100 k / (k² - 1) across.
        const double k = 1.9952623149688795;
        Part("rfport", "V1", "in", "0", ("number", "1"));
        Part("rfport", "V2", "out", "0", ("number", "2"));
        Part("resistor", "R1", "in", "mid", ("value", (50 * (k - 1) / (k + 1)).ToString("R", CultureInfo.InvariantCulture)));
        Part("resistor", "R2", "mid", "out", ("value", (50 * (k - 1) / (k + 1)).ToString("R", CultureInfo.InvariantCulture)));
        Part("resistor", "R3", "mid", "0", ("value", "{R}"));
        var across = 100 * k / ((k * k) - 1);

        using var data = Results(await RunAsync(new SimulationProfile("p", Rf(3, 1e6, 3e6, noise: true)) 
        {
            Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "R", [across, 1e9])],
            Measurements = [new RangeMeasurement("noise", RangeStatistic.Max, "NF"), new RangeMeasurement("loss", RangeStatistic.Min, "S21")],
        }));

        Assert.Equal([50, 50], data.PortImpedances);
        var (plot, noise) = (data.Plots[0], data.Plots[1]);
        Assert.Equal([2, 2], data.Plots.Select(p => p.Steps.Count));
        for (var i = 0; i < 3; i++)
        {
            Assert.InRange(plot.Find("S11")!.GetComplex(i).Magnitude, 0, 1e-6);
            Assert.InRange(plot.Find("S22")!.GetComplex(i).Magnitude, 0, 1e-6);
            Assert.Equal(1 / k, plot.Find("S21")!.GetComplex(i).Real, 1e-6);
            Assert.Equal(1 / k, plot.Find("S12")!.GetComplex(i).Real, 1e-6);
            Assert.Equal(6, noise.Find("NF")![i], 1e-3);
        }

        // The noise figure is in a plot of its own and in dB already.
        var (noiseFigure, loss) = (data.Measurements.First(m => m.Name == "noise"), data.Measurements.First(m => m.Name == "loss"));
        Assert.Equal((0, null), (noiseFigure.Step, noiseFigure.Phase));
        Assert.Equal(6, noiseFigure.Value!.Value, 1e-3);
        Assert.Equal(-6, loss.Value!.Value, 1e-3);

        // Without the one across, what is left is in series: S21 = 2 Z0 / (2 Z0 + R1 + R2).
        Assert.Equal(1 / (1 + ((k - 1) / (k + 1))), plot.Find("S21")!.GetComplex(3).Real, 1e-5);
    }

    [Fact]
    public async Task An_LC_filter_has_the_transmission_and_reflection_of_a_Butterworth()
    {
        // Third order, 100 MHz and 50 Ω: |S21|² = 1 / (1 + (f / f0)⁶).
        const double f0 = 100e6;
        var w = 2 * Math.PI * f0;
        Part("rfport", "V1", "in", "0", ("number", "1"));
        Part("rfport", "V2", "out", "0", ("number", "2"));
        Part("capacitor", "C1", "in", "0", ("value", (1 / (w * 50)).ToString("R", CultureInfo.InvariantCulture)));
        Part("inductor", "L1", "in", "out", ("value", (100 / w).ToString("R", CultureInfo.InvariantCulture)), ("rser", "0"));
        Part("capacitor", "C2", "out", "0", ("value", (1 / (w * 50)).ToString("R", CultureInfo.InvariantCulture)));

        using var data = await ResultsAsync(Rf(5, 50e6, 250e6));

        var plot = Assert.Single(data.Plots);
        for (var i = 0; i < 5; i++)
        {
            var passed = 1 / (1 + Math.Pow(plot.Scale![i] / f0, 6));
            Assert.Equal(passed, Math.Pow(plot.Find("S21")!.GetComplex(i).Magnitude, 2), 1e-4);
            Assert.Equal(1 - passed, Math.Pow(plot.Find("S11")!.GetComplex(i).Magnitude, 2), 1e-4);
        }

        // At f0, 1 / (s + 1)(s² + s + 1) turns by 135°.
        Assert.Equal(-135, plot.Find("S21")!.GetComplex(1).Phase * 180 / Math.PI, 0.1);
    }

    [Fact]
    public async Task S_parameters_and_the_noise_figure_are_measured()
    {
        // A capacitor across the line sees 25 Ω, both ports in parallel, so 1 / (2π 25 Ω C) = 100 MHz.
        Part("rfport", "V1", "in", "0", ("number", "1"));
        Part("rfport", "V2", "in", "0", ("number", "2"));
        Part("capacitor", "C1", "in", "0", ("value", (1 / (2 * Math.PI * 25 * 100e6)).ToString("R", CultureInfo.InvariantCulture)));

        using var data = Results(await RunAsync(new SimulationProfile("p", new SParameters(AcSweepType.Decade, 200, new Frequency(1e6), new Frequency(1e9), true))
        {
            Measurements =
            [
                new ValueAtMeasurement("through", "S21", 100e6),
                new ValueWhenMeasurement("cut", "dB(S21)", new Crossing("dB(S21)", 20 * Math.Log10(Math.Sqrt(0.5)), CrossingEdge.Fall)),
                new RangeMeasurement("worst", RangeStatistic.Max, "S11", null, 100e6),
                new ValueAtMeasurement("noise", "NF", 1e6),
            ],
        }));

        var found = data.Measurements.ToDictionary(m => m.Name);
        Assert.Equal(-3.0103, found["through"].Value!.Value, 0.01);
        Assert.Equal(-45, found["through"].Phase!.Value, 0.1);
        Assert.Equal(-3.0103, found["cut"].Value!.Value, 0.001);
        Assert.Null(found["cut"].Phase);
        Assert.Equal(100e6, found["cut"].At!.Value, 0.5e6);
        Assert.Equal(-3.0103, found["worst"].Value!.Value, 0.02);

        // ngspice has no number for the noise figure of a circuit without noise.
        Assert.True(found["noise"].Failed);
        using var file = new MemoryStream();
        Touchstone.Write(file, data, 0, []);
        Assert.DoesNotContain("NaN", System.Text.Encoding.UTF8.GetString(file.ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ports_with_different_impedances_match_through_an_attenuator_made_for_them()
    {
        // The least loss between 75 and 50 Ω: 75 √(1 - 50/75) in series, and 50 / √(1 - 50/75) across.
        var root = Math.Sqrt(1 - (50.0 / 75));
        Part("rfport", "V1", "in", "0", ("number", "1"), ("z0", "75"));
        Part("rfport", "V2", "out", "0", ("number", "2"));
        Part("resistor", "R1", "in", "out", ("value", (75 * root).ToString("R", CultureInfo.InvariantCulture)));
        Part("resistor", "R2", "out", "0", ("value", (50 / root).ToString("R", CultureInfo.InvariantCulture)));

        using var data = await ResultsAsync(Rf(1, 1e6, 1e6));

        Assert.Equal([75, 50], data.PortImpedances);
        Assert.InRange(data.Plots[0].Find("S11")!.GetComplex(0).Magnitude, 0, 1e-6);
        Assert.InRange(data.Plots[0].Find("S22")!.GetComplex(0).Magnitude, 0, 1e-6);
        Assert.Equal(5.72, -20 * Math.Log10(data.Plots[0].Find("S21")!.GetComplex(0).Magnitude), 0.005);
    }

    [Fact]
    public async Task A_port_is_a_source_with_its_impedance_in_other_analyses()
    {
        Part("rfport", "V1", "in", "0", ("number", "2"), ("value", "1"));
        Part("resistor", "R1", "in", "0", ("value", "50"));

        using var data = await ResultsAsync(new OperatingPoint());

        Assert.Equal(0.5, data.Plots[0].Find("V(in)")![0], 1e-9);
        Assert.Equal(-0.01, data.Plots[0].Find("I(V1)")![0], 1e-9);
    }

    [Fact]
    public async Task Points_after_each_other_are_where_LTspice_has_them()
    {
        Part("voltage", "V1", "a", "0", ("value", "PWL(0 0 +1m 1 +1m 1 +{t} 0)"));
        Part("resistor", "R1", "a", "0", ("value", "1k"));
        Directive(".param t=2m");

        using var data = await ResultsAsync(
            new Tran(new Time(5e-3)), new ValueAtMeasurement("up", "V(a)", 0.5e-3), new ValueAtMeasurement("top", "V(a)", 1.5e-3), new ValueAtMeasurement("down", "V(a)", 3e-3));

        Assert.Equal([0.5, 1, 0.5], data.Measurements.Select(m => Math.Round(m.Value!.Value, 6)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Results_that_are_saved_from_a_time_on_start_at_0(bool stepped)
    {
        Part("voltage", "V1", "a", "0", ("value", "PWL(0 0 10m {top})"));
        Part("resistor", "R1", "a", "0", ("value", "1k"));
        Directive(".param top=10");
        var profile = new SimulationProfile("p", new Tran(new Time(10e-3), Start: new Time(4e-3), MaxStep: new Time(10e-6)))
        {
            Measurements = [new ValueAtMeasurement("early", "V(a)", 1e-3), new ValueWhenMeasurement("cross", "V(a)", new Crossing("V(a)", 9, CrossingEdge.Rise)), new RangeMeasurement("mean", RangeStatistic.Average, "V(a)", 1e-3, 3e-3)],
            Sweeps = stepped ? [ParameterSweep.List(SweepTargetKind.Parameter, "top", [10, 20])] : [],
        };

        using var data = Results(await RunAsync(profile));

        var plot = data.Plots[0];
        Assert.All(plot.Steps, step =>
        {
            Assert.Equal(0, plot.Scale![step.Start], 1e-5);
            Assert.Equal(6e-3, plot.Scale[step.Start + step.Count - 1], 1e-9);
        });
        double Of(string name) => data.Measurements.First(m => m.Name == name).Value!.Value;
        Assert.Equal(5, Of("early"), 1e-3);
        Assert.Equal(6, Of("mean"), 1e-3);
        Assert.Equal(5e-3, data.Measurements.First(m => m.Name == "cross").At!.Value, 1e-7);
    }

    /// <summary>A transistor in a block, with its own parameter.</summary>
    private ComponentInstance AmplifierBlock(string model)
    {
        var q1 = NewPart(ComponentRef.Parse("melange-basic:npn"), "Q1", 0, 0, ("model", model));
        var block = new Sheet(ObjectId.NewId(), "Amp").With([
            q1, NewPart(ComponentRef.Parse("melange-basic:ground"), "G1", 32, 64),
            NewPart(ComponentRef.Parse("melange-basic:resistor"), "RC", 32, -64, ("value", "{rc}")),
            new Port(ObjectId.NewId(), new(0, 32), "b", PortDirection.Input), new Port(ObjectId.NewId(), new(32, -64), "vcc", PortDirection.Output),
            new Directive(ObjectId.NewId(), new(0, 500), ".param rc=1k"),
        ]);
        _blocks.Add(block);
        _objects.Add(NewPart(ComponentRef.ForSheet(block.Id), "X1", 5000, 0, ("rc", "2k")));
        Net("b", 5000, 0);
        Net("vcc", 5160, 0);
        return q1;
    }

    [Fact]
    public async Task Currents_inside_blocks_have_the_names_of_their_parts()
    {
        Part("voltage", "V1", "vcc", "0", ("value", "10"));
        Part("current", "I1", "0", "b", ("value", "10u"));
        AmplifierBlock("Mine");
        Directive(".model Mine NPN(BF=100)");

        using var data = await ResultsAsync(new OperatingPoint(), new ValueAtMeasurement("ic", "Ic(X1:Q1)"));

        double Value(string name) => data.Plots[0].Find(name)![0];
        Assert.Equal(1e-3, Value("Ic(X1:Q1)"), 1e-8);
        Assert.Equal(1e-5, Value("Ib(X1:Q1)"), 1e-10);
        Assert.Equal(-1.01e-3, Value("Ie(X1:Q1)"), 1e-8);
        Assert.Equal(-1e-3, Value("I(V1)"), 1e-8);
        Assert.Equal(1e-3, data.Measurements[0].Value!.Value, 1e-8);
    }

    [Fact]
    public async Task A_mistake_in_a_block_is_on_the_part_inside()
    {
        Part("voltage", "V1", "vcc", "0", ("value", "10"));
        Part("resistor", "R1", "vcc", "b", ("value", "1k"));
        var q1 = AmplifierBlock("Mine");

        // The file does not have the model, which only ngspice can find out.
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "my models.lib");
        File.WriteAllText(file, ".model Other NPN\n");
        Directive($".include \"{file}\"");

        var result = await RunAsync(new OperatingPoint());

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.True(diagnostic.IsError);
        Assert.Equal([q1.Id], diagnostic.Objects);
        Assert.EndsWith("(X1:Q1)", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_parameter_is_on_its_part()
    {
        Part("voltage", "V1", "a", "0", ("value", "1"));
        var r1 = Part("resistor", "R1", "a", "0", ("value", "{nothing}"));

        var result = await RunAsync(new OperatingPoint());

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        Assert.Contains(result.Diagnostics, d => d.IsError && d.Message.Contains("nothing", StringComparison.Ordinal) && d.Objects.SequenceEqual([r1.Id]));
    }

    [Fact]
    public async Task Sources_that_contradict_each_other_have_no_solution()
    {
        Part("voltage", "V1", "a", "0", ("value", "1"));
        Part("voltage", "V2", "a", "0", ("value", "2"));

        var result = await RunAsync(new OperatingPoint());

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        Assert.Contains("found no solution", result.Outcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_long_run_stops_in_time_and_leaves_what_it_had()
    {
        Part("voltage", "V1", "a", "0", ("value", "SINE(0 1 1k)"));
        Part("resistor", "R1", "a", "0", ("value", "1k"));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await RunAsync(new Tran(new Time(10), MaxStep: new Time(1e-7)), TimeSpan.FromSeconds(2));

        Assert.Equal(RunStatus.TimedOut, result.Outcome.Status);
        Assert.InRange(clock.Elapsed.TotalSeconds, 1, 30);
        using var data = result.Dataset;
        Assert.True(data?.Plots[0].PointCount > 1000);
        Assert.Equal(Math.Sin(2000 * Math.PI * data!.Plots[0].Scale![900]), data.Plots[0].Find("V(a)")![900], 1e-3);
    }

    [Fact]
    public async Task Leaving_early_stops_ngspice()
    {
        var installation = await InstallationAsync();
        var folder = RunFolder.Create(_folder, "test", NgspiceBackend.SimulatorId, DateTimeOffset.UtcNow);
        var netlist = new Melange.Netlist.NetlistArtifact("* t\nV1 a 0 SINE(0 1 1k)\nR1 a 0 1k\n.tran 1u 1000 0 1n\n.end\n", ".cir", Melange.Netlist.SourceMap.Empty, []);
        var pid = 0;
        await using (var run = _backend.CreateRun(new SimulationRequest(installation, netlist, folder, "test", new SimulationRunOptions())))
        {
            await foreach (var item in run.RunAsync(TestContext.Current.CancellationToken))
            {
                if (item is SimulationEvent.Started started)
                {
                    pid = started.ProcessId;
                    break;
                }
            }
        }

        Assert.NotEqual(0, pid);
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(pid));
    }

    private static readonly Tran Charge = new(new Time(5e-3), MaxStep: new Time(1e-5));

    /// <summary>A step of 1 V into R1 and C1, with parameters for both.</summary>
    private void RcWithParameters()
    {
        Part("voltage", "V1", "in", "0", ("value", "PULSE(0 1 0 1n 1n 5m 10m)"));
        Part("resistor", "R1", "in", "out", ("value", "{R}"));
        Part("capacitor", "C1", "out", "0", ("value", "{C}"));
        Directive(".param R=1 C=1u");
    }

    [Fact]
    public async Task Nested_sweeps_are_one_stepped_result()
    {
        RcWithParameters();
        var profile = new SimulationProfile("p", Charge)
        {
            Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "R", [1000, 2200]), ParameterSweep.Linear(SweepTargetKind.Parameter, "C", 0.5e-6, 1.5e-6, 0.5e-6)],
            Measurements = [new ValueWhenMeasurement("half", "V(out)", new Crossing("V(out)", 0.5, CrossingEdge.Rise))],
        };
        var progress = new List<double?>();
        var result = await RunAsync(profile, onEvent: e =>
        {
            if (e is SimulationEvent.Progress p)
            {
                progress.Add(p.Fraction);
            }

            return ValueTask.CompletedTask;
        });

        using var data = Results(result);
        var plot = Assert.Single(data.Plots);
        Assert.Equal([(1000, 0.5e-6), (2200, 0.5e-6), (1000, 1e-6), (2200, 1e-6), (1000, 1.5e-6), (2200, 1.5e-6)], plot.Steps.Select(s => (s.Parameters["R"], s.Parameters["C"])));
        foreach (var step in plot.Steps)
        {
            var tau = step.Parameters["R"] * step.Parameters["C"];
            Assert.True(step.Count > 400);
            Assert.All(Enumerable.Range(step.Start, step.Count), i => Assert.Equal(1 - Math.Exp(-plot.Scale![i] / tau), plot.Find("V(out)")![i], 2e-3));
            Assert.Equal(tau * Math.Log(2), Assert.Single(data.Measurements, m => m.Step == step.Index).At!.Value, tau * 1e-3);
        }

        Assert.Equal(6, progress.Count);
        Assert.Equal(1, progress[^1]);

        // One of each file, like a single run.
        Assert.Equal(["netlist.cir", "netlist.log", "netlist.raw"], Directory.EnumerateFiles(result.Folder!.Path, "netlist*").Select(Path.GetFileName).Order());

        // The files alone say it all.
        using var again = _backend.OpenResults(new ResultFiles("x", null, [result.Folder.File("netlist.raw")]));
        Assert.Equal(plot.Steps.Select(s => s.Parameters["R"]), again.Plots[0].Steps.Select(s => s.Parameters["R"]));
    }

    [Fact]
    public async Task The_steps_of_an_operating_point_are_over_the_swept_source()
    {
        Part("voltage", "V1", "a", "0", ("value", "SINE(9 1 1k)"));
        Part("resistor", "R1", "a", "b", ("value", "1k"));
        Part("resistor", "R2", "b", "0", ("value", "{R}"));

        Directive(".step param R list 1k 3k");

        // The one on the sheet comes after those of the profile, so it changes slowest.
        using var data = Results(await RunAsync(new SimulationProfile("p", new OperatingPoint())
        {
            Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "unused", [1, 2]), ParameterSweep.Linear(SweepTargetKind.Source, "V1", 1, 3, 1)],
        }));

        var plot = data.Plots[0];
        Assert.Equal("unused", plot.Scale!.Name);
        Assert.Equal([1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2], plot.Scale.ToArray());
        Assert.Equal([1, 1, 2, 2, 3, 3, 1, 1, 2, 2, 3, 3], plot.Steps.Select(s => s.Parameters["V1"]));
        Assert.Equal([1000, 1000, 1000, 1000, 1000, 1000, 3000, 3000, 3000, 3000, 3000, 3000], plot.Steps.Select(s => s.Parameters["R"]));
        Assert.All(plot.Steps, s => Assert.Equal(s.Parameters["V1"] * s.Parameters["R"] / (1000 + s.Parameters["R"]), plot.Find("V(b)")![s.Start], 1e-9));
    }

    public static TheoryData<string, SimulationProfile> LongRuns => new()
    {
        { "transient", new SimulationProfile("p", new Tran(new Time(2), Start: new Time(0.5), MaxStep: new Time(1e-6))) },
        { "steps", new SimulationProfile("p", new Tran(new Time(0.5), MaxStep: new Time(1e-6))) { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "R", [1e3, 2e3, 3e3, 4e3, 5e3, 6e3])] } },
        { "AC", new SimulationProfile("p", new Ac(AcSweepType.Decade, 400_000, new Frequency(1), new Frequency(1e6))) },
    };

    /// <summary>Whether ngspice writes its raw file as it goes is only known from the real program; the numbers go to the test output.</summary>
    [Theory]
    [MemberData(nameof(LongRuns), DisableDiscoveryEnumeration = true)]
    public async Task Results_can_be_followed_while_ngspice_works(string name, SimulationProfile profile)
    {
        Part("voltage", "V1", "in", "0", ("value", "SINE(0 1 1k)"), ("ac", "1"));
        Part("resistor", "R1", "in", "Out", ("value", "{R}"));
        Part("capacitor", "C1", "Out", "0", ("value", "100n"));
        Directive(".param R=1k");
        var plots = new List<Plot>();
        var fractions = new List<double>();
        using var data = Results(await RunAsync(profile, isLive: true, onEvent: e =>
        {
            if (e is SimulationEvent.LiveData live)
            {
                plots.Add(live.Plot);
                TestContext.Current.TestOutputHelper?.WriteLine($"{name}: {live.Plot.PointCount} points, {live.Plot.SettledCount} settled, x {live.XRange}");
            }
            else if (e is SimulationEvent.Progress { Fraction: { } fraction })
            {
                fractions.Add(fraction);
            }

            return ValueTask.CompletedTask;
        }));

        Assert.True(plots.Count > 1, $"Live results arrived {plots.Count} times.");
        Assert.All(fractions, f => Assert.InRange(f, 0, 1));
        Assert.Equal(fractions.Order(), fractions);
        Assert.Contains(fractions, f => f is > 0 and < 1);
        var final = data.Plots[0];
        Assert.All(plots.Zip(plots.Skip(1)), p => Assert.True(p.Second.PointCount > p.First.PointCount));
        foreach (var plot in plots)
        {
            Assert.Equal((final.Name, final.Kind, final.IsLogScale), (plot.Name, plot.Kind, plot.IsLogScale));
            Assert.Equal(final.Vectors.Select(v => v.Name), plot.Vectors.Select(v => v.Name));
            foreach (var step in plot.Steps)
            {
                var whole = final.Steps[step.Index];
                Assert.Equal(whole.Parameters, step.Parameters);
                Assert.True(step.Count <= whole.Count);
                Assert.Equal(final.Scale!.ToArray(whole.Start, step.Count), plot.Scale!.ToArray(step.Start, step.Count));
                Assert.Equal(final.Find("V(Out)")!.ToArray(whole.Start, step.Count), plot.Find("V(Out)")!.ToArray(step.Start, step.Count));
            }
        }

        // What is said to be settled is still there in the next plot.
        foreach (var (before, after) in plots.Zip(plots.Skip(1)))
        {
            Assert.Equal(before.Scale!.ToArray(0, before.SettledCount), after.Scale!.ToArray(0, before.SettledCount));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Initial_voltages_count_where_a_current_is_measured(bool everything)
    {
        Part("resistor", "R1", "a", "0", ("value", "1k"));
        Part("capacitor", "C1", "a", "0", ("value", "1u"));
        Directive(".ic V(a)=2");

        var profile = new SimulationProfile("p", new Tran(new Time(1e-3), UseInitialConditions: true));
        using var data = Results(await RunAsync(everything ? profile : profile with { Saves = ["V(a)", "I(C1)"] }));

        Assert.Equal(2, data.Plots[0].Find("V(a)")![0], 0.01);
        Assert.Equal(-2e-3, data.Plots[0].Find("I(C1)")![1], 1e-4);
    }

    [Theory]
    [InlineData]
    [InlineData("I(X1:C2)", "Ix(X1:*)")]
    public async Task Initial_voltages_and_pin_currents_reach_into_blocks(params string[] saves)
    {
        var block = new Sheet(ObjectId.NewId(), "Cell").With([
            NewPart(ComponentRef.Parse("melange-basic:capacitor"), "C1", 0, 0, ("value", "1u")), NewPart(ComponentRef.Parse("melange-basic:ground"), "G1", 0, 64),
            NewPart(ComponentRef.Parse("melange-basic:capacitor"), "C2", 200, 0, ("value", "1u")), NewPart(ComponentRef.Parse("melange-basic:ground"), "G2", 200, 64),
            NewPart(ComponentRef.Parse("melange-basic:resistor"), "R2", 400, 0, ("value", "1k")), NewPart(ComponentRef.Parse("melange-basic:ground"), "G3", 400, 64),
            new NetLabel(ObjectId.NewId(), new(200, 0), "mid"), new NetLabel(ObjectId.NewId(), new(400, 0), "mid"),
            new Port(ObjectId.NewId(), new(0, 0), "top", PortDirection.Input),
        ]);
        _blocks.Add(block);
        _objects.Add(NewPart(ComponentRef.ForSheet(block.Id), "X1", 5000, 0));
        Net("a", 5000, 0);
        Part("resistor", "R1", "a", "0", ("value", "1k"));
        Directive(".ic V(a)=2 V(X1:mid)=3");

        using var data = Results(await RunAsync(new SimulationProfile("p", new Tran(new Time(1e-3), UseInitialConditions: true)) { Saves = [.. saves] }));

        Assert.Equal(-2e-3, data.Plots[0].Find("Ix(X1:top)")![1], 1e-4);
        Assert.Equal(-3e-3, data.Plots[0].Find("I(X1:C2)")![1], 1e-4);
    }

    [Fact]
    public async Task Noise_grows_with_the_temperature()
    {
        Part("voltage", "V1", "in", "0", ("value", "1"));
        Part("resistor", "R1", "in", "out", ("value", "1k"));
        Part("resistor", "R2", "out", "0", ("value", "1k"));

        using var data = Results(await RunAsync(new SimulationProfile("p", new Noise("V(out)", "V1", AcSweepType.Decade, 10, new Frequency(10), new Frequency(1e4)))
        {
            Sweeps = [ParameterSweep.List(SweepTargetKind.Source, "temp", [-50, 27, 125])],
        }));

        var plot = Assert.Single(data.Plots);
        Assert.Equal([-50, 27, 125], plot.Steps.Select(s => s.Parameters["temp"]));
        Assert.Equal("V/√Hz", plot.Find("V(onoise)")!.Unit);
        Assert.All(plot.Steps, s =>
        {
            var density = Math.Sqrt(4 * Boltzmann * (273.15 + s.Parameters["temp"]) * 500);
            Assert.Equal(density, plot.Find("V(onoise)")![s.Start], density * 1e-3);
        });
    }

    [Theory]
    [InlineData(ToleranceMode.MonteCarlo, 21)]
    [InlineData(ToleranceMode.WorstCase, 5)]
    public async Task Tolerance_runs_use_the_values_Melange_chose(ToleranceMode mode, int count)
    {
        Part("voltage", "V1", "a", "0", ("value", "10"));
        Part("resistor", "R1", "a", "b", ("value", "1k"));
        Part("resistor", "R2", "b", "0", ("value", "{2*k}"), ("tol", "5"));
        Directive(".param k=1000");

        var result = await RunAsync(new SimulationProfile("p", new OperatingPoint()) { Tolerance = new ToleranceSettings(mode) { Runs = 20 } });

        using var data = Results(result);
        var plot = data.Plots[0];
        var parts = result.Netlist.Artifact.Tolerance!.Parts;
        Assert.Equal(count, plot.Steps.Count);
        Assert.Equal(count, plot.Find("V(b)")!.ToArray().Distinct().Count());
        for (var run = 0; run < count; run++)
        {
            var (r1, r2) = (1000 * (1 + parts.Single(p => p.DisplayName == "R1").Deviations[run]), 2000 * (1 + parts.Single(p => p.DisplayName == "R2").Deviations[run]));
            Assert.Equal(10 * r2 / (r1 + r2), plot.Find("V(b)")![run], 1e-9);
            Assert.Equal(run, plot.Steps[run].Parameters[Melange.Netlist.ToleranceRuns.RunParameter]);
        }
    }

    [Fact]
    public async Task A_step_that_fails_is_named_and_the_others_are_kept()
    {
        RcWithParameters();
        Part("resistor", "R2", "out", "0", ("value", "{1meg/x}"));

        var result = await RunAsync(new SimulationProfile("p", Charge) { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "x", [1, 0, 2])], Measurements = [new ValueAtMeasurement("end", "V(out)", 5e-3)] });

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        Assert.StartsWith("1 of 3 steps failed, step 2 (x=0). ", result.Outcome.Message, StringComparison.Ordinal);
        Assert.Contains(result.Diagnostics, d => d.IsError && d.Message.EndsWith("(step 2 (x=0))", StringComparison.Ordinal));
        using var data = result.Dataset;
        var plot = data!.Plots[0];
        Assert.Equal([true, false, true], plot.Steps.Select(s => s.Count > 0));
        Assert.Equal([1, 0, 2], plot.Steps.Select(s => s.Parameters["x"]));
        Assert.Equal([false, true, false], data.Measurements.Select(m => m.Failed));

        // To look at what ngspice did not like.
        Assert.Contains(".param x=0", File.ReadAllLines(result.Folder!.File("netlist.step2.cir")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stopping_a_sweep_keeps_the_steps_that_are_done(bool isTimeout)
    {
        // The first two are quick; the others take hours.
        Part("voltage", "V1", "a", "0", ("value", "PULSE(0 1 0 {T} {T} {T} {4*T})"));
        Part("resistor", "R1", "a", "0", ("value", "1k"));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var profile = new SimulationProfile("p", new Tran(new Time(0.1))) { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "T", [1, 0.1, 1e-10, 1e-10, 1e-10, 1e-10, 1e-10, 1e-10, 1e-10, 1e-10, 1e-10, 1e-10])] };

        var result = await RunAsync(profile, TimeSpan.FromSeconds(isTimeout ? 3 : 60), async e =>
        {
            if (!isTimeout && e is SimulationEvent.Progress { Fraction: > 1.5 / 12 })
            {
                await stop.CancelAsync();
            }
        }, stop.Token);

        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 30);
        Assert.Equal(isTimeout ? RunStatus.TimedOut : RunStatus.Cancelled, result.Outcome.Status);
        Assert.Contains("2 of 12 steps finished", result.Outcome.Message, StringComparison.Ordinal);
        using var data = result.Dataset;
        Assert.Equal(2, data!.Plots[0].Steps.Count);
        Assert.Equal(["netlist.cir", "netlist.log", "netlist.raw"], Directory.EnumerateFiles(result.Folder!.Path, "netlist*").Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task A_table_of_values_can_follow_a_step()
    {
        Part("voltage", "V1", "in", "0", ("value", "0"), ("ac", "1"));
        Part("resistor", "R1", "in", "out", ("value", "{R}"));
        Part("capacitor", "C1", "out", "0", ("value", "1u"));
        Directive(".param R={table(n,0,1k,1,2k,2,500)}");

        using var data = Results(await RunAsync(new SimulationProfile("p", new Ac(AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e4))) { Sweeps = [ParameterSweep.Linear(SweepTargetKind.Parameter, "n", 0, 2, 1)] }));

        var plot = data.Plots[0];
        foreach (var (step, r) in plot.Steps.Zip([1000.0, 2000, 500]))
        {
            Assert.All(Enumerable.Range(step.Start, step.Count), i =>
                Assert.True((plot.Find("V(out)")!.GetComplex(i) - (1 / (1 + new Complex(0, 2 * Math.PI * plot.Scale![i] * r * 1e-6)))).Magnitude < 1e-6));
        }
    }
}
