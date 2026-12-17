using System.Collections.Immutable;
using Melange.Core.Geometry;

namespace Melange.Library.Symbols;

/// <summary>
/// The graphics and pins of one symbol, in grid base units relative to the symbol origin at
/// <c>R0</c> (docs/architecture/03-schematic-model.md, "Components and the library"). Every
/// library format (<c>.msym</c>, LTspice <c>.asy</c>) is read into this one model, so the canvas
/// draws all of them the same way. Symbols are identified by <see cref="Reference"/>; they do not
/// compare by value.
/// </summary>
public sealed class SymbolDefinition
{
    public SymbolDefinition(string source, string name, ImmutableArray<SymbolPin> pins, ImmutableArray<SymbolPrimitive> graphics)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Source = source;
        Name = name;
        Pins = pins.IsDefault ? [] : pins;
        Graphics = graphics.IsDefault ? [] : graphics;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pin in Pins)
        {
            ArgumentNullException.ThrowIfNull(pin, nameof(pins));
            if (!names.Add(pin.Name))
            {
                throw new ArgumentException($"{Reference} has two pins named '{pin.Name}' (pin names ignore case).", nameof(pins));
            }
        }

        foreach (var primitive in Graphics)
        {
            ArgumentNullException.ThrowIfNull(primitive, nameof(graphics));
        }

        Bounds = GridRect.Bounds(Pins.Select(p => p.Position).Concat(Graphics.SelectMany(g => g.Extent)))
            ?? new GridRect(GridPoint.Origin, GridPoint.Origin);
    }

    public string Source { get; }

    public string Name { get; }

    /// <summary><c>source:name</c>, the form a schematic stores.</summary>
    public string Reference => $"{Source}:{Name}";

    public ImmutableArray<SymbolPin> Pins { get; }

    /// <summary>Primitives in drawing order.</summary>
    public ImmutableArray<SymbolPrimitive> Graphics { get; }

    /// <summary>
    /// The bounds of the pins and graphics at <c>R0</c>. Text counts by its anchor only, since
    /// its size on screen depends on the font.
    /// </summary>
    public GridRect Bounds { get; }

    public string Description { get; init; } = "";

    public SymbolPin? FindPin(string name) =>
        Pins.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The bounds of the symbol placed at <paramref name="origin"/> with <paramref name="orientation"/>.</summary>
    public GridRect BoundsAt(GridPoint origin, Orientation orientation) =>
        new(orientation.Apply(Bounds.Min) + origin, orientation.Apply(Bounds.Max) + origin);

    public override string ToString() => Reference;
}

/// <summary>A connection point of a symbol.</summary>
/// <param name="Name">The pin name, matching a <see cref="PinDefinition"/> of the component.</param>
/// <param name="Position">Where the pin is, relative to the symbol origin at <c>R0</c>.</param>
/// <param name="Number">The pin number shown next to it, or null.</param>
public sealed record SymbolPin(string Name, GridPoint Position, string? Number = null);
