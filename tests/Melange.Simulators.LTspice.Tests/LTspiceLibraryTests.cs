using System.Text;
using Melange.Core.Geometry;
using Melange.Formats.LTspice;
using Melange.Formats.LTspice.Models;
using Melange.Formats.LTspice.Symbols;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.Symbols;
using Melange.Simulation;
using Melange.Simulators.LTspice.Library;

namespace Melange.Simulators.LTspice.Tests;

/// <summary>Symbol and model files written for these tests in LTspice's formats; no vendor files.</summary>
public sealed class LTspiceLibraryTests : IDisposable
{
    private const string Resistor = """
        Version 4
        SymbolType CELL
        LINE Normal 16 0 16 16
        LINE Normal 16 48 16 64 2
        RECTANGLE Normal 8 16 24 48
        WINDOW 0 32 16 Left 2
        WINDOW 3 32 48 Left 2
        SYMATTR Value R
        SYMATTR Prefix R
        SYMATTR Description A test resistor
        PIN 16 0 NONE 0
        PINATTR PinName A
        PINATTR SpiceOrder 1
        PIN 16 64 NONE 0
        PINATTR PinName B
        PINATTR SpiceOrder 2
        """;

    private const string Transistor = """
        Version 4
        SymbolType CELL
        CIRCLE Normal 0 0 64 64
        ARC Normal 0 0 32 32 32 16 0 16
        TEXT 8 72 VCenter 3 hello world
        WINDOW 0 72 16 Left 2
        WINDOW 3 72 48 Invisible 2
        WINDOW 38 72 80 Left 2
        SYMATTR Value NPN
        SYMATTR Prefix QN
        PIN 64 64 NONE 0
        PINATTR PinName E
        PINATTR SpiceOrder 3
        PIN 0 32 NONE 0
        PINATTR PinName B
        PINATTR SpiceOrder 2
        PIN 64 0 NONE 0
        PINATTR PinName C
        PINATTR SpiceOrder 1
        """;

    private const string Odd = """
        Version 4
        SymbolType BLOCK
        LINE Wide 0 0 32 0 9
        TEXT 0 16 Middle 2 odd
        BEZIER 0 0 1 1 2 2
        LINE Normal 0 x 1 1
        SYMATTR Prefix Q
        SYMATTR Value 2N0000
        PIN 0 0 NONE 0
        PINATTR PinName X
        PIN 8 0 NONE 0
        PINATTR PinName X
        """;

    private const string Picture = """
        Version 4
        SymbolType CELL
        LINE Normal 0 0 16 16
        """;

    private const string Diodes = """
        * Made-up models for tests
        .model TD1 D(Is=1n Rs=.5 N=1.8 mfg=Acme type=silicon)
        .model TD2 D(Is=2n ; a comment
        + Rs=1 mfg="Two Words")
        """;

    private const string Bipolar = """
        .model TQ1 NPN(Bf=200 Vaf=100 mfg=Acme)
        .model TQ2 PNP(Bf=150)
        """;

    private const string Mos = """
        .model TM1 VDMOS(Rg=3 Vto=2 Kp=5 mfg=Acme)
        .model TM2 VDMOS(pchan Rg=3 Vto=-2 Kp=5)
        .model TM3 NMOS(Level=1)
        """;

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("melange-ltspice-");

    public LTspiceLibraryTests()
    {
        Write("sym/res.asy", Resistor);
        Write("sym/Transistors/npn-test.asy", Transistor);
        Write("sym/Misc/odd.asy", Odd);
        Write("sym/Misc/picture.asy", Picture);
        Write("cmp/standard.dio", Diodes);
        Write("cmp/standard.bjt", Bipolar);
        Write("cmp/standard.mos", Mos);
    }

    private string Lib => Path.Combine(_root.FullName, "lib");

    private string State => Path.Combine(_root.FullName, "state");

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData("Transistors/npn-test", "Transistors/npn-test")]
    [InlineData("npn-test", "Transistors/npn-test")]
    [InlineData("Old/NPN-Test", "Transistors/npn-test")]
    [InlineData("npn", null)]
    public void Parts_are_found_by_their_file_name_in_any_folder(string name, string? found)
    {
        var library = new LTspiceLibrarySource(Lib);

        Assert.Equal(found, library.LoadDefinition(name)?.Name);
        Assert.Equal(found is null, library.LoadSymbol(name) is null);
    }

    [Fact]
    public void Asy_reader_keeps_shapes_windows_attributes_and_pins()
    {
        var asy = AsyReader.Read(Resistor);

        Assert.Empty(asy.Skipped);
        Assert.Equal(3, asy.Shapes.Length);
        Assert.Equal(new AsyShape(AsyShapeKind.Line, [new(16, 48), new(16, 64)], 2, false), asy.Shapes[1]);
        Assert.Equal([0, 3], asy.Windows.Select(w => w.Number));
        Assert.Equal("A test resistor", asy.Attribute("description"));
        Assert.Equal(["A", "B"], asy.Pins.Select(p => p.Name));
        Assert.Equal([1, 2], asy.Pins.Select(p => p.SpiceOrder));
    }

    [Fact]
    public void Asy_reader_keeps_text_spacing_and_skips_what_it_does_not_know()
    {
        var text = Assert.Single(AsyReader.Read(Transistor).Texts);
        Assert.Equal("hello world", text.Text);
        Assert.True(text.Alignment.IsVertical);
        Assert.Equal("Center", text.Alignment.Horizontal);

        var odd = AsyReader.Read(Odd);
        Assert.Equal([5, 6], odd.Skipped.Select(s => s.Line));
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-16-bom")]
    [InlineData("utf-8-bom")]
    [InlineData("latin1")]
    public void Text_is_decoded_in_every_encoding_ltspice_writes(string encoding)
    {
        const string Text = "SYMATTR Description 10µF part\n";
        byte[] bytes = encoding switch
        {
            "utf-16" => Encoding.Unicode.GetBytes(Text),
            "utf-16-bom" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Text)],
            "utf-8-bom" => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Text)],
            _ => Encoding.Latin1.GetBytes(Text),
        };

        Assert.Equal(Text, LTspiceText.Decode(bytes));
        Assert.Equal("10µF part", AsyReader.Read(bytes).Attribute("Description"));
    }

    [Fact]
    public void A_resistor_maps_to_a_symbol_and_a_definition()
    {
        var log = new List<string>();
        var asy = AsyReader.Read(Resistor);

        var symbol = LTspiceSymbolMapper.MapSymbol(asy, "res", log);
        var definition = LTspiceSymbolMapper.MapDefinition(asy, "res", log)!;

        Assert.Empty(log);
        Assert.Equal("ltspice:res", symbol.Reference);
        Assert.Equal([new SymbolPin("A", new GridPoint(16, 0), "1"), new SymbolPin("B", new GridPoint(16, 64), "2")], symbol.Pins);
        Assert.Equal(LineStyle.Dot, Assert.IsType<SymbolLine>(symbol.Graphics[1]).Style);
        Assert.Equal([SymbolField.Designator, "value"], symbol.Graphics.OfType<SymbolField>().Select(f => f.Field));

        Assert.Equal("R", definition.SpicePrefix);
        Assert.Equal(["A", "B"], definition.Pins.Select(p => p.Name));
        Assert.Null(definition.FindParameter("value")!.Default);
        Assert.True(definition.FindParameter("value")!.Required);

        var line = definition.Render(Melange.Core.ObjectId.NewId(), "R1", ["in", "out"], new Dictionary<string, string> { ["value"] = "4k7" });
        Assert.Equal("R1 in out 4.7k", line.Text);
    }

    [Fact]
    public void Pins_follow_spice_order_and_values_default_from_the_symbol()
    {
        var log = new List<string>();
        var asy = AsyReader.Read(Transistor);

        var definition = LTspiceSymbolMapper.MapDefinition(asy, "Transistors/npn-test", log);
        var symbol = LTspiceSymbolMapper.MapSymbol(asy, "Transistors/npn-test", log);

        // Prefix QN netlists as a Q element.
        Assert.NotNull(definition);
        Assert.Equal("Q", definition.SpicePrefix);
        Assert.Equal(["C", "B", "E"], definition.Pins.Select(p => p.Name));
        Assert.Equal("Q1 c b e NPN", definition.Render(Melange.Core.ObjectId.NewId(), "Q1", ["c", "b", "e"], new Dictionary<string, string>()).Text);
        Assert.Contains(log, l => l.Contains("WINDOW 38", StringComparison.Ordinal));
        Assert.Equal(["C", "B", "E"], symbol.Pins.Select(p => p.Name));
        Assert.Single(symbol.Graphics.OfType<SymbolField>());
        var arc = Assert.IsType<SymbolArc>(symbol.Graphics[1]);
        Assert.Equal(new GridPoint(32, 16), arc.Start);
        Assert.Equal(21, Assert.IsType<SymbolText>(symbol.Graphics[2]).Size);

        var odd = LTspiceSymbolMapper.MapDefinition(AsyReader.Read(Odd), "Misc/odd", log)!;
        Assert.Equal("2N0000", odd.FindParameter("value")!.Default);
        Assert.Equal("Q1 c b 2N0000", odd.Render(Melange.Core.ObjectId.NewId(), "Q1", ["c", "b"], new Dictionary<string, string>()).Text);
    }

    [Theory]
    [InlineData("LEFT 8", "IN", 8, 0, TextAlignment.Left, false)]
    [InlineData("RIGHT 20", "Q", -20, 0, TextAlignment.Right, false)]
    [InlineData("TOP 8", "VCC", 0, 8, TextAlignment.Top, false)]
    [InlineData("BOTTOM 4", "GND", 0, -4, TextAlignment.Bottom, false)]
    [InlineData("VLEFT 8", "IN", 0, -8, TextAlignment.Left, true)]
    [InlineData("VRIGHT 8", "IN", 0, 8, TextAlignment.Right, true)]
    [InlineData("VTOP 8", "IN", 8, 0, TextAlignment.Top, true)]
    [InlineData("VBOTTOM 8", "IN", -8, 0, TextAlignment.Bottom, true)]
    public void Pin_names_are_drawn_where_the_symbol_puts_them(string place, string name, int x, int y, TextAlignment alignment, bool vertical)
    {
        var log = new List<string>();
        var symbol = LTspiceSymbolMapper.MapSymbol(AsyReader.Read($"Version 4\nPIN 32 48 {place}\nPINATTR PinName {name}\nPINATTR SpiceOrder 1\n"), "part", log);

        Assert.Empty(log);
        Assert.Equal(new SymbolText(new GridPoint(32 + x, 48 + y), name, alignment, vertical), Assert.Single(symbol.Graphics));
    }

    [Fact]
    public void Pin_names_can_be_overlined_hidden_missing_or_repeated()
    {
        var symbol = LTspiceSymbolMapper.MapSymbol(
            AsyReader.Read("""
                Version 4
                PIN 0 0 LEFT 8
                PINATTR PinName _FAULT
                PINATTR SpiceOrder 1
                PIN 0 16 NONE 8
                PINATTR PinName com
                PINATTR SpiceOrder 2
                PIN 0 32 LEFT 8
                PINATTR SpiceOrder 3
                PIN 0 48 LEFT 8
                PINATTR PinName GND
                PINATTR SpiceOrder 4
                PIN 0 64 LEFT 8
                PINATTR PinName GND
                PINATTR SpiceOrder 5
                """),
            "part",
            []);

        Assert.Equal(
            [
                new SymbolText(new GridPoint(8, 0), "FAULT", Overline: true),
                new SymbolText(new GridPoint(8, 48), "GND"),
                new SymbolText(new GridPoint(8, 64), "GND"),
            ],
            symbol.Graphics.OfType<SymbolText>());

        // Wires and netlists keep the name as LTspice has it.
        Assert.Equal(["_FAULT", "com", "3", "GND", "GND#5"], symbol.Pins.Select(p => p.Name));
    }

    /// <summary>A symbol with a pin of each given SPICE order, named p1, p2, ...</summary>
    private static ComponentDefinition Define(string prefix, int[] orders, params (string Name, string Value)[] attributes)
    {
        var text = "Version 4\nSymbolType CELL\n" + string.Concat(attributes.Prepend(("Prefix", prefix)).Select(a => $"SYMATTR {a.Item1} {a.Item2}\n"))
            + string.Concat(orders.Select((o, i) => $"PIN {i * 32} 0 NONE 0\nPINATTR PinName p{o}\nPINATTR SpiceOrder {o}\n"));
        return LTspiceSymbolMapper.MapDefinition(AsyReader.Read(text), "test", [])!;
    }

    private static string? Line(ComponentDefinition definition, params (string, string)[] properties) =>
        definition.Render(Melange.Core.ObjectId.NewId(), definition.SpicePrefix + "1", [.. definition.Pins.Select(p => p.Name)], properties.ToDictionary(p => p.Item1, p => p.Item2)).Text;

    [Fact]
    public void A_subcircuit_named_twice_by_its_symbol_is_written_once()
    {
        // As LTspice 26.2.1 writes symbols with these attributes.
        var library = Define("X", [1, 2], ("Value", "AMP"), ("Value2", "AMP"), ("SpiceModel", "amps.lib"));
        Assert.Equal("X1 p1 p2 AMP", Line(library));
        Assert.Equal("amps.lib", library.ValueOf("modelfile", new Dictionary<string, string>()));

        var alias = Define("X", [1, 2], ("Value", "AMP-A"), ("Value2", "AMP"), ("SpiceModel", "amps.lib"));
        Assert.Equal("X1 p1 p2 AMP", Line(alias));
        Assert.Equal("X1 p1 p2 OTHER", Line(alias, ("value2", "OTHER")));

        var file = Define("X", [1, 2], ("Value", "AMP"), ("Value2", "AMP"), ("ModelFile", "amp.sub"), ("SpiceLine", "G=2"));
        Assert.Equal("X1 p1 p2 AMP G=2", Line(file));
        Assert.Equal("amp.sub", file.ValueOf("modelfile", new Dictionary<string, string>()));
    }

    [Fact]
    public void A_model_and_its_parameters_are_both_written()
    {
        var universal = Define("X", [1, 2], ("SpiceModel", "level2"), ("Value2", "Avol=1Meg"), ("SpiceLine", "Rail=0"), ("ModelFile", "u.lib"));

        Assert.Equal("X1 p1 p2 level2 Avol=1Meg Rail=0", Line(universal));
        Assert.Equal("X1 p1 p2 level2 Avol=5 Rail=0", Line(universal, ("value2", "Avol=5")));
    }

    [Fact]
    public void A_special_function_has_eight_nodes_and_ground_where_nothing_is_connected()
    {
        var gate = Define("A", [1, 2, 7, 8], ("SpiceModel", "AND"));

        Assert.Equal("A1 p1 p2 0 0 0 0 p7 p8 AND", Line(gate));
        Assert.Equal("A1 p1 p2 0 0 0 0 p7 p8 AND Vhigh=5 Td=1n", Line(gate, ("value", "Vhigh=5"), ("value2", "Td=1n")));
        Assert.Equal("0", gate.UnconnectedNode);
    }

    [Fact]
    public void Pins_a_subcircuit_symbol_leaves_out_keep_their_place()
    {
        Assert.Equal("X1 NC_X1_1 p2 NC_X1_3 p4 AMP", Line(Define("X", [2, 4], ("Value", "AMP"))));
        Assert.Equal("Q1 p1 p2 p4 TQ1", Line(Define("Q", [1, 2, 4], ("Value", "TQ1"))));
    }

    [Fact]
    public void A_diode_symbol_uses_the_default_model()
    {
        var diode = Define("D", [1, 2], ("Value", "D"));

        Assert.Equal("D1 p1 p2 D", Line(diode));
        Assert.Equal("value", diode.ModelParameter);
    }

    [Fact]
    public void A_two_pin_J_symbol_is_a_jumper()
    {
        var jumper = Define("J", [1, 2]);

        Assert.Equal(ComponentKind.Jumper, jumper.Kind);
        Assert.Null(Line(jumper));
        Assert.Equal(ComponentKind.Element, Define("JN", [1, 2, 3], ("Value", "NJF")).Kind);
    }

    [Fact]
    public void What_does_not_map_is_logged_and_the_rest_still_draws()
    {
        var log = new List<string>();

        var symbol = LTspiceSymbolMapper.MapSymbol(AsyReader.Read(Odd), "Misc/odd", log);

        Assert.Equal(["X", "X#2"], symbol.Pins.Select(p => p.Name));
        Assert.Equal(LineStyle.Solid, Assert.IsType<SymbolLine>(symbol.Graphics[0]).Style);
        Assert.Equal(TextAlignment.Left, Assert.IsType<SymbolText>(symbol.Graphics[1]).Alignment);
        Assert.Contains(log, l => l.Contains("BEZIER", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("malformed", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("wide", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("style 9", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("Middle", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("used twice", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("off the 16-unit grid", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_source_lists_parts_with_a_prefix_and_writes_cache_and_log()
    {
        var catalog = new LibraryCatalog();
        var source = new LTspiceLibrarySource(Lib, State);
        catalog.Add(source);

        await catalog.ScanAsync(TestContext.Current.CancellationToken);

        Assert.Empty(catalog.Diagnostics);
        Assert.Equal(["Misc/odd", "res", "Transistors/npn-test"], catalog.Parts.Select(p => p.Name));
        Assert.Equal(["Misc", PartCategories.Passives, "Transistors"], catalog.Parts.Select(p => p.Category));
        Assert.Equal("A test resistor", catalog.Parts[1].Description);
        Assert.True(File.Exists(Path.Combine(State, LTspiceLibrarySource.CacheFileName)));
        var log = File.ReadAllText(Path.Combine(State, LTspiceLibrarySource.LogFileName));
        Assert.Contains("Misc/odd: ", log, StringComparison.Ordinal);
        Assert.Contains("Transistors/npn-test: ", log, StringComparison.Ordinal);

        Assert.Equal("ltspice:res", catalog.Find("ltspice:res")!.Reference);
        Assert.NotNull(catalog.FindSymbol("ltspice:Transistors/npn-test"));
        Assert.Null(catalog.FindSymbol("ltspice:../../escape"));
        Assert.Null(catalog.Find("ltspice:missing"));
    }

    [Fact]
    public void Standard_models_are_indexed_by_device_type()
    {
        var source = new LTspiceLibrarySource(Lib);

        Assert.Equal(["TD1", "TD2"], source.ModelsOf("D").Select(m => m.Name));
        Assert.Equal(["Acme", "Two Words"], source.ModelsOf("d").Select(m => m.Manufacturer));
        Assert.Equal("Is=2n Rs=1 mfg=\"Two Words\"", source.ModelsOf("D")[1].Parameters);
        Assert.Equal(["TQ1"], source.ModelsOf("NPN").Select(m => m.Name));
        Assert.Equal(["TQ2"], source.ModelsOf("PNP").Select(m => m.Name));
        Assert.Equal(["TM1", "TM3"], source.ModelsOf("NMOS").Select(m => m.Name));
        Assert.Equal(["TM2"], source.ModelsOf("PMOS").Select(m => m.Name));
    }

    [Fact]
    public void Model_reader_ignores_everything_but_models()
    {
        var models = ModelFileReader.Read(".subckt X 1 2\nR1 1 2 1k\n.ends\n.MODEL big npn bf=10\n", "f.lib");

        var model = Assert.Single(models);
        Assert.Equal(("big", "npn", "bf=10", "NPN"), (model.Name, model.Type, model.Parameters, model.DeviceType));
    }

    [Fact]
    public void The_source_comes_from_settings_or_detection()
    {
        var installation = new SimulatorInstallation("ltspice", "LTspice.exe", null, "known location", Lib);

        Assert.Equal(Path.GetFullPath(Lib), LTspiceLibrarySource.For(installation, null, null)!.LibraryFolder);
        Assert.Equal(Path.GetFullPath(State), LTspiceLibrarySource.For(installation, State, null)!.LibraryFolder);
        Assert.Null(LTspiceLibrarySource.For(null, null, null));
    }

    private void Write(string path, string text)
    {
        var full = Path.Combine(Lib, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }
}
