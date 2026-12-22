using Melange.Application;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>Results shown while the run goes on (M8): the plot grows until the run ends and the complete results take its place.</summary>
public sealed partial class RunResultsViewModel
{
    /// <summary>Drawing a run with many steps takes time on the UI thread, so it is done less often.</summary>
    private static readonly TimeSpan ManyStepsInterval = TimeSpan.FromSeconds(1);

    private const int ManySteps = 20;

    private RunLiveEventArgs? _next;
    private bool _growing;

    /// <summary>Whether the shown results are of a run that goes on.</summary>
    public bool IsLive => Current?.State == ResultsState.Running;

    /// <summary>Whether the shown results are of a run that was cancelled or failed on the way.</summary>
    public bool IsUnfinished => Current?.State == ResultsState.Unfinished;

    /// <summary>Raised when the first results of a run of the picked profile are shown.</summary>
    public event EventHandler? LiveShown;

    private void OnLive(RunLiveEventArgs e)
    {
        _next = e;
        if (!_growing)
        {
            _ = FollowRunAsync();
        }
    }

    /// <summary>Shows the newest results, one after the other: those that come while the plot still reads are skipped.</summary>
    private async Task FollowRunAsync()
    {
        _growing = true;
        try
        {
            while (_next is { } e)
            {
                _next = null;
                if (ShowLive(e) is not { } plot)
                {
                    continue;
                }

                do
                {
                    await plot.Loaded.ConfigureAwait(true);
                    await Task.Delay(plot.Steps.Count > ManySteps ? ManyStepsInterval : TimeSpan.FromMilliseconds(20)).ConfigureAwait(true);
                }
                while (!plot.CanGrow);
            }
        }
        finally
        {
            _growing = false;
        }
    }

    private PlotViewModel? ShowLive(RunLiveEventArgs e)
    {
        var data = e.Data;
        if (_results.TryGetValue(e.Profile, out var shown) && shown.State == ResultsState.Running && shown.Dataset.Path == data.Path)
        {
            shown.Plots[0].Grow(data.Plot);
            return shown.Plots[0];
        }

        if (_editor.Session.Folder is not { } folder || !IsIn(RunHistory.RunsFolder(folder), data.Path))
        {
            // Another project was opened since the run started.
            return null;
        }

        Show(e.Profile, new Dataset(data.Path, "", [data.Plot]), data.Netlist.SourceMap, data.Netlist.Tolerance, ResultsState.Running, data.XRange);
        var results = _results[e.Profile];
        if (ReferenceEquals(results, Current))
        {
            LiveShown?.Invoke(this, EventArgs.Empty);
        }

        return results.Plots[0];
    }

    private static bool IsIn(string folder, string path) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The run ended. When it left no results to open, what was plotted of it stays.</summary>
    private void EndLive()
    {
        _next = null;
        foreach (var results in _results.Values.Where(r => r.State == ResultsState.Running))
        {
            results.State = ResultsState.Unfinished;
            results.Plots[0].EndLive();
        }

        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(IsUnfinished));
        OnPropertyChanged(nameof(Title));
        UpdateStale();
    }

    /// <summary>Complete results take the place of those shown during the run: they are looked at the same way.</summary>
    private void ContinueLive(ProfileResults live, ProfileResults complete)
    {
        _restoring = true;
        try
        {
            if (complete.Plots.FirstOrDefault(p => p.Name == live.Plots[0].Name) is { } plot)
            {
                plot.Continue(live.Plots[0]);
            }
        }
        finally
        {
            _restoring = false;
        }
    }
}
