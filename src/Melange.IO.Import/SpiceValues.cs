using System.Text.RegularExpressions;
using Melange.Library;

namespace Melange.IO.Import;

/// <summary>Turns values typed for LTspice into Melange's fields and notation.</summary>
internal static partial class SpiceValues
{
    /// <summary>
    /// The part of an LTspice <c>Value</c> that is the value itself, and the rest of the line: LTspice prints both
    /// one after the other, so <c>10u Rser=5m</c> or <c>SINE(0 1 1k) AC 1</c> may be typed in one field. A source without a
    /// DC value (<c>AC 1</c>) gets 0, which is what LTspice uses. Megas are rewritten: SPICE reads <c>1M</c> as a milli.
    /// </summary>
    public static (string Value, string Tail) Split(ParameterKind kind, string text)
    {
        text = text.Trim();
        if (kind == ParameterKind.Text || Waveform().IsMatch(text))
        {
            return (text, "");
        }

        if (kind == ParameterKind.SourceValue)
        {
            text = LeadingDc().Replace(text, "");
            if (AcFirst().IsMatch(text))
            {
                return ("0", text);
            }
        }

        var end = EndOfValue(text);
        return (Milli(text[..end]), text[end..].Trim());
    }

    /// <summary>
    /// SPICE's <c>1M</c> (a milli) as <c>1m</c>, for every number of the text outside braces; <c>Meg</c> and <c>mil</c> stay.
    /// </summary>
    private static string Milli(string text) =>
        text.Contains('{', StringComparison.Ordinal)
            ? Braces().Replace(text, m => m.Value[0] == '{' ? m.Value : MilliPattern().Replace(m.Value, "$1m"))
            : MilliPattern().Replace(text, "$1m");

    /// <summary>The length of the first word, where a brace expression or a function with its arguments is one word.</summary>
    private static int EndOfValue(string text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            depth += text[i] switch { '{' or '(' => 1, '}' or ')' => -1, _ => 0 };
            if (depth > 0)
            {
                continue;
            }

            // "SINE (0 1 1k)" is one value; the arguments belong to the word before the space.
            if (char.IsWhiteSpace(text[i]) && !(char.IsAsciiLetter(text[0]) && text.AsSpan(i).TrimStart().StartsWith("(")))
            {
                return i;
            }
        }

        return text.Length;
    }

    [GeneratedRegex(@"^(PWL\s+(file\s*=|repeat\b)|wavefile\s*=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Waveform();

    [GeneratedRegex(@"^DC\s+(?=\S)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingDc();

    [GeneratedRegex(@"^AC\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AcFirst();

    [GeneratedRegex(@"\{[^}]*\}|[^{]+|\{")]
    private static partial Regex Braces();

    [GeneratedRegex(@"(?<![\w.])([+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)M(?![eE][gG]|[iI][lL])", RegexOptions.CultureInvariant)]
    private static partial Regex MilliPattern();
}
