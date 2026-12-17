using System.Collections.Immutable;
using Melange.Core;

namespace Melange.Schematic;

/// <summary>One schematic sheet: its objects, sorted by id so files and diffs stay stable.</summary>
public sealed record Sheet(ObjectId Id, string Name)
{
    public ImmutableSortedDictionary<ObjectId, SheetObject> Objects { get; init; } = ImmutableSortedDictionary<ObjectId, SheetObject>.Empty;

    public IEnumerable<ComponentInstance> Components => Objects.Values.OfType<ComponentInstance>();

    public IEnumerable<Wire> Wires => Objects.Values.OfType<Wire>();

    public IEnumerable<NetLabel> Labels => Objects.Values.OfType<NetLabel>();

    public IEnumerable<Port> Ports => Objects.Values.OfType<Port>();

    public IEnumerable<TextItem> Texts => Objects.Values.OfType<TextItem>();

    public IEnumerable<Directive> Directives => Objects.Values.OfType<Directive>();

    public SheetObject? Find(ObjectId id) => Objects.GetValueOrDefault(id);

    public T Get<T>(ObjectId id)
        where T : SheetObject =>
        Objects.TryGetValue(id, out var item) && item is T typed
            ? typed
            : throw new EditException($"Sheet '{Name}' has no {typeof(T).Name} with id {id}.");

    public Sheet With(SheetObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return this with { Objects = Objects.SetItem(item.Id, item) };
    }

    public Sheet With(IEnumerable<SheetObject> items) =>
        this with { Objects = Objects.SetItems(items.Select(i => KeyValuePair.Create(i.Id, i))) };

    public Sheet Without(IEnumerable<ObjectId> ids) => this with { Objects = Objects.RemoveRange(ids) };
}
