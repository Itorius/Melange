using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library;
using Melange.Netlist;

namespace Melange.Simulators.Ngspice;

/// <summary>What is different about a part's line in ngspice.</summary>
internal static partial class NgspiceElements
{
    private const string SeriesResistance = "rser";

    /// <summary>Why ngspice cannot simulate a part; null when it can.</summary>
    public static Diagnostic? Problem(NetlistElement element)
    {
        var definition = element.Definition;
        var problem =
            definition.SpicePrefix.Equals("A", StringComparison.OrdinalIgnoreCase) ? (NgspiceCodes.UnsupportedPart, $"{element.Designator} is one of LTspice's own special functions; ngspice does not have it.") :
            definition.ModelPath is not null ? (NgspiceCodes.UnsupportedPart, $"The model of {element.Designator} is encrypted, so only LTspice can read it.") :
            ModelReferences.FileOf(element) is { Length: > 0 } file ? (NgspiceCodes.UnsupportedPart, $"{element.Designator} needs {file} from LTspice's library, which ngspice does not have.") :
            SourceValue(element) is { } value ? (NgspiceCodes.UnsupportedWaveform, WaveformProblem(element, value)) :
            default;
        return problem.Item2 is { } message ? Diagnostic.Error(problem.Item1, message).For(element.Origin.Object) : null;
    }

    private static string? WaveformProblem(NetlistElement element, string value) =>
        SourceWaveform.IsLTspiceForm(value) ? $"{element.Designator}: ngspice cannot read a waveform from a file or repeat points."
        : SourceWaveform.Parse(value) is { Kind: WaveformKind.Sine, Arguments: { Count: > 6 } arguments } && !IsZero(arguments[6]) ? $"{element.Designator}: ngspice cannot stop a sine after a number of cycles."
        : null;

    /// <summary>The part with its value in a form ngspice reads as LTspice does.</summary>
    public static NetlistElement Adapt(NetlistElement element)
    {
        var parameter = element.Definition.Parameters.FirstOrDefault(p => p.Kind == ParameterKind.SourceValue);
        return parameter is not null && SourceValue(element) is { } value && SourceWaveform.Parse(value) is { Kind: WaveformKind.Points } points && points.Arguments.Any(IsRelative)
            ? With(element, parameter.Name, Absolute(points).ToString())
            : element;
    }

    /// <summary>The series resistance of an inductor, which ngspice's has not, and the part without it; null when it has none.</summary>
    public static (NetlistElement Element, string Resistance)? SplitResistance(NetlistElement element)
    {
        if (!element.Definition.SpicePrefix.Equals("L", StringComparison.OrdinalIgnoreCase) || element.Definition.ValueOf(SeriesResistance, element.Properties) is not { } value)
        {
            return null;
        }

        return (With(element, SeriesResistance, null), IsZero(value) ? "" : element.Definition.SpiceText(SeriesResistance, value));
    }

    /// <summary>The line of a source with another DC value; its waveform, for a transient, and its AC value stay.</summary>
    public static string WithDcValue(string line, string value)
    {
        var words = line.Split(' ', 4);
        var rest = words.Length < 4 ? "" : words[3].Trim();
        if (DcWord().Match(rest) is { Success: true } word)
        {
            rest = rest[word.Length..];
        }

        return string.Join(' ', [.. words.Take(3), "DC", value, .. DcNumber().Replace(rest, "", 1).Trim() is { Length: > 0 } others ? [others] : Array.Empty<string>()]);
    }

    private static string? SourceValue(NetlistElement element) =>
        element.Definition.Parameters.FirstOrDefault(p => p.Kind == ParameterKind.SourceValue) is { } parameter ? element.Definition.ValueOf(parameter.Name, element.Properties) : null;

    /// <summary>In a list of points, <c>+1n</c> is a time after the point before it; ngspice takes it for 1n.</summary>
    private static SourceWaveform Absolute(SourceWaveform points)
    {
        var arguments = points.Arguments.ToBuilder();
        var last = "0";
        for (var i = 0; i < arguments.Count; i += 2)
        {
            if (IsRelative(arguments[i]))
            {
                var step = arguments[i].Trim()[1..];
                arguments[i] = EngineeringNotation.TryParse(last, out var from, out _) && !from.IsExpression && EngineeringNotation.TryParse(step, out var by, out _) && !by.IsExpression
                    ? (from.Number + by.Number).ToString("R", CultureInfo.InvariantCulture)
                    : $"{{{Inner(last)}+{Inner(step)}}}";
            }

            last = arguments[i];
        }

        return points with { Arguments = arguments.ToImmutable() };

        static string Inner(string value) =>
            value.StartsWith('{') ? $"({value.Trim('{', '}')})"
            : EngineeringNotation.TryParse(value, out var parsed, out _) ? parsed.ToSpiceString()
            : value;
    }

    private static bool IsRelative(string argument) => argument.TrimStart().StartsWith('+');

    private static bool IsZero(string value) => EngineeringNotation.TryParse(value, out var parsed, out _) && !parsed.IsExpression && parsed.Number == 0;

    private static NetlistElement With(NetlistElement element, string parameter, string? value)
    {
        var properties = element.Properties.Where(p => !p.Key.Equals(parameter, StringComparison.OrdinalIgnoreCase)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        if (value is not null)
        {
            properties[parameter] = value;
        }

        return element with { Properties = properties };
    }

    [GeneratedRegex(@"\ADC\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DcWord();

    // An expression in braces, or a word that is neither a waveform nor "AC".
    [GeneratedRegex(@"\A(\{[^{}]*\}|(?!(AC|PULSE|SINE?|EXP|SFFM|PWL|AM)\b)[^\s(){}]+(?!\S|\s*\())", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DcNumber();
}
