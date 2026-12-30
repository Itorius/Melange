using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;
using Melange.Schematic.Hierarchy;

namespace Melange.Schematic.Tests;

/// <summary>Parameters of sheets and models of the project, and taking them out of directives.</summary>
public class DefinitionTests
{
    private static Sheet Sheet(string name, params string[] directives) =>
        new Sheet(ObjectId.NewId(), name).With(directives.Select((d, i) => (SheetObject)new Directive(ObjectId.NewId(), new GridPoint(0, i * 32), d)));

    private static SchematicDocument Document(params Sheet[] sheets) => sheets.Aggregate(SchematicDocument.Empty, (d, s) => d.AddSheet(s));

    private static Sheet Using(Sheet sheet, Sheet block, string value = "1") =>
        sheet.With(new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(block.Id), "X" + sheet.Components.Count(), GridPoint.Origin) { Properties = PropertyBag.Create(("model", value)) });

    private static IEnumerable<string> Texts(SchematicDocument document) => document.Sheets.SelectMany(s => s.Directives).Select(d => d.Text);

    [Theory]
    [InlineData("1M", "1m")] // a thousandth in SPICE, mega in Melange
    [InlineData("1Meg", "1Meg")]
    [InlineData("4.7k", "4.7k")]
    [InlineData("{a*2}", "{a*2}")]
    public void A_parameter_keeps_its_number_from_and_to_spice(string spice, string melange)
    {
        var parameter = SheetParameter.FromSpice("R", spice);

        Assert.Equal(melange, parameter.Value);
        Assert.Equal(parameter, SheetParameter.FromSpice("R", parameter.ToSpice()[".param R=".Length..]));
    }

    [Fact]
    public void Mega_is_written_as_simulators_read_it() => Assert.Equal(".param R=1meg", new SheetParameter("R", "1M").ToSpice(), ignoreCase: true);

    [Theory]
    [InlineData("a b", "1")]
    [InlineData("1a", "1")]
    [InlineData("a", " ")]
    [InlineData("a", "1\n.include x")]
    [InlineData("a", "(1")]
    public void What_cannot_be_a_parameter_says_so(string name, string value)
    {
        var sheet = Sheet("Main");
        Assert.NotNull(new SheetParameter(name, value).Problem);
        Assert.Throws<EditException>(() => new SetSheetParameter(sheet.Id, null, new(name, value)).Apply(Document(sheet)));
    }

    [Fact]
    public void Setting_parameters_and_models()
    {
        var sheet = Sheet("Main");
        var document = new SetSheetParameter(sheet.Id, null, new("R", "1k")).Apply(Document(sheet));
        document = new SetSheetParameter(sheet.Id, "r", new("Rload", "2k")).Apply(document);
        Assert.Equal([new("Rload", "2k")], document.Sheets[0].Parameters);
        Assert.Throws<EditException>(() => new SetSheetParameter(sheet.Id, null, new("RLOAD", "1")).Apply(document));
        Assert.Empty(new SetSheetParameter(sheet.Id, "Rload", null).Apply(document).Sheets[0].Parameters);

        var model = new ProjectModel("D1", ".model D1 D");
        document = new SetModel(null, model).Apply(document);
        Assert.Throws<EditException>(() => new SetModel(null, model with { Name = "d1" }).Apply(document));
        document = new SetModel(null, new("D1", ".subckt D1 a b\n.ends", true)).Apply(document); // another kind
        Assert.Equal([".subckt D1 a b\n.ends"], new SetModel(model, null).Apply(document).Models.Select(m => m.Text));
    }

    [Fact]
    public void Models_are_read_with_their_comments_and_lines()
    {
        const string Text = "* a diode\n.model DX D(IS=1f\n+ N=2)\n\n.subckt amp in out\n.model Q NPN\n.subckt inner a\n.ends\nR1 in out 1k\n.ends amp\n.param a=1\n.model V ako:DX D(N=3)";

        var models = ProjectModel.Read(Text, out var rest);

        Assert.Equal([("DX", "D"), ("amp", ""), ("V", "D")], models.Select(m => (m.Name, m.Type)));
        Assert.Equal("* a diode\n.model DX D(IS=1f\n+ N=2)", models[0].Text);
        Assert.Equal(".param a=1", rest);
        Assert.Equal(models, ProjectModel.Read(ProjectModel.Write(models), out var none));
        Assert.Equal("", none);
    }

    [Fact]
    public void Definitions_move_and_the_rest_of_a_directive_stays()
    {
        var sheet = Sheet("Main", ".param R=1M C={R*2} ; the filter\n.ic V(out)=0", ".model DX D(IS=1f)", ".tran 1m");

        var moved = new MoveDefinitions().Move(Document(sheet));

        Assert.Equal(["R", "C"], moved.Parameters);
        Assert.Equal(["DX"], moved.Models);
        Assert.Equal([new("R", "1m") { Comment = "the filter" }, new("C", "{R*2}")], moved.Document.Sheets[0].Parameters);
        Assert.Equal([".ic V(out)=0", ".tran 1m"], Texts(moved.Document).Order());
        Assert.True(new MoveDefinitions().Move(moved.Document).IsEmpty);
    }

    [Theory]
    [InlineData(".param f(x)={x*2}")]
    [InlineData(".func f(x) {x*2}")]
    [InlineData(".subckt broken a b\n.param R=1")]
    public void What_is_no_parameter_or_model_stays(string text)
    {
        var document = Document(Sheet("Main", text));

        Assert.True(new MoveDefinitions().Move(document).IsEmpty);
        Assert.Equal(document, new MoveDefinitions().Apply(document));
    }

    [Fact]
    public void A_second_definition_stays_unless_it_replaces_the_first()
    {
        var sheet = Sheet("Main", ".param R=1\n.model DX D(N=1)");
        var document = new MoveDefinitions().Apply(Document(sheet));
        var again = new Directive(ObjectId.NewId(), GridPoint.Origin, ".param R=2\n.model DX D(N=2)");
        document = new AddObjects(sheet.Id, [again]).Apply(document);

        Assert.True(new MoveDefinitions().Move(document).IsEmpty);
        var replaced = new MoveDefinitions([again.Id], Replace: true).Apply(document);
        Assert.Equal("2", replaced.Sheets[0].Parameters.Single().Value);
        Assert.Equal(".model DX D(N=2)", replaced.Models.Single().Text);
        Assert.Empty(Texts(replaced));
    }

    [Theory]
    [InlineData(".model DX D(IS={i})\n.param i=1f")] // uses the block's parameter
    [InlineData(".model D D(IS=1f)")] // elsewhere, D is the simulator's own
    public void A_model_that_means_something_only_in_its_block_stays(string text)
    {
        var block = Sheet("Block", text);
        var document = Document(Using(Sheet("Main"), block), block);

        Assert.Empty(new MoveDefinitions().Apply(document).Models);
    }

    [Theory]
    [InlineData(".model DX D(N=1)", "1", true)]
    [InlineData(".model DX D(N=2)", "1", false)]
    [InlineData("", "DX", false)]
    [InlineData("", "1", true)]
    public void A_block_shares_its_model_when_the_name_means_the_same_everywhere(string onTop, string usedOnTop, bool moves)
    {
        var block = Sheet("Block", ".model DX D(N=1)");
        var document = Document(Using(onTop.Length == 0 ? Sheet("Main") : Sheet("Main", onTop), block, usedOnTop), block);

        var moved = new MoveDefinitions().Apply(document);

        Assert.Equal(!moves, moved.GetSheet(block.Id).Directives.Any());
    }

    [Fact]
    public void Values_are_worked_out_as_the_sheet_is_seen()
    {
        var block = Sheet("Block", ".param twice={R*2}\n.param f(x)={x}") with { Parameters = [new("R", "1k"), new("C", "1M"), new("both", "{R+top}")] };
        var main = Sheet("Main") with { Parameters = [new("top", "10"), new("Rset", "{top*5}"), new("loop", "{pool}"), new("pool", "{loop}")] };
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(block.Id), "X1", GridPoint.Origin) { Properties = PropertyBag.Create(("R", "{Rset}")) };
        var document = Document(main.With(part), block);

        var top = ParameterScope.Of(document, BlockPath.Root);
        Assert.Equal(["top", "Rset", "loop", "pool"], top.Names);
        Assert.Equal(50, top.Evaluate("{Rset}"));
        Assert.Null(top.Evaluate("loop"));
        Assert.Null(top.Evaluate("Rset", of: "Rset"));
        Assert.Null(top.Evaluate("R"));

        var inside = ParameterScope.Of(document, BlockPath.Root.Enter(part.Id));
        Assert.Equal("R", inside.Names[0]);
        Assert.Contains("top", inside.Names);
        Assert.Equal(50, inside.Evaluate("R")); // what the block gives, not the 1k of the sheet
        Assert.Equal(100, inside.Evaluate("twice"));
        Assert.Equal(60, inside.Evaluate("both"));
        Assert.Equal(1e6, inside.Evaluate("C"));
    }

    [Fact]
    public void Ids_say_what_they_stand_for()
    {
        var document = new MoveDefinitions().Apply(Document(Sheet("Main", ".param R=1\n.model DX D")));

        Assert.Equal("parameter R of Main", document.DescribeDefinition(document.Sheets[0].Parameters[0].IdOn(document.Sheets[0].Id)));
        Assert.Equal("model DX", document.DescribeDefinition(document.Models[0].Id));
        Assert.Null(document.DescribeDefinition(ObjectId.NewId()));
    }
}
