using Melange.Results.Decimation;

namespace Melange.Results.Tests;

public class TraceLookupTests
{
    private static readonly TraceSamples Rising = new(TestVectors.Real("x", [0, 1, 2, 4, 8]), TestVectors.Real("y", [0, 10, 20, 40, 80]));
    private static readonly TraceSamples Falling = new(TestVectors.Real("x", [8, 4, 2, 1, 0]), TestVectors.Real("y", [80, 40, 20, 10, 0]));

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0.4, 0)]
    [InlineData(0.6, 1)]
    [InlineData(3.1, 3)]
    [InlineData(2.9, 2)]
    [InlineData(100, 4)]
    public void Nearest_sample_on_a_rising_scale(double x, int index) =>
        Assert.Equal(index, TraceLookup.NearestSample(Rising, 0, 5, x));

    [Theory]
    [InlineData(100, 0)]
    [InlineData(5, 1)]
    [InlineData(0.4, 4)]
    public void Nearest_sample_on_a_falling_scale(double x, int index) =>
        Assert.Equal(index, TraceLookup.NearestSample(Falling, 0, 5, x));

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(3, 30.0)]
    [InlineData(6, 60.0)]
    [InlineData(8, 80.0)]
    [InlineData(-0.1, null)]
    [InlineData(8.1, null)]
    public void Values_between_samples_are_interpolated(double x, double? y)
    {
        Assert.Equal(y, TraceLookup.ValueAt(Rising, 0, 5, x));
        Assert.Equal(y, TraceLookup.ValueAt(Falling, 0, 5, x));
    }

    [Fact]
    public void Lookups_stay_within_the_step()
    {
        // Steps [0, 3) and [3, 6) of the same sweep with different values.
        var source = new TraceSamples(TestVectors.Real("x", [0, 1, 2, 0, 1, 2]), TestVectors.Real("y", [1, 1, 1, 5, 5, 5]));

        Assert.Equal(5, TraceLookup.ValueAt(source, 3, 3, 1.5));
        Assert.Equal(1, TraceLookup.ValueAt(source, 0, 3, 1.5));
        Assert.Equal(4, TraceLookup.NearestSample(source, 3, 3, 1.2));
        Assert.Equal(-1, TraceLookup.NearestSample(source, 3, 0, 1.2));
    }
}
