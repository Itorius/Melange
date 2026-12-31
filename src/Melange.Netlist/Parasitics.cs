using System.Collections.Immutable;
using Melange.Core.Units;

namespace Melange.Netlist;

/// <summary>
/// The parasitics of a resistor, capacitor or inductor in SPICE notation; null for one it does not have. Those in series are
/// between the part's pins together with its value; those in parallel are across all of it.
/// </summary>
public sealed record Parasitics(string? SeriesResistance, string? SeriesInductance, string? ParallelResistance, string? ParallelCapacitance)
{
    /// <summary>Starts the names of the parts and nodes that stand for parasitics; the readers of results leave them out.</summary>
    public const string Added = "melange_";

    public const string SeriesResistanceParameter = "rser";
    public const string SeriesInductanceParameter = "lser";
    public const string ParallelResistanceParameter = "rpar";
    public const string ParallelCapacitanceParameter = "cpar";

    private static readonly ImmutableArray<string> Names =
        [SeriesResistanceParameter, SeriesInductanceParameter, ParallelResistanceParameter, ParallelCapacitanceParameter];

    /// <summary>Whether there is one across the part, whose current is not in that of the part's value.</summary>
    public bool HasParallel => ParallelResistance is not null || ParallelCapacitance is not null;

    /// <summary>The parasitics of an element. A 0 is none, also for a parallel resistance.</summary>
    public static Parasitics Of(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return new(Get(SeriesResistanceParameter), Get(SeriesInductanceParameter), Get(ParallelResistanceParameter), Get(ParallelCapacitanceParameter));

        string? Get(string name) =>
            IsPassive(element) && element.Definition.ValueOf(name, element.Properties) is { } value && !IsZero(value) ? element.Definition.SpiceText(name, value) : null;
    }

    /// <summary>The element without its parasitics, for a dialect that writes them as parts.</summary>
    public static NetlistElement Remove(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return IsPassive(element) ? Without(element, p => Names.Contains(p.Key, StringComparer.OrdinalIgnoreCase)) : element;
    }

    /// <summary>The element without a parallel resistance of 0, which stands for none and not for a short.</summary>
    public static NetlistElement RemoveZeroParallelResistance(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return IsPassive(element) ? Without(element, p => p.Key.Equals(ParallelResistanceParameter, StringComparison.OrdinalIgnoreCase) && IsZero(p.Value)) : element;
    }

    private static NetlistElement Without(NetlistElement element, Func<KeyValuePair<string, string>, bool> isLeftOut) =>
        !element.Properties.Any(isLeftOut) ? element
        : element with { Properties = element.Properties.Where(p => !isLeftOut(p)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase) };

    private static bool IsPassive(NetlistElement element) => element.Definition.SpicePrefix.ToUpperInvariant() is "R" or "C" or "L";

    private static bool IsZero(string value) => EngineeringNotation.TryParse(value, out var parsed, out _) && !parsed.IsExpression && parsed.Number == 0;
}
