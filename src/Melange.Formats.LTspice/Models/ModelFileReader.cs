using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Formats.LTspice.Models;

/// <summary>
/// One <c>.model</c> statement: its name, type (<c>D</c>, <c>NPN</c>, <c>PNP</c>, <c>NMOS</c>,
/// <c>VDMOS</c>, ...), parameter text and the manufacturer from its <c>mfg</c> parameter.
/// </summary>
public sealed partial record ModelEntry(string Name, string Type, string Parameters, string? Manufacturer, string File)
{
    /// <summary>
    /// The device polarity for the model picker: <c>NPN</c>/<c>PNP</c> for bipolar,
    /// <c>NMOS</c>/<c>PMOS</c> for MOSFETs (VDMOS is P-channel with the <c>pchan</c> flag),
    /// <c>NJF</c>/<c>PJF</c> for JFETs, otherwise the type itself, in upper case.
    /// </summary>
    public string DeviceType =>
        Type.ToUpperInvariant() switch
        {
            "VDMOS" => PchanPattern().IsMatch(Parameters) ? "PMOS" : "NMOS",
            var type => type,
        };

    [GeneratedRegex(@"(^|[\s(,])pchan\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PchanPattern();
}

/// <summary>
/// Reads the <c>.model</c> statements of a SPICE model file, such as LTspice's standard component
/// databases in <c>lib/cmp</c> (<c>standard.dio</c>, <c>standard.bjt</c>, <c>standard.mos</c>,
/// <c>standard.jft</c>). Continuation lines (<c>+</c>) are joined; comments (<c>*</c> lines and
/// text after <c>;</c>) are ignored; everything that is not a <c>.model</c> is skipped.
/// </summary>
public static partial class ModelFileReader
{
    public static IReadOnlyList<ModelEntry> Read(string text, string file)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(file);

        var models = new List<ModelEntry>();
        foreach (var statement in Statements(text))
        {
            if (Parse(statement, file) is { } model)
            {
                models.Add(model);
            }
        }

        return models;
    }

    /// <summary>A <c>.model</c> statement on one line; null when it is something else.</summary>
    internal static ModelEntry? Parse(string statement, string file)
    {
        var match = ModelPattern().Match(statement);
        if (!match.Success)
        {
            return null;
        }

        var parameters = match.Groups["params"].Value.Trim();
        if (parameters.StartsWith('(') && parameters.EndsWith(')'))
        {
            parameters = parameters[1..^1].Trim();
        }

        var mfg = MfgPattern().Match(parameters);
        return new ModelEntry(match.Groups["name"].Value, match.Groups["type"].Value, parameters, mfg.Success ? mfg.Groups["mfg"].Value : null, file);
    }

    private static IEnumerable<string> Statements(string text)
    {
        var current = new StringBuilder();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var comment = line.IndexOf(';', StringComparison.Ordinal);
            if (comment >= 0)
            {
                line = line[..comment];
            }

            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('*'))
            {
                continue;
            }

            if (trimmed.StartsWith('+'))
            {
                current.Append(' ').Append(trimmed[1..].Trim());
                continue;
            }

            if (current.Length > 0)
            {
                yield return current.ToString();
                current.Clear();
            }

            current.Append(trimmed);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    // ".model NAME TYPE(params)" or ".model NAME TYPE params"; LTspice also allows "ako:OTHER" before the type.
    [GeneratedRegex(@"^\.model\s+(?<name>[^\s(]+)\s+(ako:\S+\s+)?(?<type>[A-Za-z]\w*)(?<params>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex ModelPattern();

    [GeneratedRegex(@"\bmfg\s*=\s*(?:""(?<mfg>[^""]*)""|(?<mfg>[^\s)]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MfgPattern();
}
