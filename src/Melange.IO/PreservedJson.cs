using System.Collections.Immutable;
using System.Text.Json.Nodes;

namespace Melange.IO;

/// <summary>
/// JSON properties a file had that this version of Melange does not understand, kept so that
/// saving does not strip what a newer version wrote. Keyed by where they were found: <see cref="Root"/>
/// for the project file's top level, <c>sheet:</c> plus a sheet id for a sheet file's, an object's id,
/// or <c>profile:</c> plus a profile name.
/// </summary>
public sealed class PreservedJson
{
    public const string Root = "$";

    private readonly ImmutableDictionary<string, JsonObject> _items;

    private PreservedJson(ImmutableDictionary<string, JsonObject> items) => _items = items;

    public static PreservedJson Empty { get; } = new(ImmutableDictionary<string, JsonObject>.Empty);

    public bool IsEmpty => _items.IsEmpty;

    public IEnumerable<string> Keys => _items.Keys;

    /// <summary>A copy of the properties kept for <paramref name="key"/>, or null.</summary>
    public JsonObject? Get(string key) => _items.TryGetValue(key, out var value) ? (JsonObject)value.DeepClone() : null;

    public PreservedJson With(string key, JsonObject? properties) =>
        properties is null || properties.Count == 0 ? this : new(_items.SetItem(key, (JsonObject)properties.DeepClone()));

    public PreservedJson Merge(PreservedJson other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return other.IsEmpty ? this : new(_items.SetItems(other._items));
    }
}
