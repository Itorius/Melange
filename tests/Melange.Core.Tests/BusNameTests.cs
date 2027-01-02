namespace Melange.Core.Tests;

public class BusNameTests
{
    [Theory]
    [InlineData("D[3:0]", "D[3] D[2] D[1] D[0]")]
    [InlineData("D[0:1]", "D[0] D[1]")]
    [InlineData("A[5:5]", "A[5]")]
    [InlineData("D", null)]
    [InlineData("D[3]", null)]
    [InlineData("[3:0]", null)]
    [InlineData("D[-1:0]", null)]
    [InlineData("D[1000:0]", null)]
    [InlineData(null, null)]
    public void A_bus_name_lists_its_nets(string? text, string? nets)
    {
        Assert.Equal(nets is not null, BusName.TryParse(text, out var bus));
        if (nets is not null)
        {
            Assert.Equal(nets, string.Join(' ', bus.Nets));
            Assert.Equal(text, bus.ToString());
            Assert.Equal(bus.Width, bus.Nets.Count());
        }
    }

    [Theory]
    [InlineData("3", 3, 3)]
    [InlineData("7:4", 7, 4)]
    [InlineData(" 0 : 1 ", 0, 1)]
    [InlineData("", null, null)]
    [InlineData("a", null, null)]
    [InlineData("1:2:3", null, null)]
    [InlineData("900:0", null, null)]
    public void A_range_is_a_net_or_several(string text, int? first, int? last)
    {
        Assert.Equal(first is not null, BusName.TryParseRange(text, out var from, out var to));
        if (first is not null)
        {
            Assert.Equal((first, last), (from, to));
        }
    }

    [Fact]
    public void A_bus_has_a_limit() => Assert.Equal((true, false, false), (BusName.IsTooWide("D[256:0]"), BusName.IsTooWide("D[255:0]"), BusName.IsTooWide("D")));
}
