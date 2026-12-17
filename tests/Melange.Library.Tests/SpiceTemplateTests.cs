namespace Melange.Library.Tests;

public class SpiceTemplateTests
{
    private static string Render(string template, params (string Name, string Value)[] values) =>
        SpiceTemplate.Parse(template).Render(name => values.FirstOrDefault(v => v.Name == name).Value);

    [Theory]
    [InlineData("{name} {nodes} {value}", "R1 a b 1k")]
    [InlineData("{name}{?ic: ic={ic}}", "R1")]
    [InlineData("{name}{?value: v={value}{?ic: ic={ic}}}", "R1 v=1k")]
    [InlineData("\\{literal\\} {value}", "{literal} 1k")]
    [InlineData("a\\\\b", "a\\b")]
    [InlineData("{?value:\\{{value}\\}}", "{1k}")]
    [InlineData("", "")]
    public void Renders_placeholders_and_conditionals(string template, string expected)
    {
        Assert.Equal(expected, Render(template, ("name", "R1"), ("nodes", "a b"), ("value", "1k")));
    }

    [Fact]
    public void Values_are_inserted_without_interpretation()
    {
        Assert.Equal("R1 {R*2}", Render("{name} {value}", ("name", "R1"), ("value", "{R*2}")));
    }

    [Fact]
    public void Names_lists_every_reference()
    {
        Assert.Equal(new[] { "ac", "name", "value" }, SpiceTemplate.Parse("{name} {value}{?ac: AC {ac}}").Names.Order());
    }

    [Theory]
    [InlineData("{name")]
    [InlineData("{}")]
    [InlineData("{?ic ic}")]
    [InlineData("{?ic: ic={ic}")]
    [InlineData("a } b")]
    [InlineData("{na-me}")]
    public void Malformed_templates_are_rejected(string template)
    {
        Assert.Throws<FormatException>(() => SpiceTemplate.Parse(template));
    }
}
