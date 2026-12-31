using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Simulators.Ngspice;

/// <summary>A <c>.subckt</c> of an LTspice model, or what is outside of any, with its statements still as they are.</summary>
internal sealed partial class LTspiceScope(LTspiceScope? parent, string? header)
{
    public LTspiceScope? Parent { get; } = parent;

    /// <summary>The <c>.subckt</c> line; null outside of any.</summary>
    public string? Header { get; } = header;

    /// <summary>The statements in order; one that is a scope is a subcircuit inside this one.</summary>
    public List<object> Content { get; } = [];

    public List<LTspiceModel> Models { get; } = [];

    /// <summary>The functions and parameters it defines.</summary>
    public HashSet<string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

    public LTspiceModel? FindModel(string name) =>
        Models.Find(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? Parent?.FindModel(name);

    /// <summary>The model a part with this letter means: LTspice allows one of the same name for each kind of part.</summary>
    public LTspiceModel? FindModel(string name, char letter) =>
        Models.Find(m => m.Letter == letter && m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? Parent?.FindModel(name, letter) ?? FindModel(name);

    /// <summary>The name ngspice gets for a model, which has to be the only one of it.</summary>
    public string NameOf(LTspiceModel model) =>
        Models.Exists(m => m.Letter == model.Letter && m.Name.Equals(model.Name, StringComparison.OrdinalIgnoreCase)) ? FindModel(model.Name) is { } first && first.Letter != model.Letter ? $"{model.Name}_melange_{model.Letter}" : model.Name : Parent?.NameOf(model) ?? model.Name;

    /// <summary>Every name that has a meaning here.</summary>
    public HashSet<string> AllNames()
    {
        var names = Parent?.AllNames() ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        names.UnionWith(Names);
        return names;
    }

    /// <summary>Reads a model's text. Statements have their continuation lines joined, no comments, and no spaces around an equals sign.</summary>
    public static LTspiceScope Read(string text)
    {
        var root = new LTspiceScope(null, null);
        var scope = root;
        foreach (var statement in Statements(text))
        {
            if (Starts(statement, ".subckt"))
            {
                var inner = new LTspiceScope(scope, statement);
                inner.Names.UnionWith(Assigned().Matches(statement).Select(m => m.Groups[1].Value));
                scope.Content.Add(inner);
                scope = inner;
                continue;
            }

            if (Starts(statement, ".ends"))
            {
                scope = scope.Parent ?? throw new UnsupportedModelException("an .ends without a .subckt");
                continue;
            }

            if (Starts(statement, ".model") && LTspiceModel.Parse(statement) is { } model)
            {
                scope.Models.Add(model);
            }
            else if (Starts(statement, ".func") && Function().Match(statement) is { Success: true } function)
            {
                scope.Names.Add(function.Groups[1].Value);
            }
            else if (Starts(statement, ".param"))
            {
                scope.Names.UnionWith(Assigned().Matches(statement).Select(m => m.Groups[1].Value));
            }

            scope.Content.Add(statement);
        }

        return scope == root ? root : throw new UnsupportedModelException("a .subckt without its .ends");
    }

    public static bool Starts(string statement, string card) =>
        statement.StartsWith(card, StringComparison.OrdinalIgnoreCase) && (statement.Length == card.Length || !char.IsLetterOrDigit(statement[card.Length]));

    private static List<string> Statements(string text)
    {
        var statements = new List<StringBuilder>();
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var comment = raw.IndexOf(';', StringComparison.Ordinal);
            var line = (comment < 0 ? raw : raw[..comment]).Trim();
            if (line.Length == 0 || line[0] == '*')
            {
                continue;
            }

            if (line[0] == '+' && statements.Count > 0)
            {
                statements[^1].Append(' ').Append(Continuation().Replace(line, ""));
            }
            else
            {
                statements.Add(new StringBuilder(line));
            }
        }

        return [.. statements.Select(s => NoEqual().Replace(Equal().Replace(s.Replace('µ', 'u').Replace('μ', 'u').Replace('\t', ' ').ToString(), "="), "$1="))];
    }

    /// <summary>The words of a statement; what is in brackets or quotes, or follows a comma, stays together.</summary>
    public static List<string> Words(string text)
    {
        var words = new List<string>();
        var depth = 0;
        char? quote = null;
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';
            if ((quote is null && depth == 0 && char.IsWhiteSpace(c) && (i == 0 || text[i - 1] != ',')) || i == text.Length)
            {
                if (start >= 0)
                {
                    words.Add(text[start..i]);
                    start = -1;
                }

                continue;
            }

            start = start < 0 ? i : start;
            if (c is '"' or '\'')
            {
                quote = quote is null ? c : quote == c ? null : quote;
            }
            else if (quote is null)
            {
                depth += c is '(' or '{' ? 1 : c is ')' or '}' && depth > 0 ? -1 : 0;
            }
        }

        return words;
    }

    [GeneratedRegex(@"^\+(\s+\+(?=\s))*\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Continuation();

    /// <summary>LTspice reads <c>.param x table(...)</c> as if there were an equals sign.</summary>
    [GeneratedRegex(@"^(\.params?\s+[A-Za-z_]\w*)\s+(?=[A-Za-z_]\w*\()", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoEqual();

    // An equals sign that is not part of a comparison.
    [GeneratedRegex(@"\s*(?<![<>!=])=(?!=)\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Equal();

    [GeneratedRegex(@"(?<=[\s,])([A-Za-z_]\w*)=(?!=)", RegexOptions.CultureInvariant)]
    internal static partial Regex Assigned();

    [GeneratedRegex(@"^\.func\s+([A-Za-z_]\w*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Function();
}

/// <summary>A <c>.model</c> statement: <c>.model name [ako:other] type(parameter=value flag ...)</c>.</summary>
internal sealed partial record LTspiceModel(string Name, string? Like, string Type, IReadOnlyList<(string Name, string? Value)> Parameters)
{
    public static LTspiceModel? Parse(string statement)
    {
        if (Statement().Match(statement) is not { Success: true } match)
        {
            return null;
        }

        var text = match.Groups["parameters"].Value.Trim();
        if (text.StartsWith('('))
        {
            text = text.EndsWith(')') ? text[1..^1] : text[1..];
        }
        else if (text.EndsWith(')') && text.Count(c => c == ')') > text.Count(c => c == '('))
        {
            text = text[..^1];
        }

        // Commas separate parameters too, but not inside an expression.
        var depth = 0;
        var plain = string.Concat(text.Select(c =>
        {
            depth += c is '(' or '{' ? 1 : c is ')' or '}' ? -1 : 0;
            return c == ',' && depth == 0 ? ' ' : c;
        }));
        // The equals sign may be left out before a number.
        var words = new List<string>();
        foreach (var word in LTspiceScope.Words(plain))
        {
            if (words.Count > 0 && Bare().IsMatch(words[^1]) && Number().IsMatch(word))
            {
                words[^1] += "=" + word;
            }
            else
            {
                words.Add(word);
            }
        }

        return new LTspiceModel(match.Groups["name"].Value, match.Groups["like"] is { Success: true } like ? like.Value : null, match.Groups["type"].Value.ToUpperInvariant(),
            [.. words.Select(w => w.IndexOf('=', StringComparison.Ordinal) is > 0 and var equals ? (w[..equals].ToLowerInvariant(), (string?)w[(equals + 1)..]) : (w.ToLowerInvariant(), null))]);
    }

    /// <summary>What the parts that use it start with.</summary>
    public char Letter => Type switch
    {
        "NPN" or "PNP" => 'Q',
        "VDMOS" or "NMOS" or "PMOS" => 'M',
        "NJF" or "PJF" => 'J',
        "VSWITCH" => 'S',
        _ => Type[0],
    };

    /// <summary>The value of a parameter; the last one counts.</summary>
    public string? this[string parameter] => Parameters.LastOrDefault(p => p.Name == parameter).Value;

    public bool Has(string parameter) => Parameters.Any(p => p.Name == parameter);

    [GeneratedRegex(@"^\.model\s+(?<name>[^\s(]+)\s+(ako:(?<like>\S+)\s+)?(?<type>[A-Za-z]\w*)(?<parameters>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Statement();

    [GeneratedRegex(@"^[a-z_]\w*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Bare();

    [GeneratedRegex(@"^[+-]?\.?\d\S*$", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
