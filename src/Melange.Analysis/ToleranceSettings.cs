using System.Globalization;
using Melange.Core.Diagnostics;

namespace Melange.Analysis;

/// <summary>How the values of parts are chosen within their tolerances.</summary>
public enum ToleranceMode
{
    /// <summary>At random, a new set for every run.</summary>
    MonteCarlo,

    /// <summary>Every combination of highest and lowest values.</summary>
    WorstCase,
}

/// <summary>How random values are spread within a tolerance.</summary>
public enum ToleranceDistribution
{
    /// <summary>Every value within the limits is as likely.</summary>
    Uniform,

    /// <summary>Values near the nominal one are likelier: the limits are at three standard deviations, and nothing lies beyond.</summary>
    Normal,
}

/// <summary>
/// Repeats a profile's analysis with the values of resistors, capacitors and inductors moved within their tolerances
/// (docs/architecture/04-netlisting.md, "Tolerance runs"). The first run has the nominal values.
/// </summary>
/// <param name="Mode">Random values, or every combination of limits.</param>
public sealed record ToleranceSettings(ToleranceMode Mode)
{
    /// <summary>More runs than this make the netlist and the results unreasonably large.</summary>
    public const int MaxRuns = 1000;

    /// <summary>With more parts than this, worst case would need more than <see cref="MaxRuns"/> runs or so.</summary>
    public const int MaxWorstCaseParts = 10;

    /// <summary>The number of random runs, besides the nominal one (<see cref="ToleranceMode.MonteCarlo"/> only).</summary>
    public int Runs { get; init; } = 100;

    /// <summary>Where the random values start: the same seed gives the same values (<see cref="ToleranceMode.MonteCarlo"/> only).</summary>
    public int Seed { get; init; } = 1;

    /// <summary>How the random values are spread (<see cref="ToleranceMode.MonteCarlo"/> only).</summary>
    public ToleranceDistribution Distribution { get; init; }

    /// <summary>The tolerance in percent of resistors that do not set their own; null keeps them exact.</summary>
    public double? Resistors { get; init; } = 1;

    /// <summary>The tolerance in percent of capacitors that do not set their own; null keeps them exact.</summary>
    public double? Capacitors { get; init; } = 10;

    /// <summary>The tolerance in percent of inductors that do not set their own; null keeps them exact.</summary>
    public double? Inductors { get; init; } = 20;

    /// <summary>Whether a tolerance in percent can be used: a part cannot lose all of its value.</summary>
    public static bool IsPercent(double percent) => percent is >= 0 and < 100;

    internal void Validate(DiagnosticCollector diagnostics)
    {
        if (!Enum.IsDefined(Mode) || !Enum.IsDefined(Distribution))
        {
            diagnostics.Error(AnalysisCodes.Tolerance, "The tolerance runs have an unknown mode or distribution.");
        }

        if (Mode == ToleranceMode.MonteCarlo && Runs is < 1 or > MaxRuns)
        {
            diagnostics.Error(AnalysisCodes.Tolerance, $"The number of tolerance runs must be between 1 and {MaxRuns.ToString("N0", CultureInfo.InvariantCulture)} (it is {Runs}).");
        }

        foreach (var (what, percent) in new[] { ("resistors", Resistors), ("capacitors", Capacitors), ("inductors", Inductors) })
        {
            if (percent is { } p && !IsPercent(p))
            {
                diagnostics.Error(AnalysisCodes.Tolerance, $"The tolerance of {what} must be at least 0 and below 100 percent (it is {p.ToString("G6", CultureInfo.InvariantCulture)}).");
            }
        }
    }
}
