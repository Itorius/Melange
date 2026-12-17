using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Melange.Schematic;

/// <summary>
/// The parameter values of a component instance, stored as entered (<c>4k7</c>, <c>{R*2}</c>).
/// Names are case-insensitive, as in SPICE; a name keeps the spelling it was first set with.
/// Two bags are equal when they hold the same names and values.
/// </summary>
public sealed class PropertyBag : IReadOnlyDictionary<string, string>, IEquatable<PropertyBag>
{
    private readonly ImmutableSortedDictionary<string, string> _items;

    private PropertyBag(ImmutableSortedDictionary<string, string> items) => _items = items;

    public static PropertyBag Empty { get; } = new(ImmutableSortedDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase));

    public int Count => _items.Count;

    public IEnumerable<string> Keys => _items.Keys;

    public IEnumerable<string> Values => _items.Values;

    public string this[string key] => _items[key];

    public static PropertyBag Create(IEnumerable<KeyValuePair<string, string>> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Aggregate(Empty, (bag, item) => bag.Set(item.Key, item.Value));
    }

    public static PropertyBag Create(params ReadOnlySpan<(string Name, string Value)> items)
    {
        var bag = Empty;
        foreach (var (name, value) in items)
        {
            bag = bag.Set(name, value);
        }

        return bag;
    }

    public PropertyBag Set(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);

        if (_items.TryGetKey(name, out var existing))
        {
            return _items[existing] == value ? this : new PropertyBag(_items.SetItem(existing, value));
        }

        return new PropertyBag(_items.Add(name, value));
    }

    public PropertyBag Remove(string name) => _items.ContainsKey(name) ? new PropertyBag(_items.Remove(name)) : this;

    public bool ContainsKey(string key) => _items.ContainsKey(key);

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out string value) => _items.TryGetValue(key, out value);

    public string? GetValueOrDefault(string key) => _items.GetValueOrDefault(key);

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(PropertyBag? other) =>
        other is not null &&
        (ReferenceEquals(this, other) ||
         (Count == other.Count && _items.All(item => other.TryGetValue(item.Key, out var v) && v == item.Value)));

    public override bool Equals(object? obj) => obj is PropertyBag other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var (name, value) in _items)
        {
            hash.Add(name, StringComparer.OrdinalIgnoreCase);
            hash.Add(value);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => string.Join(", ", _items.Select(i => $"{i.Key}={i.Value}"));
}
