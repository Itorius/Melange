using System.Text.RegularExpressions;

namespace Melange.Core.Units;

/// <summary>
/// Works out expressions of parameters, such as <c>{Rload*2}</c>, for what is shown before a run. It knows what all
/// simulators read the same way and gives null for the rest, which only the simulation knows. Numbers follow SPICE's
/// rules (<c>1M</c> is a thousandth), because expressions go to the simulator as they are written.
/// </summary>
public static partial class ScalarExpression
{
    private const int MaxDepth = 100;

    private static readonly Dictionary<string, Func<double, double>> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["abs"] = Math.Abs,
        ["sqrt"] = Math.Sqrt,
        ["exp"] = Math.Exp,
        ["ln"] = Math.Log,
        ["log10"] = Math.Log10,
        ["sin"] = Math.Sin,
        ["cos"] = Math.Cos,
        ["tan"] = Math.Tan,
        ["atan"] = Math.Atan,
    };

    /// <summary>The functions it knows.</summary>
    public static IReadOnlyList<string> FunctionNames { get; } = [.. Functions.Keys, "min", "max"];

    /// <param name="text">The expression, with or without its braces.</param>
    /// <param name="valueOf">The value of a parameter; null when it has none.</param>
    public static double? Evaluate(string? text, Func<string, double?> valueOf)
    {
        ArgumentNullException.ThrowIfNull(valueOf);
        var tokens = Tokens(text ?? "");
        if (tokens is null)
        {
            return null;
        }

        var reader = new Reader(tokens, valueOf);
        return reader.Sum() is { } value && reader.IsAtEnd && double.IsFinite(value) ? value : null;
    }

    private static List<string>? Tokens(string text)
    {
        var tokens = new List<string>();
        for (var at = 0; at < text.Length;)
        {
            var match = Token().Match(text, at);
            if (!match.Success)
            {
                return string.IsNullOrWhiteSpace(text[at..]) ? tokens : null;
            }

            tokens.Add(match.Groups["token"].Value);
            at = match.Index + match.Length;
        }

        return tokens;
    }

    /// <summary>Reads a sum, a product, a power and so on; each gives null when something in it is not known.</summary>
    private sealed class Reader(List<string> tokens, Func<string, double?> valueOf)
    {
        private int _at;
        private int _depth;

        public bool IsAtEnd => _at == tokens.Count;

        private string Next => IsAtEnd ? "" : tokens[_at];

        private bool Take(string token)
        {
            if (Next != token)
            {
                return false;
            }

            _at++;
            return true;
        }

        public double? Sum()
        {
            var value = Product();
            while (value is not null && Next is "+" or "-")
            {
                value = Take("+") ? value + Product() : Take("-") ? value - Product() : null;
            }

            return value;
        }

        private double? Product()
        {
            var value = Signed();
            while (value is not null && Next is "*" or "/")
            {
                value = Take("*") ? value * Signed() : Take("/") ? value / Signed() : null;
            }

            return value;
        }

        private double? Signed()
        {
            if (++_depth > MaxDepth)
            {
                return null;
            }

            var value = Take("-") ? -Signed() : Take("+") ? Signed() : Power();
            _depth--;
            return value;
        }

        private double? Power()
        {
            var value = Operand();
            return value is { } number && Take("**") ? Signed() is { } exponent ? Math.Pow(number, exponent) : null : value;
        }

        private double? Operand()
        {
            if (IsAtEnd)
            {
                return null;
            }

            if (Next is "(" or "{")
            {
                var close = tokens[_at++] == "(" ? ")" : "}";
                var inner = Sum();
                return Take(close) ? inner : null;
            }

            var token = tokens[_at++];
            if (char.IsAsciiDigit(token[0]) || token[0] == '.')
            {
                return EngineeringNotation.TryParseNumber(token, ScaleRules.Spice, out var number, out _) ? number : null;
            }

            if (!(char.IsLetter(token[0]) || token[0] == '_'))
            {
                return null;
            }

            if (!Take("("))
            {
                return valueOf(token) ?? (token.Equals("pi", StringComparison.OrdinalIgnoreCase) ? Math.PI : null);
            }

            if (Sum() is not { } first)
            {
                return null;
            }

            double? result;
            if (Functions.TryGetValue(token, out var function))
            {
                result = function(first);
            }
            else if (token.ToUpperInvariant() is "MIN" or "MAX" && Take(","))
            {
                result = Sum() is { } second ? token.Equals("min", StringComparison.OrdinalIgnoreCase) ? Math.Min(first, second) : Math.Max(first, second) : null;
            }
            else
            {
                return null;
            }

            return Take(")") ? result : null;
        }
    }

    [GeneratedRegex(@"\G\s*(?<token>(\d+\.?\d*|\.\d+)(e[+-]?\d+)?[\wµμ]*|[A-Za-z_]\w*|\*\*|[-+*/(){},])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Token();
}
