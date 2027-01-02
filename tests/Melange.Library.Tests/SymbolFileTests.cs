using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Library.Basic;
using Melange.Library.Symbols;

namespace Melange.Library.Tests;

public class SymbolFileTests
{
    private static SymbolDefinition Everything() => new(
        "test",
        "everything",
        [new("A", new GridPoint(-32, 0), "1"), new("B", new GridPoint(32, 0))],
        [
            new SymbolLine(new GridPoint(-32, 0), new GridPoint(-16, 0)),
            new SymbolLine(new GridPoint(16, 0), new GridPoint(32, 0), LineStyle.DashDotDot),
            new SymbolRect(new GridPoint(-16, -8), new GridPoint(16, 8), Filled: true),
            new SymbolEllipse(new GridPoint(-4, -4), new GridPoint(4, 4), Style: LineStyle.Dot),
            new SymbolArc(new GridPoint(-8, -8), new GridPoint(8, 8), new GridPoint(8, 0), new GridPoint(-8, 0)),
            new SymbolPolygon([new(0, 0), new(4, 4), new(-4, 4)], closed: true, filled: true),
            new SymbolPolygon([new(0, -16), new(8, -24)], style: LineStyle.Dash),
            new SymbolText(new GridPoint(0, 24), "µA \"quoted\" Ω", TextAlignment.Center, Vertical: true, Size: 24),
            new SymbolText(new GridPoint(8, 24), "RESET", TextAlignment.Right, Overline: true),
            new SymbolField(new GridPoint(0, -24), SymbolField.Designator, TextAlignment.Bottom),
            new SymbolField(new GridPoint(0, 32), "value"),
        ])
    { Description = "Every primitive" };

    [Fact]
    public void Every_primitive_round_trips()
    {
        var symbol = Everything();

        var text = SymbolFile.Write(symbol);
        var result = SymbolFile.Read(text, "test");

        Assert.Empty(result.Diagnostics);
        var read = Assert.IsType<SymbolDefinition>(result.Symbol);
        Assert.Equal("test:everything", read.Reference);
        Assert.Equal(symbol.Description, read.Description);
        Assert.Equal(symbol.Pins, read.Pins);
        Assert.Equal(symbol.Graphics, read.Graphics);
        Assert.Equal(text, SymbolFile.Write(read));
    }

    [Fact]
    public void Output_has_one_item_per_line_and_omits_defaults()
    {
        var symbol = new SymbolDefinition(
            "test", "r", [new("1", GridPoint.Origin)], [new SymbolLine(GridPoint.Origin, new GridPoint(0, 16))]);

        Assert.Equal(
            """
            {
              "format": "melange.symbol",
              "version": 1,
              "name": "r",
              "pins": [
                {"name":"1","position":[0,0]}
              ],
              "graphics": [
                {"type":"line","a":[0,0],"b":[0,16]}
              ]
            }

            """,
            SymbolFile.Write(symbol));
    }

    [Fact]
    public void Empty_lists_are_written_inline()
    {
        var text = SymbolFile.Write(new SymbolDefinition("test", "empty", [], []));

        Assert.Contains("\"pins\": [],\n", text, StringComparison.Ordinal);
        Assert.Contains("\"graphics\": []\n", text, StringComparison.Ordinal);
        Assert.NotNull(SymbolFile.Read(text, "test").Symbol);
    }

    public static TheoryData<string, string> Malformed => new()
    {
        { "not json", "not valid JSON" },
        { "[]", "JSON object" },
        { """{"format":"melange.schematic","version":1,"name":"x"}""", "melange.symbol" },
        { """{"format":"melange.symbol","version":0,"name":"x"}""", "Version 0" },
        { """{"format":"melange.symbol","version":1}""", "$.name" },
        { """{"format":"melange.symbol","version":1,"name":" "}""", "$.name" },
        { """{"format":"melange.symbol","version":1,"name":"x","pins":{}}""", "$.pins" },
        { """{"format":"melange.symbol","version":1,"name":"x","pins":[{"name":"1","position":[0]}]}""", "$.pins[0].position" },
        { """{"format":"melange.symbol","version":1,"name":"x","pins":[{"name":"1","position":[0.5,0]}]}""", "$.pins[0].position" },
        { """{"format":"melange.symbol","version":1,"name":"x","pins":[{"name":"a","position":[0,0]},{"name":"A","position":[0,16]}]}""", "two pins" },
        { """{"format":"melange.symbol","version":1,"name":"x","graphics":[{"type":"line","a":[0,0]}]}""", "$.graphics[0].b" },
        { """{"format":"melange.symbol","version":1,"name":"x","graphics":[{"type":"line","a":[0,0],"b":[1,1],"style":"wavy"}]}""", "wavy" },
        { """{"format":"melange.symbol","version":1,"name":"x","graphics":[{"type":"polygon","points":[[0,0]]}]}""", "two points" },
        { """{"format":"melange.symbol","version":1,"name":"x","graphics":[{"type":"polygon","points":[[0,0],[1,1]],"filled":true}]}""", "closed" },
        { """{"format":"melange.symbol","version":1,"name":"x","graphics":[{"type":"text","anchor":[0,0],"text":"t","size":0}]}""", "size" },
        { """{"format":"melange.symbol","version":1,"name":"x","graphics":[{"type":"text","anchor":[0,0],"text":"t","align":"middle"}]}""", "middle" },
        { """{"format":"melange.symbol","version":1,"name":"x","name":"y"}""", "not valid JSON" },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Malformed_files_give_a_diagnostic_instead_of_throwing(string text, string expected)
    {
        var result = SymbolFile.Read(text, "test", "lib/x.msym");

        Assert.Null(result.Symbol);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(SymbolCodes.InvalidFile, diagnostic.Code);
        Assert.Contains(expected, diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("lib/x.msym", diagnostic.Location?.File);
    }

    [Fact]
    public void Unknown_graphics_are_skipped_with_a_warning()
    {
        var result = SymbolFile.Read(
            """{"format":"melange.symbol","version":1,"name":"x","graphics":[{"type":"bezier"},{"type":"line","a":[0,0],"b":[0,16]}]}""",
            "test");

        var symbol = Assert.IsType<SymbolDefinition>(result.Symbol);
        Assert.IsType<SymbolLine>(Assert.Single(symbol.Graphics));
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal(SymbolCodes.UnknownPrimitive, warning.Code);
        Assert.Contains("bezier", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_newer_version_is_read_with_a_warning()
    {
        var result = SymbolFile.Read("""{"format":"melange.symbol","version":99,"name":"x","future":true}""", "test");

        Assert.NotNull(result.Symbol);
        Assert.Equal(SymbolCodes.NewerVersion, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Bounds_cover_pins_and_graphics()
    {
        var symbol = Everything();

        Assert.Equal(new GridRect(new GridPoint(-32, -24), new GridPoint(32, 32)), symbol.Bounds);
        Assert.Equal(
            new GridRect(new GridPoint(68, 68), new GridPoint(124, 132)),
            symbol.BoundsAt(new GridPoint(100, 100), Orientation.R90));
    }

    [Fact]
    public void Duplicate_pin_names_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => new SymbolDefinition("test", "x", [new("a", GridPoint.Origin), new("A", new GridPoint(0, 16))], []));
    }

    public static TheoryData<string> BasicNames => [.. BasicLibrary.All.Select(d => d.Name)];

    [Theory]
    [MemberData(nameof(BasicNames))]
    public void Every_basic_part_has_a_symbol_whose_pins_match_its_definition(string name)
    {
        var definition = BasicLibrary.Find(name)!;
        var symbol = BasicSymbols.Find(name);

        Assert.NotNull(symbol);
        Assert.Equal(BasicLibrary.SourceId, symbol.Source);
        Assert.Equal(definition.Pins.Where(p => p.Bus is null or { Place: 0 }).Select(p => (p.Bus?.Name.Base ?? p.Name, p.Position)), symbol.Pins.Select(p => (p.Name, p.Position)));
        Assert.False(string.IsNullOrEmpty(symbol.Description));
    }

    [Theory]
    [MemberData(nameof(BasicNames))]
    public void Basic_symbol_files_are_canonical(string name)
    {
        var text = BasicSymbols.ReadText(name)!;

        var result = SymbolFile.Read(text, BasicLibrary.SourceId);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(text, SymbolFile.Write(result.Symbol!));
    }

    [Fact]
    public void Basic_symbols_have_every_pin_on_the_snap_grid()
    {
        Assert.Equal(BasicLibrary.All.Count, BasicSymbols.All.Count);
        Assert.All(
            BasicSymbols.All.SelectMany(s => s.Pins.Select(p => (Symbol: s.Name, Pin: p))),
            item => Assert.True(item.Pin.Position.X % 16 == 0 && item.Pin.Position.Y % 16 == 0, $"{item.Symbol} pin {item.Pin.Name} is at {item.Pin.Position}"));
    }

    [Fact]
    public void Parts_show_designator_and_value_or_model_ground_shows_neither()
    {
        foreach (var symbol in BasicSymbols.All)
        {
            var fields = symbol.Graphics.OfType<SymbolField>().Select(f => f.Field).ToList();
            string[] expected = symbol.Name switch
            {
                "ground" => [],
                "adc" or "dac" => ["bits", SymbolField.Designator],
                _ when BasicLibrary.Find(symbol.Name)!.Category == PartCategories.Logic => [SymbolField.Designator],
                "diode" or "npn" or "pnp" or "nmos" or "pmos" => [SymbolField.Designator, "model"],
                "rfport" => [SymbolField.Designator, "number", "z0"],
                "gain" or "multiplier" or "divider" or "integrator" or "differentiator" => [SymbolField.Designator, "gain"],
                "sum" => [SymbolField.Designator, "gain1", "gain2"],
                "sum3" => [SymbolField.Designator, "gain1", "gain2", "gain3"],
                "limiter" => [SymbolField.Designator, "max", "min"],
                "transfer" => [SymbolField.Designator, "num", "den"],
                "table" => [SymbolField.Designator, "x", "y"],
                "hysteresis" => [SymbolField.Designator, "upper", "lower"],
                "slewrate" => [SymbolField.Designator, "rise", "fall"],
                _ => [SymbolField.Designator, "value"],
            };
            Assert.Equal(expected, fields);
        }
    }
}
