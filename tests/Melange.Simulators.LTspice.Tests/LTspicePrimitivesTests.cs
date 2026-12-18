using Melange.Core.Geometry;
using Melange.Simulators.LTspice.Library;

namespace Melange.Simulators.LTspice.Tests;

public sealed class LTspicePrimitivesTests
{
    [Theory]
    [InlineData("res", "R", "A", 16, 16, "B", 16, 96)]
    [InlineData("cap", "C", "A", 16, 0, "B", 16, 64)]
    [InlineData("ind", "L", "A", 16, 16, "B", 16, 96)]
    [InlineData("voltage", "V", "+", 0, 16, "-", 0, 96)]
    [InlineData("current", "I", "+", 0, 0, "-", 0, 80)]
    [InlineData("diode", "D", "+", 16, 0, "-", 16, 64)]
    public void Basic_parts_have_LTspice_pins_and_no_symbol(string name, string prefix, string pin1, int x1, int y1, string pin2, int x2, int y2)
    {
        var source = new LTspicePrimitives();

        var definition = source.LoadDefinition(name)!;

        Assert.Equal("ltspice", definition.Source);
        Assert.Equal(prefix, definition.SpicePrefix);
        Assert.Equal([(pin1, new GridPoint(x1, y1)), (pin2, new GridPoint(x2, y2))], definition.Pins.Select(p => (p.Name, p.Position)));
        Assert.True(definition.FindParameter("value")!.Required);
        Assert.Null(source.LoadSymbol(name));
    }

    [Fact]
    public void It_lists_nothing_and_knows_only_its_parts()
    {
        var source = new LTspicePrimitives();

        Assert.Empty(source.ImmediateParts!);
        Assert.Null(source.LoadDefinition("Opamps/LT1001"));
        Assert.Equal(6, LTspicePrimitives.Names.Count);
    }
}
