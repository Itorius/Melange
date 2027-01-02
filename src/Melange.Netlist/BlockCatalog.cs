using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Library.Symbols;
using Melange.Schematic;
using Melange.Schematic.Hierarchy;

namespace Melange.Netlist;

/// <summary>
/// A catalog that also knows the sheets of one document as blocks (<c>sheet:&lt;id&gt;</c>), next to the parts of
/// <paramref name="library"/>, the blocks of its source files (<c>code:&lt;file&gt;</c>), and the document's own copies of parts, which
/// count instead of those of <paramref name="library"/>. A block's pins are the ports of its sheet, its parameters are
/// <see cref="BlockParameters"/>, and its symbol is a box around the pins.
/// </summary>
/// <param name="library">Where all other parts come from.</param>
/// <param name="document">The document whose sheets can be blocks.</param>
public sealed class BlockCatalog(IComponentCatalog library, SchematicDocument document) : ISymbolCatalog
{
    private readonly Dictionary<ObjectId, (ComponentDefinition Definition, SymbolDefinition Symbol)> _blocks = [];
    private readonly Lazy<Dictionary<string, ProjectPart>> _parts = new(() => document.Parts.ToDictionary(p => p.Reference.ToString(), StringComparer.OrdinalIgnoreCase));
    private ImmutableDictionary<ObjectId, string>? _names;

    // The same part gives the same definition, however many documents have it.
    private static readonly ConditionalWeakTable<ProjectPart, PartReadResult> OwnParts = [];

    /// <summary>The catalog for <paramref name="document"/>; <paramref name="library"/> itself when it already is one for this document.</summary>
    public static BlockCatalog For(IComponentCatalog library, SchematicDocument document) =>
        library is BlockCatalog blocks && ReferenceEquals(blocks.Document, document) ? blocks : new(library, document);

    public SchematicDocument Document { get; } = document;

    public ComponentDefinition? Find(string reference) =>
        SheetOf(reference) is { } id ? Block(id)?.Definition
        : CodeOf(reference) is { } file ? CodeBlockParts.Find(Document.Code, file)?.Definition
        : Own(reference) is { } own ? own.Definition : library.Find(reference);

    public SymbolDefinition? FindSymbol(string reference) =>
        SheetOf(reference) is { } id ? Block(id)?.Symbol
        : CodeOf(reference) is { } file ? CodeBlockParts.Find(Document.Code, file)?.Symbol
        : Own(reference) is { } own ? own.Symbol : (library as ISymbolCatalog)?.FindSymbol(reference);

    /// <summary>The name of the <c>.subckt</c> a sheet becomes: its own name, made legal and unique.</summary>
    public string SubcircuitName(ObjectId sheet)
    {
        if (_names is null)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _names = Document.Sheets.ToImmutableDictionary(s => s.Id, s => SpiceNames.MakeUnique(SpiceNames.Sanitize(s.Name), used));
        }

        return _names[sheet];
    }

    /// <summary>The definition and symbol of a part the project has of its own; null when it cannot be read, which <c>ProjectStore</c> does not let happen.</summary>
    public static PartContent? Read(ProjectPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return OwnParts.GetValue(part, p => PartFile.Read(p.Text)).Part;
    }

    private PartContent? Own(string reference) => !Document.Parts.IsEmpty && _parts.Value.TryGetValue(reference, out var part) ? Read(part) : null;

    private static ObjectId? SheetOf(string reference) =>
        ComponentRef.TryParse(reference, out var parsed) ? parsed.SheetId : null;

    private static string? CodeOf(string reference) =>
        ComponentRef.TryParse(reference, out var parsed) && parsed.IsCode ? parsed.Name : null;

    private (ComponentDefinition Definition, SymbolDefinition Symbol)? Block(ObjectId id)
    {
        if (Document.FindSheet(id) is not { } sheet)
        {
            return null;
        }

        lock (_blocks)
        {
            if (!_blocks.TryGetValue(id, out var block))
            {
                var pins = BlockPins.Of(sheet);
                _blocks[id] = block = (Define(sheet, pins), Draw(ComponentRef.SheetSource, sheet.Id.ToString(), sheet.Name, sheet.Name, pins));
            }

            return block;
        }
    }

    private ComponentDefinition Define(Sheet sheet, ImmutableArray<BlockPin> pins)
    {
        var parameters = BlockParameters.Of(sheet);

        // Only values given on the block are written; the .subckt line has the others, in SPICE notation as typed on the sheet.
        var values = string.Concat(parameters.Select(p => $"{{?{p.Name}: {p.Name}={{{p.Name}}}}}"));
        return new ComponentDefinition(ComponentRef.SheetSource, sheet.Id.ToString(), "X",
            [.. pins.SelectMany(p => BusName.TryParse(p.Name, out var bus)
                ? bus.Nets.Select((net, place) => new PinDefinition(net, p.Position) { Bus = new BusBit(bus, place) })
                : [new PinDefinition(p.Name, p.Position)])],
            [.. parameters.Select(p => new ParameterDefinition(p.Name) { Inherited = p.Default })],
            $"{{name}} {(pins.IsEmpty ? "0" : "{nodes}")} {SubcircuitName(sheet.Id)}{values}") // LTspice wants at least one node
        {
            Description = sheet.Name,
        };
    }

    /// <summary>A box around the pins, with their names in it and a title below.</summary>
    internal static SymbolDefinition Draw(string source, string name, string title, string description, ImmutableArray<BlockPin> pins)
    {
        const int Margin = 16;
        var body = GridRect.Bounds(pins.Select(p => p.Position)) ?? new GridRect(GridPoint.Origin, new GridPoint(BlockPins.Width, 0));
        if (body.Width == 0)
        {
            // Pins on one side only: the box extends to the other one.
            var left = pins.All(p => p.Direction == PortDirection.Output) ? body.Min.X - BlockPins.Width : body.Min.X;
            body = new GridRect(new GridPoint(left, body.Min.Y), new GridPoint(left + BlockPins.Width, body.Max.Y));
        }

        // Left and right pins need room above and below; pins on the top or bottom edge are already at the border.
        bool OnSide(BlockPin p) => p.Position.X == body.Min.X || p.Position.X == body.Max.X;
        var top = pins.Any(p => OnSide(p) && p.Position.Y == body.Min.Y) || pins.IsEmpty ? body.Min.Y - Margin : body.Min.Y;
        var bottom = pins.Any(p => OnSide(p) && p.Position.Y == body.Max.Y) || pins.IsEmpty ? body.Max.Y + Margin : body.Max.Y;
        body = new GridRect(new GridPoint(body.Min.X, top), new GridPoint(body.Max.X, bottom));

        var graphics = ImmutableArray.CreateBuilder<SymbolPrimitive>();
        graphics.Add(new SymbolRect(body.Min, body.Max));
        foreach (var pin in pins)
        {
            var (x, y) = (pin.Position.X, pin.Position.Y);
            graphics.Add(
                x == body.Max.X ? new SymbolText(new GridPoint(x - 6, y), pin.Name, TextAlignment.Right) :
                y == body.Min.Y && x != body.Min.X ? new SymbolText(new GridPoint(x, y + 4), pin.Name, TextAlignment.Top) :
                y == body.Max.Y && x != body.Min.X ? new SymbolText(new GridPoint(x, y - 4), pin.Name, TextAlignment.Bottom) :
                new SymbolText(new GridPoint(x + 6, y), pin.Name));
        }

        graphics.Add(new SymbolField(new GridPoint(body.Min.X, body.Min.Y - 12), SymbolField.Designator));
        graphics.Add(new SymbolText(new GridPoint(body.Min.X, body.Max.Y + 12), title));
        return new SymbolDefinition(source, name, [.. pins.Select(p => new SymbolPin(p.Name, p.Position))], graphics.ToImmutable())
        {
            Description = description,
        };
    }
}
