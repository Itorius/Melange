using Melange.Results;
using Melange.Results.Digital;
using Melange.Results.Ngspice;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// The results of a run that goes on, with its digital signals. ngspice writes those when the run is over, so until then they have no
/// states; but they are there, so that they can be picked and stay picked.
/// </summary>
internal sealed class NgspiceLiveDigital(ILiveResults results, IReadOnlyList<NgspiceDigitalNet> nets) : ILiveResults
{
    /// <inheritdoc/>
    public Plot? Plot { get; private set; }

    /// <inheritdoc/>
    public bool IsUnsupported => results.IsUnsupported;

    /// <inheritdoc/>
    public bool IsFull => results.IsFull;

    /// <inheritdoc/>
    public bool Poll(CancellationToken cancellationToken = default)
    {
        if (!results.Poll(cancellationToken))
        {
            return false;
        }

        Plot = results.Plot is { Kind: AnalysisKind.Transient or AnalysisKind.Dc } plot && nets.Count > 0
            ? new Plot(plot.Name, plot.Kind, plot.Scale, plot.Vectors, plot.Steps, plot.IsComplex, plot.IsLogScale, plot.SettledCount)
            {
                Digital = [.. nets.Select(n => new DigitalSignal(n.Net, n.HighLevel, [.. plot.Steps.Select(_ => LogicWave.Empty)]))],
            }
            : results.Plot;
        return true;
    }
}
