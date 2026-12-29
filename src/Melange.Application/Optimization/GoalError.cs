using Melange.Analysis;

namespace Melange.Application.Optimization;

/// <summary>A result that a goal is about.</summary>
/// <param name="Value">The value; null when the results do not have it, such as a cutoff outside the simulated frequencies.</param>
/// <param name="IsDecibels">Whether it is in decibels.</param>
public readonly record struct GoalValue(double? Value, bool IsDecibels = false);

/// <summary>How far results are from a goal, on a scale that is about the same for every kind of goal.</summary>
internal static class GoalError
{
    private const double PerDecibel = 0.1151292546497023; // ln(10)/20: 1% is about 0.09 dB

    /// <summary>What a missing result counts as: worse than any that is there.</summary>
    public const double Missing = 20;

    /// <summary>Whether the goal is reached.</summary>
    /// <param name="goal">The goal.</param>
    /// <param name="value">What came out.</param>
    /// <param name="start">What came out with the values the search started from, which gives a target of zero its scale.</param>
    public static bool IsMet(OptimizationGoal goal, GoalValue value, GoalValue start) =>
        value.Value is not { } v ? IsMetWithout(goal)
        : goal.Comparison switch
        {
            GoalComparison.AtMost => v <= goal.Target,
            GoalComparison.AtLeast => v >= goal.Target,
            _ => Math.Abs(Off(goal, value, start)) <= Tolerance(goal),
        };

    /// <summary>
    /// The error in multiples of the tolerance: zero at the target, and for a limit a little inside it, so that the
    /// search ends on the right side. Negative is below a target, or well within a limit. NaN when there is no result.
    /// </summary>
    public static double Signed(OptimizationGoal goal, GoalValue value, GoalValue start)
    {
        if (value.Value is null)
        {
            return IsMetWithout(goal) ? -1 : double.NaN;
        }

        var off = Off(goal, value, start) / Tolerance(goal);
        return goal.Comparison switch
        {
            GoalComparison.AtMost => off + 0.25,
            GoalComparison.AtLeast => 0.25 - off,
            _ => off,
        };
    }

    /// <summary>The part of <see cref="Signed"/> that counts: a limit that is kept is as good as one that is kept easily.</summary>
    public static double Counting(OptimizationGoal goal, double signed) =>
        double.IsNaN(signed) ? Missing / Tolerance(goal) : goal.Comparison == GoalComparison.Equal ? signed : Math.Max(signed, 0);

    /// <summary>A phase that never gets to -180° leaves more gain than any limit asks for.</summary>
    private static bool IsMetWithout(OptimizationGoal goal) => goal is { Quantity: GoalQuantity.GainMargin, Comparison: GoalComparison.AtLeast };

    private static double Tolerance(OptimizationGoal goal) => goal.Within / 100;

    private static double Off(OptimizationGoal goal, GoalValue value, GoalValue start)
    {
        var v = value.Value!.Value;
        if (value.IsDecibels)
        {
            return (v - goal.Target) * PerDecibel;
        }

        if (OptimizationGoal.IsFrequency(goal.Quantity) && v > 0)
        {
            return Math.Log(v / goal.Target);
        }

        var scale = goal.Target != 0 ? Math.Abs(goal.Target) : start.Value is { } s and not 0 ? Math.Abs(s) : 1;
        var relative = (v - goal.Target) / scale;

        // Near the target it is the relative error; far from it the logarithm keeps one wild result from ruling the rest.
        return Math.Sign(relative) * Math.Log(1 + Math.Abs(relative));
    }
}
