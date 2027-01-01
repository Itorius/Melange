using Melange.Core.Diagnostics;
using Melange.Core.Units;

namespace Melange.Analysis;

/// <summary>
/// Small-signal S-parameters between the RF ports of the circuit over frequency (<c>.sp</c>). The ports are parts on the sheet, so
/// the analysis does not name them.
/// </summary>
/// <param name="Sweep">How the frequencies are spaced; not a list.</param>
/// <param name="Points">Points per decade or octave, or in total for a linear sweep.</param>
/// <param name="Start">The first frequency.</param>
/// <param name="Stop">The last frequency.</param>
/// <param name="Noise">Whether to work out the noise figure too, which needs exactly two ports.</param>
public sealed record SParameters(AcSweepType Sweep, int Points, Frequency Start, Frequency Stop, bool Noise = false) : SimulationAnalysis
{
    public override bool HasSignals => false;

    internal override void Validate(DiagnosticCollector diagnostics)
    {
        if (Sweep == AcSweepType.List)
        {
            diagnostics.Error(AnalysisCodes.AcSweep, "S-parameters need a sweep by decade, by octave or linear, not a list of frequencies.");
            return;
        }

        Ac.ValidateSweep(diagnostics, Sweep, Points, Start, Stop, []);
    }
}
