using System.Collections.Immutable;
using Melange.Core.Geometry;
using Melange.Formats.LTspice.Symbols;

namespace Melange.Formats.LTspice.Schematics;

/// <summary>A wire between two points.</summary>
public sealed record AscWire(GridPoint A, GridPoint B);

/// <summary>A bus tap. It is only drawn: which net a wire at a bus is, is in the wire's own label. Either end can be the one on the bus.</summary>
public sealed record AscBusTap(GridPoint A, GridPoint B);

/// <summary>
/// A net name at a point; <c>0</c> is ground. <see cref="PortType"/> is the <c>IOPIN</c> direction
/// (<c>In</c>, <c>Out</c>, <c>BiDir</c>) when the flag is a port, else null.
/// </summary>
public sealed record AscFlag(GridPoint Position, string Name, string? PortType = null)
{
    public bool IsGround => Name == "0";
}

/// <summary>
/// A placed symbol: its name as written (<c>res</c>, <c>Opamps\LT1001</c>), its origin, its orientation
/// (<c>R0</c> to <c>R270</c>, or <c>M0</c> to <c>M270</c> when mirrored) and the attributes set on it.
/// </summary>
public sealed record AscSymbol(int Line, string Name, GridPoint Position, string Orientation, IReadOnlyDictionary<string, string> Attributes, ImmutableArray<AsyWindow> Windows)
{
    /// <summary>An attribute (<c>SYMATTR</c>) such as <c>InstName</c> or <c>Value</c>, ignoring case; null when absent or empty.</summary>
    public string? Attribute(string name) =>
        Attributes.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
}

/// <summary>Text on the sheet: a SPICE directive (written with <c>!</c>) or a comment (<c>;</c>). Lines are separated by <c>\n</c>.</summary>
public sealed record AscText(int Line, GridPoint Position, AsyAlignment Alignment, int Size, bool IsDirective, string Text);

/// <summary>A label that shows a simulated value at a point.</summary>
public sealed record AscDataFlag(int Line, GridPoint Position, string Expression);

/// <summary>An LTspice schematic file (<c>.asc</c>) as written, before mapping to Melange's model.</summary>
public sealed record AscSchematic(
    ImmutableArray<AscWire> Wires,
    ImmutableArray<AscFlag> Flags,
    ImmutableArray<AscSymbol> Symbols,
    ImmutableArray<AscText> Texts,
    ImmutableArray<AsyShape> Shapes,
    ImmutableArray<AscDataFlag> DataFlags,
    ImmutableArray<AsySkipped> Skipped)
{
    public ImmutableArray<AscBusTap> BusTaps { get; init; } = [];
}
