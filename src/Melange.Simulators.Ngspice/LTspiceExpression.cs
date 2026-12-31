using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Simulators.Ngspice;

/// <summary>A model has something that ngspice does not have, and Melange cannot write in another way. The message ends the sentence "its model uses ...".</summary>
internal sealed class UnsupportedModelException(string what) : Exception(what);

/// <summary>
/// Writes an expression of an LTspice model for ngspice. Functions that ngspice lacks, or that give other values there, are
/// written out; the formulas give the values LTspice 26.2.1 does.
/// </summary>
internal sealed partial class LTspiceExpression
{
    private static readonly HashSet<string> Same = new(StringComparer.OrdinalIgnoreCase)
    {
        "abs", "acos", "acosh", "asin", "asinh", "atan", "atanh", "ceil", "cos", "cosh", "ddt", "exp", "floor", "ln", "log", "log10",
        "max", "min", "pow", "pwr", "pwrs", "sgn", "sin", "sinh", "sqrt", "tan", "tanh",
    };

    private static readonly Dictionary<string, string> Renamed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["arccos"] = "acos", ["arccosh"] = "acosh", ["arcsin"] = "asin", ["arcsinh"] = "asinh", ["arctan"] = "atan", ["arctanh"] = "atanh",
    };

    private static readonly Dictionary<string, int> CurrentKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["i"] = 0, ["id"] = 0, ["ig"] = 1, ["is"] = 2, ["ic"] = 0, ["ib"] = 1, ["ie"] = 2,
    };

    /// <summary>LTspice's constants, which ngspice does not have in a parameter.</summary>
    private static readonly Dictionary<string, string> Constants = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pi"] = "3.141592653589793", ["e"] = "2.718281828459045", ["k"] = "1.380649e-23", ["q"] = "1.602176634e-19",
    };

    /// <summary>Names that mean something without being defined.</summary>
    private static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase) { "time", "temper", "hertz", "freq", "omega", "x" };

    /// <summary>Whether it stands in a subcircuit, whose parameters a part can set.</summary>
    public required bool IsInSubcircuit { get; init; }

    /// <summary>The names used that nothing defines: a part that uses the model has to give them, but not those with a value here.</summary>
    public SortedDictionary<string, string?> Undefined { get; private init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The names the model gives a meaning of its own: they hide what LTspice has under that name.</summary>
    public required IReadOnlySet<string> Own { get; init; }

    /// <summary>The name of a node in the ngspice netlist.</summary>
    public required Func<string, string> Node { get; init; }

    /// <summary>The source whose current is the one into a pin of a part.</summary>
    public required Func<string, int, string> Current { get; init; }

    /// <summary>For the body of a function, whose arguments are names of its own.</summary>
    public LTspiceExpression Within(IEnumerable<string> arguments) =>
        new() { Own = Own.Union(arguments).ToHashSet(StringComparer.OrdinalIgnoreCase), Node = Node, Current = Current, IsInSubcircuit = IsInSubcircuit, Undefined = Undefined };

    /// <summary>
    /// Adds a part for the change of an expression over time, and gives the expression of its result. ngspice has <c>ddt()</c>, but
    /// often finds no solution when it is multiplied by another voltage.
    /// </summary>
    public Func<string, string>? Derivative { get; init; }

    /// <summary>Called for random numbers around 0, which are written as 0.</summary>
    public Action? Random { get; init; }

    public string Translate(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length;)
        {
            if (Number().Match(text, i) is { Success: true } number)
            {
                result.Append(number.Value);
                i += number.Length;
            }
            else if (Name().Match(text, i) is { Success: true } name)
            {
                i += name.Length;
                var open = i;
                while (open < text.Length && text[open] == ' ')
                {
                    open++;
                }

                if (open < text.Length && text[open] == '(')
                {
                    var (arguments, end) = Arguments(text, open + 1);
                    result.Append(Call(name.Value, arguments));
                    i = end;
                }
                else
                {
                    result.Append(Word(name.Value));
                }
            }
            else
            {
                i += Symbol(text, i, result);
            }
        }

        return result.ToString().Trim();
    }

    /// <summary>Lines between points: <c>table(x, x1, y1, ...)</c>.</summary>
    public string Table(string x, IReadOnlyList<string> points) => NgspiceTables.Expand($"table({Translate(x)},{string.Join(',', points.Select(Translate))})");

    private string Word(string name)
    {
        if (Own.Contains(name) || BuiltIn.Contains(name))
        {
            return name;
        }

        if (name.Equals("temp", StringComparison.OrdinalIgnoreCase))
        {
            return "temper";
        }

        // A part can set k and q, which are common names, without the model saying so.
        if (Constants.TryGetValue(name, out var constant) && (!IsInSubcircuit || !name.Equals("k", StringComparison.OrdinalIgnoreCase) && !name.Equals("q", StringComparison.OrdinalIgnoreCase)))
        {
            return constant;
        }

        Undefined.TryAdd(name, constant);
        return name;
    }

    private static int Symbol(string text, int at, StringBuilder result)
    {
        var next = at + 1 < text.Length ? text[at + 1] : ' ';
        switch (text[at])
        {
            case '{':
                result.Append('(');
                return 1;
            case '}':
                result.Append(')');
                return 1;
            case '\'' or '"' or '\t':
                result.Append(' ');
                return 1;
            case '&' or '|':
                result.Append(text[at], 2);
                return next == text[at] ? 2 : 1;
            case '^':
                throw new UnsupportedModelException("the operator ^");
            default:
                result.Append(text[at]);
                return 1;
        }
    }

    private string Call(string name, List<string> arguments)
    {
        string Joined() => string.Join(',', arguments.Select(Translate));
        if (Own.Contains(name))
        {
            return $"{name}({Joined()})";
        }

        var lower = name.ToLowerInvariant();
        if (lower == "v")
        {
            return $"V({string.Join(',', arguments.Select(a => Node(a.Trim())))})";
        }

        if (CurrentKinds.TryGetValue(lower, out var pin) && arguments.Count == 1)
        {
            return $"I({Current(arguments[0].Trim(), pin)})";
        }

        if (lower == "ddt" && arguments.Count == 1 && Derivative is not null)
        {
            return Derivative(Translate(arguments[0]));
        }

        if (Same.Contains(name))
        {
            return $"{lower}({Joined()})";
        }

        if (Renamed.TryGetValue(name, out var other))
        {
            return $"{other}({Joined()})";
        }

        if (lower == "white" && arguments.Count == 1 && Random is not null)
        {
            Random();
            return "0";
        }

        var a = arguments.Select(x => $"({Translate(x)})").ToList();
        return (lower, a.Count) switch
        {
            ("table" or "tbl", >= 3) when a.Count % 2 == 1 => NgspiceTables.Expand($"table({string.Join(',', a)})"),
            ("if", 3) => $"({Condition(arguments[0], a[0])}?{a[1]}:{a[2]})",
            ("limit", 3) => $"min(max({a[0]},min({a[1]},{a[2]})),max({a[1]},{a[2]}))",
            ("uplim", 3) => $"(min({a[0]},{a[1]}-{a[2]})+{a[2]}*(1-exp(-max({a[0]}-{a[1]}+{a[2]},0)/{a[2]})))",
            ("dnlim", 3) => $"(max({a[0]},{a[1]}+{a[2]})-{a[2]}*(1-exp(-max({a[1]}+{a[2]}-{a[0]},0)/{a[2]})))",
            ("u", 1) => $"({a[0]}>0?1:0)",
            ("uramp", 1) => $"max({a[0]},0)",
            ("buf", 1) => $"({a[0]}>=0.5?1:0)",
            ("inv", 1) => $"({a[0]}>=0.5?0:1)",
            ("hypot", 2) => $"sqrt({a[0]}*{a[0]}+{a[1]}*{a[1]})",
            ("square", 1) => $"({a[0]}*{a[0]})",
            _ => throw new UnsupportedModelException($"the function {name}()"),
        };
    }

    /// <summary>A number counts as true from 0.5 on.</summary>
    private static string Condition(string argument, string translated) => argument.AsSpan().IndexOfAny("<>=!&|") >= 0 ? translated : $"({translated}>=0.5)";

    /// <summary>The arguments from after the opening parenthesis, and where the text goes on.</summary>
    private static (List<string> Arguments, int End) Arguments(string text, int start)
    {
        var arguments = new List<string>();
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(' or '{':
                    depth++;
                    break;
                case ',' when depth == 0:
                    arguments.Add(text[start..i]);
                    start = i + 1;
                    break;
                case ')' when depth == 0:
                    arguments.Add(text[start..i]);
                    return (arguments, i + 1);
                case ')' or '}':
                    depth--;
                    break;
            }
        }

        throw new UnsupportedModelException("an expression that is not complete");
    }

    [GeneratedRegex(@"\G(?<![\w.])(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?\w*", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex(@"\G[A-Za-z_]\w*", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
