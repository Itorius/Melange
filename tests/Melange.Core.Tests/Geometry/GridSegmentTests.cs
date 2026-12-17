using Melange.Core.Geometry;

namespace Melange.Core.Tests.Geometry;

public class GridSegmentTests
{
    private static readonly GridSegment Horizontal = new(new(0, 0), new(16, 0));
    private static readonly GridSegment Diagonal = new(new(0, 0), new(6, 3));

    [Theory]
    [InlineData(0, 0, true)] // endpoint A
    [InlineData(16, 0, true)] // endpoint B
    [InlineData(8, 0, true)]
    [InlineData(17, 0, false)] // collinear, past the end
    [InlineData(-1, 0, false)] // collinear, before the start
    [InlineData(8, 1, false)]
    public void Contains_includes_endpoints(int x, int y, bool expected)
    {
        Assert.Equal(expected, Horizontal.Contains(new GridPoint(x, y)));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(16, 0, false)]
    [InlineData(1, 0, true)]
    [InlineData(15, 0, true)]
    public void ContainsInInterior_excludes_endpoints(int x, int y, bool expected)
    {
        Assert.Equal(expected, Horizontal.ContainsInInterior(new GridPoint(x, y)));
    }

    [Theory]
    [InlineData(2, 1, true)]
    [InlineData(4, 2, true)]
    [InlineData(6, 3, true)]
    [InlineData(3, 1, false)] // inside the bounds, off the line
    [InlineData(8, 4, false)] // on the line, past the end
    public void Contains_works_on_diagonal_segments(int x, int y, bool expected)
    {
        Assert.Equal(expected, Diagonal.Contains(new GridPoint(x, y)));
    }

    [Fact]
    public void Vertical_and_reversed_segments_work()
    {
        var segment = new GridSegment(new(5, 10), new(5, -10));

        Assert.True(segment.IsVertical);
        Assert.True(segment.Contains(new(5, 0)));
        Assert.True(segment.Contains(new(5, -10)));
        Assert.False(segment.Contains(new(5, 11)));
    }

    [Fact]
    public void Degenerate_segment_contains_only_its_point()
    {
        var point = new GridSegment(new(2, 2), new(2, 2));

        Assert.True(point.IsPoint);
        Assert.True(point.Contains(new(2, 2)));
        Assert.False(point.ContainsInInterior(new(2, 2)));
        Assert.False(point.Contains(new(2, 3)));
    }

    [Fact]
    public void Contains_does_not_overflow_at_large_coordinates()
    {
        var segment = new GridSegment(new(int.MinValue / 2, 0), new(int.MaxValue / 2, int.MaxValue / 2));

        Assert.False(segment.Contains(new(0, 1)));
        Assert.True(segment.Contains(segment.B));
    }

    [Fact]
    public void Contains_is_exact_across_the_whole_int_range()
    {
        var segment = new GridSegment(new(int.MinValue, 0), new(int.MaxValue, 0));

        Assert.True(segment.Contains(new(0, 0)));
        Assert.False(segment.Contains(new(0, 1)));

        var diagonal = new GridSegment(new(int.MinValue, int.MinValue), new(int.MaxValue, int.MaxValue));
        Assert.True(diagonal.Contains(new(-1, -1)));
        Assert.False(diagonal.Contains(new(-1, 0)));
    }

    [Fact]
    public void Transform_rotates_then_translates()
    {
        var moved = Horizontal.Transform(Orientation.R90, new GridPoint(100, 100));

        Assert.Equal(new GridSegment(new(100, 100), new(100, 116)), moved);
    }
}
