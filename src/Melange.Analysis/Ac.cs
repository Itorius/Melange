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

    internal override void Validate(DiagnosticCollector diagnostics)
    {
        if (!Enum.IsDefined(Sweep))
        {
            diagnostics.Error(AnalysisCodes.AcSweep, $"'{Sweep}' is not an AC sweep type.");
        }

        if (Points is < 1 or > MaxPoints)
        {
            diagnostics.Error(AnalysisCodes.AcPoints, $"The number of points must be between 1 and {MaxPoints:N0} (it is {Points}).");
        }

        // A logarithmic sweep cannot start at 0 Hz; a linear one can.
        var startValid = Sweep == AcSweepType.Linear ? Start.Value >= 0 : Start.Value > 0;
        if (!startValid || !double.IsFinite(Start.Value))
        {
            var bound = Sweep == AcSweepType.Linear ? "at least zero" : "greater than zero for a logarithmic sweep";
            diagnostics.Error(AnalysisCodes.AcStart, $"The start frequency must be {bound} (it is {Start}).");
        }
        else if (!(Stop >= Start) || !double.IsFinite(Stop.Value))
        {
            diagnostics.Error(AnalysisCodes.AcStop, $"The stop frequency must not be below the start frequency (start {Start}, stop {Stop}).");
        }
    }
}
