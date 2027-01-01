using System.Collections.Immutable;
using Melange.Core.Geometry;
using Melange.Core.Units;

namespace Melange.Library.Basic;

/// <summary>
/// The analog function blocks of <c>melange-basic</c>: gain, sum, integrator, transfer function and so on, to draw a control loop as
/// blocks. A signal is the voltage of a net against ground; an input takes no current and an output is an ideal voltage. How
/// each simulator gets them is not a template: see <c>FunctionBlocks</c> in <c>Melange.Netlist</c>.
/// </summary>
public static class FunctionBlockParts
{
    private const string Prefix = "A";

    public static ComponentDefinition Gain { get; } = Block("gain", "Gain: the input times a factor", Through(5),
        Value("gain", "Gain", "1", "What the input is multiplied by"),
        Optional("in_offset", "Input offset", "Added to the input before the gain", Unit.Volt),
        Optional("out_offset", "Output offset", "Added to the output", Unit.Volt));

    public static ComponentDefinition Sum { get; } = Block("sum", "Sum of two signals, each with a gain; -1 subtracts", Junction(2),
        Value("gain1", "Gain of input 1", "1", "What input 1 is multiplied by; -1 subtracts it"),
        Value("gain2", "Gain of input 2", "1", "What input 2 is multiplied by; -1 subtracts it"));

    public static ComponentDefinition Sum3 { get; } = Block("sum3", "Sum of three signals, each with a gain; -1 subtracts", Junction(3),
        Value("gain1", "Gain of input 1", "1", "What input 1 is multiplied by; -1 subtracts it"),
        Value("gain2", "Gain of input 2", "1", "What input 2 is multiplied by; -1 subtracts it"),
        Value("gain3", "Gain of input 3", "1", "What input 3 is multiplied by; -1 subtracts it"));

    public static ComponentDefinition Multiplier { get; } = Block("multiplier", "Multiplier: the product of two signals", Junction(2),
        Value("gain", "Gain", "1", "What the product is multiplied by"));

    public static ComponentDefinition Divider { get; } = Block("divider", "Divider: input 1 divided by input 2", Junction(2),
        Value("gain", "Gain", "1", "What the quotient is multiplied by"));

    public static ComponentDefinition Limiter { get; } = Block("limiter", "Limiter: keeps a signal between two values", Through(6),
        Value("min", "Lowest output", "-1", "The output does not go below this", Unit.Volt),
        Value("max", "Highest output", "1", "The output does not go above this", Unit.Volt));

    public static ComponentDefinition Integrator { get; } = Block("integrator", "Integrator, with an initial value and limits that stop it from winding up", Through(6),
        Value("gain", "Gain", "1", "How fast the output rises with 1 V at the input, in V/s"),
        Value("ic", "Initial value", "0", "The output at the operating point, where a transient starts", Unit.Volt),
        Optional("min", "Lowest output", "The integrator stops here. Needs ngspice", Unit.Volt),
        Optional("max", "Highest output", "The integrator stops here. Needs ngspice", Unit.Volt));

    public static ComponentDefinition Differentiator { get; } = Block("differentiator", "Differentiator: the slope of a signal", Through(6),
        Value("gain", "Gain", "1", "The output when the input rises by 1 V/s"));

    public static ComponentDefinition Transfer { get; } = Block("transfer", "Transfer function in s, as the coefficients of a fraction", Through(6),
        Value("gain", "Gain", "1", "What the fraction is multiplied by"),
        Coefficients("num", "Numerator", "1", "The coefficients above the line, the highest power of s first: 1m 1 is 1m·s + 1"),
        Coefficients("den", "Denominator", "1m 1", "The coefficients below the line, the highest power of s first: 1u 1m 1 is 1u·s² + 1m·s + 1"));

    public static ComponentDefinition Hysteresis { get; } = Block("hysteresis", "Hysteresis: switches on above one value and off below another. Needs ngspice", Through(6),
        Value("lower", "Lower threshold", "-0.5", "The output goes low when the input falls below this", Unit.Volt),
        Value("upper", "Upper threshold", "0.5", "The output goes high when the input rises above this", Unit.Volt),
        Value("min", "Low output", "0", "The output when it is low", Unit.Volt),
        Value("max", "High output", "1", "The output when it is high", Unit.Volt));

    public static ComponentDefinition Table { get; } = Block("table", "Table: a curve through points, flat before the first and after the last", Through(6),
        Coefficients("x", "Inputs", "0 1", "The inputs of the points, rising: 0 1 2"),
        Coefficients("y", "Outputs", "0 1", "The output at each of these inputs: 0 1 4"));

    public static ComponentDefinition SlewRate { get; } = Block("slewrate", "Slew rate limiter: follows a signal no faster than given. Needs ngspice", Through(6),
        Value("rise", "Fastest rise", "1", "In V/s"),
        Value("fall", "Fastest fall", "1", "In V/s, as a number above 0"));

    public static IReadOnlyList<ComponentDefinition> All { get; } =
        [Gain, Sum, Sum3, Multiplier, Divider, Limiter, Integrator, Differentiator, Transfer, Table, Hysteresis, SlewRate];

    private static ComponentDefinition Block(string name, string description, ImmutableArray<PinDefinition> pins, params ImmutableArray<ParameterDefinition> parameters) =>
        new(BasicLibrary.SourceId, name, Prefix, pins, parameters, "{name} {nodes}" + string.Concat(parameters.Select(p => $"{{?{p.Name}: {p.Name}={{{p.Name}}}}}")))
        {
            Description = description,
            Category = PartCategories.FunctionBlocks,
        };

    private static ParameterDefinition Value(string name, string displayName, string byDefault, string description, Unit? unit = null) =>
        new(name, Unit: unit, Required: true, Default: byDefault, Description: description) { DisplayName = displayName };

    private static ParameterDefinition Optional(string name, string displayName, string description, Unit? unit = null) =>
        new(name, Unit: unit, Description: description) { DisplayName = displayName };

    private static ParameterDefinition Coefficients(string name, string displayName, string byDefault, string description) =>
        new(name, ParameterKind.NumberList, Required: true, Default: byDefault, Description: description) { DisplayName = displayName };

    /// <summary>The input on the left and the output on the right, so many steps apart.</summary>
    private static ImmutableArray<PinDefinition> Through(int steps) => [new("in", GridPoint.Origin), new("out", new GridPoint(steps * 16, 0))];

    /// <summary>The first input on the left, the second below and the third above.</summary>
    private static ImmutableArray<PinDefinition> Junction(int inputs) =>
        [new("in1", GridPoint.Origin), new("in2", new GridPoint(32, 32)), .. inputs == 3 ? [new PinDefinition("in3", new GridPoint(32, -32))] : Array.Empty<PinDefinition>(), new("out", new GridPoint(64, 0))];
}
