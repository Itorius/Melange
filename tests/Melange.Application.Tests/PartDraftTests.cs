using Melange.Analysis;
using Melange.Application.Export;
using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.VerilogA;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulators.LTspice;

namespace Melange.Application.Tests;

/// <summary>Parts made from a text in the part editor.</summary>
public class PartDraftTests
{
    private const string LowPass = """
        * My filter
        .subckt LowPass IN OUT COM R=1k C=100n
        R1 IN OUT {R}
        C1 OUT COM {C}
        .ends LowPass
        """;

    private const string Resistor = """
        `include "disciplines.vams"
        module VaResistor(p, n);
          inout p, n;
          electrical p, n;
          (* desc="Resistance", units="Ohm", type="instance" *) parameter real r = 1000 from (0:inf);
          analog I(p, n) <+ V(p, n) / r;
        endmodule
        """;

    private static readonly ComponentRef Filter = new(PartDraft.SourceId, "Filter");

    private static PartContent Made(PartDraft draft, ComponentRef? reference = null)
    {
        var build = draft.Build(reference ?? Filter);
        Assert.DoesNotContain(build.Problems, p => p.IsError);
        return build.Part!;
    }

    private static PartProblem Problem(PartDraft draft, IReadOnlyDictionary<string, string>? others = null) => Assert.Single(draft.Build(Filter, others).Problems);

    [Fact]
    public void A_subcircuit_gives_the_pins_and_parameters()
    {
        var part = Made(PartDraft.Spice(LowPass));

        Assert.Equal("project:Filter", part.Reference);
        Assert.Equal(["IN", "OUT", "COM"], part.Definition.Pins.Select(p => p.Name));
        Assert.Equal(["R", "C"], part.Definition.Parameters.Select(p => p.Name));
        Assert.Equal(LowPass, part.Definition.ModelText!());
        Assert.Contains(part.Symbol!.Graphics, g => g is Library.Symbols.SymbolText { Text: "Filter" });
    }

    [Fact]
    public void The_part_is_simulated_with_its_text()
    {
        var part = Made(PartDraft.Spice(LowPass));
        var placed = new ComponentInstance(ObjectId.NewId(), Filter, "X1", GridPoint.Origin) { Properties = PropertyBag.Create(("R", "2k")) };
        var document = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With(placed));
        document = new SavePart(new ProjectPart(Filter, PartFile.Write(part.Reference, part.Definition, part.Symbol))).Apply(document);

        var text = new NetlistService(LibraryCatalog.CreateBasic()).Netlist(document, new SimulationProfile("Run", new OperatingPoint()), new LTspiceDialect(), "test").Artifact.Text;

        Assert.Contains(".subckt LowPass IN OUT COM R=1k C=100n", text, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^XX?1 .*LowPass.*R=2k", text);

        // An exported schematic has the part's symbol and its model.
        var files = LTspiceExport.Create(new Project("x") { Schematic = document }, LibraryCatalog.CreateBasic(), new LTspiceDialect(), "x").Files.ToDictionary(f => f.Name, f => f.Text);
        Assert.Contains(".subckt LowPass IN OUT COM", files["x-models.lib"], StringComparison.Ordinal);
        var symbol = files.Single(f => f.Key.EndsWith(".asy", StringComparison.Ordinal));
        Assert.Contains("PinName IN", symbol.Value, StringComparison.Ordinal);
        Assert.Contains($"SYMBOL {Path.GetFileNameWithoutExtension(symbol.Key)} ", files["x.asc"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", ".subckt")]
    [InlineData(".subckt A x y\nR1 x y 1", "")]
    [InlineData(".subckt A\nR1 x y 1\n.ends", "no pins")]
    [InlineData(".subckt A x X\nR1 x 0 1\n.ends", "two pins")]
    [InlineData(".subckt A x y\nR1 x y 1\n.ends\nR2 x y 2", "outside")]
    [InlineData(".model SX SW(Ron=1)", "not a part by itself")]
    public void A_text_that_is_no_part_says_why(string text, string why)
    {
        var build = PartDraft.Spice(text).Build(Filter);

        Assert.Null(build.Part);
        Assert.Contains(build.Problems, p => p.IsError && p.Message.Contains(why, StringComparison.Ordinal));
    }

    [Fact]
    public void Problems_know_their_line()
    {
        Assert.Equal(4, Problem(PartDraft.Spice(".subckt A x y\nR1 x y 1\n.ends\nR2 x y 2")).Line);
        var missing = Problem(PartDraft.Spice(".subckt A x y\nR1 x y 1\nX1 x y Other\n.ends"));
        Assert.Equal(3, missing.Line);
        Assert.False(missing.IsError);
        Assert.Empty(PartDraft.Spice(".subckt A x y\nX1 x y Other\n.ends").Build(Filter, new Dictionary<string, string> { ["Other"] = "it" }).Problems);
    }

    [Theory]
    [InlineData("gnd")]
    [InlineData("0")]
    public void A_pin_that_ngspice_takes_for_ground_is_said(string pin)
    {
        var problem = Problem(PartDraft.Spice($".subckt A in {pin}\nR1 in {pin} 1k\n.ends"));

        Assert.Equal((false, 1), (problem.IsError, problem.Line));
        Assert.Contains($"ngspice takes {pin} for the ground", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_that_the_project_has_already_is_said() =>
        Assert.Contains("the part Old", Problem(PartDraft.Spice(LowPass), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["lowpass"] = "the part Old" }).Message, StringComparison.Ordinal);

    [Fact]
    public void Of_several_subcircuits_one_is_the_part_and_has_the_others_inside()
    {
        const string Text = ".subckt Inner a b\nR1 a b 1k\n.ends\n.subckt Outer x y\nX1 x y Inner\nD1 x y DX\n.ends\n.model DX D(IS=1n)";
        var build = PartDraft.Spice(Text).Build(Filter);

        Assert.Equal(["Outer"], build.Members);
        Assert.Empty(build.Problems);
        var text = build.Part!.Definition.ModelText!();
        Assert.Contains("Inner", text, StringComparison.Ordinal);
        Assert.Contains("DX D(IS=1n)", text, StringComparison.Ordinal);

        // What was saved can be opened and saved again.
        var again = PartDraft.Of(build.Part.Definition, build.Part.Symbol);
        Assert.Equal(text, Made(again).Definition.ModelText!());
    }

    [Theory]
    [InlineData("D", PartShape.Diode)]
    [InlineData("NPN", PartShape.Npn)]
    [InlineData("PMOS", PartShape.Pmos)]
    public void A_device_model_gets_the_symbol_of_its_type(string type, PartShape shape)
    {
        var build = PartDraft.Spice($".model Mine {type}()").Build(Filter);

        Assert.Empty(build.Problems);
        Assert.Equal(shape, build.Shape);
    }

    [Fact]
    public void A_verilog_a_module_gives_a_part()
    {
        var part = Made(PartDraft.VerilogA(Resistor));

        Assert.Equal(["p", "n"], part.Definition.Pins.Select(p => p.Name));
        Assert.Equal("Resistance", part.Definition.Parameters.Single(p => p.Name == "r").Description);
        Assert.Equal("VaResistor", part.Definition.VerilogA!.Current()!.Module);
        Assert.Equal("VaResistor.va", part.Definition.VerilogA!.Current()!.Files[0].Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("`include \"disciplines.vams\"")]
    public void A_verilog_a_text_without_a_module_is_no_part(string text) => Assert.True(Problem(PartDraft.VerilogA(text)).IsError);

    [Theory]
    [InlineData(PartShape.Box)]
    [InlineData(PartShape.Npn)]
    [InlineData(PartShape.Nmos)]
    public void A_drawn_part_opens_again_as_it_was_saved(PartShape shape)
    {
        var draft = PartDraft.Spice(LowPass) with
        {
            Shape = shape,
            Pins = [new("COM", "Ground", PinSide.Bottom), new("OUT", "Out", PinSide.Right), new("IN", "In", PinSide.Top)],
            Description = "A filter",
            Notes = PartDraft.Spice("").Notes.Add("R", new ParameterNote(Unit.Ohm, "The resistance")),
        };
        var part = Made(draft);

        // Through the file, as when the project is opened.
        var read = BlockCatalog.Read(new ProjectPart(Filter, PartFile.Write(part.Reference, part.Definition, part.Symbol)))!;
        var opened = PartDraft.Of(read.Definition, read.Symbol);

        Assert.Null(opened.Symbol);
        Assert.Equal(shape, opened.Shape);
        Assert.Equal("A filter", opened.Description);
        Assert.Equal(new ParameterNote(Unit.Ohm, "The resistance"), Assert.Single(opened.Notes).Value);
        var again = Made(opened);
        Assert.Equal(part.Symbol!.Pins, again.Symbol!.Pins);
        Assert.Equal(part.Symbol.Graphics, again.Symbol.Graphics);
        Assert.Equal(["IN", "OUT", "COM"], opened.Build(Filter).Nodes);
        Assert.Equal("In", part.Definition.Pins[0].Name);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(9)]
    public void Without_a_choice_the_symbol_stays_automatic(int pins)
    {
        var part = Made(PartDraft.Spice($".subckt A {string.Join(' ', Enumerable.Range(1, pins).Select(i => "n" + i))}\nR1 n1 0 1\n.ends"));

        var opened = PartDraft.Of(part.Definition, part.Symbol);

        Assert.Null(opened.Shape);
        Assert.Null(opened.Symbol);
        Assert.Equal("", opened.Description);
    }

    [Fact]
    public void Pins_stay_in_place_when_the_text_gets_another_one_or_renames_one()
    {
        var draft = PartDraft.Spice(LowPass) with { Shape = PartShape.Box, Pins = [new("COM", "COM", PinSide.Bottom), new("OUT", "OUT", PinSide.Right), new("IN", "IN", PinSide.Top)] };

        var added = (draft with { Files = [new VerilogAFile("", LowPass.Replace("OUT COM R", "OUT COM EN R", StringComparison.Ordinal))] }).Build(Filter);
        Assert.Equal(["COM", "OUT", "IN", "EN"], added.Pins.Select(p => p.Node));
        Assert.Equal(PinSide.Top, added.Pins[2].Side);

        var renamed = (draft with { Files = [new VerilogAFile("", LowPass.Replace("OUT", "VO", StringComparison.Ordinal))] }).Build(Filter);
        Assert.Equal(new PlacedPin("VO", "VO", PinSide.Right), renamed.Pins[1]);
    }

    [Fact]
    public void A_symbol_from_elsewhere_is_kept()
    {
        var part = Made(PartDraft.Spice(LowPass));
        var symbol = new Library.Symbols.SymbolDefinition("models", "x", part.Symbol!.Pins, [.. part.Symbol.Graphics.Skip(1)]);

        var draft = PartDraft.Of(part.Definition, symbol);

        Assert.Same(symbol, draft.Symbol);
        Assert.Equal(symbol.Graphics, Made(draft).Symbol!.Graphics);
    }

    [Fact]
    public void Two_pins_can_not_have_one_name() =>
        Assert.True(Problem(PartDraft.Spice(LowPass) with { Shape = PartShape.Box, Pins = [new("IN", "A"), new("OUT", "a "), new("COM", "G")] }).IsError);

    [Fact]
    public void The_project_says_which_models_it_has()
    {
        var part = Made(PartDraft.Spice(LowPass));
        var document = new SavePart(new ProjectPart(Filter, PartFile.Write(part.Reference, part.Definition, part.Symbol))).Apply(SchematicDocument.Empty);

        Assert.Equal("the part Filter", ProjectParts.ModelNames(document, null)["lowpass"]);
        Assert.Empty(ProjectParts.ModelNames(document, Filter));
    }
}
