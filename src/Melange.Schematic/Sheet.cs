using System.Collections.Immutable;
using Melange.Core;

namespace Melange.Schematic;

/// <summary>
/// One schematic sheet: its objects, sorted by id so files and diffs stay stable. Two sheets
/// are equal when they have the same id, name, parameters and objects.
/// </summary>
public sealed record Sheet(ObjectId Id, string Name)
{
    public ImmutableSortedDictionary<ObjectId, SheetObject> Objects { get; init; } = ImmutableSortedDictionary<ObjectId, SheetObject>.Empty;

    /// <summary>
    /// The sheet's parameters, in the order they are listed; no two have the same name (ignoring case). On a sheet used as a
    /// block, the ones that are plain numbers can be set from outside.
    /// </summary>
    public ImmutableList<SheetParameter> Parameters { get; init; } = [];

    public SheetParameter? FindParameter(string name) => Parameters.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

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

    /// <summary>The sheet with <paramref name="item"/> added or replaced; the same sheet when nothing changes.</summary>
    public Sheet With(SheetObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return WithObjects(Objects.SetItem(item.Id, item));
    }

    public Sheet With(IEnumerable<SheetObject> items) => WithObjects(Objects.SetItems(items.Select(i => KeyValuePair.Create(i.Id, i))));

    public Sheet Without(IEnumerable<ObjectId> ids) => WithObjects(Objects.RemoveRange(ids));

    public bool Equals(Sheet? other) =>
        other is not null &&
        (ReferenceEquals(this, other) ||
         (Id == other.Id && Name == other.Name &&
          (ReferenceEquals(Parameters, other.Parameters) || Parameters.SequenceEqual(other.Parameters)) &&
          (ReferenceEquals(Objects, other.Objects) ||
           (Objects.Count == other.Objects.Count &&
            Objects.All(o => other.Objects.TryGetValue(o.Key, out var item) && o.Value.Equals(item))))));

    public override int GetHashCode() => HashCode.Combine(Id, Name, Objects.Count);

    // Returning the same instance when nothing changed lets edits that change nothing be detected.
    private Sheet WithObjects(ImmutableSortedDictionary<ObjectId, SheetObject> objects) =>
        ReferenceEquals(objects, Objects) ? this : this with { Objects = objects };
}
