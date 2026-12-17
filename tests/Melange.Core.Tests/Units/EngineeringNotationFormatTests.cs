using FsCheck;
using FsCheck.Fluent;
using Melange.Core.Units;

namespace Melange.Core.Tests.Units;

public class EngineeringNotationFormatTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(-1, "-1")]
    [InlineData(4700, "4.7k")]
    [InlineData(47000, "47k")]
    [InlineData(470000, "470k")]
    [InlineData(1e6, "1meg")]
    [InlineData(2.2e9, "2.2g")]
    [InlineData(1e12, "1t")]
    [InlineData(999e12, "999t")]
    [InlineData(1e15, "1e15")]
    [InlineData(0.1, "100m")]
    [InlineData(4.7e-6, "4.7u")]
    [InlineData(10e-9, "10n")]
    [InlineData(22e-12, "22p")]
    [InlineData(3e-15, "3f")]
    [InlineData(123.456, "123.456")]
    [InlineData(1234.5678, "1.2345678k")]
    [InlineData(-0.00025, "-250u")]
    public void FormatSpice_uses_scale_factors(double value, string expected)
    {
        Assert.Equal(expected, EngineeringNotation.FormatSpice(value));
    }

    [Fact]
    public void FormatSpice_falls_back_to_exponent_notation()
    {
        Assert.Equal("1.5e-16", EngineeringNotation.FormatSpice(1.5e-16));
        Assert.Equal("1.7976931348623157e308", EngineeringNotation.FormatSpice(double.MaxValue));
        Assert.Equal("5e-324", EngineeringNotation.FormatSpice(double.Epsilon));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void FormatSpice_rejects_non_finite_values(double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => EngineeringNotation.FormatSpice(value));
    }

    [Theory]
    [InlineData(ScaleRules.Melange)]
    [InlineData(ScaleRules.Spice)]
    public void Format_then_parse_returns_the_same_value(ScaleRules rules)
    {
        // Netlists are read by simulators with SPICE rules, so the output must mean the same under both.
        var finite = ArbMap.Default.GeneratorFor<double>().Where(double.IsFinite).ToArbitrary();

        Prop.ForAll(finite, value =>
        {
            var text = EngineeringNotation.FormatSpice(value);
            return EngineeringNotation.TryParse(text, rules, out var parsed, out _) && parsed.Number.Equals(value);
        }).QuickCheckThrowOnFailure();
    }

    [Theory]
    [InlineData(1e-300)]
    [InlineData(-1e-300)]
    [InlineData(0.1 + 0.2)]
    [InlineData(1.0 / 3)]
    [InlineData(6.02214076e23)]
    [InlineData(double.MinValue)]
    public void Round_trip_holds_for_awkward_values(double value)
    {
        Assert.True(EngineeringNotation.TryParse(EngineeringNotation.FormatSpice(value), out var parsed, out _));
        Assert.Equal(value, parsed.Number);
    }

    [Theory]
    [InlineData(4700, "ohm", null, "4.7 kΩ")]
    [InlineData(1e6, "ohm", null, "1 MΩ")]
    [InlineData(10e-6, "second", null, "10 µs")]
    [InlineData(0, "volt", null, "0 V")]
    [InlineData(5, "volt", null, "5 V")]
    [InlineData(1e3, "hertz", null, "1 kHz")]
    [InlineData(-2.5e-3, "ampere", null, "-2.5 mA")]
    [InlineData(1.0 / 3, "volt", 4, "333.3 mV")]
    [InlineData(999.96, "ohm", 4, "1 kΩ")] // rounding carries into the next prefix
    [InlineData(1.5e-18, "farad", null, "1.5e-18 F")]
    [InlineData(4700, null, null, "4.7k")]
    public void FormatDisplay_uses_SI_prefixes(double value, string? unitName, int? digits, string expected)
    {
        var unit = unitName switch
        {
            "ohm" => Unit.Ohm,
            "second" => Unit.Second,
            "volt" => Unit.Volt,
            "hertz" => Unit.Hertz,
            "ampere" => Unit.Ampere,
            "farad" => Unit.Farad,
            _ => null,
        };

        Assert.Equal(expected, EngineeringNotation.FormatDisplay(value, unit, digits));
    }
}
