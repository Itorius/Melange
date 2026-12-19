using Avalonia.Input;
using Melange.Controls.Schematic.Tools;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;
using Melange.Schematic.Spatial;

namespace Melange.Controls.Tests;

/// <summary>A tool host without a window: edits apply straight to the sheet, text answers come from a queue.</summary>
internal sealed class FakeToolHost : ISchematicToolHost
{
    /// <summary>A vertical two-pin part, 16 wide: pins at its origin and 64 below.</summary>
    public static readonly ComponentRef Part = ComponentRef.Parse("test:two-pin");

    private Sheet? _sheet;

    public FakeToolHost(Sheet sheet)
    {
        Sheet = sheet;
    }

    public Sheet? Sheet
    {
        get => _sheet;
        set
        {
            _sheet = value;
            Index = value is null ? null : new SpatialIndex(value, new SheetGeometry(c => new GridRect(c.Position + new GridPoint(-8, 0), c.Position + new GridPoint(8, 64))));
        }
    }

    public SpatialIndex? Index { get; private set; }

    public IPinResolver Pins { get; } = new TwoPins();

    public IReadOnlySet<ObjectId> Selection { get; set; } = new HashSet<ObjectId>();

    public Sheet? Preview { get; set; }

    public SelectionBox? SelectionBox { get; set; }

    public GridPoint? Target { get; set; }

    public ISchematicClipboard Clipboard { get; } = new MemoryClipboard();

    public Melange.Library.IComponentCatalog? Library { get; set; }

    public List<SchematicEdit> Edits { get; } = [];

    public int Ended { get; private set; }

    /// <summary>Answers for text requests, in order; null cancels. Empty queue: the initial text.</summary>
    public Queue<string?> Answers { get; } = new();

    public List<TextRequest> Requests { get; } = [];

    public static ToolPointer At(int x, int y, KeyModifiers modifiers = KeyModifiers.None) =>
        new(new GridPoint(x, y), new GridPoint((int)Math.Round(x / 16.0) * 16, (int)Math.Round(y / 16.0) * 16), modifiers, 4);

    public void Execute(SchematicEdit edit)
    {
        Edits.Add(edit);
        Sheet = edit.Apply(SchematicDocument.Empty.AddSheet(Sheet!)).GetSheet(Sheet!.Id);
    }

    public void EndTool() => Ended++;

    /// <summary>The objects probed, in order.</summary>
    public List<ObjectId> Probes { get; } = [];

    public void Probe(ObjectId id) => Probes.Add(id);

    public Task<string?> RequestTextAsync(TextRequest request)
    {
        Requests.Add(request);
        return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : request.Initial);
    }

    private sealed class TwoPins : IPinResolver
    {
        public ResolvedPins? Resolve(ComponentInstance component) => component.Definition.Name == "ground"
            ? new([new("0", GridPoint.Origin)], IsGround: true)
            : new([new("1", GridPoint.Origin), new("2", new GridPoint(0, 64))]);
    }
}
