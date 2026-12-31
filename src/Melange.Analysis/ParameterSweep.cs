using System.Collections.Immutable;
using System.Globalization;
using Melange.Core.Diagnostics;

namespace Melange.Analysis;

/// <summary>What a <see cref="ParameterSweep"/> changes from run to run.</summary>
public enum SweepTargetKind
{
    /// <summary>A parameter defined with <c>.param</c> (<c>.step param R 1k 10k 1k</c>).</summary>
    Parameter,

    /// <summary>The value of an independent voltage or current source, by designator (<c>.step V1 1 5 1</c>).</summary>
    Source,
}

/// <summary>How the values of a <see cref="ParameterSweep"/> are chosen.</summary>
public enum SweepSpacing
{
    /// <summary>From <see cref="ParameterSweep.Start"/> to <see cref="ParameterSweep.Stop"/> in steps of <see cref="ParameterSweep.Increment"/>.</summary>
    Linear,

    /// <summary><see cref="ParameterSweep.PointsPerInterval"/> points per decade from start to stop (<c>dec</c>).</summary>
    Decade,

    /// <summary><see cref="ParameterSweep.PointsPerInterval"/> points per octave from start to stop (<c>oct</c>).</summary>
    Octave,

    /// <summary>The values in <see cref="ParameterSweep.Values"/>, in order (<c>list</c>).</summary>
    List,
}

/// <summary>
/// One sweep of a profile (SPICE's <c>.step</c>): the whole analysis is repeated for each value.
/// A profile can nest up to <see cref="SimulationProfile.MaxSweeps"/> of them.
/// </summary>
/// <param name="Kind">Whether <paramref name="Target"/> is a parameter or a source.</param>
/// <param name="Target">The parameter's name, or the source's designator such as <c>V1</c>, or <see cref="DcSweep.Temperature"/>.</param>
/// <param name="Spacing">How the values are chosen.</param>
public sealed record ParameterSweep(SweepTargetKind Kind, string Target, SweepSpacing Spacing)
{
    /// <summary>More runs than this is almost certainly a mistake.</summary>
    public const long MaxRuns = 100_000;

    /// <summary>Whether the temperature is swept, in a circuit without a part of that name.</summary>
    public bool IsTemperature => Kind == SweepTargetKind.Source && string.Equals(Target, DcSweep.Temperature, StringComparison.OrdinalIgnoreCase);

    /// <summary>First value (all spacings but <see cref="SweepSpacing.List"/>).</summary>
    public double Start { get; init; }

    /// <summary>Last value, reached if the increment divides the range (all spacings but <see cref="SweepSpacing.List"/>).</summary>
    public double Stop { get; init; }

    /// <summary>Step between values; negative to sweep down (<see cref="SweepSpacing.Linear"/> only).</summary>
    public double Increment { get; init; }

    /// <summary>Points per decade or octave (<see cref="SweepSpacing.Decade"/> and <see cref="SweepSpacing.Octave"/> only).</summary>
    public int PointsPerInterval { get; init; }

    /// <summary>The values to use, in order (<see cref="SweepSpacing.List"/> only).</summary>
    public ImmutableArray<double> Values
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    /// <summary>A linear sweep from <paramref name="start"/> to <paramref name="stop"/>.</summary>
    public static ParameterSweep Linear(SweepTargetKind kind, string target, double start, double stop, double increment) =>
        new(kind, target, SweepSpacing.Linear) { Start = start, Stop = stop, Increment = increment };

    /// <summary>A logarithmic sweep with <paramref name="points"/> per decade or octave.</summary>
    public static ParameterSweep Logarithmic(SweepTargetKind kind, string target, SweepSpacing spacing, double start, double stop, int points)
    {
        if (spacing is not (SweepSpacing.Decade or SweepSpacing.Octave))
        {
            throw new ArgumentOutOfRangeException(nameof(spacing), spacing, "A logarithmic sweep is by decade or by octave.");
        }

        return new(kind, target, spacing) { Start = start, Stop = stop, PointsPerInterval = points };
    }

    /// <summary>A sweep over the given values, in order.</summary>
    public static ParameterSweep List(SweepTargetKind kind, string target, IEnumerable<double> values) =>
        new(kind, target, SweepSpacing.List) { Values = [.. values] };

    /// <summary>How many runs the sweep produces, or null when the settings are invalid.</summary>
    public long? RunCount
    {
        get
        {
            switch (Spacing)
            {
                case SweepSpacing.List:
                    return Values.IsEmpty || Values.Any(v => !double.IsFinite(v)) ? null : Values.Length;
                case SweepSpacing.Linear:
                    if (!double.IsFinite(Start) || !double.IsFinite(Stop) || !double.IsFinite(Increment) || Increment == 0)
                    {
                        return null;
                    }

                    var steps = (Stop - Start) / Increment;
                    if (steps < 0 || steps + 1 > MaxRuns)
                    {
                        return null;
                    }

                    // Tolerate rounding, so 0..1 in steps of 0.1 is 11 runs, as for DC sweeps.
                    return (long)Math.Floor(steps * (1 + 1e-12) + 1e-12) + 1;
                case SweepSpacing.Decade or SweepSpacing.Octave:
                    if (!(Start > 0) || !(Stop >= Start) || !double.IsFinite(Stop) || PointsPerInterval < 1)
                    {
                        return null;
                    }

                    var intervals = Math.Log(Stop / Start) / Math.Log(Spacing == SweepSpacing.Decade ? 10 : 2);
                    var runs = Math.Floor(intervals * PointsPerInterval * (1 + 1e-12) + 1e-12) + 1;
                    return runs > MaxRuns ? null : (long)runs;
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// The value of a sweep that can have only one: a list of one value, or a range that stops where it starts. Null for other
    /// sweeps, also for a range smaller than its increment, because LTspice always runs the stop value too.
    /// </summary>
    public double? OnlyValue => RunCount != 1 ? null : Spacing == SweepSpacing.List ? Values[0] : Start.Equals(Stop) ? Start : null;

    /// <summary>The value of each run, in order; empty when the settings are invalid.</summary>
    public IEnumerable<double> RunValues()
    {
        for (var i = 0L; i < (RunCount ?? 0); i++)
        {
            yield return Spacing switch
            {
                SweepSpacing.List => Values[(int)i],
                SweepSpacing.Linear => Rounded(Start + (i * Increment)),
                _ => Rounded(Start * Math.Pow(Spacing == SweepSpacing.Decade ? 10 : 2, (double)i / PointsPerInterval)),
            };
        }

        // Without the noise of binary fractions, so that 3 * 0.1 is 0.3.
        static double Rounded(double value) => double.Parse(value.ToString("G14", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    internal void Validate(DiagnosticCollector diagnostics, string profileName)
    {
        var what = $"The sweep of {(string.IsNullOrWhiteSpace(Target) ? "an unnamed target" : Target)} in profile '{profileName}'";
        if (!Enum.IsDefined(Kind))
        {
            diagnostics.Error(AnalysisCodes.SweepTarget, $"'{Kind}' is not a sweep target kind.");
        }

        if (string.IsNullOrWhiteSpace(Target) || !IsIdentifier(Target))
        {
            diagnostics.Error(AnalysisCodes.SweepTarget, $"'{Target}' is not a parameter or source name; use letters, digits and underscores, starting with a letter.");
        }

        switch (Spacing)
        {
            case SweepSpacing.List:
                if (Values.IsEmpty)
                {
                    diagnostics.Error(AnalysisCodes.SweepValues, $"{what} needs at least one value.");
                }
                else if (Values.Any(v => !double.IsFinite(v)))
                {
                    diagnostics.Error(AnalysisCodes.SweepValues, $"{what} has a value that is not a finite number.");
                }
                else if (Values.Length > MaxRuns)
                {
                    diagnostics.Error(AnalysisCodes.SweepValues, $"{what} has more than {MaxRuns:N0} values.");
                }

                break;
            case SweepSpacing.Linear:
                if (!double.IsFinite(Start) || !double.IsFinite(Stop))
                {
                    diagnostics.Error(AnalysisCodes.SweepRange, $"{what} needs finite start and stop values.");
                }
                else if (!double.IsFinite(Increment) || Increment == 0)
                {
                    diagnostics.Error(AnalysisCodes.SweepIncrement, $"{what} needs a non-zero increment (it is {Format(Increment)}).");
                }
                else if (Stop != Start && Math.Sign(Stop - Start) != Math.Sign(Increment))
                {
                    diagnostics.Error(AnalysisCodes.SweepIncrement, $"{what} moves away from its stop value: going from {Format(Start)} to {Format(Stop)} needs a {(Stop > Start ? "positive" : "negative")} increment.");
                }
                else if (RunCount is null)
                {
                    diagnostics.Error(AnalysisCodes.SweepRuns, $"{what} would make more than {MaxRuns:N0} runs; check the increment.");
                }

                break;
            case SweepSpacing.Decade or SweepSpacing.Octave:
                if (!(Start > 0) || !double.IsFinite(Start))
                {
                    diagnostics.Error(AnalysisCodes.SweepRange, $"{what} is logarithmic, so its start value must be greater than zero (it is {Format(Start)}).");
                }
                else if (!(Stop >= Start) || !double.IsFinite(Stop))
                {
                    diagnostics.Error(AnalysisCodes.SweepRange, $"{what} must not stop below its start value (start {Format(Start)}, stop {Format(Stop)}).");
                }
                else if (PointsPerInterval < 1)
                {
                    diagnostics.Error(AnalysisCodes.SweepIncrement, $"{what} needs at least one point per {(Spacing == SweepSpacing.Decade ? "decade" : "octave")}.");
                }
                else if (RunCount is null)
                {
                    diagnostics.Error(AnalysisCodes.SweepRuns, $"{what} would make more than {MaxRuns:N0} runs.");
                }

                break;
            default:
                diagnostics.Error(AnalysisCodes.SweepSpacing, $"'{Spacing}' is not a sweep spacing.");
                break;
        }
    }

    public bool Equals(ParameterSweep? other) =>
        other is not null &&
        Kind == other.Kind &&
        string.Equals(Target, other.Target, StringComparison.Ordinal) &&
        Spacing == other.Spacing &&
        Start.Equals(other.Start) &&
        Stop.Equals(other.Stop) &&
        Increment.Equals(other.Increment) &&
        PointsPerInterval == other.PointsPerInterval &&
        Values.SequenceEqual(other.Values);

    public override int GetHashCode() => HashCode.Combine(Kind, Target, Spacing, Start, Stop, Increment, PointsPerInterval, Values.Length);

    internal static bool IsIdentifier(string name) =>
        name.Length > 0 && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string Format(double value) => value.ToString("G6", CultureInfo.InvariantCulture);
}
