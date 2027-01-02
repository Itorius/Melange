using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Library;
using Melange.Library.Basic;
using Melange.Library.CodeBlocks;
using Melange.Library.Symbols;
using Melange.Schematic;
using Melange.Schematic.Hierarchy;

namespace Melange.Netlist;

/// <summary>
/// The code blocks of a project as parts: a box with the inputs of the source on the left and its outputs on the right, which has the
/// parameters of the source and, like the logic parts, those for where its pins meet a voltage. How they are written is in <see cref="LogicElements"/>.
/// </summary>
public static class CodeBlockParts
{
    /// <summary>In front of the names of the logic parts' parameters, since the source can have a parameter of that name.</summary>
    internal const string Prefix = CodeBlock.ReservedPrefix;

    private const string LogicLevels = "Logic levels";

    // The same sources give the same definitions, however many documents have them.
    private static readonly ConditionalWeakTable<ImmutableList<CodeFile>, ImmutableDictionary<string, CodeBlockPart>> Parts = [];

    /// <summary>A block as a part.</summary>
    public sealed record CodeBlockPart(ComponentDefinition Definition, SymbolDefinition Symbol);

    /// <summary>The blocks among the source files, by name.</summary>
    public static IEnumerable<CodeBlockPart> All(ImmutableList<CodeFile> code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Of(code).Values.OrderBy(p => p.Definition.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The block in a file; null when there is no such file, or no block in it.</summary>
    public static CodeBlockPart? Find(ImmutableList<CodeFile> code, string file)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(file);
        return Of(code).GetValueOrDefault(file);
    }

    /// <summary>The part that a source is.</summary>
    public static CodeBlockPart Define(CodeBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (!block.IsVerilog || block.Parameters.IsEmpty)
        {
            return Define(block, null);
        }

        // The values are built into the block, and its pins can be as wide as they say.
        var variants = new ConcurrentDictionary<string, ComponentDefinition>(StringComparer.Ordinal);
        return Define(block, Variant);

        ComponentDefinition Variant(IReadOnlyDictionary<string, string> properties)
        {
            var values = block.Parameters.Select(p => properties.FirstOrDefault(v => v.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? "").ToList();
            return variants.GetOrAdd(string.Join('\n', values), _ => Define(block.With(properties), Variant).Definition);
        }
    }

    private static CodeBlockPart Define(CodeBlock block, Func<IReadOnlyDictionary<string, string>, ComponentDefinition>? variant)
    {
        var (left, right) = (0, 0);
        ImmutableArray<(CodePin Pin, GridPoint Position)> places = [.. block.Pins.Select(p => (p, p.IsOutput
            ? new GridPoint(BlockPins.Width, BlockPins.Pitch * right++)
            : new GridPoint(0, BlockPins.Pitch * left++)))];
        ImmutableArray<ParameterDefinition> levels =
        [
            Level(LogicParts.SupplyParameter, "Supply voltage", "5", "The voltage of an output that is 1, where something other than logic is on its net. A 0 is 0 V", Unit.Volt),
            new(Prefix + LogicParts.ThresholdParameter, Unit: Unit.Volt, Description: "An input is 1 above this; half the supply when empty") { DisplayName = "Input threshold", Group = LogicLevels },
            Level(LogicParts.DelayParameter, "Delay", "10n", "From what the code sets to the output", Unit.Second),
            Level(LogicParts.EdgeParameter, "Rise and fall time", "5n", "How long an output takes from low to high and back, where something other than logic is on its net", Unit.Second),
        ];
        ImmutableArray<ParameterDefinition> parameters = [.. block.Parameters.Select(p => new ParameterDefinition(p.Name, Description: p.Description) { Inherited = p.Default }), .. levels];
        var description = block.Description.Length > 0 ? block.Description : "Code block";
        var definition = new ComponentDefinition(
            ComponentRef.CodeSource, block.File, "A",
            [.. places.SelectMany(p => Nets(p.Pin, p.Position))],
            parameters,
            "{name} {nodes}" + string.Concat(parameters.Select(p => $"{{?{p.Name}: {p.Name}={{{p.Name}}}}}")))
        {
            Description = description,
            Code = block,
            Variant = variant,
        };
        var title = Path.GetFileNameWithoutExtension(block.File);
        return new(definition, BlockCatalog.Draw(ComponentRef.CodeSource, block.File, title, description,
            [.. places.Select(p => new BlockPin(p.Pin.Range is { } range ? p.Pin.Name + range : p.Pin.Width is { } width ? BusOf(p.Pin.Name, width).ToString() : p.Pin.Name, p.Position, p.Pin.IsOutput ? PortDirection.Output : PortDirection.Input))]));
    }

    private static ImmutableDictionary<string, CodeBlockPart> Of(ImmutableList<CodeFile> code) => code.IsEmpty ? ImmutableDictionary<string, CodeBlockPart>.Empty : Parts.GetValue(code, static files => files
        .Where(f => CodeBlock.IsSourceName(f.Name))
        .Select(f => CodeBlock.Read(f, files))
        .OfType<CodeBlock>()
        .DistinctBy(b => b.File, StringComparer.OrdinalIgnoreCase)
        .ToImmutableDictionary(b => b.File, Define, StringComparer.OrdinalIgnoreCase));

    private static BusName BusOf(string name, int width) => new(name, width - 1, 0);

    private static IEnumerable<PinDefinition> Nets(CodePin pin, GridPoint position)
    {
        if (pin.Width is not { } width)
        {
            return [new PinDefinition(pin.Name, position) { IsOutput = pin.IsOutput, IsOptional = pin.IsOutput }];
        }

        var bus = BusOf(pin.Name, width);
        return bus.Nets.Select((net, place) => new PinDefinition(net, position) { Bus = new BusBit(bus, place), IsOutput = pin.IsOutput, IsOptional = pin.IsOutput });
    }

    private static ParameterDefinition Level(string name, string displayName, string byDefault, string description, Unit unit) =>
        new(Prefix + name, Unit: unit, Required: true, Default: byDefault, Description: description) { DisplayName = displayName, Group = LogicLevels };
}
