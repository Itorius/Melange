using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Melange.Library.CodeBlocks;

/// <summary>
/// Works out constant expressions of Verilog, such as the <c>$clog2(DEPTH) - 1</c> of a width: numbers, parameters, the operators and <c>$clog2</c>.
/// What it does not know, such as the functions of a module, gives null.
/// </summary>
/// <param name="find">The value of a name; null when it has none.</param>
internal sealed partial class VerilogConstants(Func<string, VerilogConstants.Value?> find)
{
    /// <summary>More would be nested too deeply.</summary>
    private const int MaxTokens = 500;

    // The operators between two values, those that bind less first.
    private static readonly ImmutableArray<string[]> Operators = [["||"], ["&&"], ["|"], ["^"], ["&"], ["==", "!=", "===", "!=="], ["<", "<=", ">", ">="], ["<<", ">>", "<<<", ">>>"], ["+", "-"], ["*", "/", "%"], ["**"]];

    /// <param name="Number">The number.</param>
    /// <param name="IsReal">Whether it can have a fraction, which changes what a division gives.</param>
    public readonly record struct Value(double Number, bool IsReal = false)
    {
        public bool IsTrue => Number != 0;
    }

    public Value? Of(string expression)
    {
        if (Tokens(expression) is not { Count: <= MaxTokens } tokens)
        {
            return null;
        }

        var at = 0;
        var value = Choice(tokens, ref at);
        return at == tokens.Count && value is { } known && double.IsFinite(known.Number) ? value : null;
    }

    private static List<string>? Tokens(string text)
    {
        var tokens = new List<string>();
        var at = 0;
        foreach (Match match in Token().Matches(text))
        {
            if (!string.IsNullOrWhiteSpace(text[at..match.Index]))
            {
                return null;
            }

            tokens.Add(match.Value);
            at = match.Index + match.Length;
        }

        return string.IsNullOrWhiteSpace(text[at..]) ? tokens : null;
    }

    private Value? Choice(List<string> tokens, ref int at)
    {
        var condition = Binary(tokens, ref at, 0);
        if (!Take(tokens, ref at, "?"))
        {
            return condition;
        }

        var yes = Choice(tokens, ref at);
        if (!Take(tokens, ref at, ":"))
        {
            at = int.MaxValue;
            return null;
        }

        var no = Choice(tokens, ref at);
        return condition is not { } known ? null : known.IsTrue ? yes : no;
    }

    private Value? Binary(List<string> tokens, ref int at, int level)
    {
        if (level == Operators.Length)
        {
            return Unary(tokens, ref at);
        }

        var left = Binary(tokens, ref at, level + 1);
        while (at < tokens.Count && Operators[level].Contains(tokens[at]))
        {
            var (by, right) = (tokens[at++], Binary(tokens, ref at, level + 1));
            left = left is { } a && right is { } b ? Calculate(a, by, b) : null;
        }

        return left;
    }

    private Value? Unary(List<string> tokens, ref int at)
    {
        if (at >= tokens.Count)
        {
            at = int.MaxValue;
            return null;
        }

        var token = tokens[at++];
        switch (token)
        {
            case "+":
                return Unary(tokens, ref at);
            case "-":
                return Unary(tokens, ref at) is { } negated ? negated with { Number = -negated.Number } : null;
            case "!":
                return Unary(tokens, ref at) is { } turned ? Of(!turned.IsTrue) : null;
            case "~":
                return Unary(tokens, ref at) is { IsReal: false } bits ? new(~(long)bits.Number) : null;
            case "(":
                return Take(Choice(tokens, ref at), tokens, ref at);
            case "$clog2" when Take(tokens, ref at, "("):
                return Take(Choice(tokens, ref at), tokens, ref at) is { Number: >= 0 and < long.MaxValue } of ? new(of.Number <= 1 ? 0 : 64 - long.LeadingZeroCount((long)of.Number - 1)) : null;
        }

        return char.IsAsciiDigit(token[0]) || token[0] == '\'' ? Number(token) : char.IsAsciiLetter(token[0]) || token[0] == '_' ? find(token) : null;
    }

    private static Value? Take(Value? value, List<string> tokens, ref int at)
    {
        if (Take(tokens, ref at, ")"))
        {
            return value;
        }

        at = int.MaxValue;
        return null;
    }

    private static bool Take(List<string> tokens, ref int at, string token)
    {
        if (at < tokens.Count && tokens[at] == token)
        {
            at++;
            return true;
        }

        return false;
    }

    private static Value Of(bool value) => new(value ? 1 : 0);

    private static Value? Calculate(Value a, string by, Value b)
    {
        var (x, y, isReal) = (a.Number, b.Number, a.IsReal || b.IsReal);
        switch (by)
        {
            case "||": return Of(a.IsTrue || b.IsTrue);
            case "&&": return Of(a.IsTrue && b.IsTrue);
            case "==" or "===": return Of(x == y);
            case "!=" or "!==": return Of(x != y);
            case "<": return Of(x < y);
            case "<=": return Of(x <= y);
            case ">": return Of(x > y);
            case ">=": return Of(x >= y);
            case "+": return new(x + y, isReal);
            case "-": return new(x - y, isReal);
            case "*": return new(x * y, isReal);
            case "/": return y == 0 ? null : new(isReal ? x / y : Math.Truncate(x / y), isReal);
            case "**": return new(isReal ? Math.Pow(x, y) : Math.Truncate(Math.Pow(x, y)), isReal);
        }

        if (isReal || Math.Abs(x) > long.MaxValue / 2 || Math.Abs(y) > long.MaxValue / 2)
        {
            return null;
        }

        var (m, n) = ((long)x, (long)y);
        return by switch
        {
            "%" when n != 0 => new(m % n),
            "|" => new(m | n),
            "^" => new(m ^ n),
            "&" => new(m & n),
            "<<" or "<<<" when n is >= 0 and < 1000 => new(x * Math.Pow(2, n)),
            ">>" or ">>>" when n is >= 0 and < 64 => new(m >> (int)n),
            _ => null,
        };
    }

    /// <summary><c>12</c>, <c>1.5e-3</c>, <c>8'hFF</c> or <c>'d5</c>; null for one with unknown bits.</summary>
    private static Value? Number(string token)
    {
        var text = token.Replace("_", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (text.IndexOf('\'', StringComparison.Ordinal) is >= 0 and var quote)
        {
            var digits = text[(quote + 1)..].ToLowerInvariant().TrimStart('s');
            if (digits is "0" or "1")
            {
                return null; // '1 fills a width that is not known here.
            }

            var radix = digits[0] switch { 'b' => 2, 'o' => 8, 'h' => 16, _ => 10 };
            double value = 0;
            foreach (var digit in digits[1..])
            {
                var number = char.IsAsciiHexDigit(digit) ? Convert.ToInt32(digit.ToString(), 16) : int.MaxValue;
                if (number >= radix)
                {
                    return null;
                }

                value = value * radix + number;
            }

            return new(value);
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) ? new(plain, text.AsSpan().IndexOfAny(".eE") >= 0) : null;
    }

    [GeneratedRegex(@"(?:\d[\d_]*\s*)?'[sS]?[bodhBODH]\s*[0-9a-fA-FxXzZ?_]+|'[01]|\d[\d_]*(?:\.\d[\d_]*)?(?:[eE][+-]?\d+)?|\$?[A-Za-z_]\w*(?:::\w+)?|===|!==|<<<|>>>|\*\*|\|\||&&|==|!=|<=|>=|<<|>>|[-+*/%<>!~&|^?:()]", RegexOptions.CultureInvariant)]
    private static partial Regex Token();
}
