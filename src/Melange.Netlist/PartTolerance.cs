using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library;

namespace Melange.Netlist;

/// <summary>Finds how much the value of a resistor, capacitor or inductor may be off.</summary>
internal static partial class PartTolerance
{
    public const string ValueParameter = "value";
    public const string ToleranceParameter = "tol";

    /// <summary>
    /// The tolerance as a fraction: the part's own, else the profile's for its kind; null for a part that is exact. Parts
    /// from simulator libraries say it in their extra parameters (<c>tol=5</c>), as LTspice's own resistors do.
    /// </summary>
    public static double? Of(ComponentDefinition definition, IReadOnlyDictionary<string, string> properties, ObjectId id, string designator, ToleranceSettings settings, DiagnosticCollector diagnostics)
    {
        var usual = definition.SpicePrefix.ToUpperInvariant() switch
        {
            "R" => settings.Resistors,
            "C" => settings.Capacitors,
            "L" => settings.Inductors,
            _ => null,
        };
        if (definition.SpicePrefix.ToUpperInvariant() is not ("R" or "C" or "L") || definition.FindParameter(ValueParameter) is not { Kind: ParameterKind.Number } value)
        {
            return null;
        }

        // An equation (R=V(a)*2) has no value to be off.
        if (value.IsEquation(definition.ValueOf(ValueParameter, properties)))
        {
            return null;
        }

        var percent = usual;
        var own = TextOf(definition, properties, ToleranceParameter) ?? definition.Parameters
            .Where(p => p.Kind == ParameterKind.Text)
            .Select(p => InText().Match(TextOf(definition, properties, p.Name) ?? ""))
            .FirstOrDefault(m => m.Success)?.Groups[1].Value;
        if (own is not null)
        {
            if (!double.TryParse(own.TrimEnd('%', ' '), NumberStyles.Float, CultureInfo.InvariantCulture, out var given) || !ToleranceSettings.IsPercent(given))
            {
                diagnostics.Add(Diagnostic.Error(NetlistCodes.Tolerance, $"{designator}: '{own}' is not a tolerance; use a number of percent, at least 0 and below 100.").For(id));
                return null;
            }

            percent = given;
        }

        return percent is { } p and > 0 && ToleranceSettings.IsPercent(p) ? p / 100 : null;
    }

    /// <summary>The value as a number; null for an expression.</summary>
    public static double? NominalOf(NetlistElement element) =>
        ValueOf(element) is { } text && EngineeringNotation.TryParse(text, out var value, out _) && value.Expression is null ? value.Number : null;

    /// <summary>The value as entered, or the definition's.</summary>
    public static string? ValueOf(NetlistElement element) => TextOf(element.Definition, element.Properties, ValueParameter);

    private static string? TextOf(ComponentDefinition definition, IReadOnlyDictionary<string, string> properties, string name) =>
        definition.FindParameter(name) is not { } parameter ? null
        : properties.TryGetValue(parameter.Name, out var given) && !string.IsNullOrWhiteSpace(given) ? given.Trim()
        : parameter.Default;

    [GeneratedRegex(@"(?:^|\s)tol\s*=\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InText();
}
