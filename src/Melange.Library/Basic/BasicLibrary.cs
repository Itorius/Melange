using System.Collections.Immutable;
using Melange.Core.Geometry;
using Melange.Core.Units;

namespace Melange.Library.Basic;

/// <summary>
/// The first, code-defined part of <c>melange-basic</c>: enough primitives for the headless
/// pipeline to netlist real circuits before symbols and library files exist. Pin positions
/// are in grid base units (16 per snap step); graphics come later.
/// </summary>
public static class BasicLibrary
{
    public const string SourceId = "melange-basic";

    private const int Step = 16;

    private static readonly ImmutableArray<PinDefinition> TwoPinVertical =
        [new("1", new GridPoint(0, 0)), new("2", new GridPoint(0, 4 * Step))];

    private static readonly ImmutableArray<PinDefinition> SourcePins =
        [new("+", new GridPoint(0, 0)), new("-", new GridPoint(0, 4 * Step))];

    public static ComponentDefinition Resistor { get; } = new(
        SourceId, "resistor", "R", TwoPinVertical,
        [new("value", Unit: Unit.Ohm, Required: true, Description: "Resistance")],
        "{name} {nodes} {value}")
    { Description = "Resistor" };

    public static ComponentDefinition Capacitor { get; } = new(
        SourceId, "capacitor", "C", TwoPinVertical,
        [
            new("value", Unit: Unit.Farad, Required: true, Description: "Capacitance"),
            new("ic", Unit: Unit.Volt, Description: "Initial voltage, used with UIC"),
        ],
        "{name} {nodes} {value}{?ic: ic={ic}}")
    { Description = "Capacitor" };

    public static ComponentDefinition Inductor { get; } = new(
        SourceId, "inductor", "L", TwoPinVertical,
        [
            new("value", Unit: Unit.Henry, Required: true, Description: "Inductance"),
            new("ic", Unit: Unit.Ampere, Description: "Initial current, used with UIC"),
            new("rser", Unit: Unit.Ohm, Description: "Series resistance (LTspice only; LTspice uses 1 mΩ when it is not given)"),
        ],
        "{name} {nodes} {value}{?ic: ic={ic}}")
    {
        Description = "Inductor",
        DialectTemplates = ImmutableDictionary.CreateRange([KeyValuePair.Create("ltspice", SpiceTemplate.Parse("{name} {nodes} {value}{?ic: ic={ic}}{?rser: Rser={rser}}"))]),
    };

    public static ComponentDefinition VoltageSource { get; } = new(
        SourceId, "voltage", "V", SourcePins,
        [
            new("value", ParameterKind.SourceValue, Unit.Volt, Required: true, Default: "0", Description: "DC value, or a waveform such as PULSE(...) or SINE(...)"),
            new("ac", ParameterKind.NumberList, Unit.Volt, Description: "AC magnitude and optional phase in degrees, for AC analysis"),
        ],
        "{name} {nodes} {value}{?ac: AC {ac}}")
    { Description = "Independent voltage source" };

    public static ComponentDefinition CurrentSource { get; } = new(
        SourceId, "current", "I", SourcePins,
        [new("value", Unit: Unit.Ampere, Required: true, Default: "0", Description: "DC current, flowing from + through the source to -")],
        "{name} {nodes} {value}")
    { Description = "Independent current source" };

    public static ComponentDefinition Ground { get; } = new(
        SourceId, "ground", "", [new("0", GridPoint.Origin)], [], "", ComponentKind.Ground)
    { Description = "Ground (node 0)" };

    public static IReadOnlyList<ComponentDefinition> All { get; } = [Resistor, Capacitor, Inductor, VoltageSource, CurrentSource, Ground];

    public static ComponentDefinition? Find(string name) =>
        All.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
}
