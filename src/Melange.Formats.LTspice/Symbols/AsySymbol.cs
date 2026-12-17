using System.Collections.Immutable;
using Melange.Core.Geometry;

namespace Melange.Formats.LTspice.Symbols;

public enum AsyShapeKind
{
    Line,
    Rectangle,
    Circle,
    Arc,
}

/// <summary>
/// A <c>LINE</c>, <c>RECTANGLE</c>, <c>CIRCLE</c> or <c>ARC</c>. Lines have their two ends,
/// rectangles and circles two opposite corners of their box, arcs the box then the start and end
/// points. <see cref="Style"/> is LTspice's dash style 0 to 4.
/// </summary>
public sealed record AsyShape(AsyShapeKind Kind, ImmutableArray<GridPoint> Points, int Style, bool Wide)
{
    public bool Equals(AsyShape? other) =>
        other is not null && Kind == other.Kind && Points.SequenceEqual(other.Points) && Style == other.Style && Wide == other.Wide;

    public override int GetHashCode() => HashCode.Combine(Kind, Points.Length, Style, Wide);
}

/// <summary>
/// Text alignment as LTspice writes it: <c>Left</c>, <c>Right</c>, <c>Center</c>, <c>Top</c>,
/// <c>Bottom</c>, each optionally prefixed with <c>V</c> for vertical text, or <c>Invisible</c>.
/// </summary>
public readonly record struct AsyAlignment(string Name)
{
    public bool IsVertical => Name.Length > 1 && Name[0] is 'V' or 'v' && !Name.Equals("Invisible", StringComparison.OrdinalIgnoreCase);

    public bool IsInvisible => Name.Equals("Invisible", StringComparison.OrdinalIgnoreCase);

    /// <summary>The alignment without the vertical prefix, such as <c>Left</c>.</summary>
    public string Horizontal => IsVertical ? Name[1..] : Name;

    public override string ToString() => Name;
}

/// <summary>Fixed text on the symbol. <see cref="Size"/> is LTspice's font size index 0 to 7 (2 is normal).</summary>
public sealed record AsyText(GridPoint Position, AsyAlignment Alignment, int Size, string Text);

/// <summary>
/// Where an instance attribute is shown: <c>WINDOW 0</c> is the instance name, <c>3</c> the
/// value, <c>123</c> Value2, <c>38</c> SpiceModel, <c>39</c> SpiceLine, <c>40</c> SpiceLine2.
/// </summary>
public sealed record AsyWindow(int Number, GridPoint Position, AsyAlignment Alignment, int Size);

/// <summary>A pin and its <c>PINATTR</c>s (<c>PinName</c>, <c>SpiceOrder</c>).</summary>
public sealed record AsyPin(GridPoint Position, AsyAlignment Alignment, int Offset, IReadOnlyDictionary<string, string> Attributes)
{
    public string? Name => Attributes.GetValueOrDefault("PinName");

    public int? SpiceOrder => int.TryParse(Attributes.GetValueOrDefault("SpiceOrder"), out var order) ? order : null;
}

/// <summary>A line the reader did not understand, kept for the log of what did not map.</summary>
public sealed record AsySkipped(int Line, string Text, string Reason)
{
    public override string ToString() => $"line {Line}: {Reason}: {Text}";
}

/// <summary>An LTspice symbol file (<c>.asy</c>) as written, before mapping to Melange's model.</summary>
public sealed record AsySymbol(
    string SymbolType,
    ImmutableArray<AsyShape> Shapes,
    ImmutableArray<AsyText> Texts,
    ImmutableArray<AsyWindow> Windows,
    IReadOnlyDictionary<string, string> Attributes,
    ImmutableArray<AsyPin> Pins,
    ImmutableArray<AsySkipped> Skipped)
{
    /// <summary>A symbol attribute (<c>SYMATTR</c>) such as <c>Prefix</c> or <c>Value</c>, ignoring case; null when absent or empty.</summary>
    public string? Attribute(string name) =>
        Attributes.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
}
