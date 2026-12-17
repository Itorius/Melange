using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

/// <summary>A one-sheet document with a resistor, a wire and a label.</summary>
internal sealed class TestDocument
{
    public static readonly ComponentRef Resistor = ComponentRef.Parse("melange-basic:resistor");

    public TestDocument()
    {
        Sheet = new Sheet(ObjectId.NewId(), "Main");
        R1 = new ComponentInstance(ObjectId.NewId(), Resistor, "R1", new GridPoint(0, 0)) { Properties = PropertyBag.Create(("value", "1k")) };
        Wire = new Wire(ObjectId.NewId(), new GridPoint(0, 64), new GridPoint(64, 64));
        Label = new NetLabel(ObjectId.NewId(), new GridPoint(64, 64), "OUT");

        var document = new AddSheet(Sheet).Apply(SchematicDocument.Empty);
        Document = new AddObjects(Sheet.Id, [R1, Wire, Label]).Apply(document);
        History = new EditHistory<SchematicDocument>(Document);
    }

    public Sheet Sheet { get; }

    public ComponentInstance R1 { get; }

    public Wire Wire { get; }

    public NetLabel Label { get; }

    public SchematicDocument Document { get; }

    public EditHistory<SchematicDocument> History { get; }

    public Sheet CurrentSheet => History.Current.GetSheet(Sheet.Id);
}
