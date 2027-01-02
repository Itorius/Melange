using System.Collections.Immutable;
using System.Globalization;
using Melange.Core.Geometry;
using Melange.Formats.LTspice.Symbols;
using Melange.Library;
using Melange.Library.Symbols;

namespace Melange.Application.Export;

/// <summary>
/// Draws a Melange part as an LTspice symbol: the same pins and lines, with the designator and the value where Melange
/// shows them. LTspice does not fill shapes, so filled ones become outlines.
/// </summary>
internal static class AsyDrawing
{
    // LTspice's font sizes 0 to 7 relative to the normal one (2), which is Melange's default.
    private static readonly double[] FontSizes = [0.625 / 1.5, 1.0 / 1.5, 1.0, 2.0 / 1.5, 2.5 / 1.5, 3.5 / 1.5, 5.0 / 1.5, 7.0 / 1.5];

    /// <param name="definition">The part; its pins are in the order of the netlist.</param>
    /// <param name="symbol">Its symbol; a box around the pins when null.</param>
    /// <param name="type">The symbol type: <c>CELL</c>, or <c>BLOCK</c> for a schematic.</param>
    /// <param name="attributes">The symbol's attributes.</param>
    public static AsySymbol Of(ComponentDefinition definition, SymbolDefinition? symbol, string type, IReadOnlyDictionary<string, string> attributes)
    {
        var shapes = ImmutableArray.CreateBuilder<AsyShape>();
        var texts = ImmutableArray.CreateBuilder<AsyText>();
        var windows = ImmutableArray.CreateBuilder<AsyWindow>();
        foreach (var primitive in symbol?.Graphics ?? Box(definition))
        {
            switch (primitive)
            {
                case SymbolLine l:
                    Shape(AsyShapeKind.Line, l.Style, l.A, l.B);
                    break;
                case SymbolRect r:
                    Shape(AsyShapeKind.Rectangle, r.Style, r.A, r.B);
                    break;
                case SymbolEllipse e:
                    Shape(AsyShapeKind.Circle, e.Style, e.A, e.B);
                    break;
                case SymbolArc a:
                    Shape(AsyShapeKind.Arc, a.Style, a.A, a.B, a.Start, a.End);
                    break;
                case SymbolPolygon p:
                    foreach (var (from, to) in p.Points.Zip(p.Closed ? p.Points.Skip(1).Append(p.Points[0]) : p.Points.Skip(1)))
                    {
                        Shape(AsyShapeKind.Line, p.Style, from, to);
                    }

                    break;
                case SymbolText t:
                    texts.Add(new AsyText(t.Anchor, Alignment(t.Alignment, t.Vertical), Size(t.Size), t.Text));
                    break;

                // Whatever Melange shows below the designator, a value or a model, is LTspice's Value.
                case SymbolField f when windows.Count < 2:
                    var number = f.Field.Equals(SymbolField.Designator, StringComparison.OrdinalIgnoreCase) ? 0 : 3;
                    if (windows.All(w => w.Number != number))
                    {
                        windows.Add(new AsyWindow(number, f.Anchor, Alignment(f.Alignment, f.Vertical), Size(f.Size)));
                    }

                    break;
            }
        }

        // A pin that is a bus is one pin in LTspice too.
        var pins = definition.Pins.Where(p => p.Bus is null or { Place: 0 }).Select((p, i) => new AsyPin(p.Position, new AsyAlignment("NONE"), 0, new Dictionary<string, string>
        {
            ["PinName"] = p.Bus?.Name.ToString() ?? p.Name,
            ["SpiceOrder"] = (i + 1).ToString(CultureInfo.InvariantCulture),
        }));
        return new AsySymbol(type, shapes.ToImmutable(), texts.ToImmutable(), windows.ToImmutable(), attributes, [.. pins], []);

        void Shape(AsyShapeKind kind, LineStyle style, params ImmutableArray<GridPoint> points) => shapes.Add(new AsyShape(kind, points, (int)style, false));
    }

    private static ImmutableArray<SymbolPrimitive> Box(ComponentDefinition definition)
    {
        var bounds = (GridRect.Bounds(definition.Pins.Select(p => p.Position)) ?? new GridRect(GridPoint.Origin, GridPoint.Origin)).Inflate(8);
        return
        [
            new SymbolRect(bounds.Min, bounds.Max),
            new SymbolField(new GridPoint(bounds.Max.X + 8, bounds.Min.Y + 8), SymbolField.Designator),
            new SymbolField(new GridPoint(bounds.Max.X + 8, bounds.Min.Y + 32), "value"),
        ];
    }

    private static AsyAlignment Alignment(TextAlignment alignment, bool vertical) => new((vertical ? "V" : "") + alignment);

    private static int Size(int size)
    {
        var scale = size / (double)SymbolText.DefaultSize;
        return Enumerable.Range(0, FontSizes.Length).MinBy(i => Math.Abs(FontSizes[i] - scale));
    }
}
