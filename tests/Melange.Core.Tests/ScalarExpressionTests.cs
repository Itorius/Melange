using Melange.Core.Units;

namespace Melange.Core.Tests;

public class ScalarExpressionTests
{
    private static double? ValueOf(string name) => name.ToUpperInvariant() switch { "R" => 1e3, "ZERO" => 0, _ => null };

    [Theory]
    [InlineData("{R*2}", 2000)]
    [InlineData("r + 4k7/2 - 100", 3250)]
    [InlineData("2*(R-{500})", 1000)]
    [InlineData("-2**2", -4)]
    [InlineData("2**-1", 0.5)]
    [InlineData("8/2/2", 2)]
    [InlineData("1M*1Meg", 1000)] // as simulators read it
    [InlineData("1e3+1.5e-1", 1000.15)]
    [InlineData("max(R, 2k) + min(1,2) + sqrt(4)", 2003)]
    [InlineData("cos(pi)", -1)]
    public void Works_out_what_every_simulator_reads_the_same(string text, double expected) =>
        Assert.Equal(expected, ScalarExpression.Evaluate(text, ValueOf)!.Value, 1e-9 * Math.Abs(expected));

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{unknown*2}")]
    [InlineData("2^3")]
    [InlineData("log(10)")]
    [InlineData("f(1)")]
    [InlineData("R*")]
    [InlineData("(R")]
    [InlineData("R 2")]
    [InlineData("1/zero")]
    [InlineData("R > 1 ? 2 : 3")]
    public void Leaves_the_rest_to_the_simulation(string text) => Assert.Null(ScalarExpression.Evaluate(text, ValueOf));

    [Fact]
    public void Deep_nesting_is_not_followed() => Assert.Null(ScalarExpression.Evaluate(new string('(', 100_000), ValueOf));

    [Theory]
    [InlineData(839.9999999999999e-9, "840 ns")]
    [InlineData(1234.5678, "1.23 ks")]
    [InlineData(-123.456e-6, "-123.46 µs")]
    [InlineData(999.9999e-9, "1 µs")]
    [InlineData(4.7, "4.7 s")]
    [InlineData(1.23456e-20, "1.23e-20 s")]
    [InlineData(0, "0 s")]
    public void A_calculated_value_shows_at_most_two_decimals(double value, string expected) =>
        Assert.Equal(expected, EngineeringNotation.FormatRounded(value, Unit.Second));
}
