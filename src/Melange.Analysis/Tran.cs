using Melange.Core.Diagnostics;
using Melange.Core.Units;

namespace Melange.Analysis;

/// <summary>Transient analysis (<c>.tran</c>).</summary>
/// <remarks>
/// SPICE's <c>.tran Tstep Tstop [Tstart [Tmax]]</c> is positional; when <see cref="Start"/> or
/// <see cref="MaxStep"/> is set without <see cref="Step"/>, writers print a step of 0, which
/// lets the simulator choose.
/// </remarks>
/// <param name="Stop">End time of the simulation.</param>
/// <param name="Step">Suggested print step, or null to let the simulator choose.</param>
/// <param name="Start">Time from which data is saved, or null for zero.</param>
/// <param name="MaxStep">Largest internal time step, or null to let the simulator choose.</param>
/// <param name="UseInitialConditions">Skip the initial operating point and start from the given initial conditions (<c>uic</c>).</param>
/// <param name="Startup">Start with every independent source at zero and ramp them up in the first 20 µs (LTspice's <c>startup</c>).</param>
public sealed record Tran(
    Time Stop,
    Time? Step = null,
    Time? Start = null,
    Time? MaxStep = null,
    bool UseInitialConditions = false,
    bool Startup = false) : SimulationAnalysis
{
    internal override void Validate(DiagnosticCollector diagnostics)
    {
        if (!(Stop.Value > 0) || !double.IsFinite(Stop.Value))
        {
            diagnostics.Error(AnalysisCodes.TranStop, $"The stop time must be greater than zero (it is {Stop}).");
        }

        if (Step is { } step && (!(step.Value > 0) || !double.IsFinite(step.Value)))
        {
            diagnostics.Error(AnalysisCodes.TranStep, $"The time step must be greater than zero (it is {step}).");
        }

        if (Start is { } start && (!(start.Value >= 0) || !(start < Stop)))
        {
            diagnostics.Error(AnalysisCodes.TranStart, $"The start time must be at least zero and before the stop time (it is {start}, stop is {Stop}).");
        }

        if (MaxStep is { } maxStep && (!(maxStep.Value > 0) || !double.IsFinite(maxStep.Value)))
        {
            diagnostics.Error(AnalysisCodes.TranMaxStep, $"The maximum time step must be greater than zero (it is {maxStep}).");
        }
    }
}
