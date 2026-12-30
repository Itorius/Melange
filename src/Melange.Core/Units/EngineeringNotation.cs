using System.Globalization;
using System.Numerics;
using Melange.Core.Diagnostics;

namespace Melange.Core.Units;

/// <summary>
/// Parses and formats SPICE-style numbers: <c>1k</c>, <c>4k7</c>, <c>4.7u</c>, <c>1meg</c>,
/// <c>1M</c>, <c>2.2e-6</c>, <c>10uF</c>.
/// </summary>
/// <remarks>
/// <para>
/// Scale factors: T, G, Meg, M, K, mil, m, u (also µ), n, p, f. In Melange's own notation
/// (<see cref="ScaleRules.Melange"/>, the default) <c>M</c> and <c>Meg</c> are mega and <c>m</c> is
/// milli, as people expect; all other scale factors ignore case. SPICE simulators ignore case
/// entirely, so <c>1M</c> is 0.001 there: values read from simulator files use
/// <see cref="ScaleRules.Spice"/>, and <see cref="FormatSpice"/> always writes <c>meg</c>.
/// </para>
/// <para>
/// A scale factor may stand in for the decimal point (<c>4k7</c> is 4.7k, <c>1meg5</c> is
/// 1.5meg). Letters after the number and scale factor are ignored, so <c>10V</c> is 10 and
/// <c>4Farads</c> is 4 femto. ngspice additionally reads <c>a</c> as atto, which this parser does not.
/// </para>
/// <para>
/// Parsing never throws. It converts the decimal text in one step, so a value is read exactly
/// as <see cref="double.Parse(string)"/> would read the same number written out in full.
/// </para>
/// </remarks>
public static class EngineeringNotation
{
    public const string EmptyCode = "value.empty";
    public const string InvalidCharacterCode = "value.invalid-character";
    public const string MissingNumberCode = "value.missing-number";
    public const string UnbalancedBraceCode = "value.unbalanced-brace";
    public const string EmptyExpressionCode = "value.empty-expression";
    public const string OutOfRangeCode = "value.out-of-range";
    public const string MisencodedMicroCode = "value.misencoded-micro";

    private const int MinSpiceExponent = -15;
    private const int MaxSpiceExponent = 12;

    // Longest first, so "meg" and "mil" win over "m".
    private static readonly (string Text, int Exponent)[] Scales =
    [
        ("meg", 6), ("mil", 0), ("t", 12), ("g", 9), ("k", 3), ("m", -3),
        ("u", -6), ("µ", -6), ("μ", -6), ("n", -9), ("p", -12), ("f", -15),
    ];

    // 1 mil = 25.4e-6 m = 254 x 10^-7 m.
    private const int MilDigits = 254;
    private const int MilExponent = -7;

    /// <summary>
    /// Parses a value. On success <paramref name="diagnostic"/> is null or a warning (for example
    /// about a mis-encoded micro sign); on failure it is an error whose location points at the problem.
    /// </summary>
    public static bool TryParse(string? text, out SpiceValue value, out Diagnostic? diagnostic) =>
        TryParse(text, ScaleRules.Melange, out value, out diagnostic);

    /// <inheritdoc cref="TryParse(string?, out SpiceValue, out Diagnostic?)"/>
    /// <param name="text">The value text.</param>
    /// <param name="rules">How to read <c>M</c>: mega in Melange's notation, milli in SPICE files.</param>
    /// <param name="value">The parsed value.</param>
    /// <param name="diagnostic">An error on failure, or null or a warning on success.</param>
    public static bool TryParse(string? text, ScaleRules rules, out SpiceValue value, out Diagnostic? diagnostic)
    {
        value = default;
        diagnostic = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            diagnostic = Diagnostic.Error(EmptyCode, "A value is required.").At(SourceLocation.InLine(0, 0));
            return false;
        }

        var start = 0;
        while (char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        var end = text.Length;
        while (char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return text[start] == '{'
            ? TryParseExpression(text, start, end, out value, out diagnostic)
            : TryParseNumber(text, start, end, rules, out value, out diagnostic);
    }

    /// <summary>Parses a number; brace expressions are rejected because they cannot be evaluated here.</summary>
    public static bool TryParseNumber(string? text, out double number, out Diagnostic? diagnostic) =>
        TryParseNumber(text, ScaleRules.Melange, out number, out diagnostic);

    /// <inheritdoc cref="TryParseNumber(string?, out double, out Diagnostic?)"/>
    /// <param name="text">The value text.</param>
    /// <param name="rules">How to read <c>M</c>: mega in Melange's notation, milli in SPICE files.</param>
    /// <param name="number">The parsed number.</param>
    /// <param name="diagnostic">An error on failure, or null or a warning on success.</param>
    public static bool TryParseNumber(string? text, ScaleRules rules, out double number, out Diagnostic? diagnostic)
    {
        number = double.NaN;
        if (!TryParse(text, rules, out var value, out diagnostic))
        {
            return false;
        }

        if (value.IsExpression)
        {
            diagnostic = Diagnostic.Error(InvalidCharacterCode, "Expected a number, not an expression.")
                .At(SourceLocation.InLine(text!.IndexOf('{', StringComparison.Ordinal), value.Expression!.Length));
            return false;
        }

        number = value.Number;
        return true;
    }

    private static bool TryParseExpression(string text, int start, int end, out SpiceValue value, out Diagnostic? diagnostic)
    {
        value = default;
        diagnostic = null;

        var depth = 0;
        for (var i = start; i < end; i++)
        {
            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}' && --depth == 0 && i != end - 1)
            {
                diagnostic = Diagnostic.Error(InvalidCharacterCode, "Unexpected text after the closing brace.")
                    .At(SourceLocation.InLine(i + 1, end - i - 1));
                return false;
            }
            else if (depth < 0)
            {
                break;
            }
        }

        if (depth != 0)
        {
            diagnostic = Diagnostic.Error(UnbalancedBraceCode, "The braces in this expression do not match.")
                .At(SourceLocation.InLine(start, end - start));
            return false;
        }

        var expression = text[start..end];
        if (string.IsNullOrWhiteSpace(expression[1..^1]))
        {
            diagnostic = Diagnostic.Error(EmptyExpressionCode, "The expression is empty.")
                .At(SourceLocation.InLine(start, end - start));
            return false;
        }

        value = SpiceValue.FromExpression(expression);
        return true;
    }

    private static bool TryParseNumber(string text, int start, int end, ScaleRules rules, out SpiceValue value, out Diagnostic? diagnostic)
    {
        value = default;
        diagnostic = null;
        var i = start;

        var negative = false;
        if (text[i] is '+' or '-')
        {
            negative = text[i] == '-';
            i++;
        }

        var integerStart = i;
        while (i < end && char.IsAsciiDigit(text[i]))
        {
            i++;
        }

        var integerDigits = text[integerStart..i];
        var fractionDigits = string.Empty;
        var hasPoint = i < end && text[i] == '.';
        if (hasPoint)
        {
            var fractionStart = ++i;
            while (i < end && char.IsAsciiDigit(text[i]))
            {
                i++;
            }

            fractionDigits = text[fractionStart..i];
        }

        if (integerDigits.Length == 0 && fractionDigits.Length == 0)
        {
            diagnostic = Diagnostic.Error(MissingNumberCode, $"Expected a number at column {start + 1}.")
                .At(SourceLocation.InLine(start, 1));
            return false;
        }

        var exponent = 0;
        var hasExponent = false;
        if (i < end && text[i] is 'e' or 'E')
        {
            var j = i + 1;
            if (j < end && text[j] is '+' or '-')
            {
                j++;
            }

            var digitsStart = j;
            while (j < end && char.IsAsciiDigit(text[j]))
            {
                j++;
            }

            // "1e" or "1ex" is a number followed by ignored letters, as in SPICE.
            if (j > digitsStart)
            {
                if (!int.TryParse(text.AsSpan(i + 1, j - i - 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                {
                    if (text[i + 1] != '-')
                    {
                        return OutOfRange(text, start, end, out diagnostic);
                    }

                    // Far below the smallest double: it underflows to zero, as double.Parse would.
                    exponent = int.MinValue / 2;
                }

                hasExponent = true;
                i = j;
            }
        }

        var scaleExponent = 0;
        var isMil = false;
        foreach (var (scaleText, scaleExp) in Scales)
        {
            if (i + scaleText.Length <= end &&
                string.Compare(text, i, scaleText, 0, scaleText.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                // "meg" and "mil" are matched first, so a lone M here is mega in Melange's notation.
                scaleExponent = scaleText == "m" && text[i] == 'M' && rules == ScaleRules.Melange ? 6 : scaleExp;
                isMil = scaleText == "mil";
                i += scaleText.Length;

                // "4k7": the scale factor stands in for the decimal point.
                if (!hasPoint && !hasExponent && i < end && char.IsAsciiDigit(text[i]))
                {
                    var fractionStart = i;
                    while (i < end && char.IsAsciiDigit(text[i]))
                    {
                        i++;
                    }

                    fractionDigits = text[fractionStart..i];
                }

                break;
            }
        }

        // Whatever follows is ignored if it is a word ("F", "Ohm", "Volts").
        var tailStart = i;
        if (i < end && char.IsLetter(text[i]))
        {
            while (i < end && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }
        }

        if (i < end && i == tailStart + 1 && text[tailStart] is 'e' or 'E' && text[i] is '+' or '-')
        {
            diagnostic = Diagnostic.Error(MissingNumberCode, $"Expected exponent digits after '{text[tailStart]}{text[i]}' at column {i + 2}.")
                .At(SourceLocation.InLine(tailStart, i - tailStart + 1));
            return false;
        }

        if (i < end)
        {
            var hint = text[i] is '*' or '/' or '+' or '-' or '(' ? " Enclose expressions in braces, for example {2*R}." : string.Empty;
            diagnostic = Diagnostic.Error(InvalidCharacterCode, $"Unexpected '{text[i]}' at column {i + 1}.{hint}")
                .At(SourceLocation.InLine(i, 1));
            return false;
        }

        // Write the value as one decimal number and convert it once, so it is rounded only once.
        // A mil is 254e-7 m: multiply the digits by 254 rather than the double by 25.4e-6.
        var digits = (integerDigits.Length == 0 ? "0" : integerDigits) + fractionDigits;
        long decimalExponent = (long)exponent + scaleExponent - fractionDigits.Length;
        if (isMil)
        {
            digits = (BigInteger.Parse(digits, CultureInfo.InvariantCulture) * MilDigits).ToString(CultureInfo.InvariantCulture);
            decimalExponent += MilExponent;
        }

        var number = double.Parse(
            (negative ? "-" : string.Empty) + digits + "E" + decimalExponent.ToString(CultureInfo.InvariantCulture),
            NumberStyles.Float,
            CultureInfo.InvariantCulture);

        if (!double.IsFinite(number))
        {
            return OutOfRange(text, start, end, out diagnostic);
        }

        value = SpiceValue.FromNumber(number);

        // A UTF-8 "µ" read as Windows-1252 arrives as "Âµ": LTspice ignores it as a word,
        // making the value a million times too large.
        if (text.AsSpan(tailStart, end - tailStart).StartsWith("Âµ", StringComparison.Ordinal))
        {
            diagnostic = Diagnostic.Warning(MisencodedMicroCode,
                    "'Âµ' is a mis-encoded micro sign and is not read as micro; write 'u' instead.")
                .At(SourceLocation.InLine(tailStart, 2));
        }

        return true;
    }

    private static bool OutOfRange(string text, int start, int end, out Diagnostic diagnostic)
    {
        diagnostic = Diagnostic.Error(OutOfRangeCode, $"'{text[start..end]}' is too large to represent.")
            .At(SourceLocation.InLine(start, end - start));
        return false;
    }

    /// <summary>
    /// Formats a number for a netlist, using a scale factor where one fits: <c>4.7k</c>,
    /// <c>1meg</c>, <c>100n</c>, otherwise exponent notation (<c>1.5e-18</c>). Mega is always
    /// <c>meg</c>, which reads the same under both <see cref="ScaleRules"/>. The result is the
    /// shortest text that reads back as exactly the same <see cref="double"/>.
    /// </summary>
    public static string FormatSpice(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Only finite numbers can be written to a netlist.");
        }

        var (negative, digits, exponent) = Decompose(value.ToString("R", CultureInfo.InvariantCulture));
        if (digits.Length == 0)
        {
            return "0";
        }

        var sign = negative ? "-" : string.Empty;
        var engineering = FloorToMultipleOf3(exponent);
        if (engineering is < MinSpiceExponent or > MaxSpiceExponent)
        {
            return sign + ScientificMantissa(digits) + "e" + exponent.ToString(CultureInfo.InvariantCulture);
        }

        return sign + EngineeringMantissa(digits, exponent - engineering) + SpiceSuffix(engineering);
    }

    /// <summary>
    /// Formats a number for people with SI prefixes: <c>4.7 kΩ</c>, <c>10 µs</c>, <c>1 MΩ</c>.
    /// The space before the unit means it does not parse back; use <see cref="FormatSpice"/> for that.
    /// </summary>
    /// <param name="value">The value in the unit's base unit.</param>
    /// <param name="unit">The unit to append, or null for a bare number.</param>
    /// <param name="significantDigits">Round to this many significant digits, or null for as many as needed.</param>
    public static string FormatDisplay(double value, Unit? unit = null, int? significantDigits = null)
    {
        if (significantDigits is < 1 or > 17)
        {
            throw new ArgumentOutOfRangeException(nameof(significantDigits), significantDigits, "Must be between 1 and 17.");
        }

        var unitText = unit is null ? string.Empty : unit.Symbol;
        if (!double.IsFinite(value))
        {
            var special = double.IsNaN(value) ? "NaN" : value > 0 ? "∞" : "-∞";
            return unit is null ? special : $"{special} {unitText}";
        }

        var text = significantDigits is { } n
            ? value.ToString("E" + (n - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
            : value.ToString("R", CultureInfo.InvariantCulture);
        var (negative, digits, exponent) = Decompose(text);
        if (digits.Length == 0)
        {
            return unit is null ? "0" : $"0 {unitText}";
        }

        var sign = negative ? "-" : string.Empty;
        var engineering = FloorToMultipleOf3(exponent);
        if (engineering is < MinSpiceExponent or > MaxSpiceExponent)
        {
            var scientific = sign + ScientificMantissa(digits) + "e" + exponent.ToString(CultureInfo.InvariantCulture);
            return unit is null ? scientific : $"{scientific} {unitText}";
        }

        var number = sign + EngineeringMantissa(digits, exponent - engineering);
        var prefix = SiPrefix(engineering);
        return unit is null ? number + prefix : $"{number} {prefix}{unitText}";
    }

    /// <summary>
    /// Formats a calculated number for people, like <see cref="FormatDisplay"/>, with at most <paramref name="decimals"/>
    /// digits after the decimal point: 839.9999999999999e-9 s is <c>840 ns</c>.
    /// </summary>
    public static string FormatRounded(double value, Unit? unit = null, int decimals = 2)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 14);
        if (!double.IsFinite(value) || value == 0)
        {
            return FormatDisplay(value, unit);
        }

        var exponent = Decompose(value.ToString("R", CultureInfo.InvariantCulture)).Exponent;
        var engineering = FloorToMultipleOf3(exponent);
        var integerDigits = engineering is < MinSpiceExponent or > MaxSpiceExponent ? 1 : exponent - engineering + 1;
        return FormatDisplay(value, unit, integerDigits + decimals);
    }

    /// <summary>
    /// Splits the invariant text of a double ("4700", "-1.1E-06", "4.700E+003") into its sign,
    /// significant digits without leading or trailing zeros, and decimal exponent, so that the
    /// value is d0.d1d2... x 10^exponent. Zero has no digits.
    /// </summary>
    private static (bool Negative, string Digits, int Exponent) Decompose(string text)
    {
        var negative = text.StartsWith('-');
        var body = negative ? text[1..] : text;

        var exponentIndex = body.IndexOfAny(['E', 'e']);
        var exponent = exponentIndex < 0 ? 0 : int.Parse(body.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var mantissa = exponentIndex < 0 ? body : body[..exponentIndex];

        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        var integerLength = point < 0 ? mantissa.Length : point;
        var allDigits = point < 0 ? mantissa : mantissa.Remove(point, 1);

        var leadingZeros = 0;
        while (leadingZeros < allDigits.Length && allDigits[leadingZeros] == '0')
        {
            leadingZeros++;
        }

        var digits = allDigits[leadingZeros..].TrimEnd('0');
        return (negative, digits, integerLength + exponent - leadingZeros - 1);
    }

    private static int FloorToMultipleOf3(int exponent) => (int)Math.Floor(exponent / 3.0) * 3;

    private static string ScientificMantissa(string digits) =>
        digits.Length == 1 ? digits : digits[0] + "." + digits[1..];

    /// <summary>The digits with the point after <paramref name="shift"/> + 1 of them (0 to 2 extra places).</summary>
    private static string EngineeringMantissa(string digits, int shift)
    {
        var integerDigits = shift + 1;
        return digits.Length <= integerDigits
            ? digits.PadRight(integerDigits, '0')
            : digits[..integerDigits] + "." + digits[integerDigits..];
    }

    private static string SpiceSuffix(int exponent) => exponent switch
    {
        12 => "t",
        9 => "g",
        6 => "meg",
        3 => "k",
        0 => string.Empty,
        -3 => "m",
        -6 => "u",
        -9 => "n",
        -12 => "p",
        -15 => "f",
        _ => throw new ArgumentOutOfRangeException(nameof(exponent)),
    };

    private static string SiPrefix(int exponent) => exponent switch
    {
        12 => "T",
        9 => "G",
        6 => "M",
        3 => "k",
        0 => string.Empty,
        -3 => "m",
        -6 => "µ",
        -9 => "n",
        -12 => "p",
        -15 => "f",
        _ => throw new ArgumentOutOfRangeException(nameof(exponent)),
    };
}
