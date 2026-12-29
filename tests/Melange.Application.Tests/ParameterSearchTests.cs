using Melange.Analysis;
using Melange.Application.Optimization;

namespace Melange.Application.Tests;

/// <summary>The search on circuits with a formula, so that the answers can be checked.</summary>
public sealed class ParameterSearchTests
{
    private const int Limit = 300;

    private static async Task<(Trial Start, Trial Best, int Batches, int Simulations)> Run(SearchVariable[] variables, OptimizationGoal[] goals, Func<double[], double?[]> circuit, int limit = Limit, bool decibels = false)
    {
        var batches = 0;
        var search = new ParameterSearch(variables, goals, limit, sets =>
        {
            batches++;
            Assert.All(sets.Skip(batches == 1 ? sets.Count : 0), s => Assert.All(s.Zip(variables), v => Assert.InRange(v.First, v.Second.Min, v.Second.Max)));
            return Task.FromResult<IReadOnlyList<GoalValue[]>>([.. sets.Select(s => circuit(s).Select(v => new GoalValue(v, decibels)).ToArray())]);
        });
        var (start, best) = await search.RunAsync();
        Assert.InRange(search.Simulations, 1, limit);
        return (start, best, batches, search.Simulations);
    }

    private static double Cutoff(double r, double c) => 1 / (2 * Math.PI * r * c);

    private static OptimizationGoal CutoffAt(double target, double within = 1) => new(GoalQuantity.UpperCutoff, "V(out)", GoalComparison.Equal, target) { Within = within };

    private static SearchVariable Around(double start, PreferredValues values = PreferredValues.Any) => new(start, start / 100, start * 100, values);

    [Fact]
    public async Task One_value_reaches_one_target_in_a_few_runs()
    {
        var (start, best, batches, _) = await Run([Around(1e3)], [CutoffAt(10e3)], v => [Cutoff(v[0], 10e-9)]);

        Assert.False(start.IsMet);
        Assert.True(best.IsMet);
        Assert.Equal(1591.5, best.Values[0], 2.0);
        Assert.InRange(batches, 2, 12);
    }

    [Fact]
    public async Task With_a_choice_the_values_stay_close_to_what_they_were()
    {
        // Ten times lower: both go up about the square root of ten rather than one of them ten times.
        var (_, best, _, _) = await Run([Around(1e3), Around(100e-9)], [CutoffAt(159.15)], v => [Cutoff(v[0], v[1])]);

        Assert.True(best.IsMet);
        Assert.InRange(best.Values[0], 2.8e3, 3.6e3);
        Assert.InRange(best.Values[1], 280e-9, 360e-9);
    }

    [Fact]
    public async Task Several_goals_at_once()
    {
        // A series RLC: its resonance, and the damping from R.
        static double?[] Rlc(double[] v) => [1 / (2 * Math.PI * Math.Sqrt(v[1] * v[2])), Math.Sqrt(v[1] / v[2]) / v[0]];
        OptimizationGoal[] goals = [CutoffAt(25e3), new(GoalQuantity.Measurement, "q", GoalComparison.Equal, 5)];

        var (_, best, _, _) = await Run([Around(100), Around(1e-3), Around(100e-9)], goals, Rlc);

        Assert.True(best.IsMet);
        Assert.Equal(25e3, best.Results[0].Value!.Value, 250.0);
        Assert.Equal(5, best.Results[1].Value!.Value, 0.05);
    }

    [Fact]
    public async Task Values_from_a_series_are_chosen_together()
    {
        var (_, best, _, _) = await Run([Around(1e3, PreferredValues.E24), Around(10e-9, PreferredValues.E6)], [CutoffAt(10e3)], v => [Cutoff(v[0], v[1])]);

        Assert.True(best.IsMet);
        Assert.Contains(best.Values[0], PreferredSeries.Between(PreferredValues.E24, 10, 100e3));
        Assert.Contains(best.Values[1], PreferredSeries.Between(PreferredValues.E6, 0.1e-9, 1e-6));
    }

    [Fact]
    public async Task A_free_value_makes_up_for_one_from_a_series()
    {
        var (_, best, _, _) = await Run([Around(1e3), Around(10e-9, PreferredValues.E6)], [CutoffAt(9e3, within: 0.1)], v => [Cutoff(v[0], v[1])]);

        Assert.True(best.IsMet);
        Assert.Contains(best.Values[1], PreferredSeries.Between(PreferredValues.E6, 0.1e-9, 1e-6));
    }

    [Fact]
    public async Task When_the_series_has_no_match_the_closest_is_given()
    {
        var (_, best, _, _) = await Run([Around(1e3, PreferredValues.E6)], [CutoffAt(10e3)], v => [Cutoff(v[0], 10e-9)]);

        Assert.False(best.IsMet);
        Assert.Equal(1500, best.Values[0]);
    }

    [Fact]
    public async Task Limits_are_kept_and_a_limit_already_kept_changes_nothing()
    {
        OptimizationGoal[] goals =
        [
            new(GoalQuantity.Measurement, "delay", GoalComparison.AtMost, 1e-6),
            new(GoalQuantity.Measurement, "current", GoalComparison.AtMost, 10e-3),
        ];
        static double?[] Driver(double[] v) => [v[0] * 1e-9, 5 / v[0]];

        var (_, best, _, _) = await Run([Around(3e3)], goals, Driver);
        Assert.True(best.IsMet);
        Assert.InRange(best.Values[0], 500, 1000);

        var (start, same, _, simulations) = await Run([Around(700)], goals, Driver);
        Assert.Same(start, same);
        Assert.Equal(1, simulations);
    }

    [Fact]
    public async Task It_leaves_a_place_where_there_is_nothing_to_measure()
    {
        // The cutoff is outside the simulated frequencies at first, so nothing says which way to go.
        static double?[] InSweep(double[] v) => Cutoff(v[0], 10e-9) is var f and > 5e3 and < 50e3 ? [f] : [null];

        var (start, best, _, _) = await Run([Around(100e3)], [CutoffAt(10e3)], InSweep);

        Assert.Null(start.Results[0].Value);
        Assert.True(best.IsMet);
    }

    [Fact]
    public async Task It_leaves_a_dip_that_is_not_the_target()
    {
        // Between 1 and 3 the result turns back before it gets to 4; only above does it go there.
        static double?[] Wavy(double[] v) => [v[0] < 3 ? 2 + Math.Sin(v[0] * Math.PI / 2) : v[0] - 2];

        var (_, best, _, _) = await Run([new(0.9, 0, 10)], [new(GoalQuantity.Measurement, "m", GoalComparison.Equal, 4)], Wavy);

        Assert.True(best.IsMet);
        Assert.Equal(6, best.Values[0], 0.1);
    }

    [Fact]
    public async Task What_cannot_be_reached_ends_with_the_closest_value_within_the_limit()
    {
        var (_, best, _, simulations) = await Run([new(1e3, 900, 1100)], [CutoffAt(10e3)], v => [Cutoff(v[0], 10e-9)], limit: 150);

        Assert.False(best.IsMet);
        Assert.Equal(1100, best.Values[0], 1.0);
        Assert.True(simulations <= 150);
    }

    [Fact]
    public async Task The_answer_is_the_same_every_time()
    {
        var first = await Run([Around(1e3, PreferredValues.E12), Around(1e-9, PreferredValues.E12)], [CutoffAt(7e3)], v => [Cutoff(v[0], v[1])]);
        var second = await Run([Around(1e3, PreferredValues.E12), Around(1e-9, PreferredValues.E12)], [CutoffAt(7e3)], v => [Cutoff(v[0], v[1])]);

        Assert.Equal(first.Best.Values, second.Best.Values);
        Assert.Equal(first.Simulations, second.Simulations);
    }

    [Fact]
    public async Task A_value_outside_its_range_is_brought_into_it()
    {
        var (start, best, _, _) = await Run([new(10, 100, 10e3)], [new(GoalQuantity.Measurement, "m", GoalComparison.AtMost, 1e6)], v => [v[0]]);

        Assert.Equal(10, start.Values[0]);
        Assert.InRange(best.Values[0], 100, 10e3);
        Assert.True(best.IsMet);
    }

    [Fact]
    public async Task Decibels_with_a_target_of_zero()
    {
        var (_, best, _, _) = await Run([Around(1e3)], [new(GoalQuantity.GainAt, "V(out)", GoalComparison.Equal, 0) { At = 1e3 }], v => [20 * Math.Log10(v[0] / 4.7e3)], decibels: true);

        Assert.True(best.IsMet);
        Assert.Equal(4.7e3, best.Values[0], 47.0);
    }

    [Theory]
    [InlineData(PreferredValues.E6, 6)]
    [InlineData(PreferredValues.E12, 12)]
    [InlineData(PreferredValues.E24, 24)]
    [InlineData(PreferredValues.E96, 96)]
    public void A_series_has_as_many_values_per_decade_as_its_name(PreferredValues series, int count)
    {
        var values = PreferredSeries.Between(series, 1e3, 9.99e3);
        Assert.Equal(count, values.Length);
        Assert.Equal(1e3, values[0]);
        Assert.Contains(series == PreferredValues.E96 ? 4.75e3 : 4.7e3, values);
        Assert.Equal(values.Order(), values);
    }
}
