using System.Collections.Immutable;
using Melange.Core.Geometry;
using Melange.Library.Basic;
using Melange.Library.Symbols;

namespace Melange.Application.Models;

/// <summary>What a part made of a model looks like.</summary>
public enum PartShape
{
    Box,
    OpAmp,
    Diode,
    Npn,
    Pnp,
    Nmos,
    Pmos,
    Resistor,
    Capacitor,
    Inductor,
    Voltage,
    Current,
}

/// <summary>A side of a box that pins are at.</summary>
public enum PinSide
{
    Left,
    Right,
    Top,
    Bottom,
}

/// <summary>A pin in a symbol.</summary>
/// <param name="Node">The node of the <c>.subckt</c> line, or the port of the module, that the pin is.</param>
/// <param name="Name">What the symbol calls it.</param>
/// <param name="Side">Its side of a box; the other shapes have a place of their own for each pin.</param>
public sealed record PlacedPin(string Node, string Name, PinSide Side = PinSide.Left);

/// <summary>A symbol without its name: the pins in the order of the model's nodes, and what is drawn.</summary>
internal sealed record PartDrawing(ImmutableArray<SymbolPin> Pins, ImmutableArray<SymbolPrimitive> Graphics)
{
    public bool Equals(PartDrawing? other) => other is not null && Pins.SequenceEqual(other.Pins) && Graphics.SequenceEqual(other.Graphics);

    public override int GetHashCode() => HashCode.Combine(Pins.Length, Graphics.Length);
}

/// <summary>
/// Draws the symbols of parts that are made of a model, and finds out how an existing one was drawn, so that it can be changed. The order of the
/// placed pins says which pin comes first along the side of a box, and which place of another shape each pin has.
/// </summary>
internal static class PartSymbols
{
    private const int Step = 16;

    // Around 9 units a character.
    private const int Character = 9;

    private static readonly ImmutableArray<(string Name, GridPoint Position)> OpAmpPlaces =
    [
        ("Non-inverting input", new(0, 4 * Step)),
        ("Inverting input", new(0, 2 * Step)),
        ("Positive supply", new(3 * Step, 0)),
        ("Negative supply", new(3 * Step, 6 * Step)),
        ("Output", new(6 * Step, 3 * Step)),
    ];

    /// <summary>What the places of a shape are for, in order; empty for a box, which has room for any pins.</summary>
    public static ImmutableArray<string> Places(PartShape shape) => shape switch
    {
        PartShape.Box => [],
        PartShape.OpAmp => [.. OpAmpPlaces.Select(p => p.Name)],
        _ => [.. Basic(shape).Pins.Select(p => p.Name switch
        {
            "D" => "Drain",
            "G" => "Gate",
            "S" => "Source",
            "C" => "Collector",
            "B" => "Base",
            "E" => "Emitter",
            "A" => "Anode",
            "K" => "Cathode",
            "+" => "Positive",
            "-" => "Negative",
            var name => $"Pin {name}",
        })],
    };

    /// <summary>The shapes that a part with this many pins can have.</summary>
    public static IEnumerable<PartShape> For(int pins) => Enum.GetValues<PartShape>().Where(s => s == PartShape.Box || Places(s).Length == pins);

    /// <summary>Draws a part.</summary>
    /// <param name="shape">Its shape, which has a place for each pin.</param>
    /// <param name="pins">The pins as they are placed.</param>
    /// <param name="nodes">The nodes of the model, each of which is one of the pins.</param>
    /// <param name="title">The name on the symbol.</param>
    public static PartDrawing Draw(PartShape shape, IReadOnlyList<PlacedPin> pins, IReadOnlyList<string> nodes, string title)
    {
        var (positions, graphics) = shape switch
        {
            PartShape.Box => Box(pins, title),
            PartShape.OpAmp => ([.. OpAmpPlaces.Select(p => p.Position)], OpAmp(title)),
            _ => ([.. Basic(shape).Pins.Select(p => p.Position)], Titled(Basic(shape), title)),
        };
        return new PartDrawing(
            [.. nodes.Select(node =>
            {
                var at = Enumerable.Range(0, pins.Count).First(i => pins[i].Node == node);
                return new SymbolPin(pins[at].Name, positions[at]);
            })],
            graphics);
    }

    /// <summary>The shape and the placed pins that give a drawing; null when it was not drawn here.</summary>
    public static (PartShape Shape, ImmutableArray<PlacedPin> Pins)? Read(PartDrawing drawing, IReadOnlyList<string> nodes, string title)
    {
        if (drawing.Pins.Length != nodes.Count)
        {
            return null;
        }

        foreach (var shape in For(nodes.Count))
        {
            var pins = (shape == PartShape.Box ? InBox(drawing, nodes) : InPlaces(drawing, nodes, shape)).ToImmutableArray();
            if (pins.Length == nodes.Count && Draw(shape, pins, nodes, title).Equals(drawing))
            {
                return (shape, pins);
            }
        }

        return null;
    }

    private static IEnumerable<PlacedPin> InPlaces(PartDrawing drawing, IReadOnlyList<string> nodes, PartShape shape)
    {
        ImmutableArray<GridPoint> positions = shape == PartShape.OpAmp ? [.. OpAmpPlaces.Select(p => p.Position)] : [.. Basic(shape).Pins.Select(p => p.Position)];
        var (left, right) = (positions.Min(p => p.X), positions.Max(p => p.X));
        return positions.SelectMany(at => Enumerable.Range(0, nodes.Count).Where(i => drawing.Pins[i].Position == at).Take(1)).Select(i => new PlacedPin(nodes[i], drawing.Pins[i].Name, SideOf(drawing.Pins[i].Position)));

        // Where the pin goes when the shape becomes a box.
        PinSide SideOf(GridPoint at) =>
            left == right ? (at == positions[0] ? PinSide.Left : PinSide.Right)
            : at.X == left ? PinSide.Left
            : at.X == right ? PinSide.Right
            : at.Y == positions.Min(p => p.Y) ? PinSide.Top : PinSide.Bottom;
    }

    private static IEnumerable<PlacedPin> InBox(PartDrawing drawing, IReadOnlyList<string> nodes)
    {
        if (drawing.Graphics is not [SymbolRect box, ..])
        {
            return [];
        }

        return Enumerable.Range(0, nodes.Count)
            .Select(i => (Node: nodes[i], Pin: drawing.Pins[i]))
            .Select(p => (p.Node, p.Pin, Side: p.Pin.Position.Y == box.A.Y ? PinSide.Top : p.Pin.Position.Y == box.B.Y ? PinSide.Bottom : p.Pin.Position.X == box.A.X ? PinSide.Left : PinSide.Right))
            .OrderBy(p => p.Side).ThenBy(p => p.Side is PinSide.Left or PinSide.Right ? p.Pin.Position.Y : p.Pin.Position.X)
            .Select(p => new PlacedPin(p.Node, p.Pin.Name, p.Side));
    }

    private static SymbolDefinition Basic(PartShape shape) => BasicSymbols.Find(shape.ToString())!;

    private static ImmutableArray<SymbolPrimitive> Titled(SymbolDefinition symbol, string title)
    {
        // The name takes the place of the first of the symbol's values.
        var graphics = ImmutableArray.CreateBuilder<SymbolPrimitive>();
        var hasTitle = false;
        foreach (var primitive in symbol.Graphics)
        {
            if (primitive is not SymbolField { Field: not SymbolField.Designator } field)
            {
                graphics.Add(primitive);
            }
            else if (!hasTitle)
            {
                graphics.Add(new SymbolText(field.Anchor, title, field.Alignment, field.Vertical, field.Size));
                hasTitle = true;
            }
        }

        return graphics.ToImmutable();
    }

    private static ImmutableArray<SymbolPrimitive> OpAmp(string title) =>
    [
        new SymbolPolygon([new GridPoint(16, 0), new GridPoint(16, 96), new GridPoint(80, 48)], closed: true),
        new SymbolLine(new GridPoint(0, 32), new GridPoint(16, 32)),
        new SymbolLine(new GridPoint(0, 64), new GridPoint(16, 64)),
        new SymbolLine(new GridPoint(80, 48), new GridPoint(96, 48)),
        new SymbolLine(new GridPoint(48, 0), new GridPoint(48, 24)),
        new SymbolLine(new GridPoint(48, 72), new GridPoint(48, 96)),
        new SymbolLine(new GridPoint(21, 32), new GridPoint(29, 32)),
        new SymbolLine(new GridPoint(21, 64), new GridPoint(29, 64)),
        new SymbolLine(new GridPoint(25, 60), new GridPoint(25, 68)),
        new SymbolField(new GridPoint(56, 12), SymbolField.Designator),
        new SymbolText(new GridPoint(56, 84), title),
    ];

    private static (ImmutableArray<GridPoint> Positions, ImmutableArray<SymbolPrimitive> Graphics) Box(IReadOnlyList<PlacedPin> pins, string title)
    {
        var sides = pins.Select((p, i) => (Pin: p, Index: i)).ToLookup(p => p.Pin.Side);
        int Count(PinSide side) => sides[side].Count();
        int Longest(PinSide side) => sides[side].Select(p => p.Pin.Name.Length).DefaultIfEmpty(0).Max();

        // Names at the top and bottom are side by side, and need a row of their own.
        var across = Math.Max(Count(PinSide.Top), Count(PinSide.Bottom));
        var pitch = RoundUp(Math.Max(2 * Step, (Math.Max(Longest(PinSide.Top), Longest(PinSide.Bottom)) * Character) + Step), 2 * Step);
        var width = Math.Max(Math.Max(6 * Step, across * pitch), RoundUp(((Longest(PinSide.Left) + Longest(PinSide.Right)) * Character) + (2 * Step), 2 * Step));
        var rows = Math.Max(1, Math.Max(Count(PinSide.Left), Count(PinSide.Right)));
        var top = Count(PinSide.Top) > 0 ? -2 * Step : -Step;
        var bottom = (((rows * 2) - 1) * Step) + (Count(PinSide.Bottom) > 0 ? Step : 0);

        var positions = new GridPoint[pins.Count];
        var graphics = ImmutableArray.CreateBuilder<SymbolPrimitive>();
        graphics.Add(new SymbolRect(new GridPoint(0, top), new GridPoint(width, bottom)));
        foreach (var side in Enum.GetValues<PinSide>())
        {
            // In the middle of the edge, on the grid that wires are on.
            var start = (width - ((Count(side) - 1) * pitch)) / 2 / Step * Step;
            foreach (var ((pin, index), place) in sides[side].Select((p, n) => (p, n)))
            {
                var at = positions[index] = side switch
                {
                    PinSide.Left => new GridPoint(0, place * 2 * Step),
                    PinSide.Right => new GridPoint(width, place * 2 * Step),
                    PinSide.Top => new GridPoint(start + (place * pitch), top),
                    _ => new GridPoint(start + (place * pitch), bottom),
                };
                graphics.Add(side switch
                {
                    PinSide.Left => new SymbolText(new GridPoint(6, at.Y), pin.Name),
                    PinSide.Right => new SymbolText(new GridPoint(width - 6, at.Y), pin.Name, TextAlignment.Right),
                    PinSide.Top => new SymbolText(new GridPoint(at.X, top + 4), pin.Name, TextAlignment.Top),
                    _ => new SymbolText(new GridPoint(at.X, bottom - 4), pin.Name, TextAlignment.Bottom),
                });
            }
        }

        // Beside the wires of the pins at the top and bottom.
        graphics.Add(new SymbolField(Count(PinSide.Top) > 0 ? new GridPoint(width + 8, top - 4) : new GridPoint(0, top - 12), SymbolField.Designator));
        graphics.Add(new SymbolText(Count(PinSide.Bottom) > 0 ? new GridPoint(width + 8, bottom + 4) : new GridPoint(0, bottom + 12), title));
        return ([.. positions], graphics.ToImmutable());
    }

    private static int RoundUp(int value, int to) => (value + to - 1) / to * to;
}
