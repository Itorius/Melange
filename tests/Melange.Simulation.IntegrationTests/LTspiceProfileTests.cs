using Melange.Analysis;
using Melange.Application;
using Melange.Application.Optimization;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Formats.LTspice.Schematics;
using Melange.IO;
using Melange.IO.Import;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Results;
using Melange.Results.LTspice;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;

namespace Melange.Simulation.IntegrationTests;

/// <summary>
/// M4 end to end with the installed LTspice (#114): an RC filter drawn in Melange, run through its transient and AC
/// profiles with a .step sweep and .meas measurements, as the editor runs them. Skipped where LTspice is not installed.
/// </summary>
[Trait("Requires", "ltspice")]
public sealed class LTspiceProfileTests : IDisposable
{
    private static readonly double[] Resistances = [500, 1000, 2000];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-integration", Guid.NewGuid().ToString("N"));
    private readonly LTspiceBackend _backend = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>V1 in-0 (a pulse, AC 1), R1 {Rv} in-out, C1 1u out-0, with .param Rv=1k on the sheet.</summary>
    private DocumentSession Project(params SimulationProfile[] profiles)
    {
        static ComponentInstance Part(string kind, string designator, int x, int y, params (string, string)[] properties) =>
            new(ObjectId.NewId(), ComponentRef.Parse($"melange-basic:{kind}"), designator, new GridPoint(x, y)) { Properties = PropertyBag.Create(properties) };

        var sheet = new Sheet(ObjectId.NewId(), "Main").With(
        [
            Part("voltage", "V1", 0, 0, ("value", "PULSE(0 1 0 1n 1n 5m 10m)"), ("ac", "1")),
            Part("resistor", "R1", 100, 0, ("value", "{Rv}")),
            Part("capacitor", "C1", 200, 64, ("value", "1u")),
            Part("ground", "G1", 0, 64),
            Part("ground", "G2", 200, 128),
            new Wire(ObjectId.NewId(), new GridPoint(0, 0), new GridPoint(100, 0)),
            new Wire(ObjectId.NewId(), new GridPoint(100, 64), new GridPoint(200, 64)),
            new NetLabel(ObjectId.NewId(), new GridPoint(200, 64), "out"),
            new Directive(ObjectId.NewId(), new GridPoint(0, 200), ".param Rv=1k"),
        ]);

        var session = DocumentSession.New(new Project("rc") { Schematic = SchematicDocument.Empty.AddSheet(sheet), Profiles = [.. profiles] });
        session.Save(Path.Combine(_folder, "rc.mproj"));
        return session;
    }

    private async Task<(RunResult Result, Melange.Results.LTspice.LTspiceLog Log)> RunAsync(DocumentSession session, string profile, IComponentCatalog? catalog = null)
    {
        var installation = (await _backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "LTspice is not installed.");

        var service = new SimulationService(new NetlistService(catalog ?? ComponentCatalog.Basic));
        var result = await service.RunAsync(session, profile, _backend, installation!, new SimulationRunOptions(TimeSpan.FromMinutes(2)), cancellationToken: TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine(result.Netlist.Artifact.Text);
        foreach (var diagnostic in result.Diagnostics)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{diagnostic.Severity}: {diagnostic.Message}");
        }

        Assert.True(result.Outcome.Succeeded, result.Outcome.Message);
        Assert.DoesNotContain(result.Diagnostics, d => d.IsError);
        Assert.NotNull(result.Dataset);
        var log = LTspiceLogReader.Read(result.Files!.Log!);
        foreach (var measurement in log.Measurements)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"meas {measurement.Name} step {measurement.Step}: {measurement.Value} ({measurement.Text})");
        }

        return (result, log);
    }

    private static ParameterSweep Sweep => ParameterSweep.List(SweepTargetKind.Parameter, "Rv", Resistances);

    /// <summary>The steps of the plot carry the swept values, in order.</summary>
    private static void AssertSteps(Plot plot)
    {
        Assert.True(plot.IsStepped);
        Assert.Equal(Resistances, plot.Steps.Select(s => s.Parameters.Single(p => p.Key.Equals("Rv", StringComparison.OrdinalIgnoreCase)).Value));
    }

    /// <summary>LTspice refuses <c>.step</c> with one value, so these run without it.</summary>
    [Theory]
    [InlineData(SweepTargetKind.Parameter, "Rv", 3e3, 0.2835, "")]
    [InlineData(SweepTargetKind.Source, "temp", 85, 0.6321, "temp = 85")]
    public async Task A_sweep_with_one_value_runs(SweepTargetKind kind, string target, double value, double expected, string logged)
    {
        var alone = ParameterSweep.List(kind, target, [value]);
        var extra = ParameterSweep.List(SweepTargetKind.Parameter, "extra", [1, 2]);
        SimulationProfile Profile(string name, params ParameterSweep[] sweeps) => new(name, new Tran(new Time(2e-3), null, null, new Time(1e-6)))
        {
            Sweeps = [.. sweeps],
            Measurements = [new ValueAtMeasurement("v", "V(out)", 1e-3)],
        };
        var session = Project(Profile("Alone", alone), Profile("With another", alone, extra));

        var (single, log) = await RunAsync(session, "Alone");
        Assert.Equal(expected, Assert.Single(log.Measurements).Value!.Value, 0.001);
        Assert.Contains(logged, File.ReadAllText(single.Files!.Log!), StringComparison.Ordinal);

        var (result, stepped) = await RunAsync(session, "With another");
        Assert.Equal(2, result.Dataset!.Plots[0].Steps.Count);
        Assert.All(stepped.Measurements, m => Assert.Equal(expected, m.Value!.Value, 0.001));
    }

    [Fact]
    public async Task A_source_sweep_with_one_value_runs()
    {
        var session = Project(new SimulationProfile("OP", new OperatingPoint())
        {
            Sweeps = [ParameterSweep.List(SweepTargetKind.Source, "V1", [5])],
            Measurements = [new ValueAtMeasurement("v", "V(out)")],
        });

        var (_, log) = await RunAsync(session, "OP");

        Assert.Equal(5, Assert.Single(log.Measurements).Value!.Value, 0.001);
    }

    [Fact]
    public async Task The_optimizer_finds_values_for_a_cutoff()
    {
        var session = Project(new SimulationProfile("AC", new Ac(AcSweepType.Decade, 50, new Frequency(1), new Frequency(1e7)))
        {
            Optimization = new OptimizationSettings
            {
                Variables = [new OptimizationVariable("Rv"), new OptimizationVariable("C1", 1e-9, 1e-6, PreferredValues.E12)],
                Goals =
                [
                    new OptimizationGoal(GoalQuantity.UpperCutoff, "V(out)", GoalComparison.Equal, 10e3),
                    new OptimizationGoal(GoalQuantity.GainAt, "V(out)", GoalComparison.AtMost, -19) { At = 100e3 },
                ],
            },
        });
        var installation = (await _backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "LTspice is not installed.");
        var runs = new RunController(new SimulationService(new NetlistService(ComponentCatalog.Basic)));

        var result = await runs.OptimizeAsync(session, "AC", _backend, installation!, new SimulationRunOptions(TimeSpan.FromMinutes(2)), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(OptimizationStatus.Reached, result.Status);
        Assert.Equal(10e3, 1 / (2 * Math.PI * result.Values[0].After * result.Values[1].After), 200.0);

        // Applied, an ordinary run gives the same.
        session.Execute(result.Edit!);
        var again = await runs.OptimizeAsync(session, "AC", _backend, installation!, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal((OptimizationStatus.Reached, 1), (again.Status, again.Simulations));
        Assert.Equal(result.Goals[0].After.Value!.Value, again.Goals[0].After.Value!.Value, 1.0);
    }

    [Fact]
    public async Task A_pulse_without_a_rise_time_runs_and_an_unstepped_rise_time_is_measured()
    {
        var profile = new SimulationProfile("Transient", new Tran(new Time(10e-3), null, null, new Time(10e-6)))
        {
            Measurements = [new IntervalMeasurement("rise", new Crossing("V(out)", 0.1, CrossingEdge.Rise), new Crossing("V(out)", 0.9, CrossingEdge.Rise))],
        };
        var session = Project(profile);
        var sheet = session.Schematic.Sheets[0];
        var source = sheet.Components.Single(c => c.Designator == "V1");
        session = DocumentSession.New(session.Project with
        {
            Schematic = session.Schematic.UpdateSheet(sheet.Id, s => s.With([source with { Properties = PropertyBag.Create([("value", "PULSE(0 1 0 0 0 5m 10m)"), ("ac", "1")]) }])),
        });
        session.Save(Path.Combine(_folder, "zero.mproj"));

        var (result, _) = await RunAsync(session, "Transient");

        // LTspice makes the rise 0.5 ms, which it says in the log.
        Assert.Contains(result.Diagnostics, d => !d.IsError && d.Message.Contains("Limiting rise time", StringComparison.Ordinal));
        Assert.InRange(Assert.Single(result.Dataset!.Measurements).Value!.Value, 2e-3, 2.5e-3);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task Startup_ramps_a_constant_source_up_from_zero(bool startup, double first)
    {
        var session = Project(new SimulationProfile("Transient", new Tran(new Time(10e-3), Startup: startup)));
        var sheet = session.Schematic.Sheets[0];
        var source = sheet.Components.Single(c => c.Designator == "V1");
        session = DocumentSession.New(session.Project with
        {
            Schematic = session.Schematic.UpdateSheet(sheet.Id, s => s.With([source with { Properties = PropertyBag.Create([("value", "1")]) }])),
        });
        session.Save(Path.Combine(_folder, "startup.mproj"));

        var (result, _) = await RunAsync(session, "Transient");

        // R1 C1 is 1 ms: the capacitor is charged from the start without startup, and charges through R1 with it.
        using var dataset = result.Dataset!;
        var plot = dataset.Plots.Single(p => p.Scale is not null);
        var output = plot.Find("V(out)")!;
        Assert.Equal(first, output[0], 6);
        Assert.Equal(1, output[plot.PointCount - 1], 3);
    }

    [Fact]
    public async Task A_DC_sweep_with_an_outer_source_and_temperature_runs_in_the_order_of_a_nested_one()
    {
        var profile = new SimulationProfile("DC", new DcSweep("V1", 0, 2, 1))
        {
            Sweeps = [ParameterSweep.Linear(SweepTargetKind.Source, "I1", 1e-3, 2e-3, 1e-3), ParameterSweep.List(SweepTargetKind.Source, "temp", [0, 50])],
        };
        var session = Project(profile);
        session = DocumentSession.New(session.Project with
        {
            // From ground into out: V(out) = V1 + I1 * 1k.
            Schematic = session.Schematic.UpdateSheet(session.Schematic.Sheets[0].Id, s => s.With(
            [
                new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:current"), "I1", new GridPoint(400, 0)) { Properties = PropertyBag.Create([("value", "0")]) },
                new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:ground"), "G3", new GridPoint(400, 0)),
                new NetLabel(ObjectId.NewId(), new GridPoint(400, 64), "out"),
            ])),
        });
        session.Save(Path.Combine(_folder, "nested.mproj"));

        var (result, _) = await RunAsync(session, "DC");

        using var dataset = result.Dataset!;
        var plot = dataset.Plots.Single(p => p.Scale is not null);
        Assert.Equal([(1e-3, 0), (2e-3, 0), (1e-3, 50), (2e-3, 50)], plot.Steps.Select(s => (s.Parameters["I1"], s.Parameters["temp"])));
        Assert.Equal([1, 2, 3, 2, 3, 4, 1, 2, 3, 2, 3, 4], plot.Find("V(out)")!.ToArray(0, plot.PointCount).Select(v => Math.Round(v, 6)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)] // with two, LTspice 26.2.1 leaves out a point of a stepped run
    public async Task Noise_at_listed_frequencies_is_that_of_the_resistor(int count)
    {
        Frequency[] frequencies = [new(1), new(2), new(500)];
        var profile = new SimulationProfile("Noise", Noise.List("V(out)", "V1", frequencies.Take(count))) { Sweeps = [Sweep] };

        var (result, _) = await RunAsync(Project(profile), "Noise");

        using var dataset = result.Dataset!;
        var plot = dataset.Plots.Single(p => p.Scale is not null);
        double[] frequency = [.. Resistances.SelectMany(_ => frequencies.Take(count)).Select(f => f.Value)];
        double[] resistance = [.. Resistances.SelectMany(r => Enumerable.Repeat(r, count))];

        // One frequency is drawn over the stepped resistance.
        Assert.Equal(count == 1 ? resistance : frequency, plot.Scale!.ToArray(0, plot.PointCount));
        var density = plot.Find("V(onoise)")!.ToArray(0, plot.PointCount);
        for (var i = 0; i < density.Length; i++)
        {
            var pole = 2 * Math.PI * frequency[i] * resistance[i] * 1e-6;
            Assert.InRange(density[i] / Math.Sqrt(4 * 1.380649e-23 * 300.15 * resistance[i] / (1 + (pole * pole))), 0.999, 1.001);
        }
    }

    [Fact]
    public async Task A_transfer_function_gives_the_resistances_of_each_step()
    {
        var (result, _) = await RunAsync(Project(new SimulationProfile("Gain", new TransferFunction("V(out)", "V1")) { Sweeps = [Sweep] }), "Gain");

        using var dataset = result.Dataset!;
        var plot = Assert.Single(dataset.Plots);
        Assert.Equal(Resistances.Length, plot.Steps.Count);
        Assert.All(plot.Find("gain")!.ToArray(), gain => Assert.Equal(1, gain, 3));
        Assert.Equal(Resistances, plot.Find("Rout")!.ToArray().Select(r => Math.Round(r, 1)));
    }

    [Fact]
    public async Task Stepped_transient_measures_the_rise_time_of_each_step()
    {
        var profile = new SimulationProfile("Transient", new Tran(new Time(5e-3)))
        {
            Sweeps = [Sweep],
            Measurements =
            [
                new IntervalMeasurement("rise", new Crossing("V(out)", 0.1, CrossingEdge.Rise), new Crossing("V(out)", 0.9, CrossingEdge.Rise)),
                new RangeMeasurement("vavg", RangeStatistic.Average, "V(out)"),
                new ValueAtMeasurement("vend", "V(out)", 4e-3),
            ],
        };
        var (result, log) = await RunAsync(Project(profile), "Transient");

        using var dataset = result.Dataset!;
        AssertSteps(dataset.Plots.Single(p => p.Scale is not null));

        // 10 % to 90 % of an RC step is RC ln 9.
        var rise = log.Measurements.Where(m => m.Name.Equals("rise", StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.Step).ToList();
        Assert.Equal(Resistances.Length, rise.Count);
        for (var i = 0; i < Resistances.Length; i++)
        {
            Assert.InRange(rise[i].Value!.Value, Resistances[i] * 1e-6 * Math.Log(9) * 0.97, Resistances[i] * 1e-6 * Math.Log(9) * 1.03);
        }

        Assert.Equal(Resistances.Length, log.Measurements.Count(m => m.Name.Equals("vavg", StringComparison.OrdinalIgnoreCase) && !m.Failed));
        var end = log.Measurements.Where(m => m.Name.Equals("vend", StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.Step).Select(m => m.Value!.Value).ToList();
        Assert.Equal(1 - Math.Exp(-4e-3 / 500e-6), end[0], 2);
        Assert.True(end[0] > end[1] && end[1] > end[2]);
    }

    [Fact]
    public async Task Imported_equations_split_waveforms_and_own_prefixes_mean_what_they_do_in_LTspice()
    {
        // Three loads of net a: a divider by a MOSFET symbol that is a subcircuit, one with an equation, and a magnetic core.
        const string Asc = """
            SYMBOL voltage 0 0 R0
            SYMATTR InstName V1
            SYMATTR Value PWL(
            SYMATTR Value2 0 1 1m
            SYMATTR SpiceLine 1 +1u 5)
            FLAG 0 16 a
            FLAG 0 96 0
            SYMBOL res 200 0 R0
            SYMATTR InstName R1
            SYMATTR Value 1k
            FLAG 216 16 a
            FLAG 216 96 d
            SYMBOL nmos 400 0 R0
            SYMATTR InstName M1
            SYMATTR Value HALF
            SYMATTR Prefix X
            FLAG 448 0 d
            FLAG 400 80 0
            FLAG 448 96 0
            SYMBOL res 600 0 R0
            SYMATTR InstName R2
            SYMATTR Value R=1k*3
            FLAG 616 16 a
            FLAG 616 96 e
            SYMBOL res 800 0 R0
            SYMATTR InstName R3
            SYMATTR Value 1k
            FLAG 816 16 e
            FLAG 816 96 0
            SYMBOL ind 1000 0 R0
            SYMATTR InstName L1
            SYMATTR Value Hc=16. Bs=.44 Br=.10 A=0.0000251 Lm=0.0198 Lg=0.0006858 N=1000
            FLAG 1016 16 a
            FLAG 1016 96 f
            SYMBOL res 1200 0 R0
            SYMATTR InstName R4
            SYMATTR Value 1k
            FLAG 1216 16 f
            FLAG 1216 96 0
            TEXT 0 300 Left 2 !.subckt HALF d g s\nR1 d s 1k\nR2 g s 1k\n.ends
            TEXT 0 400 Left 2 !.tran 0 2m 0 10u
            """;
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(new LTspicePrimitives());
        var session = DocumentSession.New(AscImporter.Import(AscReader.Read(Asc), "syntax", catalog).Project);
        session.Save(Path.Combine(_folder, "syntax.mproj"));

        var (result, _) = await RunAsync(session, session.Project.Profiles[0].Name, catalog);

        using var dataset = result.Dataset!;
        var plot = dataset.Plots.Single(p => p.Scale is not null);
        double[] last = [.. new[] { "V(a)", "V(d)", "V(e)" }.Select(v => plot.Find(v)![plot.PointCount - 1])];
        Assert.Equal([5, 2.5, 1.25], last.Select(v => Math.Round(v, 4)));

        // The step comes 1 us after 1 ms, not at 1 us.
        var middle = Enumerable.Range(0, plot.PointCount).First(i => plot.Scale![i] > 0.5e-3);
        Assert.Equal(1, plot.Find("V(a)")![middle], 4);
    }

    [Fact]
    public async Task Expressions_can_use_nets_named_like_supplies()
    {
        var profile = new SimulationProfile("Bias", new OperatingPoint())
        {
            Measurements = [new ValueAtMeasurement("supply", "V(+V)")],
        };
        var sheet = new Sheet(ObjectId.NewId(), "Main").With(
        [
            new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:voltage"), "V1", new GridPoint(0, 0)) { Properties = PropertyBag.Create([("value", "5")]) },
            new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:ground"), "G1", new GridPoint(0, 64)),
            new NetLabel(ObjectId.NewId(), new GridPoint(0, 0), "+V"),
            new Directive(ObjectId.NewId(), new GridPoint(0, 200), "B1 -V 0 V=-V(+V)\nB2 out 0 V=V(+V,-V)*2"),
        ]);
        var session = DocumentSession.New(new Project("supplies") { Schematic = SchematicDocument.Empty.AddSheet(sheet), Profiles = [profile] });
        session.Save(Path.Combine(_folder, "supplies.mproj"));

        var (result, _) = await RunAsync(session, "Bias");

        var plot = result.Dataset!.Plots[0];
        Assert.Equal(5, plot.Find("V(+V)")![0], 6);
        Assert.Equal(20, plot.Find("V(out)")![0], 6);
    }

    [Fact]
    public async Task Stepped_AC_measures_the_gain_and_the_corner_of_each_step()
    {
        var profile = new SimulationProfile("AC", new Ac(AcSweepType.Decade, 50, new Frequency(1), new Frequency(1e5)))
        {
            Sweeps = [Sweep],
            Measurements =
            [
                new ValueAtMeasurement("gain", "V(out)", 1000),
                new ValueWhenMeasurement("corner", "V(out)", new Crossing("mag(V(out))", 1 / Math.Sqrt(2), CrossingEdge.Fall)),
            ],
        };
        var (result, log) = await RunAsync(Project(profile), "AC");

        using var dataset = result.Dataset!;
        var plot = dataset.Plots.Single(p => p.Scale is not null);
        Assert.True(plot.IsComplex);
        AssertSteps(plot);

        var gain = log.Measurements.Where(m => m.Name.Equals("gain", StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.Step).ToList();
        Assert.Equal(Resistances.Length, gain.Count);
        Assert.All(gain, m => Assert.True(m.IsComplex, m.Text));

        // |H| = 1 / sqrt(1 + (w R C)^2) at 1 kHz.
        for (var i = 0; i < Resistances.Length; i++)
        {
            var wrc = 2 * Math.PI * 1000 * Resistances[i] * 1e-6;
            Assert.Equal(-10 * Math.Log10(1 + (wrc * wrc)), gain[i].Value!.Value, 1);
        }

        // The corner of an RC low-pass is 1 / (2 pi R C), where the gain is -3 dB and the phase -45 degrees.
        var corner = log.Measurements.Where(m => m.Name.Equals("corner", StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.Step).ToList();
        Assert.Equal(Resistances.Length, corner.Count);
        for (var i = 0; i < Resistances.Length; i++)
        {
            var expected = 1 / (2 * Math.PI * Resistances[i] * 1e-6);
            Assert.InRange(corner[i].At!.Value, expected * 0.97, expected * 1.03);
            Assert.Equal(-3.01, corner[i].Value!.Value, 1);
            Assert.Equal(-45, corner[i].Phase!.Value, 0);
        }
    }

    [Fact]
    public async Task The_temperature_can_be_swept()
    {
        var sheet = new Sheet(ObjectId.NewId(), "Main").With(
        [
            new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:voltage"), "V1", new GridPoint(0, 0)) { Properties = PropertyBag.Create([("value", "1")]) },
            new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:ground"), "G1", new GridPoint(0, 64)),
            new NetLabel(ObjectId.NewId(), new GridPoint(0, 0), "in"),
            new Directive(ObjectId.NewId(), new GridPoint(0, 200), "I1 0 out 1m\nR1 out 0 1k tc=0.01"),
        ]);
        var session = DocumentSession.New(new Project("temperature") { Schematic = SchematicDocument.Empty.AddSheet(sheet), Profiles = [new SimulationProfile("DC", new DcSweep("temp", -50, 100, 50))] });
        session.Save(Path.Combine(_folder, "temperature.mproj"));

        var (result, _) = await RunAsync(session, "DC");

        var plot = result.Dataset!.Plots[0];
        Assert.Equal([-50, 0, 50, 100], plot.Scale!.ToArray());
        Assert.Equal([0.23, 0.73, 1.23, 1.73], plot.Find("V(out)")!.ToArray().Select(v => Math.Round(v, 3)));
    }
}
