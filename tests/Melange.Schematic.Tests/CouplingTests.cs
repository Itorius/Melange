using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class CouplingTests
{
    private static readonly ComponentInstance L1 = L("L1", 0), L2 = L("L2", 200), L3 = L("L3", 400);
    private static readonly Sheet Main = new Sheet(ObjectId.NewId(), "Main").With([L1, L2, L3]);

    private static ComponentInstance L(string name, int x) => new(ObjectId.NewId(), ComponentRef.Parse("melange-basic:inductor"), name, new GridPoint(x, 0));

    private static InductorCoupling K(string name, string coefficient, params ComponentInstance[] inductors) =>
        new(ObjectId.NewId(), name, [.. inductors.Select(i => i.Id)], coefficient);

    private static SchematicDocument With(params InductorCoupling[] couplings) =>
        couplings.Aggregate(SchematicDocument.Empty.AddSheet(Main), (d, c) => new SetCoupling(Main.Id, c.Id, c).Apply(d));

    [Theory]
    [InlineData("0.99", null)]
    [InlineData("-1", null)]
    [InlineData("990m", null)]
    [InlineData("{k}", null)]
    [InlineData("1.01", "from -1 to 1")]
    [InlineData("k", "expression in braces")]
    [InlineData("", "needs a coefficient")]
    public void A_coefficient_is_from_minus_one_to_one_or_an_expression(string coefficient, string? problem)
    {
        var found = K("K1", coefficient, L1, L2).Problem;

        Assert.Equal(problem is null, found is null);
        Assert.Contains(problem ?? "", found ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void Three_inductors_cannot_all_oppose_each_other_fully()
    {
        Assert.Null(K("K1", "-0.5", L1, L2, L3).Problem);
        Assert.NotNull(K("K1", "-0.6", L1, L2, L3).Problem);
    }

    [Fact]
    public void What_cannot_be_coupled_is_refused()
    {
        var document = With(K("K1", "1", L1, L2));

        foreach (var wrong in new[] { K("K2", "1", L2, L1), K("k1", "1", L2, L3), K("K2", "1", L1), K("K2", "1", L1, L1), K("X1", "1", L1, L3), K("K2", "1", L1, L("L9", 0)) })
        {
            Assert.Throws<EditException>(() => new SetCoupling(Main.Id, wrong.Id, wrong).Apply(document));
        }

        Assert.Equal("K2", SetCoupling.NextName(document));
    }

    [Fact]
    public void Deleting_an_inductor_takes_it_out_of_its_couplings()
    {
        var document = With(K("K1", "0.9", L1, L2, L3));

        var two = new RemoveObjects(Main.Id, [L2.Id]).Apply(document);
        Assert.Equal([L1.Id, L3.Id], Assert.Single(two.Sheets[0].Couplings).Inductors);
        Assert.Empty(new RemoveObjects(Main.Id, [L3.Id]).Apply(two).Sheets[0].Couplings);
    }

    [Fact]
    public void Copies_are_coupled_to_each_other()
    {
        var document = With(K("K1", "0.9", L1, L2, L3));
        var clip = SchematicClip.Of(document.Sheets[0], [L3.Id, L1.Id]);
        var copies = ObjectCopies.Make(clip.Objects, new GridPoint(0, 200), ["L1", "L2", "L3"]);

        var pasted = new CompositeEdit("Paste", [new AddObjects(Main.Id, copies), new AddCouplings(Main.Id, ObjectCopies.Couplings(clip, copies))]).Apply(document);

        var made = pasted.Sheets[0].Couplings[1];
        Assert.Equal(("K2", "0.9"), (made.Name, made.Coefficient));
        Assert.Equal([copies[1].Id, copies[0].Id], made.Inductors);
        Assert.Empty(SchematicClip.Of(document.Sheets[0], [L1.Id]).Couplings);
    }

    [Theory]
    [InlineData("K1 L1 L2 0.99", "K1", "0.99", 2)]
    [InlineData("  kt l1 L2\n+ L3 {k} ; all windings", "kt", "{k}", 3)]
    public void A_line_typed_as_a_directive_becomes_a_coupling(string text, string name, string coefficient, int count)
    {
        var directive = new Directive(ObjectId.NewId(), GridPoint.Origin, text + "\n.ic I(L1)=0");
        var move = new MoveDefinitions().Move(SchematicDocument.Empty.AddSheet(Main.With(directive)));

        var coupling = Assert.Single(move.Document.Sheets[0].Couplings);
        Assert.Equal((name, coefficient, count), (coupling.Name, coupling.Coefficient, coupling.Inductors.Length));
        Assert.Equal([name], move.Couplings);
        Assert.Equal(".ic I(L1)=0", Assert.Single(move.Document.Sheets[0].Directives).Text);
    }

    [Theory]
    [InlineData("K1 L1 L9 0.99")]
    [InlineData("K1 L1 L2 1.5")]
    [InlineData("K1 L1 0.5")]
    [InlineData(".subckt T a b\nL1 a 0 1\nL2 b 0 1\nK1 L1 L2 1\n* .ends")]
    public void Another_line_stays_as_it_is(string text)
    {
        var document = SchematicDocument.Empty.AddSheet(Main.With(new Directive(ObjectId.NewId(), GridPoint.Origin, text)));

        Assert.True(new MoveDefinitions().Move(document).IsEmpty);
        Assert.Equal(document, new MoveDefinitions().Apply(document));
    }

    [Fact]
    public void Typing_a_coupling_again_changes_it()
    {
        var document = With(K("K1", "0.9", L1, L2));
        var directive = new Directive(ObjectId.NewId(), GridPoint.Origin, "K1 L1 L2 0.5");
        document = new AddObjects(Main.Id, [directive]).Apply(document);

        Assert.True(new MoveDefinitions().Move(document).IsEmpty);
        Assert.Equal("0.5", Assert.Single(new MoveDefinitions([directive.Id], Replace: true).Apply(document).Sheets[0].Couplings).Coefficient);
    }

    [Fact]
    public void A_coupling_is_a_change_of_the_sheet()
    {
        var before = SchematicDocument.Empty.AddSheet(Main);
        var after = With(K("K1", "0.9", L1, L2));

        Assert.NotEqual(before, after);
        Assert.Equal(ChangeKind.Changed, Assert.Single(SchematicDiff.Compute(before, after).Sheets).Kind);
    }
}
