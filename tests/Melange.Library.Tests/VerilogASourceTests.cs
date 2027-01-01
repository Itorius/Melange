using Melange.Library.VerilogA;

namespace Melange.Library.Tests;

public class VerilogASourceTests
{
    private static VerilogASource Read(string text, params (string Name, string Text)[] others) =>
        VerilogASource.Read([new("main.va", text), .. others.Select(o => new VerilogAFile(o.Name, o.Text))]);

    private static VerilogAModule Module(string text, params (string Name, string Text)[] others) => Assert.Single(Read(text, others).Modules);

    [Fact]
    public void Pins_and_parameters_are_read_with_what_the_source_says_of_them()
    {
        var module = Module("""
            `include "constants.vams"
            /* module no(a); endmodule */
            (* desc="A resistor" *)
            module res(p, n);
                inout p, n; electrical p, n;
                (* desc="Resistance", units="Ohm", type="instance" *) parameter real r = 4.7k from (0:inf);
                parameter integer level = -2 from [-3:3], other = 1 + 2 * 3;
                parameter string kind = "a, b; c" from '{"a, b; c", "d"};
                parameter x = `M_PI;
                localparam real hidden = 1;
                parameter real list[0:1] = '{1, 2};
                real v; // parameter real no = 1;
            endmodule
            """);

        Assert.Equal(("res", "A resistor", null), (module.Name, module.Description, module.Problem));
        Assert.Equal(["p", "n"], module.Ports);
        Assert.Equal(
            [
                new("r", VerilogAType.Real, "4700", "Resistance", "Ohm", true),
                new("level", VerilogAType.Integer, "-2", "", "", false),
                new("other", VerilogAType.Integer, "7", "", "", false),
                new("kind", VerilogAType.Text, "a, b; c", "", "", false),
                new("x", VerilogAType.Real, null, "", "", false),
            ],
            module.Parameters);
        Assert.Equal(["list"], module.Lists);
    }

    [Fact]
    public void Pins_can_have_their_direction_in_the_list() =>
        Assert.Equal(["d", "g", "s"], Module("module m(inout electrical d, input electrical g, inout s);\nendmodule").Ports);

    [Fact]
    public void Macros_conditions_and_includes_are_worked_out()
    {
        var source = Read("""
            `include "sub/params.inc"
            `define TWO(name, value) \
                parameter real name = value; \
                parameter real twice = (value)*2;
            module m(a, b);
            `ifdef __OPENVAF__
                `TWO(x, 3)
            `else
                parameter real wrong = 1;
            `endif
            `ifndef NOT_DEFINED
                `SHARED
            `endif
            `undef SHARED
            `ifdef SHARED
                parameter real gone = 1;
            `elsif MORE
                parameter real more = 1;
            `endif
            endmodule
            """, ("sub/params.inc", "`include \"deep.inc\"\n"), ("sub/deep.inc", "`define SHARED parameter real shared = 5;\n`define MORE\n"));

        Assert.Equal([("x", "3"), ("twice", "6"), ("shared", "5"), ("more", "1")], source.Modules.Single().Parameters.Select(p => (p.Name, p.Default!)));
        Assert.Equal(["main.va", "sub/params.inc", "sub/deep.inc"], source.Files.Select(f => f.Name));
        Assert.Empty(source.Missing);
    }

    [Fact]
    public void Files_that_are_missing_are_told_and_the_standard_ones_are_not()
    {
        var source = Read("`include \"disciplines.vams\"\n`include \"gone.va\"\n`include \"/etc/passwd\"\nmodule m(a);\nendmodule");

        Assert.Equal(["gone.va", "/etc/passwd"], source.Missing);
        Assert.Single(source.Files);
    }

    [Fact]
    public void Names_of_files_start_at_the_folder_that_holds_them_all()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "va"));
        var files = new Dictionary<string, string>
        {
            [Path.Combine(root, "model", "m.va")] = "`include \"../common/laws.va\"\nmodule m(a);\nendmodule",
            [Path.Combine(root, "common", "laws.va")] = "// laws",
        };

        var source = VerilogASource.Read(Path.Combine(root, "model", "m.va"), p => files.GetValueOrDefault(p));

        Assert.Equal(["model/m.va", "common/laws.va"], source.Files.Select(f => f.Name));
    }

    [Theory]
    [InlineData("module m; endmodule", "has no pins")]
    [InlineData("module m(a); inout a; endmodule", null)]
    [InlineData("module m([0:3] a, b); endmodule", "has pins with more than one wire, which Melange can't draw")]
    [InlineData("module m(a, a); endmodule", "has two pins with one name")]
    public void What_cannot_be_a_part_says_why(string text, string? problem) => Assert.Equal(problem, Module(text).Problem);

    [Theory]
    [InlineData("`include \"main.va\"")]
    [InlineData("`define A `B `B\n`define B `A `A\nmodule m(a); `A endmodule")]
    public void Text_without_end_is_refused(string text) => Assert.Throws<InvalidDataException>(() => Read(text));

    [Theory]
    [InlineData("module")]
    [InlineData("module m(")]
    [InlineData("module m(a); parameter real")]
    [InlineData("module m(a); parameter real x = (1")]
    [InlineData("(* desc=\"a")]
    [InlineData("/* never closed")]
    [InlineData("`ifdef")]
    [InlineData("`define")]
    [InlineData("`include")]
    [InlineData("`endif `else `elsif")]
    [InlineData("\"never closed\nmodule m(a);")]
    public void Unfinished_source_is_left_to_the_compiler(string text) => Assert.NotNull(Read(text));
}
