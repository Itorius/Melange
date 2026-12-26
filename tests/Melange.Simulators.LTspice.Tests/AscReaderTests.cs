using System.Text;
using Melange.Core.Geometry;
using Melange.Formats.LTspice.Schematics;
using Melange.Formats.LTspice.Symbols;

namespace Melange.Simulators.LTspice.Tests;

public sealed class AscReaderTests
{
    // Written by hand for these tests.
    private const string Filter = """
        Version 4
        SHEET 1 880 680
        WIRE 192 96 96 96
        WIRE 352 96 272 96
        FLAG 96 176 0
        FLAG 352 96 out
        IOPIN 352 96 Out
        FLAG 96 96 net name
        SYMBOL res 288 80 R90
        WINDOW 0 0 56 VBottom 2
        WINDOW 3 32 56 VTop 2
        SYMATTR InstName R1
        SYMATTR Value 1k
        SYMBOL Op amps\\new\\LT1001 96 80 m180
        SYMATTR InstName U1
        SYMATTR SpiceLine tol=1  pwr=0.1
        TEXT 88 256 Left 2 !.tran 10m\n.param R=1k
        TEXT 88 300 VCenter 3 ;Low pass, see C:\\notes
        TEXT 88 340 Left 2 !.lib C:\\models\\new.lib
        DATAFLAG 144 176 "round($*1k)/1k"
        RECTANGLE Normal 0 0 100 200 2
        LINE Wide 0 0 16 16
        """;

    [Fact]
    public void Everything_on_a_sheet_is_read()
    {
        var asc = AscReader.Read(Filter);

        Assert.Empty(asc.Skipped);
        Assert.Equal([new AscWire(new(192, 96), new(96, 96)), new AscWire(new(352, 96), new(272, 96))], asc.Wires);
        Assert.Equal([new AscFlag(new(96, 176), "0"), new AscFlag(new(352, 96), "out", "Out"), new AscFlag(new(96, 96), "net name")], asc.Flags);
        Assert.True(asc.Flags[0].IsGround);

        Assert.Equal(["res", @"Op amps\new\LT1001"], asc.Symbols.Select(s => s.Name));
        Assert.Equal([new GridPoint(288, 80), new GridPoint(96, 80)], asc.Symbols.Select(s => s.Position));
        Assert.Equal(["R90", "M180"], asc.Symbols.Select(s => s.Orientation));
        Assert.Equal("1k", asc.Symbols[0].Attribute("value"));
        Assert.Equal([0, 3], asc.Symbols[0].Windows.Select(w => w.Number));
        Assert.Equal("tol=1  pwr=0.1", asc.Symbols[1].Attribute("SpiceLine"));
        Assert.Null(asc.Symbols[1].Attribute("Value"));

        Assert.Equal([".tran 10m\n.param R=1k", @"Low pass, see C:\notes", @".lib C:\models\new.lib"], asc.Texts.Select(t => t.Text));
        Assert.Equal([true, false, true], asc.Texts.Select(t => t.IsDirective));
        Assert.Equal([17, 18, 19], asc.Texts.Select(t => t.Line));
        Assert.Equal("round($*1k)/1k", Assert.Single(asc.DataFlags).Expression);
        Assert.Equal([AsyShapeKind.Rectangle, AsyShapeKind.Line], asc.Shapes.Select(s => s.Kind));
    }

    [Theory]
    [InlineData("WIRE 1 2 3")]
    [InlineData("WIRE a b c d")]
    [InlineData("FLAG 1 2")]
    [InlineData("IOPIN 1 2 In")]
    [InlineData("SYMBOL res 1 2")]
    [InlineData("SYMATTR InstName R1")]
    [InlineData("WINDOW 0 1 2 Left 2")]
    [InlineData("TEXT 1 2 Left")]
    [InlineData("BUSTAP 0 0 16 16")]
    [InlineData("LINE Normal 1 2 3")]
    [InlineData("SOMETHING new")]
    [InlineData("\0\u0001\ufffd")]
    [InlineData("WIRE 99999999999 0 0 0")]
    public void A_line_that_is_not_understood_is_reported_with_its_number_and_the_rest_is_read(string line)
    {
        var asc = AscReader.Read($"Version 4\r\n\r\n{line}\r\nWIRE 0 0 16 0\r\n");

        var skipped = Assert.Single(asc.Skipped);
        Assert.Equal(3, skipped.Line);
        Assert.Single(asc.Wires);
        Assert.Empty(asc.Symbols);
    }

    [Fact]
    public void Attributes_after_an_unreadable_symbol_do_not_land_on_the_one_before()
    {
        var asc = AscReader.Read("SYMBOL res 0 0 R0\nSYMATTR InstName R1\nSYMBOL cap x 0 R0\nSYMATTR InstName C1\n");

        Assert.Equal("R1", Assert.Single(asc.Symbols).Attribute("InstName"));
        Assert.Equal([3, 4], asc.Skipped.Select(s => s.Line));
    }

    [Fact]
    public void Utf16_utf8_and_old_code_page_files_read_the_same()
    {
        const string Text = "SYMBOL cap 0 0 R0\nSYMATTR Value 10µ\n";
        foreach (var bytes in new[] { Encoding.Unicode.GetBytes(Text), Encoding.UTF8.GetBytes(Text), Encoding.Latin1.GetBytes(Text) })
        {
            Assert.Equal("10µ", Assert.Single(AscReader.Read(bytes).Symbols).Attribute("Value"));
        }
    }
}
