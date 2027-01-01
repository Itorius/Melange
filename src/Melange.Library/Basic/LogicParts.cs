using System.Collections.Immutable;
using Melange.Core.Geometry;
using Melange.Core.Units;

namespace Melange.Library.Basic;

/// <summary>
/// The logic parts of <c>melange-basic</c>: gates and flip-flops. They have no supply pins; the supply is a value, and a signal is the
/// voltage of a net against ground. An input takes no current. How each simulator gets them is not a template: see <c>LogicElements</c>
/// in <c>Melange.Netlist</c>.
/// </summary>
public static class LogicParts
{
    public const string SupplyParameter = "supply";
    public const string ThresholdParameter = "threshold";
    public const string LowerParameter = "lower";
    public const string UpperParameter = "upper";
    public const string DelayParameter = "delay";
    public const string EdgeParameter = "edge";

    private const string Prefix = "A";
    private const int Step = 16;

    public static ComponentDefinition Inverter { get; } = Part("inverter", "Inverter (NOT gate)", Single);

    public static ComponentDefinition Buffer { get; } = Part("buffer", "Logic buffer: the output follows the input", Single);

    public static ComponentDefinition And { get; } = Part("and", "AND gate: high when both inputs are", Gate);

    public static ComponentDefinition Or { get; } = Part("or", "OR gate: high when an input is", Gate);

    public static ComponentDefinition Nand { get; } = Part("nand", "NAND gate: low when both inputs are high", Gate);

    public static ComponentDefinition Nor { get; } = Part("nor", "NOR gate: low when an input is high", Gate);

    public static ComponentDefinition Xor { get; } = Part("xor", "XOR gate: high when the inputs differ", Gate);

    public static ComponentDefinition SchmittTrigger { get; } = Part("schmitt", "Schmitt trigger: a buffer that goes high above one input voltage and low below another", Single,
        Optional(LowerParameter, "Lower threshold", "The output goes low when the input falls below this; a third of the supply when empty", Unit.Volt),
        Optional(UpperParameter, "Upper threshold", "The output goes high when the input rises above this; two thirds of the supply when empty", Unit.Volt));

    public static ComponentDefinition DFlipFlop { get; } = Part("dflipflop", "D flip-flop: takes over D at the rising edge of the clock. It starts low",
        [
            new("D", GridPoint.Origin), new("CLK", new GridPoint(0, 2 * Step)),
            new("PRE", new GridPoint(3 * Step, -2 * Step)) { IsOptional = true }, new("CLR", new GridPoint(3 * Step, 4 * Step)) { IsOptional = true },
            .. Outputs,
        ]);

    public static ComponentDefinition SrFlipFlop { get; } = Part("srflipflop", "SR flip-flop: high from a high S on, and low from a high R on. R wins over S. It starts low",
        [new("S", GridPoint.Origin), new("R", new GridPoint(0, 2 * Step)), .. Outputs]);

    public static IReadOnlyList<ComponentDefinition> All { get; } = [Inverter, Buffer, And, Or, Nand, Nor, Xor, SchmittTrigger, DFlipFlop, SrFlipFlop];

    private static ImmutableArray<PinDefinition> Single => [new("A", GridPoint.Origin), new("Y", new GridPoint(5 * Step, 0)) { IsOutput = true }];

    private static ImmutableArray<PinDefinition> Gate => [new("A", GridPoint.Origin), new("B", new GridPoint(0, 2 * Step)), new("Y", new GridPoint(6 * Step, Step)) { IsOutput = true }];

    private static PinDefinition[] Outputs =>
    [
        new("Q", new GridPoint(6 * Step, 0)) { IsOutput = true, IsOptional = true },
        new("QN", new GridPoint(6 * Step, 2 * Step)) { IsOutput = true, IsOptional = true },
    ];

    private static ComponentDefinition Part(string name, string description, ImmutableArray<PinDefinition> pins, params ImmutableArray<ParameterDefinition> thresholds)
    {
        ImmutableArray<ParameterDefinition> parameters =
        [
            Value(SupplyParameter, "Supply voltage", "5", "The output when it is high. Low is 0 V", Unit.Volt),
            .. thresholds.IsEmpty ? [Optional(ThresholdParameter, "Input threshold", "An input is high above this; half the supply when empty", Unit.Volt)] : thresholds,
            Value(DelayParameter, "Delay", "10n", "From the input at its threshold to the output halfway. It is at least half of the rise time", Unit.Second),
            Value(EdgeParameter, "Rise and fall time", "5n", "How long the output takes from low to high, and back", Unit.Second),
        ];
        return new(BasicLibrary.SourceId, name, Prefix, pins, parameters, "{name} {nodes}" + string.Concat(parameters.Select(p => $"{{?{p.Name}: {p.Name}={{{p.Name}}}}}")))
        {
            Description = description,
            Category = PartCategories.Logic,
        };
    }

    private static ParameterDefinition Value(string name, string displayName, string byDefault, string description, Unit unit) =>
        new(name, Unit: unit, Required: true, Default: byDefault, Description: description) { DisplayName = displayName };

    private static ParameterDefinition Optional(string name, string displayName, string description, Unit unit) =>
        new(name, Unit: unit, Description: description) { DisplayName = displayName };
}
