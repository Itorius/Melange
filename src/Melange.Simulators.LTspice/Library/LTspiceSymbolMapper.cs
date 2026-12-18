using System.Collections.Immutable;
using System.Globalization;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Formats.LTspice.Symbols;
using Melange.Library;
using Melange.Library.Symbols;

namespace Melange.Simulators.LTspice.Library;

/// <summary>
/// Turns an LTspice <c>.asy</c> symbol into Melange's <see cref="SymbolDefinition"/> and
/// <see cref="ComponentDefinition"/> (docs/architecture/03-schematic-model.md, "Component library
/// sources"). Coordinates map 1:1. What does not map cleanly is left out and described in the
/// log, one entry per item, so the symbol still draws.
/// </summary>
public static class LTspiceSymbolMapper
{
    public const string SourceId = "ltspice";

    // LTspice's font size indexes 0 to 7 as multiples of the normal size (index 2).
    private static readonly double[] FontScale = [0.625 / 1.5, 1.0 / 1.5, 1.0, 2.0 / 1.5, 2.5 / 1.5, 3.5 / 1.5, 5.0 / 1.5, 7.0 / 1.5];

    private static readonly Dictionary<int, string> WindowFields = new()
    {
        [0] = SymbolField.Designator,
        [3] = "value",
        [123] = "value2",
        [39] = "spiceline",
        [40] = "spiceline2",
    };

    private static readonly Dictionary<string, TextAlignment> Alignments = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Left"] = TextAlignment.Left,
        ["Center"] = TextAlignment.Center,
        ["Right"] = TextAlignment.Right,
        ["Top"] = TextAlignment.Top,
        ["Bottom"] = TextAlignment.Bottom,
    };

    public static SymbolDefinition MapSymbol(AsySymbol asy, string name, ICollection<string> log)
    {
        ArgumentNullException.ThrowIfNull(asy);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(log);

        foreach (var skipped in asy.Skipped)
        {
            log.Add(skipped.ToString());
        }

        var graphics = ImmutableArray.CreateBuilder<SymbolPrimitive>();
        foreach (var shape in asy.Shapes)
        {
            var style = Style(shape.Style, log);
            if (shape.Wide)
            {
                log.Add($"{shape.Kind} drawn with normal width instead of wide");
            }

            graphics.Add(shape.Kind switch
            {
                AsyShapeKind.Line => new SymbolLine(shape.Points[0], shape.Points[1], style),
                AsyShapeKind.Rectangle => new SymbolRect(shape.Points[0], shape.Points[1], Style: style),
                AsyShapeKind.Circle => new SymbolEllipse(shape.Points[0], shape.Points[1], Style: style),
                _ => new SymbolArc(shape.Points[0], shape.Points[1], shape.Points[2], shape.Points[3], style),
            });
        }

        foreach (var text in asy.Texts)
        {
            if (Text(text.Alignment, text.Size, log) is var (alignment, vertical, size))
            {
                graphics.Add(new SymbolText(text.Position, text.Text, alignment, vertical, size));
            }
        }

        foreach (var window in asy.Windows)
        {
            if (!WindowFields.TryGetValue(window.Number, out var field))
            {
                log.Add($"WINDOW {window.Number.ToString(CultureInfo.InvariantCulture)} is not shown (no matching field)");
                continue;
            }

            if (Text(window.Alignment, window.Size, log) is var (alignment, vertical, size))
            {
                graphics.Add(new SymbolField(window.Position, field, alignment, vertical, size));
            }
        }

        var pins = ResolvePins(asy, log).Select(p => new SymbolPin(p.Name, p.Position, p.Order?.ToString(CultureInfo.InvariantCulture)));
        return new SymbolDefinition(SourceId, name, [.. pins], graphics.ToImmutable()) { Description = asy.Attribute("Description") ?? "" };
    }

    /// <summary>
    /// The component definition, built from the symbol's <c>Prefix</c>, <c>Value</c>,
    /// <c>Value2</c>, <c>SpiceLine</c>, <c>SpiceLine2</c> and the pins' <c>SpiceOrder</c>; null for
    /// symbols without a usable prefix (graphics-only symbols).
    /// </summary>
    public static ComponentDefinition? MapDefinition(AsySymbol asy, string name, ICollection<string> log)
    {
        ArgumentNullException.ThrowIfNull(asy);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(log);

        var prefix = asy.Attribute("Prefix")?.Trim();
        if (prefix is null)
        {
            return null;
        }

        // LTspice's stock transistors use two-letter prefixes (QN, QP, MN, MP, JN, JP) to pick the
        // polarity of the default model; the netlist line still starts with the first letter.
        if (prefix.Length == 0 || !prefix.All(char.IsAsciiLetter))
        {
            log.Add($"Prefix '{prefix}' is not a letter; the symbol has no netlist definition");
            return null;
        }

        var letter = char.ToUpperInvariant(prefix[0]);
        var value = asy.Attribute("Value") ?? asy.Attribute("SpiceModel");

        // LTspice uses the prefix letter itself as a "no value yet" placeholder (res.asy has Value R).
        if (value is not null && value.Equals(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = null;
        }

        var (kind, unit, required) = letter switch
        {
            'R' => (ParameterKind.Number, Unit.Ohm, true),
            'C' => (ParameterKind.Number, Unit.Farad, true),
            'L' => (ParameterKind.Number, Unit.Henry, true),
            'V' => (ParameterKind.SourceValue, Unit.Volt, true),
            'I' => (ParameterKind.SourceValue, Unit.Ampere, true),
            'D' or 'Q' or 'M' or 'J' or 'Z' or 'X' or 'U' => (ParameterKind.Text, (Unit?)null, true),
            _ => (ParameterKind.Text, (Unit?)null, false),
        };

        if (kind == ParameterKind.Number && value is not null && !EngineeringNotation.TryParse(value, out _, out _))
        {
            log.Add($"Value '{value}' is not a number and is not used as the default");
            value = null;
        }

        var parameters = ImmutableArray.Create(
            new ParameterDefinition("value", kind, unit, required, value, "Value"),
            new ParameterDefinition("value2", ParameterKind.Text, Default: asy.Attribute("Value2"), Description: "Second value (Value2)"),
            new ParameterDefinition("spiceline", ParameterKind.Text, Default: asy.Attribute("SpiceLine"), Description: "Extra parameters (SpiceLine)"),
            new ParameterDefinition("spiceline2", ParameterKind.Text, Default: asy.Attribute("SpiceLine2"), Description: "More parameters (SpiceLine2)"));

        var pins = ResolvePins(asy, []).Select(p => new PinDefinition(p.Name, p.Position));
        return new ComponentDefinition(
            SourceId, name, letter.ToString(), [.. pins], parameters,
            "{name} {nodes}{?value: {value}}{?value2: {value2}}{?spiceline: {spiceline}}{?spiceline2: {spiceline2}}")
        {
            Description = asy.Attribute("Description") ?? "",
        };
    }

    /// <summary>
    /// Pins in SPICE order (by <c>SpiceOrder</c>, then as listed), named by <c>PinName</c>, or by
    /// their order when unnamed; a repeated name gets its order appended so names stay unique.
    /// </summary>
    private static List<(string Name, GridPoint Position, int? Order)> ResolvePins(AsySymbol asy, ICollection<string> log)
    {
        var result = new List<(string Name, GridPoint Position, int? Order)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = asy.Pins.Select((pin, index) => (Pin: pin, Index: index)).OrderBy(p => p.Pin.SpiceOrder ?? int.MaxValue).ThenBy(p => p.Index);
        foreach (var (pin, index) in ordered)
        {
            var order = pin.SpiceOrder;
            var name = pin.Name?.Trim() is { Length: > 0 } given ? given : (order ?? (index + 1)).ToString(CultureInfo.InvariantCulture);
            if (!used.Add(name))
            {
                var unique = $"{name}#{(order ?? (index + 1)).ToString(CultureInfo.InvariantCulture)}";
                log.Add($"pin name '{name}' is used twice; the second is called '{unique}'");
                name = unique;
                used.Add(name);
            }

            if (pin.Position.X % 16 != 0 || pin.Position.Y % 16 != 0)
            {
                log.Add($"pin '{name}' at {pin.Position} is off the 16-unit grid");
            }

            result.Add((name, pin.Position, order));
        }

        return result;
    }

    private static LineStyle Style(int style, ICollection<string> log)
    {
        if (style is >= 0 and <= 4)
        {
            return (LineStyle)style;
        }

        log.Add($"line style {style.ToString(CultureInfo.InvariantCulture)} drawn solid");
        return LineStyle.Solid;
    }

    private static (TextAlignment Alignment, bool Vertical, int Size)? Text(AsyAlignment alignment, int size, ICollection<string> log)
    {
        if (alignment.IsInvisible)
        {
            return null;
        }

        if (!Alignments.TryGetValue(alignment.Horizontal, out var mapped))
        {
            log.Add($"text alignment '{alignment}' drawn as Left");
            mapped = TextAlignment.Left;
        }

        if (size < 0 || size >= FontScale.Length)
        {
            log.Add($"font size {size.ToString(CultureInfo.InvariantCulture)} drawn at normal size");
            size = 2;
        }

        return (mapped, alignment.IsVertical, (int)Math.Round(SymbolText.DefaultSize * FontScale[size]));
    }
}
