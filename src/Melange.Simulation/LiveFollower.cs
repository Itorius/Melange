using System.Threading.Channels;
using Melange.Results;

namespace Melange.Simulation;

/// <summary>Reports the results of a run while the simulator writes them.</summary>
public static class LiveFollower
{
    /// <summary>How often the results are looked at.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    /// <summary>Looks for new results until <paramref name="ended"/>, and reports them with how far the run is.</summary>
    /// <param name="results">What to look at.</param>
    /// <param name="path">The result file the run is going to leave.</param>
    /// <param name="request">The run.</param>
    /// <param name="events">Where to report.</param>
    /// <param name="progress">How far the run is, by its plot so far.</param>
    /// <param name="ended">Cancelled when the simulator has ended.</param>
    /// <param name="maxBytes">The limit of <paramref name="results"/>, for the message that it was reached.</param>
    public static async Task FollowAsync(ILiveResults results, string path, SimulationRequest request, ChannelWriter<SimulationEvent> events, Func<Plot, SimulationEvent.Progress> progress, long maxBytes, CancellationToken ended)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(progress);
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (!results.IsUnsupported && !results.IsFull && await timer.WaitForNextTickAsync(ended).ConfigureAwait(false))
            {
                if (results.Poll(ended) && results.Plot is { } plot)
                {
                    events.TryWrite(new SimulationEvent.LiveData(path, plot, request.Netlist, request.Options.Extent?.RangeOf(plot)));
                    events.TryWrite(progress(plot));
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (results.IsFull)
        {
            events.TryWrite(new SimulationEvent.Progress(null, null));
            events.TryWrite(new SimulationEvent.LogLine($"The plot stops following the run after {maxBytes >> 20} MB of results. All of them are shown when the run ends.", LogLevel.Info));
        }
    }
}
