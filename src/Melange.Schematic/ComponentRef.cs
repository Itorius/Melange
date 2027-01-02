using Melange.Core;

namespace Melange.Schematic;

/// <summary>
/// A reference to a component definition in a library source, written <c>source:name</c>
/// (<c>melange-basic:resistor</c>, <c>ltspice:res</c>). A schematic stores the reference,
/// never a copy of the definition.
/// </summary>
public readonly record struct ComponentRef
{
    /// <summary>The reserved source of hierarchical blocks: <c>sheet:&lt;sheet id&gt;</c> is the sheet with that id.</summary>
    public const string SheetSource = "sheet";

    /// <summary>The reserved source of code blocks: <c>code:pid.cpp</c> is the block in that file, see <see cref="CodeFile"/>.</summary>
    public const string CodeSource = "code";

    public ComponentRef(string source, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (source.Contains(':', StringComparison.Ordinal) || source.Trim() != source)
        {
            throw new ArgumentException("A library source id cannot contain ':' or start or end with spaces.", nameof(source));
        }

        if (name.Trim() != name)
        {
            throw new ArgumentException("A component name cannot start or end with spaces.", nameof(name));
        }

        Source = source;
        Name = name;
    }

    /// <summary>The library source id; null only for <c>default(ComponentRef)</c>, which is not a valid reference.</summary>
    public string Source { get; }

    public string Name { get; }

    /// <summary>The sheet a hierarchical block stands for, or null for a library part.</summary>
    public ObjectId? SheetId =>
        string.Equals(Source, SheetSource, StringComparison.OrdinalIgnoreCase) && ObjectId.TryParse(Name, out var id) ? id : null;

    /// <summary>Whether it is a code block, whose name is its file.</summary>
    public bool IsCode => string.Equals(Source, CodeSource, StringComparison.OrdinalIgnoreCase);

    /// <summary>The reference of a block that stands for the sheet <paramref name="sheetId"/>.</summary>
    public static ComponentRef ForSheet(ObjectId sheetId) => new(SheetSource, sheetId.ToString());

    public static ComponentRef Parse(string text) =>
        TryParse(text, out var reference) ? reference : throw new FormatException($"'{text}' is not a component reference; expected 'source:name'.");

    public static bool TryParse(string? text, out ComponentRef reference)
    {
        reference = default;
        var colon = text?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        if (colon <= 0 || colon == text!.Length - 1)
        {
            return false;
        }

        string source = text[..colon], name = text[(colon + 1)..];
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(name) || source.Trim() != source || name.Trim() != name)
        {
            return false;
        }

        reference = new ComponentRef(text[..colon], text[(colon + 1)..]);
        return true;
    }

    public override string ToString() => $"{Source}:{Name}";
}
