using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class SavePartTests
{
    private static readonly ComponentRef Old = new("project", "Old");
    private static readonly ComponentRef New = new("project", "New");

    private static SchematicDocument Document() => SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With([
        new ComponentInstance(ObjectId.NewId(), Old, "X1", GridPoint.Origin),
        new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), "R1", new(200, 0))]));

    [Fact]
    public void A_new_part_is_added()
    {
        var saved = new SavePart(new ProjectPart(Old, "a")).Apply(Document());

        Assert.Equal(new ProjectPart(Old, "a"), Assert.Single(saved.Parts));
    }

    [Fact]
    public void A_part_changes_in_place_and_the_sheets_follow_its_name()
    {
        var document = new SavePart(new ProjectPart(Old, "a")).Apply(Document());

        var saved = new SavePart(new ProjectPart(New, "b"), Old).Apply(document);

        Assert.Equal(new ProjectPart(New, "b"), Assert.Single(saved.Parts));
        Assert.Equal(["project:New", "melange-basic:resistor"], saved.Sheets[0].Components.OrderBy(c => c.Position.X).Select(c => c.Definition.ToString()));
        Assert.Same(document, new SavePart(new ProjectPart(Old, "a"), Old).Apply(document));
    }

    [Fact]
    public void Two_parts_can_not_have_one_name()
    {
        var document = new SavePart(new ProjectPart(New, "b")).Apply(new SavePart(new ProjectPart(Old, "a")).Apply(Document()));

        Assert.Throws<EditException>(() => new SavePart(new ProjectPart(new("project", "new"), "c")).Apply(document));
        Assert.Throws<EditException>(() => new SavePart(new ProjectPart(New, "c"), Old).Apply(document));
    }
}
