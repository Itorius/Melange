using Melange.Core.Geometry;

namespace Melange.Core.Tests.Geometry;

public class OrientationTests
{
    public static TheoryData<string> Names => new(Orientation.All.Select(o => o.ToString()));

    public static TheoryData<string, string> Pairs =>
        new(from a in Orientation.All from b in Orientation.All select (a.ToString(), b.ToString()));

    private static readonly GridPoint[] Probes = [new(0, 0), new(3, 1), new(-2, 5), new(7, -4), new(-1, -1)];

    // Where (3, 1) ends up, per the transform table in LTspice's schematic reference: the
    // y axis points down, R90 turns clockwise on screen, and M rotates first, then mirrors.
    [Theory]
    [InlineData("R0", 3, 1)]
    [InlineData("R90", -1, 3)]
    [InlineData("R180", -3, -1)]
    [InlineData("R270", 1, -3)]
    [InlineData("M0", -3, 1)]
    [InlineData("M90", 1, 3)]
    [InlineData("M180", 3, -1)]
    [InlineData("M270", -1, -3)]
    public void Apply_transforms_a_point(string name, int x, int y)
    {
        Assert.Equal(new GridPoint(x, y), Orientation.Parse(name).Apply(new GridPoint(3, 1)));
    }

    [Fact]
    public void All_eight_orientations_are_distinct()
    {
        var images = Orientation.All.Select(o => o.Apply(new GridPoint(3, 1))).ToHashSet();
        Assert.Equal(8, images.Count);
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Then_equals_applying_both_in_order(string first, string second)
    {
        var a = Orientation.Parse(first);
        var b = Orientation.Parse(second);

        foreach (var p in Probes)
        {
            Assert.Equal(b.Apply(a.Apply(p)), a.Then(b).Apply(p));
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Inverse_undoes_the_orientation(string name)
    {
        var o = Orientation.Parse(name);

        Assert.Equal(Orientation.R0, o.Then(o.Inverse()));
        Assert.Equal(Orientation.R0, o.Inverse().Then(o));
        foreach (var p in Probes)
        {
            Assert.Equal(p, o.Inverse().Apply(o.Apply(p)));
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Name_round_trips(string name)
    {
        Assert.Equal(name, Orientation.Parse(name).ToString());
        Assert.Equal(Orientation.Parse(name), Orientation.Parse(name.ToLowerInvariant()));
    }

    [Fact]
    public void Default_is_R0()
    {
        Assert.Equal(Orientation.R0, default);
    }

    [Fact]
    public void Create_normalises_quarter_turns()
    {
        Assert.Equal(Orientation.R270, Orientation.Create(-1, false));
        Assert.Equal(Orientation.M90, Orientation.Create(5, true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("R")]
    [InlineData("R45")]
    [InlineData("X90")]
    [InlineData("R90 ")]
    public void Invalid_names_do_not_parse(string? text)
    {
        Assert.False(Orientation.TryParse(text, out _));
    }
}
