using System.Collections.Concurrent;
using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;

namespace Melange.Library.Basic;

/// <summary>
/// The converters of <c>melange-basic</c> between a voltage and a number on a bus. How many nets the bus has is a value of the part, so its
/// pins depend on it (<see cref="ComponentDefinition.For"/>). Like the logic parts they have no supply pins, and voltages are against
/// ground. How they are written is in <c>LogicElements</c> in <c>Melange.Netlist</c>.
/// </summary>
public static class ConverterParts
{
    public const string BitsParameter = "bits";
    public const string LowParameter = "low";
    public const string HighParameter = "high";
    public const string SettlingParameter = "settling";

    /// <summary>With one bit a converter would be a comparator, which ngspice writes in another way.</summary>
    public const int MinBits = 2;

    public const int MaxBits = 24;

    private const string AdcName = "adc";
    private const string DacName = "dac";
    private const int DefaultBits = 8;
    private const int Step = 16;
    private const string LogicLevels = "Logic levels";

    private static readonly ConcurrentDictionary<(string Name, int Bits), ComponentDefinition> Made = new();

    public static ComponentDefinition Adc { get; } = Of(AdcName, DefaultBits);

    public static ComponentDefinition Dac { get; } = Of(DacName, DefaultBits);

    public static IReadOnlyList<ComponentDefinition> All { get; } = [Adc, Dac];

    /// <summary>Whether a definition is the ADC, with any number of bits.</summary>
    public static bool IsAdc(ComponentDefinition definition) => Is(definition, AdcName);

    /// <summary>Whether a definition is the DAC, with any number of bits.</summary>
    public static bool IsDac(ComponentDefinition definition) => Is(definition, DacName);

    /// <summary>The number of bits that a value means; null when a converter cannot have it, or it is an expression.</summary>
    public static int? BitsOf(string? value) =>
        EngineeringNotation.TryParse(value ?? "", out var parsed, out _) && !parsed.IsExpression && parsed.Number is >= MinBits and <= MaxBits && double.IsInteger(parsed.Number)
            ? (int)parsed.Number
            : null;

    private static bool Is(ComponentDefinition definition, string name)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Source == BasicLibrary.SourceId && definition.Name == name;
    }

    private static ComponentDefinition Of(string name, int bits) => Made.GetOrAdd((name, bits), static key => Make(key.Name, key.Bits));

    private static ComponentDefinition Make(string name, int bits)
    {
        var isAdc = name == AdcName;
        var bus = new BusName("D", bits - 1, 0);
        IEnumerable<PinDefinition> Number(int x) => bus.Nets.Select((net, place) => new PinDefinition(net, new GridPoint(x, 0)) { Bus = new BusBit(bus, place), IsOutput = isAdc });
        ImmutableArray<PinDefinition> pins = isAdc
            ? [new("IN", GridPoint.Origin), .. Number(7 * Step)]
            : [.. Number(0), new("OUT", new GridPoint(7 * Step, 0)) { IsOutput = true }];
        ImmutableArray<ParameterDefinition> parameters =
        [
            Value(BitsParameter, "Bits", DefaultBits.ToString(System.Globalization.CultureInfo.InvariantCulture), $"How many bits the number has, {MinBits} to {MaxBits}. The pin D is a bus with as many nets, the highest bit first", null),
            Value(LowParameter, "Lowest voltage", "0", isAdc ? "The voltage where the range starts. Anything below it gives 0 too" : "The output for 0", Unit.Volt),
            Value(HighParameter, "Highest voltage", "5", isAdc ? "The voltage where the range ends. Anything above it gives the highest number too" : "The end of the range. The highest number gives one step less", Unit.Volt),
            .. isAdc
                ? new[]
                {
                    Value(LogicParts.DelayParameter, "Delay", "10n", "From a change of the voltage to the number", Unit.Second),
                    Value(LogicParts.SupplyParameter, "Supply voltage", "5", "The voltage of a bit that is 1, where something other than logic is on its net. A 0 is 0 V", Unit.Volt) with { Group = LogicLevels },
                    Value(LogicParts.EdgeParameter, "Rise and fall time", "5n", "How long a bit takes from low to high and back, where something other than logic is on its net", Unit.Second) with { Group = LogicLevels },
                }
                :
                [
                    Value(SettlingParameter, "Settling time", "10n", "How long the output takes over the whole range; a smaller change takes less", Unit.Second),
                    Value(LogicParts.SupplyParameter, "Supply voltage", "5", "The supply of the part's logic, which only its input threshold depends on", Unit.Volt) with { Group = LogicLevels },
                    new(LogicParts.ThresholdParameter, Unit: Unit.Volt, Description: "A bit is 1 above this; half the supply when empty") { DisplayName = "Input threshold", Group = LogicLevels },
                ],
        ];
        return new(BasicLibrary.SourceId, name, "A", pins, parameters, "{name} {nodes}" + string.Concat(parameters.Select(p => $"{{?{p.Name}: {p.Name}={{{p.Name}}}}}")))
        {
            Description = isAdc ? "ADC: turns a voltage into a number on a bus" : "DAC: turns a number on a bus into a voltage",
            Category = PartCategories.Logic,
            Variant = properties => Of(name, BitsOf(properties.FirstOrDefault(p => p.Key.Equals(BitsParameter, StringComparison.OrdinalIgnoreCase)).Value) ?? DefaultBits),
        };
    }

    private static ParameterDefinition Value(string name, string displayName, string byDefault, string description, Unit? unit) =>
        new(name, Unit: unit, Required: true, Default: byDefault, Description: description) { DisplayName = displayName };
}
