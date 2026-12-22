using Melange.Core.Diagnostics;
using Melange.Core.Units;

namespace Melange.Analysis;

/// <summary>How the points of an AC sweep are spaced.</summary>
public enum AcSweepType
{
    /// <summary><see cref="Ac.Points"/> points per decade (<c>dec</c>).</summary>
    Decade,

    /// <summary><see cref="Ac.Points"/> points per octave (<c>oct</c>).</summary>
    Octave,

    /// <summary><see cref="Ac.Points"/> points in total, evenly spaced (<c>lin</c>).</summary>
    Linear,
}

/// <summary>Small-signal AC analysis (<c>.ac</c>).</summary>
public sealed record Ac(AcSweepType Sweep, int Points, Frequency Start, Frequency Stop) : SimulationAnalysis
{
    /// <summary>More points (per decade, per octave or in total) than this is almost certainly a mistake.</summary>
    public const int MaxPoints = 1_000_000;

    internal override void Validate(DiagnosticCollector diagnostics) => ValidateSweep(diagnostics, Sweep, Points, Start, Stop);

    /// <summary>Checks a frequency sweep, which noise analysis has too.</summary>
    internal static void ValidateSweep(DiagnosticCollector diagnostics, AcSweepType sweep, int points, Frequency start, Frequency stop)
    {
        if (!Enum.IsDefined(sweep))
        {
            diagnostics.Error(AnalysisCodes.AcSweep, $"'{sweep}' is not an AC sweep type.");
        }

        if (points is < 1 or > MaxPoints)
        {
            diagnostics.Error(AnalysisCodes.AcPoints, $"The number of points must be between 1 and {MaxPoints:N0} (it is {points}).");
        }

        // A logarithmic sweep cannot start at 0 Hz; a linear one can.
        var startValid = sweep == AcSweepType.Linear ? start.Value >= 0 : start.Value > 0;
        if (!startValid || !double.IsFinite(start.Value))
        {
            var bound = sweep == AcSweepType.Linear ? "at least zero" : "greater than zero for a logarithmic sweep";
            diagnostics.Error(AnalysisCodes.AcStart, $"The start frequency must be {bound} (it is {start}).");
        }
        else if (!(stop >= start) || !double.IsFinite(stop.Value))
        {
            diagnostics.Error(AnalysisCodes.AcStop, $"The stop frequency must not be below the start frequency (start {start}, stop {stop}).");
        }
    }
}
