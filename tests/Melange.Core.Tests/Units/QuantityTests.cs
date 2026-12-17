using Melange.Core.Units;

namespace Melange.Core.Tests.Units;

public class QuantityTests
{
    [Fact]
    public void Quantities_parse_and_format()
    {
        Assert.True(Quantity.TryParse<Resistance>("4k7", out var r, out _));
        Assert.Equal(new Resistance(4700), r);
        Assert.Equal("4.7 kΩ", r.Value.ToString());
        Assert.Equal("4.7k", r.Value.ToSpiceString());

        Assert.True(Quantity.TryParse<Capacitance>("100nF", out var c, out _));
        Assert.Equal("100 nF", c.Value.ToDisplayString());

        Assert.Equal("10 µs", new Time(10e-6).ToString());
        Assert.Equal("1 kHz", new Frequency(1e3).ToString());
        Assert.Equal("3.3 V", new Voltage(3.3).ToString());
        Assert.Equal("10 mA", new Current(0.01).ToString());
        Assert.Equal("1 µH", new Inductance(1e-6).ToString());
    }

    [Fact]
    public void Quantity_rejects_expressions_and_bad_input()
    {
        Assert.False(Quantity.TryParse<Time>("{tstop}", out var t, out var diagnostic));
        Assert.Null(t);
        Assert.NotNull(diagnostic);

        Assert.False(Quantity.TryParse<Time>("1 ms", out _, out diagnostic));
        Assert.Equal(EngineeringNotation.InvalidCharacterCode, diagnostic!.Code);
    }

    [Fact]
    public void Quantities_compare_by_value()
    {
        Assert.True(new Time(1e-3) < new Time(1e-2));
        Assert.Equal([new Time(1), new Time(2), new Time(3)], new[] { new Time(3), new Time(1), new Time(2) }.Order());
    }
}
