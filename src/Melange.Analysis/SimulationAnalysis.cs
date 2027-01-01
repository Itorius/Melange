using Melange.Core.Diagnostics;

namespace Melange.Analysis;

/// <summary>
/// The primary analysis of a simulation profile: a typed record with units, which each
/// netlist dialect prints in its own syntax (04-netlisting.md, "Analysis model").
/// </summary>
public abstract record SimulationAnalysis
{
    private protected SimulationAnalysis()
    {
    }

    /// <summary>
    /// Whether the results are the voltages and currents of the circuit, which a profile can choose from to save. Others, such as a
    /// noise analysis, have results of their own.
    /// </summary>
    public virtual bool HasSignals => true;

    /// <summary>Checks the settings; an empty result means the analysis can be netlisted.</summary>
    public IReadOnlyList<Diagnostic> Validate()
    {
        var diagnostics = new DiagnosticCollector();
        Validate(diagnostics);
        return diagnostics.ToList();
    }

    internal abstract void Validate(DiagnosticCollector diagnostics);
}

/// <summary>DC operating point (<c>.op</c>).</summary>
public sealed record OperatingPoint : SimulationAnalysis
{
    internal override void Validate(DiagnosticCollector diagnostics)
    {
    }
}
