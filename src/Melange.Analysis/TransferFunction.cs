using Melange.Core.Diagnostics;

namespace Melange.Analysis;

/// <summary>
/// Small-signal transfer function at the operating point (<c>.tf</c>): the gain from a source to an output, with the input and the output resistance.
/// </summary>
/// <param name="Output">A voltage, <c>V(out)</c> or <c>V(a,b)</c> between two nets, or the current of a voltage source, <c>I(V2)</c>.</param>
/// <param name="Source">The input: a voltage or current source, by designator.</param>
public sealed record TransferFunction(string Output, string Source) : SimulationAnalysis
{
    public override bool HasSignals => false;

    /// <summary>The source whose current is the output; null when the output is not a current.</summary>
    public string? OutputSource => SourceOf(Output);

    internal override void Validate(DiagnosticCollector diagnostics)
    {
        if (!IsOutput(Output))
        {
            diagnostics.Error(AnalysisCodes.TransferFunctionOutput, $"The output of a transfer function must be a voltage such as V(out) or V(a,b), or the current of a voltage source such as I(V2) (it is '{Output}').");
        }

        if (string.IsNullOrWhiteSpace(Source) || Source.Any(char.IsWhiteSpace))
        {
            diagnostics.Error(AnalysisCodes.TransferFunctionSource, "A transfer function needs an input source, such as V1.");
        }
    }

    /// <summary>Whether the text has the form of an output.</summary>
    internal static bool IsOutput(string? output) => Noise.Nets(output) is not null || SourceOf(output) is not null;

    private static string? SourceOf(string? output)
    {
        var text = (output ?? "").Trim();
        return text.StartsWith("I(", StringComparison.OrdinalIgnoreCase) && text.EndsWith(')') && text[2..^1].Trim() is { Length: > 0 } name && !name.Any(c => char.IsWhiteSpace(c) || c is '(' or ')' or ',') ? name : null;
    }
}
