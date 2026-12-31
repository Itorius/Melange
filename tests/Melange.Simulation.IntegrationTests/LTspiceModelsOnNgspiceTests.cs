using Melange.Analysis;
using Melange.Application;
using Melange.Core;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Results;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>LTspice's models in the installed ngspice. Skipped where ngspice, or the LTspice a test needs, is not installed.</summary>
[Trait("Requires", "ngspice")]
public sealed class LTspiceModelsOnNgspiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-integration", Guid.NewGuid().ToString("N"));
    private readonly LibraryCatalog _catalog = LibraryCatalog.CreateBasic();
    private readonly List<SheetObject> _objects = [];

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>A part with a label on each pin.</summary>
    private void Part(string reference, string designator, string[] nets, params (string, string)[] properties)
    {
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse(reference), designator, new(_objects.Count * 1000, 0)) { Properties = PropertyBag.Create(properties) };
        _objects.Add(part);
        foreach (var (pin, net) in _catalog.Find(reference)!.Pins.Zip(nets))
        {
            _objects.Add(new NetLabel(ObjectId.NewId(), part.Position + pin.Position, net));
        }
    }

    private void Voltage(string net, string value) => Part("melange-basic:voltage", "V" + net, [net, "0"], ("value", value));

    private async Task<Dataset> RunAsync(ISimulatorBackend backend, SimulationAnalysis analysis)
    {
        var installation = (await backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, $"{backend.DisplayName} is not installed.");
        var sheet = new Sheet(ObjectId.NewId(), "Main").With(_objects);
        var session = DocumentSession.New(new Project("models") { Schematic = SchematicDocument.Empty.AddSheet(sheet), Profiles = [new SimulationProfile("Run", analysis)] });
        session.Save(Path.Combine(_folder, backend.Id, "models.mproj"));
        var result = await new SimulationService(new NetlistService(_catalog)).RunAsync(session, "Run", backend, installation!, new SimulationRunOptions(TimeSpan.FromMinutes(2)), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Outcome.Succeeded, $"{result.Outcome.Message}\n{string.Join('\n', result.Diagnostics)}\n{result.Netlist.Artifact.Text}");
        return result.Dataset!;
    }

    private void Write(string name, string text)
    {
        var path = Path.Combine(_folder, "lib", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Models made for this test. The curves were measured in LTspice 26.2.1.</summary>
    [Fact]
    public async Task Idealized_parts_have_the_curves_they_have_in_LTspice()
    {
        const string Source = """
            .subckt Curves in diode limited load gm ota smooth level2 even oneway product pspice capped negative steep nmos pmos table
            D6 in negative D6
            .model D6 D(Ron=100 Roff=1T Vfwd=.2 epsilon=-.1)
            D7 in steep D7
            .model D7 D(Ron=100 Roff=10k Vfwd=.2 epsilon=.1 ilimit=1u)
            M1 nmos one low low MN
            M2 pmos low one one MP m=2
            V3 low 0 1.5
            .model MN VDMOS(Vto=-1.2 kp=30m lambda=.1 is=0)
            .model MP VDMOS(pchan Vto=1.2 kp=30m mtriode=.5 is=0)
            D5 capped in D5
            .model D5 D(Ron=10 Roff=100 Vrev=0 revilimit=10u)
            S4 one pspice (in,0) S4
            .model S4 VSWITCH(Ron=1 Roff=100k Von=.6 Voff=-.1)
            D1 in diode DD
            D2 in limited DL
            D3 in even DE
            I1 in load 1m load
            G1 0 gm in 0 1m dir=1 vto=.1
            A1 0 in 0 0 0 0 ota 0 OTA g=1m iout=100u vhigh=1e308 vlow=-1e308
            A2 in 0 in 0 0 0 product 0 OTA g=1m linear ref=.05
            S3 oneway none1 one 0 S3
            V2 none1 0 1.5
            .model S3 SW(level=2 Ron=2 Roff=1G Vt=-100 Vh=-1m oneway vser=.7 ilimit=1 epsilon=.5)
            S1 one smooth in 0 SM
            S2 one level2 in 0 S2
            V1 one 0 1
            B1 table 0 V=table(V(in),0,0,.5,1,1,3)+limit(V(in),1,2)+uplim(V(in),.3,.1)
            .model DD D(Ron=1 Roff=1T Vfwd=.2 epsilon=.1)
            .model DL D(Ron=1 Roff=1T Vfwd=.2 ilimit=10m)
            .model DE D(Ron=2 Roff=1 Vfwd=.1)
            .model SM SW(Ron=1 Roff=1Meg Vt=.25 Vh=-.1)
            .model S2 SW(level=2 Ron=1 Roff=1Meg Vt=.15 Vh=-.1)
            .ends

            """;
        string[] outputs = ["diode", "limited", "load", "gm", "ota", "smooth", "level2", "even", "oneway", "product", "pspice", "capped", "negative", "steep", "nmos", "pmos"];
        Write("sub/curves.lib", Source);
        Write("sym/Curves.asy", $"Version 4\nSymbolType CELL\nSYMATTR Prefix X\nSYMATTR Value Curves\nSYMATTR ModelFile curves.lib\n{string.Concat(((string[])["in", .. outputs, "table"]).Select((p, i) => $"PIN {i * 16} 0 NONE 0\nPINATTR PinName {p}\nPINATTR SpiceOrder {i + 1}\n"))}");
        _catalog.Add(new LTspiceLibrarySource(Path.Combine(_folder, "lib")));
        var library = new LTspiceModelLibrary(Path.Combine(_folder, "lib"));
        Voltage("in", "0.25");
        Part("ltspice:Curves", "X1", ["in", .. outputs, "table"]);

        Part("melange-basic:resistor", "R1", ["table", "0"], ("value", "1k"));

        // Every output is held at 0 V, so what flows in there is the current of the part.
        foreach (var output in outputs)
        {
            Voltage(output, "0");
        }

        using var data = await RunAsync(new NgspiceBackend(HostEnvironment.Current, null, () => library), new OperatingPoint());

        var plot = data.Plots[0];
        double Current(string output) => plot.Find($"I(V{output})")![0];
        Assert.Equal(0.05 * 0.05 / 0.2, Current("diode"), 1e-6);
        Assert.Equal(0.01 * Math.Tanh(0.05 / 0.01), Current("limited"), 1e-6);
        Assert.Equal(1e-3 * 0.75, Current("load"), 1e-8);
        Assert.Equal(1e-3 * 0.15 * 0.15, Current("gm"), 1e-9);
        Assert.Equal(1e-4 * Math.Tanh(2.5), Math.Abs(Current("ota")), 1e-8);
        Assert.Equal(0.1 + (0.15 / 2), Current("even"), 1e-6);
        Assert.Equal(0.267, Current("oneway"), 5e-4);
        Assert.Equal(1e-3 * 0.2 * 0.25, Math.Abs(Current("product")), 1e-9);
        Assert.Equal(0.03 * (1 + (0.1 * 1.5)) * 1.5 * (2.2 - (1.5 / 2)), Math.Abs(Current("nmos")), 1e-6);
        Assert.Equal(2 * 0.03 * 0.5 * (0.7 - (0.5 / 2)), Math.Abs(Current("pmos")), 1e-6);
        Assert.Equal(0.05 / 100, Current("negative"), 1e-8);
        Assert.Equal((0.2 + 0.05 - (0.05 * 0.05 / 0.2)) / 10e3, Current("steep"), 1e-9);
        Assert.Equal(1e-5, Math.Abs(Current("capped")), 1e-9);
        Assert.Equal(1 / 316.2, Current("pspice"), 1e-6);
        Assert.Equal(1e-3, Current("smooth"), 1e-6);
        Assert.Equal(1e-3 * Math.Exp(Math.Log(1e6) / 4), Current("level2"), 1e-5);
        Assert.Equal(0.5 + 1 + 0.2 + (0.1 * (1 - Math.Exp(-0.5))), plot.Find("V(table)")![0], 1e-6);
    }

    /// <summary>Points on the edges, 1 us after an input goes to 1 V, and 1 us after it goes back at 6 us; measured in LTspice 26.2.1.</summary>
    [Fact]
    public async Task Schmitt_triggers_and_gates_switch_as_in_LTspice()
    {
        const string Source = """
            .subckt Logic a b slope inverted tau late and xor clamp
            A1 a 0 0 0 0 0 slope 0 SCHMITT vt=.5 vh=.1 trise=1u
            A2 a 0 0 0 0 inverted 0 0 SCHMITT vt=.5 vh=.1 trise=1u tfall=2u vhigh=5 vlow=1
            A3 a 0 0 0 0 0 tau 0 SCHMITT vt=.5 vh=.1 tau=1u
            A4 a 0 0 0 0 0 late 0 SCHMITT vt=.5 vh=.1 td=1u
            A5 a b 0 0 0 0 and 0 AND
            A6 a b 0 0 0 0 xor 0 XOR rout=1k cout=1n
            A7 a b 0 0 0 0 clamp 0 VARISTOR
            I7 0 clamp 1
            .ends

            """;
        string[] pins = ["a", "b", "slope", "inverted", "tau", "late", "and", "xor", "clamp"];
        Write("sub/logic.lib", Source);
        Write("sym/Logic.asy", $"Version 4\nSymbolType CELL\nSYMATTR Prefix X\nSYMATTR Value Logic\nSYMATTR ModelFile logic.lib\n{string.Concat(pins.Select((p, i) => $"PIN {i * 16} 0 NONE 0\nPINATTR PinName {p}\nPINATTR SpiceOrder {i + 1}\n"))}");
        _catalog.Add(new LTspiceLibrarySource(Path.Combine(_folder, "lib")));
        var library = new LTspiceModelLibrary(Path.Combine(_folder, "lib"));
        Voltage("a", "PULSE(0 1 1u 1n 1n 5u 20u)");
        Voltage("b", "0.3");
        Part("ltspice:Logic", "X1", pins);
        for (var i = 2; i < pins.Length; i++)
        {
            Part("melange-basic:resistor", $"R{i}", [pins[i], "0"], ("value", "1G"));
        }

        using var data = await RunAsync(new NgspiceBackend(HostEnvironment.Current, null, () => library), new Tran(new Time(9e-6), MaxStep: new Time(5e-9)));

        var plot = data.Plots[0];
        var time = plot.Scale!.ToArray(0, plot.Scale.Length);
        void Check(string net, double at, double expected)
        {
            var i = Array.FindIndex(time, t => t >= at * 1e-6);
            Assert.Equal(expected, plot.Find($"V({net})")![i], 0.01 * Math.Max(1, expected));
        }

        Check("slope", 1.5, 0.5);
        Check("slope", 2, 0.981);
        Check("slope", 6.5, 0.5);
        Check("inverted", 1.5, 4);
        Check("inverted", 5.9, 1);
        Check("tau", 2, 0.632);
        Check("tau", 3, 0.865);
        Check("late", 1.9, 0);
        Check("late", 2.1, 1);
        Check("late", 6.9, 1);
        Check("late", 7.1, 0);
        Check("and", 3, 0);
        Check("xor", 2, 0.632);
        Check("clamp", 0.5, 1.3);
        Check("clamp", 3, 1.7);
    }

    /// <summary>When the outputs change was measured in LTspice 26.2.1.</summary>
    [Fact]
    public async Task Flip_flops_keep_their_state_as_in_LTspice()
    {
        const string Source = """
            .subckt FlipFlops set reset clock latch half cleared started
            A1 set reset 0 0 0 0 latch 0 SRFLOP trise=10n
            A2 other 0 clock 0 0 other half 0 DFLOP trise=10n
            A3 0 0 clock 0 reset 0 cleared 0 DFLOP trise=10n
            A4 0 reset 0 0 0 0 started 0 SRFLOP ic=1
            .ends

            """;
        string[] pins = ["set", "reset", "clock", "latch", "half", "cleared", "started"];
        Write("sub/flops.lib", Source);
        Write("sym/FlipFlops.asy", $"Version 4\nSymbolType CELL\nSYMATTR Prefix X\nSYMATTR Value FlipFlops\nSYMATTR ModelFile flops.lib\n{string.Concat(pins.Select((p, i) => $"PIN {i * 16} 0 NONE 0\nPINATTR PinName {p}\nPINATTR SpiceOrder {i + 1}\n"))}");
        _catalog.Add(new LTspiceLibrarySource(Path.Combine(_folder, "lib")));
        var library = new LTspiceModelLibrary(Path.Combine(_folder, "lib"));
        Voltage("set", "PULSE(0 1 1u 1n 1n 5u 50u)");
        Voltage("reset", "PULSE(0 1 3u 1n 1n 1u 50u)");
        Voltage("clock", "PULSE(0 1 .5u 1n 1n 1u 2u)");
        Part("ltspice:FlipFlops", "X1", pins);
        for (var i = 3; i < pins.Length; i++)
        {
            Part("melange-basic:resistor", $"R{i}", [pins[i], "0"], ("value", "1G"));
        }

        using var data = await RunAsync(new NgspiceBackend(HostEnvironment.Current, null, () => library), new Tran(new Time(9e-6), MaxStep: new Time(5e-9)));

        var plot = data.Plots[0];
        var time = plot.Scale!.ToArray(0, plot.Scale.Length);
        void Check(string net, params (double At, double Expected)[] points) => Assert.All(points, p =>
            Assert.Equal(p.Expected, plot.Find($"V({net})")![Array.FindIndex(time, t => t >= p.At * 1e-6)], 0.01));

        // The reset wins, and the input that is still high sets it again.
        Check("latch", (0.9, 0), (2, 1), (3.5, 0), (4.5, 1), (8, 1));

        // Each rising edge changes it once.
        Check("half", (0.4, 0), (1, 1), (2.4, 1), (3, 0), (5, 1), (7, 0));

        // An end of the clear is no edge of the clock.
        Check("cleared", (0.4, 0), (1, 1), (2.9, 1), (3.1, 0), (4.4, 0), (4.6, 1));
        Check("started", (0.1, 1), (2.9, 1), (3.1, 0), (8, 0));
    }

    /// <summary>The same circuit on both, with models of the installed LTspice.</summary>
    [Fact]
    [Trait("Requires", "ltspice")]
    public async Task Stock_parts_give_what_they_give_in_LTspice()
    {
        var ltspice = new LTspiceBackend();
        var folder = (await ltspice.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault()?.LibraryFolder;
        Assert.SkipWhen(folder is null, "LTspice or its library is not installed.");
        _catalog.Add(new LTspiceLibrarySource(folder!));
        var library = new LTspiceModelLibrary(folder!);
        Voltage("vcc", "10");
        Voltage("s", "0");
        Part("melange-basic:resistor", "R1", ["s", "d"], ("value", "1k"));
        Part("melange-basic:diode", "D1", ["d", "0"], ("model", "1N4148"));
        Part("melange-basic:resistor", "R2", ["s", "b"], ("value", "10k"));
        Part("melange-basic:resistor", "R3", ["vcc", "c"], ("value", "1k"));
        Part("ltspice:npn", "Q1", ["c", "b", "0"], ("value", "2N3904"));

        var analysis = new DcSweep("Vs", 0, 5, 0.1);
        using var expected = await RunAsync(ltspice, analysis);
        using var found = await RunAsync(new NgspiceBackend(HostEnvironment.Current, null, () => library), analysis);

        foreach (var signal in new[] { "V(d)", "V(b)", "V(c)" })
        {
            var (a, b) = (expected.Plots[0].Find(signal)!, found.Plots[0].Find(signal)!);
            Assert.Equal(a.Length, b.Length);
            for (var i = 0; i < a.Length; i++)
            {
                Assert.Equal(a[i], b[i], 0.02);
            }
        }
    }
}
