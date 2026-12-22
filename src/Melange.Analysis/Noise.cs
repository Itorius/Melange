using Melange.Core.Diagnostics;
using Melange.Core.Units;

namespace Melange.Analysis;

/// <summary>Small-signal noise analysis (<c>.noise</c>): the noise at an output, and what it amounts to at the input.</summary>
/// <param name="Output">Where the noise is measured: <c>V(out)</c>, or <c>V(a,b)</c> between two nets.</param>
/// <param name="Source">The input the noise is referred to: a voltage or current source, by designator.</param>
/// <param name="Sweep">How the frequencies are spaced.</param>
/// <param name="Points">Points per decade or octave, or in total for a linear sweep.</param>
/// <param name="Start">The first frequency.</param>
/// <param name="Stop">The last frequency.</param>
public sealed record Noise(string Output, string Source, AcSweepType Sweep, int Points, Frequency Start, Frequency Stop) : SimulationAnalysis
{
    internal override void Validate(DiagnosticCollector diagnostics)
    {
        if (Nets(Output) is null)
        {
            diagnostics.Error(AnalysisCodes.NoiseOutput, $"The noise output must be a voltage such as V(out) or V(a,b) (it is '{Output}').");
        }

        if (string.IsNullOrWhiteSpace(Source) || Source.Any(char.IsWhiteSpace))
        {
            diagnostics.Error(AnalysisCodes.NoiseSource, "Noise analysis needs an input source, such as V1.");
        }

        Ac.ValidateSweep(diagnostics, Sweep, Points, Start, Stop);
    }

    /// <summary>The one or two nets of an output such as <c>V(out)</c>; null when it is written in another way.</summary>
    public static IReadOnlyList<string>? Nets(string? output)
    {
        var text = (output ?? "").Trim();
        if (!text.StartsWith("V(", StringComparison.OrdinalIgnoreCase) || !text.EndsWith(')'))
        {
            return null;
        }

        var nets = text[2..^1].Split(',', StringSplitOptions.TrimEntries);
        return nets.Length <= 2 && nets.All(n => n.Length > 0 && !n.Any(c => char.IsWhiteSpace(c) || c is '(' or ')')) ? nets : null;
    }
}
