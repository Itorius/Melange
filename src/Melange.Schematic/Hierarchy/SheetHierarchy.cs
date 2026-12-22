using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Melange.Core;

namespace Melange.Schematic.Hierarchy;

/// <summary>
/// Which sheets of a document are used as blocks, and by what. Sheets no block uses are the top level. Results are cached
/// per snapshot.
/// </summary>
public sealed class SheetHierarchy
{
    private static readonly ConditionalWeakTable<SchematicDocument, SheetHierarchy> Cache = new();

    private readonly SchematicDocument _document;
    private readonly HashSet<ObjectId> _used;

    private SheetHierarchy(SchematicDocument document)
    {
        _document = document;
        var blocks = document.Sheets
            .SelectMany(s => s.Components.Where(c => c.Definition.SheetId is not null).Select(c => (Sheet: s.Id, Component: c, Target: c.Definition.SheetId!.Value)))
            .ToList();
        var ids = document.Sheets.Select(s => s.Id).ToHashSet();

        _used = blocks.Select(b => b.Target).Where(ids.Contains).ToHashSet();
        TopSheets = [.. document.Sheets.Where(s => !_used.Contains(s.Id))];
        Missing = [.. blocks.Where(b => !ids.Contains(b.Target)).Select(b => b.Component)];

        // A block is recursive when its sheet leads back to the sheet it is placed on.
        var targets = blocks.Where(b => ids.Contains(b.Target)).ToLookup(b => b.Sheet, b => b.Target);
        var reachable = ids.ToDictionary(id => id, id => Reach(id, targets));
        Recursive = [.. blocks.Where(b => ids.Contains(b.Target) && reachable[b.Target].Contains(b.Sheet)).Select(b => b.Component)];
    }

    /// <summary>The sheets no block uses, in document order.</summary>
    public ImmutableArray<Sheet> TopSheets { get; }

    /// <summary>Blocks whose sheet is not in the document.</summary>
    public ImmutableArray<ComponentInstance> Missing { get; }

    /// <summary>Blocks that contain the sheet they are placed on, directly or through other blocks.</summary>
    public ImmutableArray<ComponentInstance> Recursive { get; }

    public bool HasBlocks => _used.Count > 0;

    /// <summary>Whether a block uses the sheet.</summary>
    public bool IsBlock(ObjectId sheet) => _used.Contains(sheet);

    /// <summary>
    /// The components whose designators must differ from each other: those of all top-level sheets together, and those of
    /// each sheet used as a block.
    /// </summary>
    public IEnumerable<IEnumerable<ComponentInstance>> DesignatorScopes =>
        _document.Sheets.Where(s => IsBlock(s.Id)).Select(s => s.Components).Prepend(TopSheets.SelectMany(s => s.Components));

    /// <summary>The shortest way to a sheet: the root for a top-level one, null when no top-level sheet leads there.</summary>
    public BlockPath? PathTo(ObjectId sheet)
    {
        var open = new Queue<(ObjectId Sheet, BlockPath Path)>(TopSheets.Select(s => (s.Id, BlockPath.Root)));
        var seen = TopSheets.Select(s => s.Id).ToHashSet();
        while (open.TryDequeue(out var next))
        {
            if (next.Sheet == sheet)
            {
                return next.Path;
            }

            foreach (var block in _document.FindSheet(next.Sheet)?.Components ?? [])
            {
                if (block.Definition.SheetId is { } target && seen.Add(target))
                {
                    open.Enqueue((target, next.Path.Enter(block.Id)));
                }
            }
        }

        return null;
    }

    public static SheetHierarchy Of(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Cache.GetValue(document, d => new SheetHierarchy(d));
    }

    /// <summary>Whether placing a block of <paramref name="sheet"/> on <paramref name="on"/> would make a sheet contain itself.</summary>
    public static bool WouldRecurse(SchematicDocument document, ObjectId sheet, ObjectId on)
    {
        ArgumentNullException.ThrowIfNull(document);
        var targets = document.Sheets
            .SelectMany(s => s.Components.Select(c => (s.Id, Target: c.Definition.SheetId)))
            .Where(b => b.Target is not null)
            .ToLookup(b => b.Id, b => b.Target!.Value);
        return Reach(sheet, targets).Contains(on);
    }

    /// <summary>The sheet itself and every sheet below it.</summary>
    private static HashSet<ObjectId> Reach(ObjectId sheet, ILookup<ObjectId, ObjectId> targets)
    {
        var found = new HashSet<ObjectId> { sheet };
        var open = new Stack<ObjectId>([sheet]);
        while (open.TryPop(out var next))
        {
            foreach (var target in targets[next].Where(found.Add))
            {
                open.Push(target);
            }
        }

        return found;
    }
}
