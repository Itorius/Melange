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

        foreach (var pin in asy.Pins)
        {
            if (PinLabel(pin, log) is { } label)
            {
                graphics.Add(label);
            }
        }

        var pins = ResolvePins(asy, log).Select(p => new SymbolPin(p.Name, p.Position, p.Order?.ToString(CultureInfo.InvariantCulture)));
        return new SymbolDefinition(SourceId, name, [.. pins], graphics.ToImmutable()) { Description = asy.Attribute("Description") ?? "" };
    }

    /// <summary>
    /// The component definition, built from the symbol's <c>Prefix</c>, <c>Value</c>,
    /// <c>Value2</c>, <c>SpiceLine</c>, <c>SpiceLine2</c>, <c>SpiceModel</c>, <c>ModelFile</c> and the pins'
    /// <c>SpiceOrder</c>; null for symbols without a usable prefix (graphics-only symbols).
    /// </summary>
    /// <remarks>
    /// The rules are those of LTspice's own netlists (26.2.1). They print SpiceModel, Value, Value2, SpiceLine and
    /// SpiceLine2 one after the other and load ModelFile, with one exception: in a subcircuit symbol that has SpiceModel and
    /// Value2 but no ModelFile, SpiceModel is the file, Value2 the subcircuit, and the others are not written.
    /// </remarks>
    public static ComponentDefinition? MapDefinition(AsySymbol asy, string name, ICollection<string> log)
    {
        ArgumentNullException.ThrowIfNull(asy);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(log);

        if (asy.Attribute("Prefix")?.Trim() is not { } own)
        {
            return null;
        }

        // A part can have a prefix of its own, which counts instead of the symbol's. A jumper is not an element, so it stays one.
        return MapDefinition(asy, name, own, log, prefix => MapDefinition(asy, name, prefix, [], null) is { Kind: ComponentKind.Element } other ? other : null);
    }

    private static ComponentDefinition? MapDefinition(AsySymbol asy, string name, string prefix, ICollection<string> log, Func<string, ComponentDefinition?>? withPrefix)
    {

        // LTspice's stock transistors use two-letter prefixes (QN, QP, MN, MP, JN, JP) to pick the
        // polarity of the default model; the netlist line still starts with the first letter.
        if (prefix.Length == 0 || !prefix.All(char.IsAsciiLetter))
        {
            log.Add($"Prefix '{prefix}' is not a letter; the symbol has no netlist definition");
            return null;
        }

        var letter = char.ToUpperInvariant(prefix[0]);
        var resolved = ResolvePins(asy, []);
        var pins = resolved.Select(p => new PinDefinition(p.Name, p.Position)).ToImmutableArray();
        var description = asy.Attribute("Description") ?? "";
        var value = Given("Value");
        var value2 = Given("Value2");
        var model = Given("SpiceModel");
        var file = Given("ModelFile");

        // A JFET has three pins; with two it is the jumper, which gives a net a second name.
        if (letter == 'J' && pins.Length == 2)
        {
            return new ComponentDefinition(SourceId, name, "J", pins, [], "", ComponentKind.Jumper) { Description = description };
        }

        var nodes = Nodes(letter, resolved, model is not null);
        if (letter == 'X' && model is not null && value2 is not null && file is null)
        {
            return new ComponentDefinition(
                SourceId, name, "X", pins,
                [
                    new ParameterDefinition("value", ParameterKind.Text, Default: value, Description: "Name shown on the sheet (Value); the netlist has Value2") { DisplayName = "Shown name", IsWritten = false },
                    new ParameterDefinition("value2", ParameterKind.Text, Required: true, Default: value2, Description: "Subcircuit (Value2)") { DisplayName = "Subcircuit" },
                    ModelFile(model, "SpiceModel"),
                ],
                $"{{name}} {nodes} {{value2}}")
            {
                Description = description,
                WithPrefix = withPrefix,
            };
        }

        // Symbols often repeat the subcircuit's name in Value2, and LTspice prints it once.
        if (letter == 'X' && value == value2)
        {
            value2 = null;
        }

        // LTspice uses the prefix letter itself as a "no value yet" placeholder (res.asy has Value R). D is the default diode.
        if (value is not null && letter != 'D' && (value.Equals(prefix, StringComparison.OrdinalIgnoreCase) || value.Equals(asy.Attribute("Prefix")?.Trim(), StringComparison.OrdinalIgnoreCase)))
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

        var valueParameter = new ParameterDefinition("value", kind, unit, required && model is null, value, "Value")
        {
            DisplayName = letter switch
            {
                'R' => "Resistance",
                'C' => "Capacitance",
                'L' => "Inductance",
                'V' => "Voltage",
                'I' => "Current",
                'D' or 'Q' or 'M' or 'J' when model is null => "Model",
                'X' when model is null => "Subcircuit",
                _ => "Value",
            },
            AllowsEquation = kind == ParameterKind.Number,
        };
        if (kind == ParameterKind.Number && value is not null && !valueParameter.IsEquation(value) && !EngineeringNotation.TryParse(value, out _, out _))
        {
            log.Add($"Value '{value}' is not a number and is not used as the default");
            valueParameter = valueParameter with { Default = null };
        }

        ImmutableArray<ParameterDefinition> parameters =
        [
            .. model is null ? [] : new[] { new ParameterDefinition("spicemodel", ParameterKind.Text, Default: model, Description: "Model or kind of part (SpiceModel)") { DisplayName = "Model" } },
            valueParameter,
            new ParameterDefinition("value2", ParameterKind.Text, Default: value2, Description: "Second value (Value2)") { DisplayName = "Second value" },
            new ParameterDefinition("spiceline", ParameterKind.Text, Default: asy.Attribute("SpiceLine"), Description: "Extra parameters (SpiceLine)") { DisplayName = "Extra parameters" },
            new ParameterDefinition("spiceline2", ParameterKind.Text, Default: asy.Attribute("SpiceLine2"), Description: "More parameters (SpiceLine2)") { DisplayName = "More parameters" },
            .. letter == 'X' ? new[] { ModelFile(file, "ModelFile") } : [],
        ];
        return new ComponentDefinition(
            SourceId, name, letter.ToString(), pins, parameters,
            $"{{name}} {nodes}{(model is null ? "" : "{?spicemodel: {spicemodel}}")}{{?value: {{value}}}}{{?value2: {{value2}}}}{{?spiceline: {{spiceline}}}}{{?spiceline2: {{spiceline2}}}}")
        {
            Description = description,
            ModelParameter = letter is 'D' or 'Q' or 'M' or 'J' ? model is null ? "value" : "spicemodel" : null,
            UnconnectedNode = letter == 'A' ? "0" : null,
            WithPrefix = withPrefix,
        };

        string? Given(string attribute) => asy.Attribute(attribute)?.Trim() is { Length: > 0 } text ? text : null;

        static ParameterDefinition ModelFile(string? file, string attribute) =>
            new(ComponentDefinition.ModelFileParameter, ParameterKind.Text, Default: file, Description: $"File with the subcircuit ({attribute})") { DisplayName = "Model file", IsWritten = false };
    }

    /// <summary>
    /// The nodes of the netlist line. A subcircuit and a special function (<c>A</c>) go by <c>SpiceOrder</c>, whose gaps are
    /// nodes too: unused ones, and ground for a special function, which always has eight. A MOSFET drawn without its body
    /// has it at the source.
    /// </summary>
    private static string Nodes(char letter, List<(string Name, GridPoint Position, int? Order)> pins, bool hasModel)
    {
        const string All = "{nodes}";
        if (letter == 'M' && pins.Count == 3)
        {
            return All + " {node_3}";
        }

        var orders = pins.Select(p => p.Order ?? 0).ToList();
        if (letter is not ('A' or 'X') || orders.Count == 0 || orders.Exists(o => o is < 1 or > 1000) || orders.Distinct().Count() != orders.Count)
        {
            return All;
        }

        var count = letter == 'A' && hasModel ? Math.Max(8, orders.Max()) : orders.Max();
        return count == orders.Count ? All : string.Join(' ', Enumerable.Range(1, count).Select(o => orders.IndexOf(o) switch
        {
            >= 0 and var pin => $"{{node_{(pin + 1).ToString(CultureInfo.InvariantCulture)}}}",
            _ when letter == 'A' => "0",
            _ => $"NC_{{name}}_{o.ToString(CultureInfo.InvariantCulture)}",
        }));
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

    /// <summary>
    /// The pin's name as LTspice draws it: aligned as the <c>PIN</c> line says and moved away from the pin by its offset.
    /// A leading underscore stands for a line over the name. Null when the symbol hides the name (<c>NONE</c>) or has none.
    /// </summary>
    private static SymbolText? PinLabel(AsyPin pin, ICollection<string> log)
    {
        if (pin.Alignment.Name.Equals("NONE", StringComparison.OrdinalIgnoreCase) || pin.Name?.Trim() is not { Length: > 0 } name)
        {
            return null;
        }

        if (Text(pin.Alignment, 2, log) is not var (alignment, vertical, size))
        {
            return null;
        }

        // Text reads along x, or up when vertical; the offset goes the way the text lies from the pin.
        var (along, down) = vertical ? (new GridPoint(0, -pin.Offset), new GridPoint(pin.Offset, 0)) : (new GridPoint(pin.Offset, 0), new GridPoint(0, pin.Offset));
        var offset = alignment switch
        {
            TextAlignment.Left => along,
            TextAlignment.Right => -along,
            TextAlignment.Top => down,
            TextAlignment.Bottom => -down,
            _ => GridPoint.Origin,
        };

        var overline = name.Length > 1 && name[0] == '_';
        return new SymbolText(pin.Position + offset, overline ? name[1..] : name, alignment, vertical, size, overline);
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
