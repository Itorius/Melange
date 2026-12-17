using Melange.Results;

namespace Melange.Application.Tests;

public class ResultsServiceTests
{
    [Theory]
    [InlineData(5, 10, new[] { 0, 1, 2, 3, 4 })]
    [InlineData(101, 5, new[] { 0, 25, 50, 75, 100 })]
    [InlineData(10, 1, new[] { 9 })]
    [InlineData(0, 3, new int[0])]
    [InlineData(3_000_000, 3, new[] { 0, 1_500_000, 2_999_999 })]
    public void Samples_keep_first_and_last(int points, int max, int[] expected)
    {
        Assert.Equal(expected, ResultsService.SampleIndices(points, max));
    }

    [Fact]
    public void Value_at_interpolates_within_a_step()
    {
        using var data = new FakeBackend().OpenResults(new Melange.Simulation.ResultFiles("n", null, ["r"]));
        var plot = data.Plots[0];

        Assert.Equal(0.25, ResultsService.ValueAt(plot, plot.Find("V(out)")!, 0.5e-3));
        Assert.Equal(0.75, ResultsService.ValueAt(plot, plot.Find("V(out)")!, 2e-3));
        Assert.Null(ResultsService.ValueAt(plot, plot.Find("V(out)")!, 5e-3));
    }

    [Fact]
    public void Samples_of_a_long_vector_are_in_range_and_ordered()
    {
        var indices = ResultsService.SampleIndices(3_000_000, 1000);

        Assert.Equal(1000, indices.Count);
        Assert.Equal(0, indices[0]);
        Assert.Equal(2_999_999, indices[^1]);
        Assert.Equal(indices.Order(), indices);
    }

    [Fact]
    public void Lists_the_scale_first()
    {
        using var data = new FakeBackend().OpenResults(new Melange.Simulation.ResultFiles("n", null, ["r"]));

        Assert.Equal([("time", VectorKind.Time, "s"), ("V(out)", VectorKind.Voltage, "V")],
            ResultsService.ListVectors(data.Plots[0]).Select(v => (v.Name, v.Kind, v.Unit)));
    }
}
