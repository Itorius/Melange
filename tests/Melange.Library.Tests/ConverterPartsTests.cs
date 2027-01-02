using Melange.Core.Geometry;
using Melange.Library.Basic;

namespace Melange.Library.Tests;

public class ConverterPartsTests
{
    [Theory]
    [InlineData("2", 2)]
    [InlineData("12", 12)]
    [InlineData("24", 24)]
    [InlineData(null, 8)]
    [InlineData("1", 8)]
    [InlineData("25", 8)]
    [InlineData("{n}", 8)]
    public void The_bus_is_as_wide_as_the_bits_say(string? value, int bits)
    {
        Dictionary<string, string> properties = value is null ? [] : new() { ["bits"] = value };

        var adc = ConverterParts.Adc.For(properties)!.Pins;
        var dac = ConverterParts.Dac.For(properties)!.Pins;

        Assert.Equal(["IN", .. Enumerable.Range(0, bits).Select(b => $"D[{bits - 1 - b}]")], adc.Select(p => p.Name));
        Assert.Equal([.. Enumerable.Range(0, bits).Select(b => $"D[{bits - 1 - b}]"), "OUT"], dac.Select(p => p.Name));
        Assert.Equal(new GridPoint(112, 0), Assert.Single(adc.Where(p => p.Bus is not null).Select(p => p.Position).Distinct()));
        Assert.All(adc, p => Assert.Equal(p.Bus is not null, p.IsOutput));
        Assert.All(dac, p => Assert.Equal(p.Bus is null, p.IsOutput));
    }
}
