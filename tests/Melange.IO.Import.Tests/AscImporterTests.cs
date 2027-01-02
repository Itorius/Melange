using Melange.Analysis;
using Melange.Core.Units;
using Melange.Application;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Formats.LTspice.Schematics;
using Melange.Library.Sources;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;

namespace Melange.IO.Import.Tests;

public sealed class AscImporterTests
{
    // Written by hand: V1 drives R1 (turned) into C1, as in an RC low-pass.
    private const string Rc = """
        Version 4
        SHEET 1 880 680
        WIRE 96 96 0 96
        WIRE 256 96 176 96
        WIRE 256 128 256 96
        WIRE 0 112 0 96
        FLAG 0 192 0
        FLAG 256 192 0
        FLAG 256 96 out
        IOPIN 256 96 Out
        FLAG 0 96 in
        SYMBOL voltage 0 96 R0
        SYMATTR InstName V1
        SYMATTR Value PULSE(0 1 0 1n 1n 5M 10m)
        SYMATTR Value2 AC 1
        SYMBOL res 192 80 R90
        WINDOW 0 0 56 VBottom 2
        SYMATTR InstName R1
        SYMATTR Value 1K
        SYMBOL cap 240 128 R0
        SYMATTR InstName C1
        SYMATTR Value 100n Rser=1M
        """;

    private static readonly LibraryCatalog Catalog = CreateCatalog();

    private static LibraryCatalog CreateCatalog()
    {
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(new LTspicePrimitives());
        return catalog;
    }

    private static ImportResult Import(string text, string? file = null, params string[] files) =>
        AscImporter.Import(AscReader.Read(text), "rc", Catalog, file, files.Contains);

    /// <summary>Imports <c>/work/top.asc</c> of a folder given as name and content of each file.</summary>
    private static ImportResult ImportFolder(params (string Name, string Text)[] files)
    {
        var contents = files.ToDictionary(f => Path.GetFullPath("/work/" + f.Name), f => System.Text.Encoding.UTF8.GetBytes(f.Text));
        var top = Path.GetFullPath("/work/top.asc");
        return AscImporter.Import(AscReader.Read(contents[top]), "top", Catalog, top, contents.ContainsKey, p => contents[p]);
    }

    private static Sheet SheetOf(ImportResult result) => Assert.Single(result.Project.Schematic.Sheets);

    private static string[] Netlist(ImportResult result, int profile = 0)
    {
        var netlist = new NetlistService(Catalog).Netlist(result.Project.Schematic, result.Project.Profiles[profile], new LTspiceDialect(), "t");
        Assert.DoesNotContain(netlist.Diagnostics, d => d.IsError);
        return netlist.Artifact.Text.TrimEnd().Split('\n');
    }

    [Fact]
    public void An_RC_filter_netlists_the_same_nodes_and_values()
    {
        var result = Import(Rc + "\nTEXT 0 240 Left 2 !.tran 0 20m 0 10u\n");

        Assert.Equal(
        [
            "* t",
            "C1 out 0 100n Rser=1M",
            "R1 out in 1K",
            "V1 in 0 PULSE(0 1 0 1n 1n 5m 10m) AC 1",
            ".tran 0 20m 0 10u",
            ".options plotwinsize=0",
            ".end",
        ], Netlist(result), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("ltspice", result.Project.PreferredSimulator);
        Assert.All(result.Report, d => Assert.Equal(DiagnosticSeverity.Info, d.Severity));
    }

    [Fact]
    public void Objects_keep_their_place_and_kind()
    {
        var sheet = SheetOf(Import(Rc + "\nFLAG 500 0 $G_VDD\nTEXT 8 16 Left 2 ;A note\\nin two lines\n"));

        var r1 = sheet.Components.Single(c => c.Designator == "R1");
        Assert.Equal((new GridPoint(192, 80), Orientation.R90, "ltspice:res"), (r1.Position, r1.Orientation, r1.Definition.ToString()));
        Assert.Equal(["GND1", "GND2"], sheet.Components.Where(c => c.Definition.Name == "ground").Select(c => c.Designator));
        Assert.Equal(("out", PortDirection.Output), (Assert.Single(sheet.Ports).Name, sheet.Ports.Single().Direction));
        Assert.Equal([("in", LabelScope.Local), ("$G_VDD", LabelScope.Global)], sheet.Labels.OrderBy(l => l.Id).Select(l => (l.Name, l.Scope)));
        Assert.Equal("A note\nin two lines", Assert.Single(sheet.Texts).Text);
        Assert.Equal(4, sheet.Wires.Count());
    }

    [Theory]
    [InlineData("voltage", "AC 1 90", "0", "AC 1 90")]
    [InlineData("voltage", "DC 5 AC 1", "5", "AC 1")]
    [InlineData("voltage", "SINE (0 1M 1k) AC 1 Rser=5", "SINE (0 1m 1k)", "AC 1 Rser=5")]
    [InlineData("voltage", "{Vin * 1M}", "{Vin * 1M}", null)]
    [InlineData("voltage", "PULSE(0 {max(a, b)} 1MEG 0 0)", "PULSE(0 {max(a, b)} 1MEG 0 0)", null)]
    [InlineData("voltage", "PWL file=points.txt", "PWL file=points.txt", null)]
    [InlineData("res", "4M7 tol=1", "4m7", "tol=1")]
    [InlineData("res", "10Meg", "10Meg", null)]
    [InlineData("res", "2.2MIL", "2.2MIL", null)]
    [InlineData("nmos", "IRF1 M=2", "IRF1 M=2", null)]
    public void One_typed_value_is_split_and_kept_in_scale(string symbol, string typed, string value, string? value2)
    {
        var result = Import($"SYMBOL {symbol} 0 0 R0\nSYMATTR InstName X1\nSYMATTR Value {typed}\n");

        var part = Assert.Single(SheetOf(result).Components);
        Assert.Equal((value, value2), (part.Properties.GetValueOrDefault("value"), part.Properties.GetValueOrDefault("value2")));
        Assert.DoesNotContain(result.Report, d => d.Code == AscImporter.ValueCode);
    }

    /// <summary>The line of the part X1 at the nets a, b and c.</summary>
    private static string LineOf(string symbol, string attributes, params string[] flags) =>
        Assert.Single(Netlist(Import($"SYMBOL {symbol} 0 0 R0\nSYMATTR InstName X1\n{attributes}\n{string.Join('\n', flags)}\nSYMBOL voltage 800 0 R0\nSYMATTR InstName V9\nSYMATTR Value 1\nFLAG 800 16 a\nFLAG 800 96 0\nTEXT 0 0 Left 2 !.op\n")), l => !l.StartsWith("V9", StringComparison.Ordinal) && l.Contains(" a b", StringComparison.Ordinal));

    [Theory] // as LTspice 26.2.1 writes them
    [InlineData("SYMATTR Value SINE(\nSYMATTR Value2 0 100u\nSYMATTR SpiceLine 5Meg\nSYMATTR SpiceLine2 0 0 0 1)", "VX1 a b SINE(0 100u 5meg 0 0 0 1)")]
    [InlineData("SYMATTR Value PWL(\nSYMATTR Value2 0 40u\nSYMATTR SpiceLine 10u 0) AC 1\nSYMATTR SpiceLine2 Rser=5", "VX1 a b PWL(0 40u 10u 0) AC 1 Rser=5")]
    [InlineData("SYMATTR Value PWL(0 1 1m 1 +1n 5)", "VX1 a b PWL(0 1 1m 1 +1n 5)")]
    public void A_waveform_spread_over_the_fields_is_one_value(string attributes, string line) =>
        Assert.Equal(line, LineOf("voltage", attributes, "FLAG 0 16 a", "FLAG 0 96 b"));

    [Fact]
    public void A_waveform_that_never_closes_is_left_as_typed_and_reported()
    {
        var result = Import("SYMBOL voltage 0 0 R0\nSYMATTR InstName V1\nSYMATTR Value SINE(\nSYMATTR Value2 0 1 1k\n");

        var part = Assert.Single(SheetOf(result).Components);
        Assert.Equal(("SINE(", "0 1 1k"), (part.Properties["value"], part.Properties["value2"]));
        Assert.Contains(result.Report, d => d.Code == AscImporter.ValueCode);
    }

    [Theory]
    [InlineData("ind", "Hc=16. Bs=.44 Br=.10 A=0.0000251", "LX1 a b Hc=16. Bs=.44 Br=.10 A=0.0000251")]
    [InlineData("ind", "Flux=1m*tanh(5*x)", "LX1 a b Flux=1m*tanh(5*x)")]
    [InlineData("res", "R=V(a) * 2 tol=1", "RX1 a b R=V(a) * 2 tol=1")]
    public void Equations_and_core_settings_are_written_as_typed(string symbol, string value, string line) =>
        Assert.Equal(line, LineOf(symbol, $"SYMATTR Value {value}", "FLAG 16 16 a", "FLAG 16 96 b"));

    [Theory]
    [InlineData("nmos", "X", "MYFET", "X1 a b c MYFET", "X")]
    [InlineData("nmos", "MN", "MYFET", "MX1 a b c c MYFET", null)]
    [InlineData("nmos", "\"\"", "MYFET", "MX1 a b c c MYFET", null)]
    [InlineData("nmos", "z", "MYFET", "ZX1 a b c MYFET", "z")]
    public void A_part_with_a_prefix_of_its_own_is_that_kind_of_element(string symbol, string prefix, string value, string line, string? kept)
    {
        var attributes = $"SYMATTR Value {value}\nSYMATTR Prefix {prefix}";
        var result = Import($"SYMBOL {symbol} 0 0 R0\nSYMATTR InstName X1\n{attributes}\n");

        Assert.Equal(line, LineOf(symbol, attributes, "FLAG 48 0 a", "FLAG 0 80 b", "FLAG 48 96 c"));
        Assert.Equal(kept, Assert.Single(SheetOf(result).Components).Properties.GetValueOrDefault("prefix"));
        Assert.DoesNotContain(result.Report, d => d.Code is AscImporter.AttributeCode or AscImporter.ValueCode);
    }

    [Fact]
    public void A_prefix_that_cannot_be_used_is_an_error_when_simulating()
    {
        var result = Import("SYMBOL nmos 0 0 R0\nSYMATTR InstName M1\nSYMATTR Value MYFET\nSYMATTR Prefix X\nTEXT 0 0 Left 2 !.op\n");
        var sheet = SheetOf(result);
        var part = Assert.Single(sheet.Components);
        var schematic = result.Project.Schematic.UpdateSheet(sheet.Id, s => s.With([part with { Properties = part.Properties.Set("prefix", "7") }]));

        var netlist = new NetlistService(Catalog).Netlist(schematic, result.Project.Profiles[0], new LTspiceDialect(), "t");

        Assert.Contains(netlist.Diagnostics, d => d.IsError && d.Objects.Contains(part.Id) && d.Message.Contains("'7'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("voltage", "SYMATTR Value2 AC 1", "0", "AC 1")]
    [InlineData("current", "SYMATTR Value \"\"\nSYMATTR Value2 AC 2 45", "0", "AC 2 45")]
    [InlineData("voltage", "SYMATTR SpiceLine Rser=5", "0", null)]
    [InlineData("voltage", "", null, null)]
    [InlineData("res", "SYMATTR SpiceLine tol=1", null, null)]
    public void A_source_without_a_value_of_its_own_is_zero(string symbol, string attributes, string? value, string? value2)
    {
        var result = Import($"SYMBOL {symbol} 0 0 R0\nSYMATTR InstName X1\n{attributes}\n");

        var part = Assert.Single(SheetOf(result).Components);
        Assert.Equal((value, value2), (part.Properties.GetValueOrDefault("value"), part.Properties.GetValueOrDefault("value2")));
    }

    [Theory]
    [InlineData("SYMATTR Value2 AC 1", null)]
    [InlineData("SYMATTR Value \"\"\nSYMATTR Value2 AC 1", "0")]
    public void A_source_whose_symbol_has_a_value_keeps_it(string attributes, string? value)
    {
        var library = Directory.CreateTempSubdirectory("melange-asc-");
        try
        {
            Directory.CreateDirectory(Path.Combine(library.FullName, "sym"));
            File.WriteAllText(Path.Combine(library.FullName, "sym", "sine.asy"), "Version 4\nSymbolType CELL\nSYMATTR Prefix V\nSYMATTR Value SINE(0 2 50)\nPIN 0 16 NONE 0\nPINATTR SpiceOrder 1\nPIN 0 96 NONE 0\nPINATTR SpiceOrder 2\n");
            var catalog = LibraryCatalog.CreateBasic();
            catalog.Add(new LTspiceLibrarySource(library.FullName));

            var result = AscImporter.Import(AscReader.Read($"SYMBOL sine 0 0 R0\nSYMATTR InstName V1\n{attributes}\n"), "top", catalog, null, _ => false);

            Assert.Equal(value, Assert.Single(SheetOf(result).Components).Properties.GetValueOrDefault("value"));
        }
        finally
        {
            library.Delete(recursive: true);
        }
    }

    [Fact]
    public void Symbols_written_without_their_folder_are_found()
    {
        var library = Directory.CreateTempSubdirectory("melange-asc-");
        try
        {
            Directory.CreateDirectory(Path.Combine(library.FullName, "sym", "OpAmps"));
            File.WriteAllText(Path.Combine(library.FullName, "sym", "OpAmps", "MyAmp.asy"), "Version 4\nSymbolType CELL\nSYMATTR Prefix X\nSYMATTR Value MyAmp\nPIN 0 16 NONE 0\nPINATTR PinName in\nPINATTR SpiceOrder 1\n");
            var catalog = LibraryCatalog.CreateBasic();
            catalog.Add(new LTspiceLibrarySource(library.FullName));
            const string Asc = "SYMBOL myamp 0 0 R0\nSYMATTR InstName U1\nSYMBOL Old\\MyAmp 160 0 R0\nSYMATTR InstName U2\n";
            var top = Path.GetFullPath("/work/top.asc");

            var found = AscImporter.Import(AscReader.Read(Asc), "top", catalog, top, _ => false);
            var ownSymbol = AscImporter.Import(AscReader.Read(Asc), "top", catalog, top, f => f == Path.GetFullPath("/work/myamp.asy"));

            Assert.All(SheetOf(found).Components, c => Assert.Equal("ltspice:OpAmps/MyAmp", c.Definition.ToString()));
            Assert.DoesNotContain(found.Report, d => d.Code == AscImporter.UnknownSymbolCode);
            Assert.Contains("next to the schematic", Assert.Single(ownSymbol.Report, d => d.Code == AscImporter.UnknownSymbolCode).Message, StringComparison.Ordinal);
        }
        finally
        {
            library.Delete(recursive: true);
        }
    }

    [Fact]
    public void Analyses_become_profiles_with_the_sweeps_and_measurements_that_fit()
    {
        var result = Import(Rc + """

            TEXT 0 240 Left 2 !.tran {stop} startup steady\n.step param R 1k 2k 500\n.param stop=20m, k=2
            TEXT 0 300 Left 2 ;ac dec 10 1 1Meg
            TEXT 0 320 Left 2 ;op amp goes here
            TEXT 0 340 Left 2 !.meas TRAN vmax\n+ MAX V(out)
            TEXT 0 360 Left 2 !.meas AC peak MAX V(out)\n.meas TRAN odd PARAM vmax*2\n.step temp 0 50 25
            TEXT 0 380 Left 2 !.options reltol=1m plotwinsize=0\n.end
            """);

        Assert.Equal(["Transient", "AC"], result.Project.Profiles.Select(p => p.Name));
        var (tran, ac) = (result.Project.Profiles[0], result.Project.Profiles[1]);
        Assert.Equal(new Tran(new(0.02), Startup: true), tran.Analysis);
        Assert.Equal(new Ac(AcSweepType.Decade, 10, new(1), new(1e6)), ac.Analysis);
        Assert.All(result.Project.Profiles, p => Assert.Equal([ParameterSweep.Linear(SweepTargetKind.Parameter, "R", 1000, 2000, 500)], p.Sweeps));
        Assert.Equal("vmax", Assert.Single(tran.Measurements).Name);
        Assert.Equal("peak", Assert.Single(ac.Measurements).Name);

        var sheet = SheetOf(result);
        Assert.Equal([new("stop", "20m"), new("k", "2")], sheet.Parameters);
        Assert.Equal([".meas TRAN odd PARAM vmax*2\n.step temp 0 50 25", ".options reltol=1m"], sheet.Directives.OrderBy(d => d.Id).Select(d => d.Text));
        Assert.Equal("op amp goes here", Assert.Single(sheet.Texts).Text);
        Assert.Contains(result.Report, d => d.Severity == DiagnosticSeverity.Warning && d.Message.EndsWith(": steady is not supported, so the profile runs without it.", StringComparison.Ordinal));
        Assert.Contains(result.Report, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("parameter stop", StringComparison.Ordinal));
        Assert.Contains(".tran 20m startup", Netlist(result));
        Netlist(result, 1);
    }

    [Theory]
    [InlineData(".tf out V1")]
    [InlineData(".dc V1 0 5 1 V2 0 5")]
    [InlineData(".dc V1 0 5 1 V2 5 0 1")]
    [InlineData(".tran {later}")]
    public void An_analysis_melange_cannot_run_is_kept_as_a_comment_and_reported(string card)
    {
        var result = Import(Rc + $"\nTEXT 0 240 Left 2 !{card}\n");

        Assert.Empty(result.Project.Profiles);
        Assert.Empty(SheetOf(result).Directives);
        Assert.Equal(card, Assert.Single(SheetOf(result).Texts).Text);
        Assert.Contains(result.Report, d => d.Code == AscImporter.AnalysisCode && d.Severity == DiagnosticSeverity.Warning && d.Location?.Line == 23);
    }

    [Fact]
    public void A_transfer_function_becomes_a_profile()
    {
        var profile = Assert.Single(Import(Rc + "\nTEXT 0 240 Left 2 !.tf V(out) V1\n").Project.Profiles);

        Assert.Equal(("Transfer function", new TransferFunction("V(out)", "V1")), (profile.Name, profile.Analysis));
    }

    [Fact]
    public void A_noise_analysis_becomes_a_profile_with_its_measurements()
    {
        var result = Import(Rc + "\nTEXT 0 240 Left 2 !.noise V(out) V1 dec 10 1 1k\nTEXT 0 260 Left 2 !.meas noise total INTEG V(onoise)\n");

        var profile = Assert.Single(result.Project.Profiles);
        Assert.Equal("Noise", profile.Name);
        Assert.Equal(new Noise("V(out)", "V1", AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e3)), profile.Analysis);
        Assert.Equal(new RangeMeasurement("total", RangeStatistic.Integral, "V(onoise)"), Assert.Single(profile.Measurements));
    }

    [Fact]
    public void The_outer_source_of_a_nested_DC_sweep_varies_before_the_other_sweeps()
    {
        var result = Import(Rc + """

            SYMBOL current 400 0 R0
            SYMATTR InstName I1
            SYMATTR Value 0
            TEXT 0 240 Left 2 !.step param R 1k 2k 500
            TEXT 0 260 Left 2 !.dc V1 0 10 10m I1 10u 50u 10u
            TEXT 0 300 Left 2 ;.dc V1 0 1 .1 temp 0 50 25
            """);

        Assert.Equal(["DC sweep", "DC sweep 2"], result.Project.Profiles.Select(p => p.Name));
        Assert.Equal([".dc V1 0 10 10m", ".step I1 10u 50u 10u", ".step param R 1k 2k 500"], Netlist(result).Where(l => l.StartsWith(".dc") || l.StartsWith(".step")));
        Assert.Equal([".dc V1 0 1 100m", ".step temp 0 50 25", ".step param R 1k 2k 500"], Netlist(result, 1).Where(l => l.StartsWith(".dc") || l.StartsWith(".step")));
    }

    [Theory]
    [InlineData(".noise V(out) V1 list 10K")]
    [InlineData(".noise V(in,out) V1 list 10K")]
    [InlineData(".noise V(in,out) V1 dec 10 1 1k")]
    [InlineData(".ac list 60 1K 10K")]
    public void An_analysis_at_listed_frequencies_or_between_two_nets_becomes_a_profile(string card) =>
        Assert.Contains(card, Netlist(Import(Rc + $"\nTEXT 0 240 Left 2 !{card}\n")), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void A_DC_sweep_without_an_increment_gets_one()
    {
        var result = Import(Rc + "\nTEXT 0 240 Left 2 !.dc V1 5V -5V\n");

        Assert.Equal(new DcSweep("V1", 5, -5, -0.1), Assert.Single(result.Project.Profiles).Analysis);
    }

    [Fact]
    public void What_is_not_carried_over_is_reported()
    {
        var result = Import("""
            WIRE 0 0 zero 0
            SYMBOL Opamps\\LT1001 0 0 R45
            SYMATTR InstName U1
            SYMBOL own 0 0 R0
            SYMATTR InstName X2
            SYMBOL res 400 0 R0
            WINDOW 3 0 0 Left 2
            SYMATTR InstName R1
            SYMATTR Value abc
            SYMATTR Prefix 7
            SYMATTR Type resistor
            LINE Normal 0 0 16 16
            CIRCLE Normal 0 0 16 16
            DATAFLAG 0 0 ""
            TEXT 0 0 Center 4 ;Big
            """, Path.GetFullPath("/work/top.asc"), Path.GetFullPath("/work/own.asy"));

        var messages = result.Report.Select(d => d.Message).ToList();
        void Reported(string code, string text) => Assert.Contains(result.Report, d => d.Code == code && d.Message.Contains(text, StringComparison.Ordinal));
        Reported(AscImporter.UnreadableLineCode, "WIRE 0 0 zero 0");
        Reported(AscImporter.UnreadableLineCode, "R45");
        Reported(AscImporter.UnknownSymbolCode, @"Opamps\LT1001, which is not in the LTspice library");
        Reported(AscImporter.UnknownSymbolCode, "own.asy next to the schematic");
        Reported(AscImporter.ValueCode, "R1: 'abc' is not a valid resistance");
        Reported(AscImporter.AttributeCode, "Prefix (7)");
        Reported(AscImporter.AppearanceCode, "2 drawn shapes were left out");
        Reported(AscImporter.AppearanceCode, "1 label showing a simulated value was left out");
        Reported(AscImporter.AppearanceCode, "1 part has moved or hidden texts, which are back in their usual place");
        Reported(AscImporter.AppearanceCode, "1 text has its own size or alignment, which is not kept");
        Reported(AscImporter.AnalysisCode, "no analysis");
        Assert.Equal(messages.Count, messages.Distinct().Count());

        // The parts are there all the same, under the name the library gives them.
        Assert.Contains(SheetOf(result).Components, c => c.Definition.ToString() == "ltspice:Opamps/LT1001");
    }

    [Fact]
    public void Files_next_to_the_schematic_are_named_in_full()
    {
        var folder = Path.GetFullPath("/my work");
        var model = Path.Combine(folder, "models", "a.lib");
        var points = Path.Combine(folder, "p.txt");
        var result = Import("""
            SYMBOL voltage 0 0 R0
            SYMATTR InstName V1
            SYMATTR Value PWL file=p.txt
            TEXT 0 0 Left 2 !.lib models\\a.lib\n.include opamp.sub\n.lib C:\\gone\\b.lib
            """, Path.Combine(folder, "top.asc"), model, points);

        var sheet = SheetOf(result);
        Assert.Equal($".lib \"{model}\"\n.include opamp.sub\n.lib C:\\gone\\b.lib", Assert.Single(sheet.Directives).Text);
        Assert.Equal($"PWL file=\"{points}\"", Assert.Single(sheet.Components).Properties["value"]);
        Assert.Contains(result.Report, d => d.Code == AscImporter.FileReferenceCode && d.Severity == DiagnosticSeverity.Warning && d.Message.Contains(@"C:\gone\b.lib", StringComparison.Ordinal));
    }

    [Fact]
    public void Parts_without_a_name_get_a_free_one()
    {
        var sheet = SheetOf(Import("SYMBOL res 0 0 R0\nSYMATTR InstName R1\nSYMBOL res 0 200 R0\nSYMBOL res 0 400 R0\n"));

        Assert.Equal(["R1", "R2", "R3"], sheet.Components.Select(c => c.Designator).Order());
    }

    [Fact]
    public void Model_attributes_become_the_parts_model_and_file()
    {
        // Made-up symbols with the attributes that LTspice's op-amps and special functions have.
        var library = Directory.CreateTempSubdirectory("melange-import-");
        try
        {
            void Symbol(string name, string attributes) => File.WriteAllText(Path.Combine(library.CreateSubdirectory("sym").FullName, name + ".asy"),
                $"Version 4\nSymbolType CELL\n{attributes}\nPIN 0 0 NONE 0\nPINATTR PinName a\nPINATTR SpiceOrder 1\nPIN 32 0 NONE 0\nPINATTR PinName b\nPINATTR SpiceOrder 2\n");
            Symbol("amp", "SYMATTR Prefix X\nSYMATTR Value AMP\nSYMATTR Value2 AMP\nSYMATTR SpiceModel amps.lib");
            Symbol("level", "SYMATTR Prefix X\nSYMATTR SpiceModel level1\nSYMATTR Value2 Avol=1\nSYMATTR ModelFile level.lib");
            Symbol("gate", "SYMATTR Prefix A\nSYMATTR SpiceModel AND");
            var catalog = LibraryCatalog.CreateBasic();
            catalog.Add(new LTspiceLibrarySource(library.FullName));

            var project = AscImporter.Import(AscReader.Read("""
                Version 4
                SHEET 1 880 680
                FLAG 0 0 in
                FLAG 32 0 0
                FLAG 0 100 in
                FLAG 32 100 0
                FLAG 0 200 in
                FLAG 32 200 0
                FLAG 0 300 in
                SYMBOL amp 0 0 R0
                SYMATTR InstName U1
                SYMBOL amp 0 100 R0
                SYMATTR InstName U2
                SYMATTR SpiceModel other.lib
                SYMATTR Value2 AMP2
                SYMBOL level 0 200 R0
                SYMATTR InstName U3
                SYMATTR SpiceModel level2
                SYMATTR ModelFile new.lib
                SYMBOL gate 0 300 R0
                SYMATTR InstName A1
                SYMATTR Value Vhigh=5
                TEXT 0 400 Left 2 !.op
                """), "t", catalog).Project;
            var lines = new NetlistService(catalog).Netlist(project.Schematic, project.Profiles[0], new LTspiceDialect(), "t").Artifact.Text.Split('\n');

            Assert.Equal(
            [
                "A1 in 0 0 0 0 0 0 0 AND Vhigh=5",
                "XU1 in 0 AMP",
                "XU2 in 0 AMP2",
                "XU3 in 0 level2 Avol=1",
                ".lib amps.lib",
                ".lib new.lib",
                ".lib other.lib",
            ], lines[1..8]);
        }
        finally
        {
            library.Delete(recursive: true);
        }
    }

    [Fact]
    public void An_empty_file_makes_an_empty_project()
    {
        var result = Import("");

        Assert.Empty(SheetOf(result).Objects);
        Assert.Empty(result.Project.Profiles);
    }

    private const string DividerSymbol = """
        Version 4
        SymbolType BLOCK
        RECTANGLE Normal 80 48 -80 -48
        SYMATTR SpiceLine Rb=3k
        PIN -80 0 LEFT 8
        PINATTR PinName IN
        PINATTR SpiceOrder 1
        PIN 80 0 RIGHT 8
        PINATTR PinName out
        PINATTR SpiceOrder 2
        """;

    // R1 from in to out, R2 from out to ground. "in" is a port, "out" only a label, "test" a port the symbol has no pin for.
    private const string Divider = """
        Version 4
        SHEET 1 880 680
        WIRE 96 0 0 0
        FLAG 0 0 in
        IOPIN 0 0 In
        FLAG 96 80 out
        FLAG 96 160 0
        FLAG 400 0 test
        IOPIN 400 0 Out
        SYMBOL res 80 -16 R0
        SYMATTR InstName R1
        SYMATTR Value {Ra}
        SYMBOL res 80 64 R0
        SYMATTR InstName R2
        SYMATTR Value {Rb}
        TEXT 0 300 Left 2 !.param Ra=1k
        TEXT 0 332 Left 2 !.tran 1m
        """;

    // Two dividers one after the other, the second one mirrored.
    private const string Chain = """
        Version 4
        SHEET 1 880 680
        WIRE 336 0 176 0
        FLAG 16 0 a
        FLAG 496 0 b
        SYMBOL divider 96 0 R0
        SYMATTR InstName X1
        SYMBOL divider 416 0 M0
        SYMATTR InstName X2
        SYMATTR SpiceLine PARAMS: Ra=2k Rb={2*Rload}
        """;

    private const string ChainSymbol = """
        Version 4
        SymbolType BLOCK
        PIN 0 -32 TOP 8
        PINATTR PinName a
        PINATTR SpiceOrder 1
        PIN 0 32 BOTTOM 8
        PINATTR PinName b
        PINATTR SpiceOrder 2
        """;

    private const string ChainTop = """
        Version 4
        SHEET 1 880 680
        WIRE 0 -32 -200 -32
        FLAG -200 48 0
        FLAG 0 -32 in
        FLAG 0 32 end
        SYMBOL voltage -200 -48 R0
        SYMATTR InstName V1
        SYMATTR Value 1
        SYMBOL parts\\chain 0 0 R0
        SYMATTR InstName U1
        SYMATTR SpiceLine Rload=10k
        TEXT 0 300 Left 2 !.op
        """;

    [Fact]
    public void Schematics_used_as_blocks_become_sheets()
    {
        var result = ImportFolder(("top.asc", ChainTop), ("parts/chain.asy", ChainSymbol), ("parts/chain.asc", Chain), ("parts/divider.asy", DividerSymbol), ("parts/divider.asc", Divider));

        Assert.DoesNotContain(result.Report, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Contains(result.Report, d => d.Message.Contains("'.tran 1m' is for running this sheet on its own", StringComparison.Ordinal) && d.Location?.File == "divider.asc");
        Assert.Equal(["top", "chain", "divider"], result.Project.Schematic.Sheets.Select(s => s.Name));
        Assert.Equal(["Operating point"], result.Project.Profiles.Select(p => p.Name));
        Assert.Equal(
        [
            "* t",
            "XU1 in end chain Rload=10k",
            "V1 in 0 1",
            ".subckt chain a b params: Rload=10k",
            "X1 a N001 divider Rb=3k",
            "X2 b N001 divider Ra=2k Rb={2*Rload}",
            ".ends chain",
        ], Netlist(result).Take(7));
        Assert.Contains(".subckt divider in out params: Ra=1k Rb=3k", Netlist(result));
    }

    [Fact]
    public void Blocks_that_do_not_set_an_undeclared_parameter_still_get_it_from_outside()
    {
        var symbol = DividerSymbol.Replace("SYMATTR SpiceLine Rb=3k\n", "", StringComparison.Ordinal);
        var top = "TEXT 0 0 Left 2 !.param Rb=5k\\n.op\n" + Chain;

        var lines = Netlist(ImportFolder(("top.asc", top.Replace("{2*Rload}", "{2*Rb}", StringComparison.Ordinal)), ("divider.asy", symbol), ("divider.asc", Divider)));

        Assert.Contains("X1 a N001 divider Rb={Rb}", lines);
        Assert.Contains("X2 b N001 divider Ra=2k Rb={2*Rb}", lines);
        Assert.Contains(".subckt divider in out params: Ra=1k Rb=0", lines);
    }

    [Fact]
    public void What_a_block_cannot_have_is_reported()
    {
        var result = ImportFolder(
            ("top.asc", Chain.Replace("InstName X1", "InstName X1\nSYMATTR Value fast Ra=7\nSYMATTR Foo 1", StringComparison.Ordinal)),
            ("divider.asy", DividerSymbol + "\nPIN 0 48 BOTTOM 8\nPINATTR PinName gone\n"),
            ("divider.asc", Divider.Replace("Ra=1k", "Ra={Rb/2}", StringComparison.Ordinal)));

        void Reported(string code, string text) => Assert.Contains(result.Report, d => d.Code == code && d.Message.Contains(text, StringComparison.Ordinal));
        Reported(AscImporter.AttributeCode, "X1: 'fast' in Value is not a parameter");
        Reported(AscImporter.AttributeCode, "X1: the attribute Foo (1)");
        Reported(AscImporter.BlockCode, "divider: The symbol has a pin gone, but the schematic has no net with that name");
        Reported(AscImporter.BlockCode, "X1 sets Ra to 7, but divider works it out itself");
        Reported(AscImporter.BlockCode, "X2 sets Ra to 2k, but divider works it out itself");
        Assert.All(result.Project.Schematic.Sheets[0].Components, c => Assert.False(c.Properties.ContainsKey("Ra")));
    }

    [Theory]
    [InlineData("top.asc")] // the top schematic
    [InlineData("chain.asc")] // itself
    public void A_schematic_that_contains_itself_is_reported_and_not_followed(string inside)
    {
        var name = Path.GetFileNameWithoutExtension(inside);
        var chain = Chain.Replace("SYMBOL divider 96", $"SYMBOL {name} 96", StringComparison.Ordinal);

        var result = ImportFolder(("top.asc", ChainTop.Replace(@"parts\\", "", StringComparison.Ordinal)), ("chain.asy", ChainSymbol), ("chain.asc", chain),
            ("divider.asy", DividerSymbol), ("divider.asc", Divider), ("top.asy", ChainSymbol));

        var problem = Assert.Single(result.Report, d => d.Code == AscImporter.BlockCode);
        Assert.Equal($"X1 is left without contents: its schematic {inside} contains itself.", problem.Message);
        Assert.Equal("chain.asc", problem.Location?.File);
        Assert.Equal(["top", "chain", "divider"], result.Project.Schematic.Sheets.Select(s => s.Name));
        Assert.Contains(result.Project.Schematic.Sheets[1].Components, c => c.Definition.ToString() == $"ltspice:{name}");
    }

    [Fact]
    public void A_missing_schematic_is_reported()
    {
        var result = ImportFolder(("top.asc", Chain), ("divider.asy", DividerSymbol));

        Assert.Equal(["X1", "X2"], result.Report.Where(d => d.Code == AscImporter.BlockCode).Select(d => d.Message[..2]));
        Assert.All(result.Report.Where(d => d.Code == AscImporter.BlockCode), d => Assert.Contains("its schematic divider.asc is not next to its symbol", d.Message, StringComparison.Ordinal));
        Assert.Single(result.Project.Schematic.Sheets);
    }

    [Fact]
    public void Taps_start_on_the_bus_and_go_by_the_label_of_their_wire()
    {
        var result = Import("""
            WIRE 0 0 320 0
            WIRE 64 16 64 64
            BUSTAP 64 16 48 0
            BUSTAP 112 0 128 16
            FLAG 0 0 D[0:7]
            FLAG 64 64 D[3]
            """);

        Assert.DoesNotContain(result.Report, d => d.Code == AscImporter.BusCode);
        Assert.Equal([new GridPoint(48, 0), new GridPoint(112, 0)], SheetOf(result).Taps.Select(t => t.BusEnd).OrderBy(p => p.X));
        Assert.All(SheetOf(result).Taps, t => Assert.Null(t.Nets));
    }

    [Fact]
    public void A_wire_drawn_across_a_part_does_not_short_it()
    {
        // The pins of R1 are at 16 and 96 on one wire from "a" to "b"; the ones of R2 are both on it too, but with a label between.
        var result = Import("""
            WIRE 0 0 600 0
            FLAG 0 0 a
            FLAG 600 0 b
            FLAG 350 0 c
            FLAG 700 0 0
            SYMBOL res 112 -16 R90
            SYMATTR InstName R1
            SYMATTR Value 1k
            SYMBOL res 412 -16 R90
            SYMATTR InstName R2
            SYMATTR Value 1k
            TEXT 0 100 Left 2 !.op
            """);

        Assert.Equal([(0, 16), (96, 600)], SheetOf(result).Wires.Select(w => (Math.Min(w.A.X, w.B.X), Math.Max(w.A.X, w.B.X))).Order());
        Assert.Contains("shorts two pins of R1", Assert.Single(result.Report, d => d.Code == AscImporter.WireCode).Message, StringComparison.Ordinal);
    }
}
