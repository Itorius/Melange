using System.Text.RegularExpressions;

namespace Melange.Netlist;

/// <summary>Changes the netlist line of an independent source.</summary>
public static partial class SourceLine
{
    /// <summary>The line of a source with another DC value; its waveform, for a transient, and its AC value stay.</summary>
    public static string WithDcValue(string line, string value)
    {
        ArgumentNullException.ThrowIfNull(line);
        var words = line.Split(' ', 4);
        var rest = words.Length < 4 ? "" : words[3].Trim();
        if (DcWord().Match(rest) is { Success: true } word)
        {
            rest = rest[word.Length..];
        }

        return string.Join(' ', [.. words.Take(3), "DC", value, .. DcNumber().Replace(rest, "", 1).Trim() is { Length: > 0 } others ? [others] : Array.Empty<string>()]);
    }

    [GeneratedRegex(@"\ADC\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DcWord();

    // An expression in braces, or a word that is neither a waveform nor "AC".
    [GeneratedRegex(@"\A(\{[^{}]*\}|(?!(AC|PULSE|SINE?|EXP|SFFM|PWL|AM)\b)[^\s(){}]+(?!\S|\s*\())", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DcNumber();
}
