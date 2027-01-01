using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Core.Units;
using Melange.Formats.LTspice.Models;
using Melange.Library;
using Melange.Library.Basic;
using Melange.Library.Symbols;
using Melange.Library.VerilogA;

namespace Melange.Application.Models;

/// <summary>
/// Makes a part of a vendor's <c>.subckt</c> or <c>.model</c>: its netlist line, and a symbol. Transistors, diodes and op
/// amps are drawn as such when their pins are known; the rest is a box with the pins' names.
/// </summary>
internal sealed partial class ModelPart
{
    private ModelPart(string kind, ComponentDefinition definition, SymbolDefinition symbol)
    {
        Kind = kind;
        Definition = definition;
        Symbol = symbol;
    }

    /// <summary>What it is, for the library: <c>N-channel MOSFET</c>, <c>Subcircuit with 8 pins</c>.</summary>
    public string Kind { get; }

    public ComponentDefinition Definition { get; }

    public SymbolDefinition Symbol { get; }

    private sealed record Shape(string Kind, ImmutableArray<SymbolPin> Pins, ImmutableArray<SymbolPrimitive> Graphics);

    /// <summary>A subcircuit as a part; <paramref name="name"/> is the part's name in the library and <paramref name="text"/> gives what its line refers to, or <paramref name="path"/> is the file to load for it.</summary>
    public static ModelPart Of(SubcircuitEntry subcircuit, string name, Func<string>? text, string? path = null)
    {
        var shape = Draw(subcircuit);

        // Only values that were given are written; the .subckt line has the others.
        var parameters = subcircuit.Parameters.Where(p => IsParameterName(p.Name)).ToList();
        var values = string.Concat(parameters.Select(p => $"{{?{p.Name}: {p.Name}={{{p.Name}}}}}"));
        var nodes = subcircuit.Nodes.Count == 0 ? "0" : "{nodes}"; // LTspice wants at least one node
        var definition = new ComponentDefinition(
            ImportedModels.SourceId, name, "X",
            [.. shape.Pins.Select(p => new PinDefinition(p.Name, p.Position))],
            [
                .. parameters.Select(p => new ParameterDefinition(p.Name, EngineeringNotation.TryParse(p.Default, out _, out _) || p.Default.StartsWith('{') ? ParameterKind.Number : ParameterKind.Text)
                {
                    Inherited = Shown(p.Default),
                }),
            ],
            $"{{name}} {nodes} {Literal(subcircuit.Name)}{values}")
        {
            Description = shape.Kind,
            ModelText = text,
            ModelPath = path,
        };
        return new ModelPart(shape.Kind, definition, Symbolize(shape, name));
    }

    /// <summary>A <c>.model</c> of a diode or transistor as a part; null for other types, which are not parts of their own.</summary>
    public static ModelPart? Of(ModelEntry model, string name, Func<string> text)
    {
        var (prefix, basic) = model.DeviceType switch
        {
            "D" => ("D", "diode"),
            "NPN" => ("Q", "npn"),
            "PNP" => ("Q", "pnp"),
            "NMOS" => ("M", "nmos"),
            "PMOS" => ("M", "pmos"),
            "NJF" or "PJF" => ("J", ""),
            _ => ("", ""),
        };
        if (prefix.Length == 0)
        {
            return null;
        }

        var like = BasicLibrary.Find(basic);
        var shape = like is null
            ? Box(["D", "G", "S"], model.Name) with { Kind = model.DeviceType == "NJF" ? "N-channel JFET" : "P-channel JFET" }
            : Like(basic, [.. like.Pins.Select(p => p.Name)], model.Name);

        // Without a body pin, the body is the source.
        var parameters = like?.Parameters.Where(p => p.Name is "area" or "l" or "w").ToList() ?? [];
        var values = string.Concat(parameters.Select(p => p.Name == "area" ? "{?area: {area}}" : $"{{?{p.Name}: {p.Name}={{{p.Name}}}}}"));
        var definition = new ComponentDefinition(
            ImportedModels.SourceId, name, prefix,
            [.. shape.Pins.Select(p => new PinDefinition(p.Name, p.Position))],
            [.. parameters],
            $"{{name}} {{nodes}}{(prefix == "M" ? " {node_3}" : "")} {Literal(model.Name)}{values}")
        {
            Description = shape.Kind,
            ModelText = text,
        };
        return new ModelPart(shape.Kind, definition, Symbolize(shape, name));
    }

    /// <summary>
    /// The most parameters of a model that the part itself has. The published transistor models have up to a thousand, which a manufacturer gives in a
    /// <c>.model</c> line.
    /// </summary>
    private const int MostParameters = 60;

    /// <summary>The parameter that names a <c>.model</c> of the project.</summary>
    private const string ModelName = "model";

    /// <summary>The number of parts in parallel, which ngspice gives every device.</summary>
    private const string Multiplier = "m";

    /// <summary>A Verilog-A module as a part. Its line here only says what it is: the dialect of ngspice, the one simulator that can use it, writes its own.</summary>
    public static ModelPart Of(VerilogAModule module, string name, VerilogAModel model)
    {
        var pins = $"{module.Ports.Length.ToString(CultureInfo.InvariantCulture)} {(module.Ports.Length == 1 ? "pin" : "pins")}";
        var shape = Draw(module.Ports, null, module.Name) with { Kind = module.Description.Length > 0 ? module.Description : $"Verilog-A model with {pins}" };
        var ofModel = module.Parameters.Count(p => !p.IsInstance);
        var parameters = module.Parameters
            .Where(p => (p.IsInstance || ofModel <= MostParameters) && IsParameterName(p.Name))
            .OrderBy(p => p.IsInstance ? 0 : 1)
            .Select(ParameterOf).ToList();
        var instance = module.Parameters.Where(p => p.IsInstance).Select(p => p.Name).ToList();
        if (!module.Parameters.Any(p => p.Name.Equals(Multiplier, StringComparison.OrdinalIgnoreCase)))
        {
            parameters.Insert(instance.Count(IsParameterName), new ParameterDefinition(Multiplier, Description: "Number of these in parallel") { Inherited = "1" });
            instance.Add(Multiplier);
        }

        var modelParameter = module.Parameters.Any(p => p.Name.Equals(ModelName, StringComparison.OrdinalIgnoreCase)) ? null : ModelName;
        if (modelParameter is not null)
        {
            parameters.Insert(0, new ParameterDefinition(modelParameter, ParameterKind.Text, Description: $"A .model of the project with the values of the model's parameters: .model <name> {model.NetlistName} <parameter>=<value>") { DisplayName = "Model" });
        }

        var values = string.Concat(parameters.Where(p => p.Name != modelParameter).Select(p => $"{{?{p.Name}: {p.Name}={{{p.Name}}}}}"));
        var definition = new ComponentDefinition(
            ImportedModels.SourceId, name, "N",
            [.. shape.Pins.Select(p => new PinDefinition(p.Name, p.Position))],
            [.. parameters],
            $"{{name}} {{nodes}} {(modelParameter is null ? "" : "{?model:{model} }")}{module.Name}{values}")
        {
            Description = shape.Kind,
            ModelParameter = modelParameter,
            VerilogA = model with { InstanceParameters = [.. instance] },
        };
        return new ModelPart(shape.Kind, definition, Symbolize(shape, name));
    }

    /// <summary>The module's parameters that the part does not have: those with names it can't have, and lists of numbers.</summary>
    public static IReadOnlyList<string> LeftOut(VerilogAModule module) => [.. module.Parameters.Select(p => p.Name).Where(n => !IsParameterName(n)), .. module.Lists];

    private static ParameterDefinition ParameterOf(VerilogAParameter parameter)
    {
        Unit? unit = parameter.Unit switch
        {
            "Ohm" or "ohm" or "Ohms" or "ohms" => Unit.Ohm,
            "F" => Unit.Farad,
            "H" => Unit.Henry,
            "V" => Unit.Volt,
            "A" => Unit.Ampere,
            "s" => Unit.Second,
            "Hz" => Unit.Hertz,
            _ => null,
        };
        var shown = parameter.Type != VerilogAType.Text && parameter.Default is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? EngineeringNotation.FormatDisplay(number)
            : parameter.Default;
        return new ParameterDefinition(
            parameter.Name,
            parameter.Type == VerilogAType.Text ? ParameterKind.Text : ParameterKind.Number,
            unit,
            Description: unit is null && parameter.Unit.Length > 0 ? $"{parameter.Description} ({parameter.Unit})".TrimStart() : parameter.Description)
        {
            Inherited = string.IsNullOrEmpty(shown) ? null : shown,
        };
    }

    private static SymbolDefinition Symbolize(Shape shape, string name) =>
        new(ImportedModels.SourceId, name, shape.Pins, shape.Graphics) { Description = shape.Kind };

    private static Shape Draw(SubcircuitEntry subcircuit)
    {
        var labels = subcircuit.NodeLabels is { } found && subcircuit.Nodes.All(n => n.All(char.IsAsciiDigit)) ? [.. found.Select(PinRoles.ShortName)] : subcircuit.Nodes;
        return Draw(labels, subcircuit.TransistorType, subcircuit.Name);
    }

    private static Shape Draw(IReadOnlyList<string> labels, string? transistorType, string name)
    {
        var roles = labels.Select(PinRoles.Of).ToList();
        var nodes = Unique(labels);
        if (OpAmp(roles, nodes) is { } opAmp)
        {
            var drawing = PartSymbols.Draw(PartShape.OpAmp, opAmp, nodes, name);
            return new Shape("Op amp or comparator", drawing.Pins, drawing.Graphics);
        }

        // A MOSFET whose polarity is not known gets a box rather than the wrong arrow.
        var like = (roles.Order().ToArray(), transistorType) switch
        {
            ([PinRole.Drain, PinRole.Gate, PinRole.Source], "NMOS") => "nmos",
            ([PinRole.Drain, PinRole.Gate, PinRole.Source], "PMOS") => "pmos",
            ([PinRole.Collector, PinRole.Base, PinRole.Emitter], "NPN") => "npn",
            ([PinRole.Collector, PinRole.Base, PinRole.Emitter], "PNP") => "pnp",
            ([PinRole.Anode, PinRole.Cathode], null) => "diode",
            _ => null,
        };
        return like is null ? Box(labels, name) : Like(like, [.. roles.Select(ShortNameOf)], name);
    }

    private static string ShortNameOf(PinRole role) => role switch
    {
        PinRole.Drain => "D",
        PinRole.Gate => "G",
        PinRole.Source => "S",
        PinRole.Collector => "C",
        PinRole.Base => "B",
        PinRole.Emitter => "E",
        PinRole.Anode => "A",
        _ => "K",
    };

    /// <summary>The symbol of a basic part with the model's name on it, and its pins in the order of <paramref name="pins"/>.</summary>
    private static Shape Like(string basic, IReadOnlyList<string> pins, string text)
    {
        var symbol = BasicSymbols.Find(basic)!;
        var drawing = PartSymbols.Draw(Enum.Parse<PartShape>(basic, ignoreCase: true), [.. symbol.Pins.Select(p => new PlacedPin(p.Name, p.Name))], pins, text);
        return new Shape(
            basic switch
            {
                "nmos" => "N-channel MOSFET",
                "pmos" => "P-channel MOSFET",
                "npn" => "NPN transistor",
                "pnp" => "PNP transistor",
                _ => "Diode",
            },
            drawing.Pins,
            drawing.Graphics);
    }

    /// <summary>The pins of an op amp as they are placed in its symbol, when the five nodes are those; null otherwise.</summary>
    private static ImmutableArray<PlacedPin>? OpAmp(List<PinRole> roles, IReadOnlyList<string> nodes)
    {
        var order = new[] { PinRole.InPlus, PinRole.InMinus, PinRole.SupplyPlus, roles.Contains(PinRole.Ground) ? PinRole.Ground : PinRole.SupplyMinus, PinRole.Output };
        return roles.Count == order.Length && roles.Order().SequenceEqual(order.Order())
            ? [.. order.Select(r => new PlacedPin(nodes[roles.IndexOf(r)], r switch { PinRole.InPlus => "IN+", PinRole.InMinus => "IN-", PinRole.SupplyPlus => "V+", PinRole.SupplyMinus => "V-", PinRole.Ground => "GND", _ => "OUT" }))]
            : null;
    }

    /// <summary>A box with the pins at its sides, drawn like a block: outputs and supplies on the right, the rest on the left.</summary>
    private static Shape Box(IReadOnlyList<string> labels, string text)
    {
        var names = Unique(labels);
        var roles = labels.Select(PinRoles.Of).ToList();
        var known = roles.Exists(r => r is PinRole.Output) && roles.Count(r => r != PinRole.Other) * 2 >= roles.Count;
        var right = new List<int>();
        var left = new List<int>();
        if (known)
        {
            right.AddRange(Indexes(r => r == PinRole.SupplyPlus));
            right.AddRange(Indexes(r => r == PinRole.Output));
            left.AddRange(Indexes(r => r is not (PinRole.SupplyPlus or PinRole.Output or PinRole.SupplyMinus or PinRole.Ground)));
            right.AddRange(Indexes(r => r is PinRole.SupplyMinus or PinRole.Ground));

            // Neither side much longer than the other.
            while (left.Count > right.Count + 1)
            {
                right.Insert(0, left[^1]);
                left.RemoveAt(left.Count - 1);
            }
        }
        else
        {
            // As on a chip: down the left side, up the right one.
            var half = (labels.Count + 1) / 2;
            left.AddRange(Enumerable.Range(0, half));
            right.AddRange(Enumerable.Range(half, labels.Count - half).Reverse());
        }

        var drawing = PartSymbols.Draw(
            PartShape.Box,
            [.. left.Select(i => new PlacedPin(names[i], names[i], PinSide.Left)), .. right.Select(i => new PlacedPin(names[i], names[i], PinSide.Right))],
            names,
            text);
        var kind = $"Subcircuit with {labels.Count.ToString(CultureInfo.InvariantCulture)} {(labels.Count == 1 ? "pin" : "pins")}";
        return new Shape(kind, drawing.Pins, drawing.Graphics);

        IEnumerable<int> Indexes(Func<PinRole, bool> which) => Enumerable.Range(0, roles.Count).Where(i => which(roles[i]));
    }

    private static List<string> Unique(IReadOnlyList<string> labels)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        for (var i = 0; i < labels.Count; i++)
        {
            var name = labels[i];
            for (var n = i + 1; !used.Add(name); n++)
            {
                name = $"{labels[i]}#{n.ToString(CultureInfo.InvariantCulture)}";
            }

            names.Add(name);
        }

        return names;
    }

    // Names a template can have, and that mean nothing else in one.
    private static bool IsParameterName(string name) =>
        ParameterName().IsMatch(name) &&
        !name.StartsWith(ComponentDefinition.NodePlaceholderPrefix, StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith(ComponentDefinition.PinPlaceholderPrefix, StringComparison.OrdinalIgnoreCase) &&
        !new[] { ComponentDefinition.NamePlaceholder, ComponentDefinition.NodesPlaceholder, ComponentDefinition.PrefixProperty }.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal static string Literal(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("{", "\\{", StringComparison.Ordinal).Replace("}", "\\}", StringComparison.Ordinal);

    /// <summary>A default as Melange writes numbers: <c>1M</c> is milli in SPICE, and mega in a field of Melange.</summary>
    private static string Shown(string value) => Milli().Replace(value, "$1m");

    [GeneratedRegex(@"^[A-Za-z_]\w*$", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterName();

    [GeneratedRegex(@"^([+-]?[\d.]+)M(?!EG)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Milli();
}
