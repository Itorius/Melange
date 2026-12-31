using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Schematic.Hierarchy;

/// <summary>A parameter of a block: the value its sheet gives it, which each block can override.</summary>
/// <param name="Name">The parameter's name.</param>
/// <param name="Default">The value as written on the sheet, in SPICE notation.</param>
public sealed record BlockParameter(string Name, string Default);

/// <summary>
/// The parameters of a sheet used as a block. They are the sheet's parameters that are a plain number, and the
/// <c>.param</c> directives on it that give one (<c>.param R=1k</c>). A parameter with an expression is worked out from the
/// others inside the block, so it is not something to set from outside and stays in the block as written.
/// </summary>
public static partial class BlockParameters
{
    /// <summary>The parameters of <paramref name="sheet"/>, in the order they are written; the first of two with one name counts.</summary>
    public static ImmutableArray<BlockParameter> Of(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        return [.. Texts(sheet).SelectMany(t => Split(t).Parameters).DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The names a <c>.param</c> on <paramref name="sheet"/> works out from an expression, which a block cannot set.</summary>
    public static ImmutableArray<string> Computed(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        return
        [
            .. Texts(sheet).SelectMany(t => LogicalLines(Split(t).Remaining))
                .Select(l => Param().Match(l)).Where(m => m.Success)
                .SelectMany(m => Assignments(m.Groups["list"].Value)).Select(a => a.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static IEnumerable<string> Texts(Sheet sheet) => sheet.Parameters.Select(p => p.ToSpice()).Concat(sheet.Directives.Select(d => d.Text));

    /// <summary>Takes the parameters out of a directive's text; the remaining text is what stays, empty when nothing does.</summary>
    public static (ImmutableArray<BlockParameter> Parameters, string Remaining) Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parameters = ImmutableArray.CreateBuilder<BlockParameter>();
        var kept = new List<string>();
        foreach (var line in LogicalLines(text))
        {
            if (Param().Match(line) is not { Success: true } match)
            {
                kept.Add(line);
                continue;
            }

            var computed = new List<string>();
            var found = 0;
            foreach (var (name, value) in Assignments(match.Groups["list"].Value))
            {
                found++;
                if (Number().IsMatch(value))
                {
                    parameters.Add(new BlockParameter(name, value));
                }
                else
                {
                    computed.Add($"{name}={value}");
                }
            }

            if (found == 0 || computed.Count == found)
            {
                kept.Add(line); // not understood, or nothing to take out: leave it exactly as written
            }
            else if (computed.Count > 0)
            {
                kept.Add(".param " + string.Join(' ', computed));
            }
        }

        return (parameters.ToImmutable(), string.Join('\n', kept));
    }

    /// <summary>Everything the <c>.param</c> lines of a directive define, except those inside a <c>.subckt</c>.</summary>
    internal static IEnumerable<(string Name, string Value)> In(string text)
    {
        var depth = 0;
        foreach (var line in LogicalLines(text))
        {
            var card = line.TrimStart();
            depth += card.StartsWith(".subckt", StringComparison.OrdinalIgnoreCase) ? 1 : card.StartsWith(".ends", StringComparison.OrdinalIgnoreCase) ? -1 : 0;
            if (depth == 0 && Param().Match(line.Split(';')[0]) is { Success: true } match)
            {
                foreach (var assignment in Assignments(match.Groups["list"].Value))
                {
                    yield return assignment;
                }
            }
        }
    }

    /// <summary>Lines with their <c>+</c> continuation lines attached.</summary>
    internal static List<string> LogicalLines(string text)
    {
        var lines = new List<string>();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (lines.Count > 0 && line.StartsWith('+'))
            {
                lines[^1] += "\n" + line;
            }
            else
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    /// <summary><c>a=1, b = {x + 1} c=2</c> as pairs. A value ends where the next <c>name =</c> starts outside braces.</summary>
    public static IReadOnlyList<(string Name, string Value)> Assignments(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.ReplaceLineEndings("\n").Replace("\n+", " ", StringComparison.Ordinal);
        return [.. Places(text).Select(a => (a.Name, text[a.Start..a.End]))];
    }

    /// <summary>
    /// Gives a parameter another value wherever a <c>.param</c> of a directive defines it, except inside a <c>.subckt</c>. The
    /// rest of the text stays. Null when the directive does not define it.
    /// </summary>
    public static string? WithValue(string text, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = LogicalLines(text);
        var depth = 0;
        var isFound = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var card = lines[i].TrimStart();
            depth += card.StartsWith(".subckt", StringComparison.OrdinalIgnoreCase) ? 1 : card.StartsWith(".ends", StringComparison.OrdinalIgnoreCase) ? -1 : 0;

            // Spaces for comments and continuations, so that places stay the same.
            var code = Comment().Replace(lines[i], m => new string(' ', m.Length)).Replace("\n+", "  ", StringComparison.Ordinal);
            if (depth != 0 || Param().Match(code) is not { Success: true } match)
            {
                continue;
            }

            var list = match.Groups["list"];
            foreach (var place in Places(list.Value).Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Reverse())
            {
                lines[i] = string.Concat(lines[i].AsSpan(0, list.Index + place.Start), value, lines[i].AsSpan(list.Index + place.End));
                isFound = true;
            }
        }

        return isFound ? string.Join('\n', lines) : null;
    }

    /// <summary>The names and where their values are, in a text without continuation lines.</summary>
    private static List<(string Name, int Start, int End)> Places(string text)
    {
        // Braces, parentheses and quotes may hold '=' (a comparison), so blank them out before looking for names.
        var plain = new StringBuilder(text);
        var depth = 0;
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            quoted ^= text[i] == '\'';
            depth += text[i] switch { '{' or '(' => 1, '}' or ')' => -1, _ => 0 };
            if (depth > 0 || quoted)
            {
                plain[i] = '.';
            }
        }

        var places = new List<(string, int, int)>();
        var names = AssignmentName().Matches(plain.ToString());
        for (var i = 0; i < names.Count; i++)
        {
            var start = names[i].Index + names[i].Length;
            var end = i + 1 < names.Count ? names[i + 1].Index : text.Length;
            start += text[start..end].Length - text[start..end].TrimStart().Length;
            places.Add((names[i].Groups["name"].Value, start, start + text[start..end].TrimEnd().TrimEnd(',').TrimEnd().Length));
        }

        return places;
    }

    [GeneratedRegex(@"^\s*\.params?\s+(?<list>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Param();

    [GeneratedRegex(@";[^\n]*", RegexOptions.CultureInvariant)]
    private static partial Regex Comment();

    [GeneratedRegex(@"(?<![\w.])(?<name>[A-Za-z_]\w*)\s*=(?!=)", RegexOptions.CultureInvariant)]
    private static partial Regex AssignmentName();

    [GeneratedRegex(@"^[+-]?(\d+\.?\d*|\.\d+)(e[+-]?\d+)?([a-zµ]+\d*[a-z]*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
