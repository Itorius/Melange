using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Schematic.Editing;

namespace Melange.Application.Optimization;

public enum OptimizationStatus
{
    /// <summary>Every goal is reached.</summary>
    Reached,

    /// <summary>The goals are not all reached; the values are the closest that were found.</summary>
    Closest,

    /// <summary>It was stopped; the values are the best until then.</summary>
    Cancelled,

    /// <summary>It could not start: the diagnostics say why.</summary>
    Failed,
}

/// <summary>A value before and after.</summary>
/// <param name="Name">The part or parameter.</param>
/// <param name="Unit">The unit, when it has one.</param>
/// <param name="Before">The value in the schematic.</param>
/// <param name="After">The value found.</param>
public sealed record OptimizedValue(string Name, Unit? Unit, double Before, double After)
{
    public string BeforeText => EngineeringNotation.FormatDisplay(Before, Unit);

    public string AfterText => EngineeringNotation.FormatDisplay(After, Unit);
}

/// <summary>What a goal is about, before and after.</summary>
/// <param name="Goal">The goal.</param>
/// <param name="Before">The result with the values in the schematic.</param>
/// <param name="After">The result with the values found.</param>
/// <param name="IsMet">Whether the values found reach it.</param>
public sealed record OptimizedGoal(OptimizationGoal Goal, GoalValue Before, GoalValue After, bool IsMet)
{
    public string BeforeText => Goal.Format(Before.Value, Before.IsDecibels);

    public string AfterText => Goal.Format(After.Value, After.IsDecibels);

    /// <summary>The target, such as "at most 20 Hz".</summary>
    public string TargetText => Goal.Aim(After.IsDecibels || Before.IsDecibels);
}

/// <summary>How far the optimizer is.</summary>
/// <param name="Simulations">How many sets of values it has simulated.</param>
/// <param name="GoalsMet">How many goals the best of them reaches.</param>
/// <param name="Goals">How many there are.</param>
public sealed record OptimizationProgress(int Simulations, int GoalsMet, int Goals);

/// <summary>What the optimizer found.</summary>
/// <param name="Status">How it ended.</param>
/// <param name="Values">The values, in the order of the settings; empty when it failed.</param>
/// <param name="Goals">The goals, in the order of the settings; empty when it failed.</param>
/// <param name="Simulations">How many sets of values were simulated.</param>
/// <param name="Edit">Gives the schematic the values found; null when they are the ones it has.</param>
/// <param name="Diagnostics">What went wrong.</param>
public sealed record OptimizationResult(
    OptimizationStatus Status,
    IReadOnlyList<OptimizedValue> Values,
    IReadOnlyList<OptimizedGoal> Goals,
    int Simulations,
    SchematicEdit? Edit,
    IReadOnlyList<Diagnostic> Diagnostics);
