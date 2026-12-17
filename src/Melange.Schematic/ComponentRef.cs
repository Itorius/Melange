namespace Melange.Schematic;

/// <summary>
/// A reference to a component definition in a library source, written <c>source:name</c>
/// (<c>melange-basic:resistor</c>, <c>ltspice:res</c>). A schematic stores the reference,
/// never a copy of the definition.
/// </summary>
public readonly record struct ComponentRef
{
    public ComponentRef(string source, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (source.Contains(':', StringComparison.Ordinal))
        {
            throw new ArgumentException("A library source id cannot contain ':'.", nameof(source));
        }

        Source = source;
        Name = name;
    }

    public string Source { get; }

    public string Name { get; }

    public static ComponentRef Parse(string text) =>
        TryParse(text, out var reference) ? reference : throw new FormatException($"'{text}' is not a component reference; expected 'source:name'.");

    public static bool TryParse(string? text, out ComponentRef reference)
    {
        reference = default;
        var colon = text?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        if (colon <= 0 || colon == text!.Length - 1 || string.IsNullOrWhiteSpace(text[..colon]) || string.IsNullOrWhiteSpace(text[(colon + 1)..]))
        {
            return false;
        }

        reference = new ComponentRef(text[..colon], text[(colon + 1)..]);
        return true;
    }

    public override string ToString() => $"{Source}:{Name}";
}
