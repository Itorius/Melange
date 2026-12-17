using Melange.Core.Geometry;

namespace Melange.Core.Tests.Geometry;

public class GridRectTests
{
    [Fact]
    public void Corners_are_normalised()
    {
        var rect = new GridRect(new(10, -2), new(-4, 6));

        Assert.Equal(new GridPoint(-4, -2), rect.Min);
        Assert.Equal(new GridPoint(10, 6), rect.Max);
        Assert.Equal(14, rect.Width);
        Assert.Equal(8, rect.Height);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(10, 10, true)]
    [InlineData(5, 10, true)]
    [InlineData(11, 5, false)]
    [InlineData(-1, 5, false)]
    public void Contains_includes_edges(int x, int y, bool expected)
    {
        Assert.Equal(expected, new GridRect(new(0, 0), new(10, 10)).Contains(new GridPoint(x, y)));
    }

    [Fact]
    public void Rects_touching_at_an_edge_intersect()
    {
        var a = new GridRect(new(0, 0), new(10, 10));

        Assert.True(a.Intersects(new GridRect(new(10, 10), new(20, 20))));
        Assert.False(a.Intersects(new GridRect(new(11, 0), new(20, 10))));
    }

    [Fact]
    public void Bounds_covers_all_points()
    {
        var bounds = GridRect.Bounds([new(1, 5), new(-3, 2), new(4, -1)]);

        Assert.Equal(new GridRect(new(-3, -1), new(4, 5)), bounds);
        Assert.Null(GridRect.Bounds([]));
    }

    [Fact]
    public void Union_and_inflate()
    {
        var a = new GridRect(new(0, 0), new(2, 2));
        var b = new GridRect(new(5, -1), new(6, 1));

        Assert.Equal(new GridRect(new(0, -1), new(6, 2)), a.Union(b));
        Assert.Equal(new GridRect(new(-1, -1), new(3, 3)), a.Inflate(1));
        Assert.Equal(new GridRect(new(1, 1), new(1, 1)), a.Inflate(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => a.Inflate(-2));
    }
}
