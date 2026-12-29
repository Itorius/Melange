using Melange.Results.Expressions;

namespace Melange.Results.Tests;

public sealed class ExpressionNamesTests
{
    [Theory]
    [InlineData("gain = V(out)/V(in)", "gain", "V(out)/V(in)")]
    [InlineData(" p=I(R1)^2 ", "p", "I(R1)^2")]
    [InlineData("V(out)", null, "V(out)")]
    [InlineData("V(a=b)", null, "V(a=b)")]
    [InlineData("\"a=b\"*2", null, "\"a=b\"*2")]
    public void A_definition_is_a_name_and_a_formula(string text, string? name, string formula) =>
        Assert.Equal((name, formula), ExpressionNames.Split(text));

    [Theory]
    [InlineData("gain", true)]
    [InlineData("_x1", true)]
    [InlineData("1x", false)]
    [InlineData("a-b", false)]
    [InlineData("pi", false)]
    [InlineData("Time", false)]
    [InlineData("db", false)]
    public void Names_that_mean_something_else_cannot_be_given(string name, bool isFree) =>
        Assert.Equal(isFree, ExpressionNames.ProblemWith(name) is null);

    [Fact]
    public void Names_of_nets_parts_functions_and_numbers_are_not_names_an_expression_uses()
    {
        Assert.Equal(["gain", "x"], ExpressionNames.UsedBy("db(gain)*V(out)+2k*V(a,x1)-min(x, 3) + \"q\"").Order());
        Assert.Equal("db(g)*V(gain)+gains+g", ExpressionNames.Rename("db(gain)*V(gain)+gains+GAIN", "gain", "g"));
    }
}
