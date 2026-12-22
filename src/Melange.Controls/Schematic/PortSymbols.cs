using Melange.Core.Geometry;
using Melange.Library.Symbols;
using Melange.Schematic;

namespace Melange.Controls.Schematic;

/// <summary>The outlines of ports: an arrow into the sheet, out of it, or both. The connection point is the origin.</summary>
internal static class PortSymbols
{
    private static readonly SymbolDefinition Input = Outline("input", new(0, 0), new(-8, -8), new(-24, -8), new(-24, 8), new(-8, 8));
    private static readonly SymbolDefinition Output = Outline("output", new(0, -8), new(16, -8), new(24, 0), new(16, 8), new(0, 8));
    private static readonly SymbolDefinition Bidirectional = Outline("bidirectional", new(0, 0), new(-8, -8), new(-16, -8), new(-24, 0), new(-16, 8), new(-8, 8));

    public static SymbolDefinition For(PortDirection direction) => direction switch
    {
        PortDirection.Input => Input,
        PortDirection.Output => Output,
        _ => Bidirectional,
    };

    /// <summary>Where the name goes: beside the outline, away from the wire.</summary>
    public static (GridPoint Offset, TextAlignment Alignment) NameOf(PortDirection direction) =>
        direction == PortDirection.Output ? (new GridPoint(28, 0), TextAlignment.Left) : (new GridPoint(-28, 0), TextAlignment.Right);

    private static SymbolDefinition Outline(string name, params GridPoint[] points) =>
        new("melange-port", name, [], [new SymbolPolygon([.. points], closed: true)]);
}
