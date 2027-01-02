using Melange.Analysis;
using Melange.Application.Export;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Formats.LTspice.Schematics;
using Melange.Formats.LTspice.Symbols;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;

namespace Melange.Application.Tests;

public sealed class LTspiceExportTests : IDisposable
{
    private static readonly LTspiceDialect Dialect = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("melange-export-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("audio-amplifier")]
    [InlineData("buck-converter")]
    [InlineData("butterworth-filter")]
    [InlineData("opamp-stability")]
    [InlineData("rc-lowpass")]
    [InlineData("ring-oscillator")]
    [InlineData("rlc-resonance")]
    [InlineData("transistor-curves")]
    public void LTspice_makes_the_same_circuit_of_a_sample(string sample)
    {
        var (session, _) = DocumentSession.Open(Path.Combine(Root(), "samples", sample, sample + ".mproj"));

        Assert.All(Export(session!.Project).Report, d => Assert.Equal(LTspiceExport.ToleranceCode, d.Code));
        AssertSameCircuit(session.Project);
    }

    [Fact]
    public void An_imported_schematic_goes_back_to_the_same_circuit()
    {
        var samples = Path.Combine(Root(), "samples", "ltspice-import");
        var original = Directory.GetFiles(samples).ToDictionary(f => Path.GetFileName(f), File.ReadAllText, StringComparer.OrdinalIgnoreCase);
        var (session, _) = ProjectImport.FromLTspice(Path.Combine(samples, "two-stage-filter.asc"), Catalog());

        var export = Export(session.Project);

        Assert.Empty(export.Report);
        AssertSameCircuit(session.Project);
        var before = new LTspiceNetlister(original, Installed).Parts("two-stage-filter").ToDictionary(p => p.Name);
        var after = new LTspiceNetlister(Files(export), Installed).Parts("export").ToDictionary(p => p.Name);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.All(before.Values.Where(p => p.Name[0] != 'X'), p => Assert.Equal(p.Rest, after[p.Name].Rest));

        var first = AscReader.Read(original["two-stage-filter.asc"]);
        var second = AscReader.Read(export.Files[0].Text);
        Assert.Equal(first.Wires.ToHashSet(), second.Wires.ToHashSet());
        Assert.Equal(first.Symbols.Select(s => (s.Position, s.Orientation)).ToHashSet(), second.Symbols.Select(s => (s.Position, s.Orientation)).ToHashSet());
        Assert.Equal(first.Flags.Select(f => (f.Position, f.Name)).ToHashSet(), second.Flags.Select(f => (f.Position, f.Name)).ToHashSet());
    }

    [Theory]
    [InlineData("nmos", "SYMATTR Value UHF\nSYMATTR Prefix X", "XM1", "UHF")]
    [InlineData("nmos", "SYMATTR Value MYFET\nSYMATTR Prefix MN", "M1", "MYFET")]
    [InlineData("ind", "SYMATTR Value Hc=16. Bs=.44 Br=.10 A=0.0000251 Lm=0.0198 Lg=0.0006858 N=1000", "LM1", "Hc=16. Bs=.44 Br=.10 A=0.0000251 Lm=0.0198 Lg=0.0006858 N=1000")]
    [InlineData("res", "SYMATTR Value R=V(a)*2", "RM1", "R=V(a)*2")]
    public void An_imported_part_with_syntax_of_its_own_goes_back_as_it_was(string symbol, string attributes, string name, string rest)
    {
        var asc = Path.Combine(_folder, "part.asc");
        File.WriteAllText(asc, $"Version 4\nSHEET 1 880 680\nSYMBOL {symbol} 0 0 R0\nSYMATTR InstName M1\n{attributes}\n");
        var (session, _) = ProjectImport.FromLTspice(asc, Catalog());

        var export = Export(session.Project);

        Assert.Empty(export.Report);
        AssertSameCircuit(session.Project);
        var part = Assert.Single(new LTspiceNetlister(Files(export), Installed).Parts("export"));
        Assert.Equal((name, rest), (part.Name.Replace("§", "", StringComparison.Ordinal), part.Rest));
    }

    [Fact]
    public void Every_orientation_keeps_its_connections()
    {
        var sheet = new Sheet(ObjectId.NewId(), "Main");
        for (var i = 0; i < Orientation.All.Count; i++)
        {
            var part = Part("melange-basic:npn", $"Q{i + 1}", 400 * i, 0) with { Orientation = Orientation.All[i] };
            sheet = sheet.With([part, .. "cbe".Select((name, pin) => new NetLabel(ObjectId.NewId(), PinOf(part, pin), $"{name}{i}"))]);
        }

        AssertSameCircuit(Project(sheet));
        Assert.Equal(["c5", "b5", "e5"], new LTspiceNetlister(Files(Export(Project(sheet))), Installed).Parts("export").Single(p => p.Name == "Q6").Nodes);
    }

    [Fact]
    public void Several_top_sheets_become_one_that_is_still_connected()
    {
        var one = new Sheet(ObjectId.NewId(), "One").With(
        [
            Part("melange-basic:resistor", "R1", 0, 0, ("value", "1k")),
            new GlobalOrLocal("shared", 0, 0).Port(),
            new GlobalOrLocal("local", 0, 64).Label(),
        ]);
        var two = new Sheet(ObjectId.NewId(), "Two").With(
        [
            Part("melange-basic:resistor", "R2", 0, 0, ("value", "2k")),
            new GlobalOrLocal("shared", 0, 0).Port(),
            new GlobalOrLocal("local", 0, 64).Label(),
        ]);
        var project = Project(one, two);

        AssertSameCircuit(project);
        Assert.Contains(Export(project).Report, d => d.Code == LTspiceExport.SheetsCode);
    }

    [Fact]
    public void Names_inside_a_block_stay_apart_and_match_its_pins()
    {
        // The local x is not the global one, and "in 1" is not a name LTspice knows.
        var inner = new Sheet(ObjectId.NewId(), "Inner").With(
        [
            Part("melange-basic:resistor", "R1", 0, 0, ("value", "1k")),
            Part("melange-basic:resistor", "R2", 160, 0, ("value", "2k")),
            new Port(ObjectId.NewId(), new GridPoint(0, 0), "in 1"),
            new NetLabel(ObjectId.NewId(), new GridPoint(0, 0), "same"),
            new NetLabel(ObjectId.NewId(), new GridPoint(0, 64), "x"),
            new NetLabel(ObjectId.NewId(), new GridPoint(160, 0), "x", LabelScope.Global),
            new NetLabel(ObjectId.NewId(), new GridPoint(160, 64), "0"),
        ]);
        var top = new Sheet(ObjectId.NewId(), "Top").With([new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(inner.Id), "X1", new GridPoint(0, 0))]);

        var files = Files(Export(Project(top, inner)));
        var netlister = new LTspiceNetlister(files, Installed);
        var parts = netlister.Parts("export-Inner");

        Assert.Equal([netlister.Symbol("export-Inner").Pins.Single().Attributes["PinName"], "x_2"], parts[0].Nodes);
        Assert.Equal(["x", "0"], parts[1].Nodes);
        Assert.Contains("!.global x", files["export.asc"], StringComparison.Ordinal);
    }

    [Fact]
    public void Sweeps_with_one_value_become_that_value()
    {
        var sheet = new Sheet(ObjectId.NewId(), "Main").With(
        [
            Part("melange-basic:voltage", "V1", 0, 0, ("value", "10"), ("ac", "1")),
            Part("melange-basic:resistor", "R1", 160, 0, ("value", "{Rload}")),
            new Directive(ObjectId.NewId(), new GridPoint(0, 200), ".param Rload=2k"),
        ]);
        var project = Project(sheet) with
        {
            Profiles =
            [
                new SimulationProfile("OP", new OperatingPoint())
                {
                    Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "Rload", [3e3]), ParameterSweep.List(SweepTargetKind.Source, "V1", [5]), ParameterSweep.List(SweepTargetKind.Source, "temp", [85])],
                },
            ],
        };

        var export = Export(project);

        var text = Files(export)["export.asc"];
        Assert.Contains("!.param Rload=3k", text, StringComparison.Ordinal);
        Assert.Contains("!.temp 85", text, StringComparison.Ordinal);
        Assert.Contains("SYMATTR Value 5\nSYMATTR Value2 AC 1", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain(".step", text, StringComparison.Ordinal);
        Assert.Equal(3, export.Report.Count(d => d.Code == LTspiceExport.ValueCode));
    }

    [Fact]
    public void Profiles_become_directives_and_comments_that_import_reads_back()
    {
        var (session, _) = RcProject.Create(_folder);
        var project = session.Project with
        {
            Profiles =
            [
                new SimulationProfile("Transient", new Tran(new Time(5e-3))),
                new SimulationProfile("Bode", new Ac(AcSweepType.Decade, 20, new Frequency(1), new Frequency(1e6))),
            ],
            ActiveProfile = "Bode",
        };

        var export = Export(project);
        var texts = AscReader.Read(export.Files[0].Text).Texts;
        Assert.Contains(texts, t => t.IsDirective && t.Text == ".ac dec 20 1 1meg");
        Assert.Contains(texts, t => !t.IsDirective && t.Text == "tran 5m");

        export.Write(_folder);
        var (imported, _) = ProjectImport.FromLTspice(Path.Combine(_folder, "export.asc"), Catalog());
        Assert.Equal([new Ac(AcSweepType.Decade, 20, new Frequency(1), new Frequency(1e6)), new Tran(new Time(5e-3))], imported.Profiles.Select(p => p.Analysis));
        Assert.IsType<Ac>(imported.ActiveProfile!.Analysis);
    }

    [Fact]
    public void Couplings_become_directives_that_import_reads_back()
    {
        var (one, two) = (Part("melange-basic:inductor", "L1", 0, 0, ("value", "1m")), Part("melange-basic:inductor", "L2", 200, 0, ("value", "4m")));
        var sheet = new Sheet(ObjectId.NewId(), "Main") { Couplings = [new(ObjectId.NewId(), "K1", [one.Id, two.Id], "0.99")] }.With([one, two]);

        var export = Export(Project(sheet));
        Assert.Contains(AscReader.Read(export.Files[0].Text).Texts, t => t.IsDirective && t.Text == "K1 L1 L2 0.99");

        export.Write(_folder);
        var imported = ProjectImport.FromLTspice(Path.Combine(_folder, "export.asc"), Catalog()).Session.Schematic.Sheets[0];
        var coupling = Assert.Single(imported.Couplings);
        Assert.Equal(("K1", "0.99"), (coupling.Name, coupling.Coefficient));
        Assert.Equal(["L1", "L2"], coupling.Inductors.Select(id => imported.Get<ComponentInstance>(id).Designator));
        Assert.DoesNotContain(imported.Directives, d => d.Text.StartsWith('K'));
    }

    [Fact]
    public void A_net_without_a_label_that_a_directive_names_gets_one()
    {
        var (session, _) = RcProject.Create(_folder);
        var sheet = session.Schematic.Sheets[0];
        var node = Elaborate(session.Project).Elements.Single(e => e.Name == "R1").Nodes[0];
        var project = session.Project with
        {
            Schematic = session.Schematic.ReplaceSheet(sheet.With([new Directive(ObjectId.NewId(), new GridPoint(0, 300), $".ic V({node})=1")])),
        };

        Assert.Contains(AscReader.Read(Export(project).Files[0].Text).Flags, f => f.Name == node);
        AssertSameCircuit(project);
    }

    [Fact]
    public void What_LTspice_cannot_have_is_reported()
    {
        var sheet = new Sheet(ObjectId.NewId(), "Main").With(
        [
            Part("nowhere:thing", "U1", 0, 0),
            Part("melange-basic:resistor", "R1", 0, 200, ("value", "1k"), ("tol", "5%")),
            new NetLabel(ObjectId.NewId(), new GridPoint(0, 200), "a b"),
        ]);

        var export = Export(Project(sheet));

        Assert.Equal([LTspiceExport.SkippedCode, LTspiceExport.RenamedCode, LTspiceExport.ToleranceCode], export.Report.Select(d => d.Code).OrderBy(c => c != LTspiceExport.SkippedCode).ThenBy(c => c, StringComparer.Ordinal));
        Assert.Contains("SYMATTR Value 1k\n", export.Files[0].Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_function_block_is_left_out_and_reported()
    {
        var export = Export(Project(new Sheet(ObjectId.NewId(), "Main").With([Part("melange-basic:gain", "A1", 0, 0), Part("melange-basic:resistor", "R1", 0, 200, ("value", "1k"))])));

        Assert.StartsWith("A1 is left out: LTspice has no symbol for a function block.", Assert.Single(export.Report, d => d.Code == LTspiceExport.SkippedCode).Message, StringComparison.Ordinal);
        Assert.DoesNotContain("A1", export.Files[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_logic_part_is_left_out()
    {
        var export = Export(Project(new Sheet(ObjectId.NewId(), "Main").With([Part("melange-basic:nand", "A1", 0, 0), Part("melange-basic:resistor", "R1", 0, 200, ("value", "1k"))])));

        Assert.StartsWith("A1 is left out: logic parts cannot be exported yet.", Assert.Single(export.Report, d => d.Code == LTspiceExport.SkippedCode).Message, StringComparison.Ordinal);
        Assert.DoesNotContain("A1", export.Files[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_adc_is_left_out()
    {
        var export = Export(Project(new Sheet(ObjectId.NewId(), "Main").With([Part("melange-basic:adc", "A1", 0, 0), Part("melange-basic:resistor", "R1", 0, 200, ("value", "1k"))])));

        Assert.StartsWith("A1 is left out: LTspice has no converter between a voltage and a number on a bus.", Assert.Single(export.Report, d => d.Code == LTspiceExport.SkippedCode).Message, StringComparison.Ordinal);
        Assert.DoesNotContain("A1", export.Files[0].Text, StringComparison.Ordinal);
    }

    /// <summary>Buses with and without a label, tapped and through blocks: LTspice sees them only where there are labels.</summary>
    [Fact]
    public void Buses_are_the_same_circuit_in_LTspice()
    {
        static Wire W(int x1, int y1, int x2, int y2) => new(ObjectId.NewId(), new GridPoint(x1, y1), new GridPoint(x2, y2));
        static NetLabel L(string name, int x, int y) => new(ObjectId.NewId(), new GridPoint(x, y), name);
        static BusTap T(string nets, int x, int y) => new(ObjectId.NewId(), new GridPoint(x, y), new GridPoint(x + 16, y + 16), nets);
        static ComponentInstance R(string name, int x, int y) => Part("melange-basic:resistor", name, x, y, ("value", "1k"));
        var inner = new Sheet(ObjectId.NewId(), "Inner").With(
        [
            new Port(ObjectId.NewId(), new GridPoint(0, 0), "in[3:0]", PortDirection.Input), W(0, 0, 400, 0), T("2", 100, 0), T("0", 200, 0), R("R1", 116, 16), R("R2", 216, 16), L("x", 216, 80),
            new Port(ObjectId.NewId(), new GridPoint(0, 400), "out[3:0]", PortDirection.Output), L("out[1]", 116, 80), L("out[3]", 500, 0), R("R3", 500, 0), L("x", 500, 64),
        ]);
        ComponentInstance Block(string name, int x) => new(ObjectId.NewId(), ComponentRef.ForSheet(inner.Id), name, new GridPoint(x, 0));
        var main = new Sheet(ObjectId.NewId(), "Main").With(
        [
            L("D[7:0]", -400, 0), W(-400, 0, -100, 0), T("7:4", -400, 0), W(-384, 16, -384, 200), R("R9", -384, 400), L("D[6]", -384, 400), T("3:0", -100, 0), W(-84, 16, -84, 48), W(-84, 48, 0, 48), W(0, 48, 0, 0),
            Block("X1", 0), W(160, 0, 320, 0), Block("X2", 320), // nothing names the bus between them, nor the one after X2
            T("3", 240, 0), R("R4", 256, 16), R("R5", 1000, 0), R("R6", 1000, 64),
        ]);
        var project = new Project("buses") { Schematic = SchematicDocument.Empty.AddSheet(main).AddSheet(inner), Profiles = [new SimulationProfile("op", new OperatingPoint()) { Measurements = [] }] };

        var export = Export(project);

        Assert.DoesNotContain(export.Report, d => d.Severity > Melange.Core.Diagnostics.DiagnosticSeverity.Info);
        AssertSameCircuit(project);
        var asc = AscReader.Read(export.Files[0].Text);
        Assert.Equal(3, asc.BusTaps.Length);
        Assert.Contains(asc.Flags, f => f.Name == "D[7:4]");
        Assert.Contains(asc.Flags, f => f.Name == "bus1[3]");
    }

    private const string BusTop = """
        Version 4.1
        SHEET 1 1680 680
        WIRE 400 0 0 0
        WIRE 160 64 160 16
        WIRE 1000 0 800 0
        BUSTAP 176 0 160 16
        FLAG 0 0 D[0:3]
        FLAG 160 64 D[1]
        FLAG 160 144 0
        FLAG 400 32 EN
        FLAG 560 64 EN
        FLAG 560 144 0
        FLAG 800 0 Q[3:0]
        FLAG 1000 32 EN
        FLAG 320 64 Q[3]
        FLAG 320 144 0
        SYMBOL res 144 48 R0
        SYMATTR InstName R1
        SYMATTR Value 1k
        SYMBOL res 304 48 R0
        SYMATTR InstName R4
        SYMATTR Value 1k
        SYMBOL voltage 560 48 R0
        SYMATTR InstName V1
        SYMATTR Value 1
        SYMBOL child 400 0 R0
        SYMATTR InstName X1
        SYMBOL child 1000 0 R0
        SYMATTR InstName X2
        TEXT 0 300 Left 2 !.op
        """;

    private const string BusChild = """
        Version 4.1
        SHEET 1 880 680
        WIRE 0 0 -64 0
        WIRE 64 64 32 64
        WIRE 64 160 32 160
        FLAG -64 0 D[0:3]
        IOPIN -64 0 BiDir
        FLAG 64 144 0
        FLAG 64 64 D[0]
        FLAG 224 64 D[3]
        FLAG 224 144 0
        FLAG 384 64 EN
        IOPIN 384 64 In
        FLAG 384 144 0
        SYMBOL res 48 48 R0
        SYMATTR InstName R1
        SYMATTR Value 1k
        SYMBOL res 208 48 R0
        SYMATTR InstName R2
        SYMATTR Value 2k
        SYMBOL res 368 48 R0
        SYMATTR InstName R3
        SYMATTR Value 3k
        """;

    private const string BusChildSymbol = """
        Version 4
        SymbolType BLOCK
        RECTANGLE Normal 96 64 0 -32
        WINDOW 0 48 -40 Bottom 2
        PIN 0 0 LEFT 8
        PINATTR PinName D[0:3]
        PINATTR SpiceOrder 1
        PIN 0 32 LEFT 8
        PINATTR PinName EN
        PINATTR SpiceOrder 2
        """;

    /// <summary>LTspice 26.2.1 gives <c>X§X1 D[0] D[1] D[2] D[3] EN child</c> and <c>X§X2 Q[3] Q[2] Q[1] Q[0] EN child</c> for this schematic.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // The nets of the pin only have labels of their own.
    public void A_bus_of_an_LTspice_schematic_comes_and_goes_back(bool hasBusLabel)
    {
        File.WriteAllText(Path.Combine(_folder, "top.asc"), BusTop);
        File.WriteAllText(Path.Combine(_folder, "child.asc"), hasBusLabel ? BusChild : BusChild.Replace("FLAG -64 0 D[0:3]\n        IOPIN -64 0 BiDir\n".Replace("        ", "", StringComparison.Ordinal), "", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(_folder, "child.asy"), BusChildSymbol);

        var (session, report) = ProjectImport.FromLTspice(Path.Combine(_folder, "top.asc"), Catalog());

        Assert.DoesNotContain(report, d => d.Severity > Melange.Core.Diagnostics.DiagnosticSeverity.Info);
        var tap = Assert.Single(session.Project.Schematic.Sheets[0].Taps);
        Assert.Equal((new GridPoint(176, 0), new GridPoint(160, 16), null), (tap.BusEnd, tap.NetEnd, tap.Nets));
        var document = Elaborate(session.Project);
        var ports = Assert.Single(document.Subcircuits).Ports;
        string[] Nodes(string name) => [.. document.Elements.Single(e => e.Name.EndsWith(name, StringComparison.Ordinal)).Nodes.Zip(ports).OrderBy(n => n.Second, StringComparer.Ordinal).Select(n => n.First)];
        Assert.Equal(["D[0]", "D[1]", "D[2]", "D[3]", "EN"], Nodes("X1"));
        Assert.Equal(["Q[3]", "Q[2]", "Q[1]", "Q[0]", "EN"], Nodes("X2"));
        Assert.Equal(["D[0]", "D[1]", "D[2]", "D[3]", "EN"], ports.Order(StringComparer.Ordinal));
        AssertSameCircuit(session.Project);
        Assert.Equal(AscReader.Read(BusTop).BusTaps, AscReader.Read(Export(session.Project).Files[0].Text).BusTaps);
    }

    [Fact]
    public void Parasitics_LTspice_has_are_exported_and_those_of_a_resistor_reported()
    {
        var sheet = new Sheet(ObjectId.NewId(), "Main").With(
        [
            Part("melange-basic:capacitor", "C1", 0, 0, ("value", "1u"), ("rser", "10m"), ("lser", "1n")),
            Part("melange-basic:resistor", "R1", 0, 200, ("value", "1k"), ("lser", "5n")),
        ]);

        var export = Export(Project(sheet));

        Assert.Equal("R1: series inductance (5n) is not carried over.", Assert.Single(export.Report, d => d.Code == LTspiceExport.ValueCode).Message);
        Assert.Contains("SYMATTR Value2 Rser=10m Lser=1n\n", export.Files[0].Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Text_is_in_the_Windows_code_page_which_LTspice_reads()
    {
        var sheet = new Sheet(ObjectId.NewId(), "Main").With([new TextItem(ObjectId.NewId(), new GridPoint(0, 0), "© 10 µF, 5 Ω, 雪\nsecond \\n line")]);
        var export = Export(Project(sheet));
        export.Write(_folder);

        // UTF-16 does not open in LTspice 26, and UTF-8 shows µ as Âµ.
        var bytes = File.ReadAllBytes(Path.Combine(_folder, "export.asc"));
        Assert.Equal((byte)'V', bytes[0]);
        Assert.Contains((byte)0xB5, bytes);
        Assert.DoesNotContain((byte)0xC2, bytes);
        Assert.Equal("© 10 µF, 5 Ohm, ?\nsecond \\n line", AscReader.Read(bytes).Texts[0].Text);
        Assert.EndsWith(": Ω雪", Assert.Single(export.Report, d => d.Code == LTspiceExport.CharactersCode).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_other_peoples_files_are_conflicts()
    {
        var (session, _) = RcProject.Create(_folder);
        var export = Export(session.Project);
        Assert.Empty(export.Conflicts(_folder));

        export.Write(_folder);
        Assert.Empty(export.Conflicts(_folder));

        File.WriteAllText(Path.Combine(_folder, "melange-resistor.asy"), "mine");
        Assert.Equal(["melange-resistor.asy"], export.Conflicts(_folder));
    }

    private static LTspiceExportResult Export(Project project) => LTspiceExport.Create(project, Catalog(), Dialect, "export");

    private static NetlistDocument Elaborate(Project project) =>
        new Elaborator(Catalog()).Elaborate(project.Schematic, new SimulationProfile("Any", new OperatingPoint()), "any", Dialect).Document;

    /// <summary>
    /// The netlist LTspice makes of the exported files has the parts, values and connections of Melange's own. Only the
    /// numbers of nets without a name may differ.
    /// </summary>
    private static void AssertSameCircuit(Project project)
    {
        var document = Elaborate(project);
        var ltspice = new LTspiceNetlister(Files(Export(project)), Installed);
        Same(document.Elements, "export");
        foreach (var block in document.Subcircuits)
        {
            Same(block.Elements, "export-" + block.Name);
            var symbol = ltspice.Symbol("export-" + block.Name);
            Assert.Equal(block.Ports, symbol.Pins.SelectMany(p => BusName.TryParse(p.Name, out var bus) ? bus.Nets : [p.Name!]));
        }

        void Same(IEnumerable<NetlistElement> elements, string schematic)
        {
            var actual = ltspice.Parts(schematic).ToDictionary(p => p.Name);
            var nodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var expected = elements.ToList();
            Assert.Equal(expected.Select(e => e.Name).Order(), actual.Keys.Order());
            foreach (var element in expected)
            {
                var line = element.Definition.Render(element.Origin.Object, element.Name, element.Nodes, element.Properties, Dialect.Id).Text!.Split(' ', 2)[1];
                var part = actual[element.Name];
                foreach (var node in part.Nodes)
                {
                    var word = line.Split(' ', 2);
                    if (!nodes.TryAdd(node, word[0]))
                    {
                        Assert.Equal(nodes[node], word[0]);
                    }

                    Assert.True(node[0] == '?' || (node.StartsWith("bus", StringComparison.Ordinal) && word[0][0] == 'N') || node.Equals(word[0], StringComparison.OrdinalIgnoreCase), $"{element.Name}: {node} is not {word[0]}");
                    line = word.Length > 1 ? word[1] : "";
                }

                if (element.Name[0] != 'X' || element.BlockSheet is null)
                {
                    Assert.Equal(line, part.Rest);
                    continue;
                }

                // LTspice gets every parameter, Melange writes only those that differ from the block's.
                var words = line.Split(' ');
                Assert.StartsWith("export-" + words[0], part.Rest, StringComparison.Ordinal);
                Assert.All(words.Skip(1), w => Assert.Contains(w, part.Rest.Split(' ')));
            }

            Assert.Equal(nodes.Count, nodes.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
    }

    private static Dictionary<string, string> Files(LTspiceExportResult export) => export.Files.ToDictionary(f => f.Name, f => f.Text, StringComparer.OrdinalIgnoreCase);

    private static AsySymbol Installed(string name)
    {
        var part = new LTspicePrimitives().LoadDefinition(name)!;
        var prefix = name is "npn" or "pnp" ? "Q" + name[0] : name is "nmos" or "pmos" ? "M" + name[0] : part.SpicePrefix;
        return new AsySymbol("CELL", [], [], [], new Dictionary<string, string> { ["Prefix"] = prefix.ToUpperInvariant() },
            [.. part.Pins.Select((p, i) => new AsyPin(p.Position, new AsyAlignment("NONE"), 0, new Dictionary<string, string> { ["SpiceOrder"] = $"{i + 1}" }))], []);
    }

    private static LibraryCatalog Catalog()
    {
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(new LTspicePrimitives());
        return catalog;
    }

    private static Project Project(params Sheet[] sheets) => new("export") { Schematic = sheets.Aggregate(SchematicDocument.Empty, (d, s) => d.AddSheet(s)) };

    private static ComponentInstance Part(string reference, string designator, int x, int y, params (string, string)[] properties) =>
        new(ObjectId.NewId(), ComponentRef.Parse(reference), designator, new GridPoint(x, y)) { Properties = PropertyBag.Create(properties) };

    private static GridPoint PinOf(ComponentInstance part, int pin) =>
        part.Orientation.Apply(Catalog().Find(part.Definition.ToString())!.Pins[pin].Position) + part.Position;

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Melange.slnx")))
        {
            folder = folder.Parent!;
        }

        return folder.FullName;
    }

    private sealed record GlobalOrLocal(string Name, int X, int Y)
    {
        public Port Port() => new(ObjectId.NewId(), new GridPoint(X, Y), Name, PortDirection.Bidirectional);

        public NetLabel Label() => new(ObjectId.NewId(), new GridPoint(X, Y), Name);
    }
}
