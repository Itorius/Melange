using Melange.Core.Diagnostics;
using Melange.Core.Units;

namespace Melange.Core.Tests.Units;

public class EngineeringNotationParseTests
{
    [Theory]
    // Plain numbers and exponents
    [InlineData("0", 0)]
    [InlineData("42", 42)]
    [InlineData("-3.3", -3.3)]
    [InlineData("+5", 5)]
    [InlineData(".5", 0.5)]
    [InlineData("5.", 5)]
    [InlineData("2.2e-6", 2.2e-6)]
    [InlineData("2.2E-6", 2.2e-6)]
    [InlineData("1e3", 1e3)]
    [InlineData("1e+3", 1e3)]
    [InlineData("1e-400", 0)] // underflows, as in double.Parse
    [InlineData("1e-99999999999", 0)]
    // Every scale factor, in both cases
    [InlineData("1t", 1e12)]
    [InlineData("1T", 1e12)]
    [InlineData("1g", 1e9)]
    [InlineData("1G", 1e9)]
    [InlineData("1meg", 1e6)]
    [InlineData("1MEG", 1e6)]
    [InlineData("1Meg", 1e6)]
    [InlineData("1k", 1e3)]
    [InlineData("1K", 1e3)]
    [InlineData("1mil", 25.4e-6)]
    [InlineData("1MIL", 25.4e-6)]
    [InlineData("100m", 0.1)]
    [InlineData("1M", 1e6)] // mega in Melange's notation
    [InlineData("2.2M", 2.2e6)]
    [InlineData("1MOhm", 1e6)]
    [InlineData("1MΩ", 1e6)]
    [InlineData("4M7", 4.7e6)]
    [InlineData("1mOhm", 1e-3)]
    [InlineData("1m5", 1.5e-3)]
    [InlineData("1MeG", 1e6)]
    [InlineData("1mIL", 25.4e-6)]
    [InlineData("4.7u", 4.7e-6)]
    [InlineData("4.7U", 4.7e-6)]
    [InlineData("4.7µ", 4.7e-6)] // U+00B5 micro sign
    [InlineData("4.7μ", 4.7e-6)] // U+03BC Greek mu
    [InlineData("10n", 10e-9)]
    [InlineData("10N", 10e-9)]
    [InlineData("22p", 22e-12)]
    [InlineData("22P", 22e-12)]
    [InlineData("3f", 3e-15)]
    [InlineData("3F", 3e-15)]
    // Exponent and scale factor together
    [InlineData("1e3k", 1e6)]
    // Scale factor as the decimal point
    [InlineData("4k7", 4.7e3)]
    [InlineData("6K34", 6.34e3)]
    [InlineData("1meg5", 1.5e6)]
    [InlineData("2u2", 2.2e-6)]
    [InlineData("4k7Ohm", 4.7e3)]
    // Trailing words are ignored
    [InlineData("10uF", 10e-6)]
    [InlineData("1kOhm", 1e3)]
    [InlineData("1kΩ", 1e3)]
    [InlineData("5V", 5)]
    [InlineData("10Volts", 10)]
    [InlineData("10Hz", 10)]
    [InlineData("4Farads", 4e-15)] // the classic pitfall: F is femto
    [InlineData("1Mega", 1e6)]
    [InlineData("1e", 1)]
    [InlineData("1A", 1)] // LTspice has no atto
    // Surrounding whitespace
    [InlineData("  1k  ", 1e3)]
    public void Parses_numbers(string text, double expected)
    {
        Assert.True(EngineeringNotation.TryParse(text, out var value, out var diagnostic), diagnostic?.ToString());

        Assert.Null(diagnostic);
        Assert.False(value.IsExpression);
        Assert.Equal(expected, value.Number);
    }

    [Theory]
    [InlineData("1M", 1e-3)] // SPICE ignores case: M is milli
    [InlineData("100M", 0.1)]
    [InlineData("4M7", 4.7e-3)]
    [InlineData("1m", 1e-3)]
    [InlineData("1Meg", 1e6)]
    [InlineData("1MEG", 1e6)]
    [InlineData("1MIL", 25.4e-6)]
    [InlineData("4.7K", 4.7e3)]
    public void Spice_rules_read_M_as_milli(string text, double expected)
    {
        Assert.True(EngineeringNotation.TryParse(text, ScaleRules.Spice, out var value, out var diagnostic), diagnostic?.ToString());
        Assert.Equal(expected, value.Number);

        Assert.True(EngineeringNotation.TryParseNumber(text, ScaleRules.Spice, out var number, out _));
        Assert.Equal(expected, number);
    }

    [Theory]
    [InlineData("4.7k", "4.7e3")]
    [InlineData("1.1u", "1.1e-6")]
    [InlineData("0.1", "0.1")]
    [InlineData("3m", "3e-3")]
    [InlineData("3mil", "76.2e-6")]
    [InlineData("1.5mil", "38.1e-6")]
    [InlineData("7mil", "177.8e-6")]
    public void Scale_factors_are_read_exactly(string text, string plain)
    {
        // The parser converts the decimal text once, so it matches double.Parse exactly
        // (multiplying 1.1 by 1e-6 would not).
        Assert.True(EngineeringNotation.TryParse(text, out var value, out _));
        Assert.Equal(double.Parse(plain, System.Globalization.CultureInfo.InvariantCulture), value.Number);
    }

    [Theory]
    [InlineData("{Rload*2}", "{Rload*2}")]
    [InlineData("{R}", "{R}")]
    [InlineData(" {a+{b}} ", "{a+{b}}")]
    public void Brace_expressions_are_passed_through(string text, string expected)
    {
        Assert.True(EngineeringNotation.TryParse(text, out var value, out var diagnostic));

        Assert.Null(diagnostic);
        Assert.True(value.IsExpression);
        Assert.Equal(expected, value.Expression);
        Assert.Equal(expected, value.ToSpiceString());
    }

    [Theory]
    [InlineData(null, EngineeringNotation.EmptyCode, 1, 0)]
    [InlineData("", EngineeringNotation.EmptyCode, 1, 0)]
    [InlineData("   ", EngineeringNotation.EmptyCode, 1, 0)]
    [InlineData("k", EngineeringNotation.MissingNumberCode, 1, 1)]
    [InlineData("abc", EngineeringNotation.MissingNumberCode, 1, 1)]
    [InlineData("  .", EngineeringNotation.MissingNumberCode, 3, 1)]
    [InlineData("-", EngineeringNotation.MissingNumberCode, 1, 1)]
    [InlineData("1 k", EngineeringNotation.InvalidCharacterCode, 2, 1)]
    [InlineData("1k*2", EngineeringNotation.InvalidCharacterCode, 3, 1)]
    [InlineData("1.2.3", EngineeringNotation.InvalidCharacterCode, 4, 1)]
    [InlineData("1k7.5", EngineeringNotation.InvalidCharacterCode, 4, 1)]
    [InlineData("10%", EngineeringNotation.InvalidCharacterCode, 3, 1)]
    [InlineData("1,5", EngineeringNotation.InvalidCharacterCode, 2, 1)]
    [InlineData("{R*2", EngineeringNotation.UnbalancedBraceCode, 1, 4)]
    [InlineData("{R}}", EngineeringNotation.InvalidCharacterCode, 4, 1)]
    [InlineData("{R}k", EngineeringNotation.InvalidCharacterCode, 4, 1)]
    [InlineData("{ }", EngineeringNotation.EmptyExpressionCode, 1, 3)]
    [InlineData("R*2}", EngineeringNotation.MissingNumberCode, 1, 1)]
    [InlineData("1e-", EngineeringNotation.MissingNumberCode, 2, 2)]
    [InlineData("1E+", EngineeringNotation.MissingNumberCode, 2, 2)]
    [InlineData("1e400", EngineeringNotation.OutOfRangeCode, 1, 5)]
    [InlineData("1e99999999999", EngineeringNotation.OutOfRangeCode, 1, 13)]
    public void Invalid_input_returns_a_located_error(string? text, string code, int column, int length)
    {
        Assert.False(EngineeringNotation.TryParse(text, out _, out var diagnostic));

        Assert.NotNull(diagnostic);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(SourceLocation.InLine(column - 1, length), diagnostic.Location);
    }

    [Fact]
    public void Operator_in_a_number_suggests_braces()
    {
        EngineeringNotation.TryParse("1k*2", out _, out var diagnostic);

        Assert.Contains("braces", diagnostic!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Misencoded_micro_sign_parses_with_a_warning()
    {
        // What LTspice does with a UTF-8 µ read as Windows-1252: the value is 4.7, not 4.7e-6.
        Assert.True(EngineeringNotation.TryParse("4.7Âµ", out var value, out var diagnostic));

        Assert.Equal(4.7, value.Number);
        Assert.NotNull(diagnostic);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(EngineeringNotation.MisencodedMicroCode, diagnostic.Code);
        Assert.Equal(SourceLocation.InLine(3, 2), diagnostic.Location);
    }

    [Fact]
    public void TryParseNumber_rejects_expressions()
    {
        Assert.False(EngineeringNotation.TryParseNumber("{R}", out _, out var diagnostic));
        Assert.Equal(EngineeringNotation.InvalidCharacterCode, diagnostic!.Code);

        Assert.True(EngineeringNotation.TryParseNumber("4k7", out var number, out _));
        Assert.Equal(4700, number);
    }
}
