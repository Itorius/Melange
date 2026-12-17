namespace Melange.Schematic.Tests;

public class ModelTests
{
    [Theory]
    [InlineData("melange-basic:resistor", "melange-basic", "resistor")]
    [InlineData("ltspice:Misc\\battery", "ltspice", "Misc\\battery")]
    [InlineData("project:my:part", "project", "my:part")]
    public void Component_refs_parse(string text, string source, string name)
    {
        var reference = ComponentRef.Parse(text);

        Assert.Equal(source, reference.Source);
        Assert.Equal(name, reference.Name);
        Assert.Equal(text, reference.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("resistor")]
    [InlineData(":resistor")]
    [InlineData("ltspice:")]
    [InlineData(" :x")]
    [InlineData(" ltspice:res")]
    [InlineData("ltspice: res")]
    [InlineData("ltspice:res ")]
    public void Invalid_component_refs_do_not_parse(string? text)
    {
        Assert.False(ComponentRef.TryParse(text, out _));
    }

    [Fact]
    public void Property_bags_compare_by_content_ignoring_name_case()
    {
        var a = PropertyBag.Create(("value", "1k"), ("tc1", "0.01"));
        var b = PropertyBag.Create(("TC1", "0.01"), ("Value", "1k"));

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, b.Set("value", "2k"));
        Assert.Same(a, a.Set("VALUE", "1k"));
        Assert.Same(a, a.Remove("missing"));
    }
}
