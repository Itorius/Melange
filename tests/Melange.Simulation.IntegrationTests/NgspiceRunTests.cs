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

/// <summary>Runs the installed ngspice and compares with circuit theory. Skipped where ngspice is not installed; never run in CI.</summary>
[Trait("Requires", "ngspice")]
public sealed class NgspiceRunTests : IDisposable
{
    private const double Boltzmann = 1.380649e-23;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-integration", Guid.NewGuid().ToString("N"));
    private readonly NgspiceBackend _backend = new();
    private readonly List<SheetObject> _objects = [];
    private readonly List<Sheet> _blocks = [];
    private int _x;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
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
        var top = new Sheet(ObjectId.NewId(), "Main").With(_objects);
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
        var profile = new SimulationProfile("p", analysis) { Measurements = [.. measurements] };
        var installation = await InstallationAsync();
        return await new SimulationService(new NetlistService(LibraryCatalog.CreateBasic()))
            .RunAsync(Session(profile), "p", _backend, installation, new SimulationRunOptions(timeout ?? TimeSpan.FromMinutes(1)), cancellationToken: TestContext.Current.CancellationToken);
    }

    private async Task<Dataset> ResultsAsync(SimulationAnalysis analysis, params Measurement[] measurements)
    {
        var result = await RunAsync(analysis, measurements: measurements);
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
    public async Task Points_after_each_other_are_where_LTspice_has_them()
    {
        Part("voltage", "V1", "a", "0", ("value", "PWL(0 0 +1m 1 +1m 1 +{t} 0)"));
        Part("resistor", "R1", "a", "0", ("value", "1k"));
        Directive(".param t=2m");

        using var data = await ResultsAsync(
            new Tran(new Time(5e-3)), new ValueAtMeasurement("up", "V(a)", 0.5e-3), new ValueAtMeasurement("top", "V(a)", 1.5e-3), new ValueAtMeasurement("down", "V(a)", 3e-3));

        Assert.Equal([0.5, 1, 0.5], data.Measurements.Select(m => Math.Round(m.Value!.Value, 6)));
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
}
