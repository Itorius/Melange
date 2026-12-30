using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// LTspice's <c>table(x, x1, y1, x2, y2, ...)</c> in a <c>.param</c>, which ngspice does not have there: the same straight lines
/// between points, and constant outside them, as a sum of ramps.
/// </summary>
internal static partial class NgspiceTables
{
    /// <summary>The text with its tables written out; those that are not complete stay as they are.</summary>
    public static string Expand(string text)
    {
        var result = new StringBuilder();
        var at = 0;
        while (Table().Match(text, at) is { Success: true } match)
        {
            result.Append(text, at, match.Index - at);
            var start = match.Index + match.Length;
            if (Arguments(text, start) is not ({ Count: >= 3 } arguments, var end) || arguments.Count % 2 == 0)
            {
                result.Append(match.Value);
                at = start;
                continue;
            }

            var parts = arguments.Select(a => $"({Expand(a.Trim())})").ToList();
            result.Append('(').Append(parts[2]);
            for (var i = 3; i < parts.Count; i += 2)
            {
                var (x0, y0, x1, y1) = (parts[i - 2], parts[i - 1], parts[i], parts[i + 1]);
                result.Append($"+({y1}-{y0})*min(max(({parts[0]}-{x0})/({x1}-{x0}),0),1)");
            }

            result.Append(')');
            at = end;
        }

        return result.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>The arguments from after the opening parenthesis, and where the text goes on; null when it is not closed.</summary>
    private static (List<string> Arguments, int End)? Arguments(string text, int start)
    {
        var arguments = new List<string>();
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(':
                    depth++;
                    break;
                case ',' when depth == 0:
                    arguments.Add(text[start..i]);
                    start = i + 1;
                    break;
                case ')' when depth-- == 0:
                    arguments.Add(text[start..i]);
                    return (arguments, i + 1);
            }
        }

        return null;
    }

    [GeneratedRegex(@"(?<![\w.])table\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Table();
}
