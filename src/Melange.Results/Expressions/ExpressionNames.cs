using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Results.Expressions;

/// <summary>
/// Names for expressions: <c>gain = V(out)/V(in)</c> defines <c>gain</c>, which other expressions can use. The parser finds
/// a name like any other vector; this is about the text around it.
/// </summary>
public static partial class ExpressionNames
{
    /// <summary>Names an expression reads as something else: constants and the x axis.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "pi", "e", "i", "j", "time", "freq", "frequency", "w", "omega" };

    /// <summary>A text as the name it defines, if any, and the expression.</summary>
    public static (string? Name, string Formula) Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Definition().Match(text) is { Success: true } match
            ? (match.Groups["name"].Value, match.Groups["formula"].Value.Trim())
            : (null, text.Trim());
    }

    /// <summary>The text that <see cref="Split"/> takes apart.</summary>
    public static string Join(string? name, string formula) => name is null ? formula : $"{name} = {formula}";

    /// <summary>Why a name cannot be given; null when it can.</summary>
    public static string? ProblemWith(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return !Valid().IsMatch(name) ? $"{name} cannot be a name. Use letters, digits and _, starting with a letter."
            : Reserved.Contains(name) ? $"{name} already means something in an expression. Choose another name."
            : TraceExpression.Functions.Contains(name, StringComparer.OrdinalIgnoreCase) ? $"{name} is a function. Choose another name."
            : null;
    }

    /// <summary>The names an expression uses by themselves, not those of nets and parts in parentheses.</summary>
    public static IReadOnlySet<string> UsedBy(string formula)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (start, length) in BareNames(formula))
        {
            names.Add(formula.Substring(start, length));
        }

        return names;
    }

    /// <summary>The expression with a name it uses replaced by another.</summary>
    public static string Rename(string formula, string name, string newName)
    {
        ArgumentNullException.ThrowIfNull(name);
        var result = new StringBuilder();
        var at = 0;
        foreach (var (start, length) in BareNames(formula).Where(n => formula.AsSpan(n.Start, n.Length).Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            result.Append(formula, at, start - at).Append(newName);
            at = start + length;
        }

        return result.Append(formula, at, formula.Length - at).ToString();
    }

    private static List<(int Start, int Length)> BareNames(string formula)
    {
        ArgumentNullException.ThrowIfNull(formula);
        var names = new List<(int, int)>();
        var at = 0;
        while (at < formula.Length)
        {
            if (formula[at] == '"')
            {
                var end = formula.IndexOf('"', at + 1);
                at = end < 0 ? formula.Length : end + 1;
                continue;
            }

            if (!IsName(formula[at]))
            {
                at++;
                continue;
            }

            var start = at;
            while (at < formula.Length && IsName(formula[at]))
            {
                at++;
            }

            var next = at;
            while (next < formula.Length && char.IsWhiteSpace(formula[next]))
            {
                next++;
            }

            var word = formula[start..at];
            if (next < formula.Length && formula[next] == '(')
            {
                if (!TraceExpression.Functions.Contains(word, StringComparer.OrdinalIgnoreCase))
                {
                    // V(...) holds the name of a net, whatever it looks like.
                    var depth = 0;
                    for (at = next; at < formula.Length; at++)
                    {
                        depth += formula[at] switch { '(' => 1, ')' => -1, _ => 0 };
                        if (depth == 0)
                        {
                            at++;
                            break;
                        }
                    }
                }
            }
            else if (!char.IsAsciiDigit(word[0]) && word[0] != '.')
            {
                names.Add((start, at - start));
            }
        }

        return names;

        static bool IsName(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '#' or '$';
    }

    [GeneratedRegex(@"^\s*(?<name>[^\s=()""]+)\s*=(?!=)(?<formula>.*)$", RegexOptions.Singleline)]
    private static partial Regex Definition();

    [GeneratedRegex(@"^[A-Za-z_]\w*$")]
    private static partial Regex Valid();
}
