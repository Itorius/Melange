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

    /// <summary>How much the value may be off; used by the tolerance runs of a profile.</summary>
    private static ParameterDefinition Tolerance { get; } = new("tol", ParameterKind.Text, Description: "Tolerance in percent, for tolerance runs; the profile's when empty, 0 for exact") { DisplayName = "Tolerance (%)", IsWritten = false };

    private static ParameterDefinition Parasitic(string name, string displayName, Unit unit, string description) =>
        new(name, Unit: unit, Description: description) { DisplayName = displayName, Group = "Parasitics" };

    public static ComponentDefinition Resistor { get; } = new(
        SourceId, "resistor", "R", TwoPinVertical,
        [
            new("value", Unit: Unit.Ohm, Required: true, Description: "Resistance") { DisplayName = "Resistance" },
            Tolerance,
            Parasitic("lser", "Series inductance", Unit.Henry, "Series inductance"),
            Parasitic("cpar", "Parallel capacitance", Unit.Farad, "Parallel capacitance"),
        ],
        "{name} {nodes} {value}")
    { Description = "Resistor" };

    public static ComponentDefinition Capacitor { get; } = new(
        SourceId, "capacitor", "C", TwoPinVertical,
        [
            new("value", Unit: Unit.Farad, Required: true, Description: "Capacitance") { DisplayName = "Capacitance" },
            new("ic", Unit: Unit.Volt, Description: "Initial voltage, used with UIC") { DisplayName = "Initial voltage" },
            Tolerance,
            Parasitic("rser", "Series resistance", Unit.Ohm, "Series resistance (ESR)"),
            Parasitic("lser", "Series inductance", Unit.Henry, "Series inductance (ESL)"),
            Parasitic("rpar", "Parallel resistance", Unit.Ohm, "Parallel resistance, for leakage; none when empty or 0"),
            Parasitic("cpar", "Parallel capacitance", Unit.Farad, "Parallel capacitance"),
        ],
        "{name} {nodes} {value}{?ic: ic={ic}}")
    {
        Description = "Capacitor",
        DialectTemplates = ImmutableDictionary.CreateRange([KeyValuePair.Create("ltspice", SpiceTemplate.Parse("{name} {nodes} {value}{?ic: ic={ic}}{?rser: Rser={rser}}{?lser: Lser={lser}}{?rpar: Rpar={rpar}}{?cpar: Cpar={cpar}}"))]),
    };

    public static ComponentDefinition Inductor { get; } = new(
        SourceId, "inductor", "L", TwoPinVertical,
        [
            new("value", Unit: Unit.Henry, Required: true, Description: "Inductance") { DisplayName = "Inductance" },
            new("ic", Unit: Unit.Ampere, Description: "Initial current, used with UIC") { DisplayName = "Initial current" },
            Tolerance,
            Parasitic("rser", "Series resistance", Unit.Ohm, "Series resistance of the winding. LTspice uses 1 mΩ when it is empty; enter 0 for none"),
            Parasitic("rpar", "Parallel resistance", Unit.Ohm, "Parallel resistance, for core losses; none when empty or 0"),
            Parasitic("cpar", "Parallel capacitance", Unit.Farad, "Parallel capacitance of the winding"),
        ],
        "{name} {nodes} {value}{?ic: ic={ic}}")
    {
        Description = "Inductor",
        DialectTemplates = ImmutableDictionary.CreateRange([KeyValuePair.Create("ltspice", SpiceTemplate.Parse("{name} {nodes} {value}{?ic: ic={ic}}{?rser: Rser={rser}}{?rpar: Rpar={rpar}}{?cpar: Cpar={cpar}}"))]),
    };

    public static ComponentDefinition VoltageSource { get; } = new(
        SourceId, "voltage", "V", SourcePins,
        [
            new("value", ParameterKind.SourceValue, Unit.Volt, Required: true, Default: "0", Description: "DC value, or a waveform such as PULSE(...) or SINE(...)") { DisplayName = "Voltage" },
            new("ac", ParameterKind.NumberList, Unit.Volt, Description: "AC magnitude and optional phase in degrees, for AC analysis") { DisplayName = "AC magnitude and phase" },
        ],
        "{name} {nodes} {value}{?ac: AC {ac}}")
    { Description = "Independent voltage source" };

    public static ComponentDefinition CurrentSource { get; } = new(
        SourceId, "current", "I", SourcePins,
        [new("value", ParameterKind.SourceValue, Unit.Ampere, Required: true, Default: "0", Description: "DC current, flowing from + through the source to -, or a waveform such as PULSE(...) or SINE(...)") { DisplayName = "Current" }],
        "{name} {nodes} {value}")
    { Description = "Independent current source" };

    /// <summary>
    /// Where a circuit is driven and loaded for S-parameters. In any other analysis it is a voltage source with its impedance in series;
    /// the plain template has the source alone, for a dialect that writes the impedance as a part.
    /// </summary>
    public static ComponentDefinition RfPort { get; } = new(
        SourceId, "rfport", "V", SourcePins,
        [
            new("number", Required: true, Default: "1", Description: "The port's number for S-parameters: the ports of a circuit are 1, 2, and so on") { DisplayName = "Port number", IsWritten = false },
            new("z0", Unit: Unit.Ohm, Required: true, Default: "50", Description: "The impedance of the port") { DisplayName = "Impedance" },
            new("value", ParameterKind.SourceValue, Unit.Volt, Required: true, Default: "0", Description: "DC value, or a waveform, of the source behind the impedance; for other analyses, and as a bias") { DisplayName = "Source voltage" },
            new("ac", ParameterKind.NumberList, Unit.Volt, Description: "AC magnitude and optional phase in degrees of the source behind the impedance, for AC analysis") { DisplayName = "AC magnitude and phase" },
        ],
        "{name} {nodes} {value}{?ac: AC {ac}}")
    {
        Description = "RF port for S-parameters: a signal with an impedance",
        DialectTemplates = ImmutableDictionary.CreateRange(
        [
            KeyValuePair.Create("ltspice", SpiceTemplate.Parse("{name} {nodes} {value}{?ac: AC {ac}} Rser={z0}")),
            KeyValuePair.Create("ngspice", SpiceTemplate.Parse("{name} {nodes} {value} portnum {number} z0 {z0}")),
        ]),
    };

    public static ComponentDefinition Ground { get; } = new(
        SourceId, "ground", "", [new("0", GridPoint.Origin)], [], "", ComponentKind.Ground)
    { Description = "Ground (node 0)" };

    private static ParameterDefinition Model(string defaultModel, string what) =>
        new("model", ParameterKind.Text, Required: true, Default: defaultModel, Description: $"The {what} .model to use; pick one, or write your own with the pencil") { DisplayName = "Model" };

    private static ParameterDefinition Area { get; } = new("area", Description: "Area factor") { DisplayName = "Area factor" };

    public static ComponentDefinition Diode { get; } = new(
        SourceId, "diode", "D", [new("A", new GridPoint(0, 0)), new("K", new GridPoint(0, 4 * Step))],
        [Model("D", "diode"), Area],
        "{name} {nodes} {model}{?area: {area}}")
    { Description = "Diode", ModelParameter = "model" };

    private static readonly ImmutableArray<PinDefinition> NpnPins =
        [new("C", new GridPoint(2 * Step, 0)), new("B", new GridPoint(0, 2 * Step)), new("E", new GridPoint(2 * Step, 4 * Step))];

    private static readonly ImmutableArray<PinDefinition> PnpPins =
        [new("C", new GridPoint(2 * Step, 4 * Step)), new("B", new GridPoint(0, 2 * Step)), new("E", new GridPoint(2 * Step, 0))];

    public static ComponentDefinition Npn { get; } = new(
        SourceId, "npn", "Q", NpnPins, [Model("NPN", "NPN transistor"), Area],
        "{name} {nodes} {model}{?area: {area}}")
    { Description = "NPN bipolar transistor", ModelParameter = "model" };

    public static ComponentDefinition Pnp { get; } = new(
        SourceId, "pnp", "Q", PnpPins, [Model("PNP", "PNP transistor"), Area],
        "{name} {nodes} {model}{?area: {area}}")
    { Description = "PNP bipolar transistor", ModelParameter = "model" };

    private static readonly ParameterDefinition[] MosfetSize =
    [
        new("l", Description: "Channel length in metres") { DisplayName = "Channel length (m)" },
        new("w", Description: "Channel width in metres") { DisplayName = "Channel width (m)" },
    ];

    public static ComponentDefinition Nmos { get; } = new(
        SourceId, "nmos", "M",
        [new("D", new GridPoint(2 * Step, 0)), new("G", new GridPoint(0, 2 * Step)), new("S", new GridPoint(2 * Step, 4 * Step))],
        [Model("NMOS", "N-channel MOSFET"), .. MosfetSize],
        "{name} {nodes} {pin_S} {model}{?l: l={l}}{?w: w={w}}")
    { Description = "N-channel MOSFET (three-terminal)", ModelParameter = "model" };

    public static ComponentDefinition Pmos { get; } = new(
        SourceId, "pmos", "M",
        [new("D", new GridPoint(2 * Step, 4 * Step)), new("G", new GridPoint(0, 2 * Step)), new("S", new GridPoint(2 * Step, 0))],
        [Model("PMOS", "P-channel MOSFET"), .. MosfetSize],
        "{name} {nodes} {pin_S} {model}{?l: l={l}}{?w: w={w}}")
    { Description = "P-channel MOSFET (three-terminal)", ModelParameter = "model" };

    public static IReadOnlyList<ComponentDefinition> All { get; } = [Resistor, Capacitor, Inductor, VoltageSource, CurrentSource, RfPort, Ground, Diode, Npn, Pnp, Nmos, Pmos, .. FunctionBlockParts.All, .. LogicParts.All, .. ConverterParts.All];

    public static ComponentDefinition? Find(string name) =>
        All.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
}
