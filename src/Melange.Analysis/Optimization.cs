using System.Collections.Immutable;
using System.Globalization;
using Melange.Core.Diagnostics;
using Melange.Core.Units;

namespace Melange.Analysis;

/// <summary>The values a part is made in, which an optimizer has to choose from.</summary>
public enum PreferredValues
{
    /// <summary>Any value.</summary>
    Any,

    /// <summary>6 values per decade.</summary>
    E6,

    /// <summary>12 values per decade.</summary>
    E12,

    /// <summary>24 values per decade.</summary>
    E24,

    /// <summary>96 values per decade.</summary>
    E96,
}

/// <summary>A value the optimizer may change.</summary>
/// <param name="Name">A part with a number for its value (<c>R1</c>, or <c>X1:R1</c> in a block), or else a parameter defined with <c>.param</c>.</param>
/// <param name="Min">The smallest value to try; null for a tenth of what it is now.</param>
/// <param name="Max">The largest value to try; null for ten times what it is now.</param>
/// <param name="Values">The values it can have.</param>
public sealed record OptimizationVariable(string Name, double? Min = null, double? Max = null, PreferredValues Values = PreferredValues.Any);

/// <summary>What a goal is about.</summary>
public enum GoalQuantity
{
    /// <summary>A measurement of the profile, by its name.</summary>
    Measurement,

    /// <summary>Where a low-pass response has fallen to half power (-3 dB), in hertz.</summary>
    UpperCutoff,

    /// <summary>Where a high-pass response has risen to half power (-3 dB), in hertz.</summary>
    LowerCutoff,

    /// <summary>The gain at one frequency, in decibels.</summary>
    GainAt,

    /// <summary>The largest gain, in decibels.</summary>
    PeakGain,

    /// <summary>Where the gain crosses 0 dB, in hertz.</summary>
    UnityGain,

    /// <summary>Phase left at the unity gain, in degrees.</summary>
    PhaseMargin,

    /// <summary>Gain left where the phase crosses -180°, in decibels.</summary>
    GainMargin,
}

/// <summary>How a result compares with the target of a goal.</summary>
public enum GoalComparison
{
    Equal,
    AtMost,
    AtLeast,
}

/// <summary>Something the optimizer has to reach.</summary>
/// <param name="Quantity">What is looked at.</param>
/// <param name="Of">The measurement's name, or the signal or expression whose response is looked at (<c>V(out)</c>, <c>V(out)/V(in)</c>).</param>
/// <param name="Comparison">Whether the target is a value to hit or a limit.</param>
/// <param name="Target">The target, in the unit of the quantity.</param>
public sealed record OptimizationGoal(GoalQuantity Quantity, string Of, GoalComparison Comparison, double Target)
{
    /// <summary>The frequency of <see cref="GoalQuantity.GainAt"/>.</summary>
    public double? At { get; init; }

    /// <summary>How far off the target still counts as reached, in percent (<see cref="GoalComparison.Equal"/> only). In decibels, 1% is about 0.1 dB.</summary>
    public double Within { get; init; } = 1;

    public static bool IsFrequency(GoalQuantity quantity) => quantity is GoalQuantity.UpperCutoff or GoalQuantity.LowerCutoff or GoalQuantity.UnityGain;

    public static bool IsDecibels(GoalQuantity quantity) => quantity is GoalQuantity.GainAt or GoalQuantity.PeakGain or GoalQuantity.GainMargin;

    /// <summary>A result for this goal as text, such as <c>9.94 kHz</c> or <c>-3 dB</c>.</summary>
    /// <param name="value">The result, or null when there was none.</param>
    /// <param name="decibels">Whether a measurement is in decibels; the other quantities have a unit of their own.</param>
    public string Format(double? value, bool decibels = false) => value is not { } number ? "none"
        : IsFrequency(Quantity) ? EngineeringNotation.FormatDisplay(number, Unit.Hertz, 4)
        : IsDecibels(Quantity) || (Quantity == GoalQuantity.Measurement && decibels) ? $"{number.ToString("0.##", CultureInfo.InvariantCulture)} dB"
        : Quantity == GoalQuantity.PhaseMargin ? $"{number.ToString("0.#", CultureInfo.InvariantCulture)}°"
        : EngineeringNotation.FormatDisplay(number, null, 4);

    /// <summary>What is looked at, such as "Upper cutoff of V(out)".</summary>
    public string Subject => Quantity switch
    {
        GoalQuantity.Measurement => Of,
        GoalQuantity.UpperCutoff => $"Upper cutoff of {Of}",
        GoalQuantity.LowerCutoff => $"Lower cutoff of {Of}",
        GoalQuantity.GainAt => $"Gain of {Of} at {EngineeringNotation.FormatDisplay(At ?? double.NaN, Unit.Hertz)}",
        GoalQuantity.PeakGain => $"Peak gain of {Of}",
        GoalQuantity.UnityGain => $"Unity gain of {Of}",
        GoalQuantity.PhaseMargin => $"Phase margin of {Of}",
        _ => $"Gain margin of {Of}",
    };

    /// <summary>The target as text, such as "at most 20 Hz".</summary>
    public string Aim(bool decibels = false) => (Comparison switch { GoalComparison.AtMost => "at most ", GoalComparison.AtLeast => "at least ", _ => "" }) + Format(Target, decibels);
}

/// <summary>
/// What the optimizer changes for a profile, and what it has to reach. It says nothing about ordinary runs of the profile, so
/// problems with it do not keep those from running: see <see cref="Validate(SimulationProfile)"/>.
/// </summary>
public sealed record OptimizationSettings
{
    /// <summary>More values than this need too many simulations to find.</summary>
    public const int MaxVariables = 10;

    public const int MaxSimulationLimit = 10_000;

    public ImmutableArray<OptimizationVariable> Variables
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    public ImmutableArray<OptimizationGoal> Goals
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    /// <summary>How many sets of values to try at most.</summary>
    public int MaxSimulations { get; init; } = 300;

    public bool IsEmpty => Variables.IsEmpty && Goals.IsEmpty;

    public bool Equals(OptimizationSettings? other) =>
        other is not null && MaxSimulations == other.MaxSimulations && Variables.SequenceEqual(other.Variables) && Goals.SequenceEqual(other.Goals);

    public override int GetHashCode() => HashCode.Combine(MaxSimulations, Variables.Length, Goals.Length);

    /// <summary>What keeps the optimizer from starting, as far as the profile alone can tell.</summary>
    public IReadOnlyList<Diagnostic> Validate(SimulationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var diagnostics = new DiagnosticCollector();
        void Error(string message) => diagnostics.Error(AnalysisCodes.Optimization, message);

        if (Variables.IsEmpty)
        {
            Error("Add a part or parameter to change.");
        }

        if (Goals.IsEmpty)
        {
            Error("Add a goal to reach.");
        }

        if (Variables.Length > MaxVariables)
        {
            Error($"The optimizer can change at most {MaxVariables} values at once (there are {Variables.Length}).");
        }

        if (MaxSimulations is < 1 or > MaxSimulationLimit)
        {
            Error($"The number of simulations must be between 1 and {MaxSimulationLimit.ToString("N0", CultureInfo.InvariantCulture)} (it is {MaxSimulations}).");
        }

        foreach (var variable in Variables)
        {
            if (string.IsNullOrWhiteSpace(variable.Name))
            {
                Error("Name the part or parameter to change, such as R1.");
            }

            if (variable.Min is { } min && !double.IsFinite(min) || variable.Max is { } max && !double.IsFinite(max))
            {
                Error($"The range of {variable.Name} needs finite values.");
            }
            else if (variable.Min >= variable.Max)
            {
                Error($"The largest value of {variable.Name} must be above its smallest.");
            }
        }

        foreach (var twice in Variables.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && !string.IsNullOrWhiteSpace(g.Key)))
        {
            Error($"{twice.Key} is in the list of values to change more than once.");
        }

        foreach (var goal in Goals)
        {
            Validate(goal, profile, Error);
        }

        return diagnostics.ToList();
    }

    private static void Validate(OptimizationGoal goal, SimulationProfile profile, Action<string> error)
    {
        if (!Enum.IsDefined(goal.Quantity) || !Enum.IsDefined(goal.Comparison))
        {
            error("A goal has an unknown quantity or comparison.");
            return;
        }

        if (goal.Quantity == GoalQuantity.Measurement)
        {
            if (string.IsNullOrWhiteSpace(goal.Of))
            {
                error("A goal needs the name of a measurement; add one on the Measure tab.");
            }
            else if (!profile.Measurements.Any(m => string.Equals(m.Name, goal.Of, StringComparison.OrdinalIgnoreCase)))
            {
                error($"The profile has no measurement named {goal.Of}; add it on the Measure tab.");
            }
        }
        else
        {
            if (profile.Analysis is not (Ac or SParameters))
            {
                error("Cutoffs, gains and margins are read from a frequency response, so they need an AC analysis or S-parameters. Use a measurement for other analyses.");
            }

            if (string.IsNullOrWhiteSpace(goal.Of))
            {
                error(profile.Analysis is SParameters ? "A goal needs a signal, such as S21." : "A goal needs a signal, such as V(out).");
            }
        }

        if (!double.IsFinite(goal.Target))
        {
            error("A goal needs a finite target.");
        }
        else if (OptimizationGoal.IsFrequency(goal.Quantity) && goal.Target <= 0)
        {
            error("A target frequency must be above zero.");
        }

        if (goal.Quantity == GoalQuantity.GainAt && goal.At is not > 0)
        {
            error("A goal for the gain at a frequency needs that frequency.");
        }

        if (goal.Within is not (> 0 and <= 100))
        {
            error("How far a goal may be off must be above 0 and at most 100 percent.");
        }
    }
}
