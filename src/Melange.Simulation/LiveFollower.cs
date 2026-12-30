using System.Threading.Channels;
using Melange.Results;

namespace Melange.Simulation;

/// <summary>Reports the results of a run while the simulator writes them.</summary>
public static class LiveFollower
{
    /// <summary>Looks for new results until <paramref name="ended"/>, and reports them with how far the run is.</summary>
    /// <param name="results">What to look at.</param>
    /// <param name="path">The result file the run is going to leave.</param>
    /// <param name="request">The run, whose options say how often to look.</param>
    /// <param name="events">Where to report.</param>
    /// <param name="progress">How far the run is, by its plot so far.</param>
    /// <param name="ended">Cancelled when the simulator has ended.</param>
    public static async Task FollowAsync(ILiveResults results, string path, SimulationRequest request, ChannelWriter<SimulationEvent> events, Func<Plot, SimulationEvent.Progress> progress, CancellationToken ended)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(progress);
        var isOutOfMemory = false;
        using var timer = new PeriodicTimer(request.Options.LiveInterval);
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
        catch (OutOfMemoryException)
        {
            // The limit can be set higher than what this computer has. The run needs nothing of this.
            isOutOfMemory = true;
        }

        if (results.IsFull || isOutOfMemory)
        {
            events.TryWrite(new SimulationEvent.Progress(null, null));
            events.TryWrite(new SimulationEvent.LogLine($"The plot stops following the run {(isOutOfMemory ? "because the memory is full" : $"after {request.Options.LiveMaxBytes >> 20} MB of results")}. All of them are shown when the run ends.", LogLevel.Info));
        }
    }
}
