using System.Collections.ObjectModel;
using Melange.Application;
using Melange.Netlist;
using Melange.Results;
using Melange.Simulation;

namespace Melange.App.ViewModels;

/// <summary>
/// Results the user opened instead of the picked profile's last ones: a run kept in the project, or a result file. They
/// stay until the profile runs again, another profile is picked or something else is opened.
/// </summary>
public sealed partial class ResultsViewModel
{
    private readonly ObservableCollection<ProfileResults> _files = [];
    private ProfileResults? _opened;
    private ProfileResults? _earlier;
    private string? _followed;
    private int _opening;

    /// <summary>
    /// What a run's netlist would be if it was made of the open project now, given by the window; its
    /// names are used when the circuit is still the one that ran. Null when it cannot be made.
    /// </summary>
    public Func<RunRecord, NetlistArtifact?>? NetlistNow { get; set; }

    /// <summary>The result files that are open, in the order they were opened.</summary>
    public ReadOnlyObservableCollection<ProfileResults> Files => field ??= new(_files);

    /// <summary>What was opened and is shown instead of the picked profile's last results; null for none.</summary>
    public ProfileResults? Opened
    {
        get => _opened;
        private set
        {
            if (!ReferenceEquals(_opened, value))
            {
                _opened = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The folder of the run that is shown; null for a file or when nothing is shown.</summary>
    public string? ShownRunFolder => Current is { Source: not ResultsSource.File } results ? Path.GetDirectoryName(Path.GetFullPath(results.Dataset.Path)) : null;

    /// <summary>Shows a result file. It stays open until it is closed or another project is opened.</summary>
    public void OpenFile(Dataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var results = new ProfileResults(Path.GetFileName(dataset.Path), dataset, DateTimeOffset.Now) { Source = ResultsSource.File };
        SelectedPlotOf(results)?.PlotDefault();
        var known = _files.FirstOrDefault(f => SamePath(f.Dataset.Path, dataset.Path));
        if (known is null)
        {
            _files.Add(results);
        }
        else
        {
            _files[_files.IndexOf(known)] = results;
        }

        ShowOpened(results);
        known?.Dispose();
    }

    /// <summary>Shows a file that is open already.</summary>
    public void ShowFile(ProfileResults file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (_files.Contains(file))
        {
            ShowOpened(file);
        }
    }

    /// <summary>Closes a result file.</summary>
    public void CloseFile(ProfileResults file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (_files.Remove(file))
        {
            Leave(file);
            file.Dispose();
        }
    }

    /// <summary>Whether a profile's last results of this session are there to show.</summary>
    public bool HasLast(string profile) => _results.ContainsKey(profile);

    /// <summary>Shows a profile's last results; false when it has not run in this session.</summary>
    public bool ShowLast(string profile)
    {
        if (!_results.TryGetValue(profile, out var results))
        {
            return false;
        }

        ShowOpened(results);
        return true;
    }

    /// <summary>Shows a run kept in the project.</summary>
    /// <returns>Why it could not be shown; null when it is, or when something else was opened meanwhile.</returns>
    public Task<string?> OpenRunAsync(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var opened = ReadRunAsync(run);
        RunOpened = opened;
        return opened;
    }

    /// <summary>Completes when the run opened last is shown or could not be (for tests).</summary>
    public Task RunOpened { get; private set; } = Task.CompletedTask;

    private async Task<string?> ReadRunAsync(RunRecord run)
    {
        var opening = ++_opening;
        if (_results.Values.FirstOrDefault(r => IsOf(run, r.Dataset)) is { } last)
        {
            ShowOpened(last);
            return null;
        }

        if (_earlier is not null && IsOf(run, _earlier.Dataset))
        {
            ShowOpened(_earlier);
            return null;
        }

        if (run.Info.Raw is not [var raw, ..] || OpenResults is not { } open)
        {
            return "The run left no results.";
        }

        var session = _editor.Session;
        Dataset dataset;
        try
        {
            dataset = await open(raw).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or RawFormatException or UnauthorizedAccessException)
        {
            return e.Message;
        }

        if (opening != _opening || !ReferenceEquals(session, _editor.Session))
        {
            dataset.Dispose();
            return null;
        }

        var netlist = SameCircuit(run);
        var results = new ProfileResults(run.Profile, dataset, run.Info.Started, netlist?.SourceMap, netlist?.Tolerance)
        {
            Source = ResultsSource.EarlierRun,
            State = run.Info.Status == RunStatus.Succeeded ? ResultsState.Complete : ResultsState.Unfinished,
        };
        NameVectors(results);
        Restore(results, _editor.Session.PlotLayoutOf(run.Profile));
        if (results.Plots.Count > 0 && results.Plots.All(p => p.Legend.Count == 0))
        {
            // Nothing that is plotted now was in that run.
            results.Plots[0].PlotDefault();
        }

        var before = _earlier;
        _earlier = results;
        ShowOpened(results);
        before?.Dispose();
        return null;
    }

    /// <summary>The netlist of the open project when its parts are those of the run, so its names are the run's names too.</summary>
    private NetlistArtifact? SameCircuit(RunRecord run)
    {
        try
        {
            return run.Info.Netlist is { } file && NetlistNow?.Invoke(run) is { } now && RunHistory.Compare(File.ReadAllText(file), now.Text).Elements.Count == 0 ? now : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void ShowOpened(ProfileResults results)
    {
        Opened = results.Source == ResultsSource.LastRun && string.Equals(results.Profile, Profile, StringComparison.OrdinalIgnoreCase) ? null : results;
        ShowCurrent(results);
        OnPropertyChanged(nameof(Title));
        UpdateStale();
        ResultsOpened?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when the user opened results; the window shows them.</summary>
    public event EventHandler? ResultsOpened;

    /// <summary>Goes back to the picked profile's results when <paramref name="results"/> were shown.</summary>
    private void Leave(ProfileResults results)
    {
        if (ReferenceEquals(_opened, results))
        {
            Opened = null;
        }

        if (ReferenceEquals(Current, results))
        {
            Follow();
        }
    }

    /// <summary>Closes the files of a run that is about to be deleted.</summary>
    private void ReleaseOpened(RunRecord run)
    {
        if (_earlier is { } earlier && IsOf(run, earlier.Dataset))
        {
            _earlier = null;
            Leave(earlier);
            earlier.Dispose();
        }

        foreach (var (profile, results) in _results.Where(r => r.Value.State != ResultsState.Running && IsOf(run, r.Value.Dataset)).ToList())
        {
            _results.Remove(profile);
            Leave(results);
            results.Dispose();
        }
    }

    private void ClearOpened()
    {
        _opening++;
        Opened = null;
        _earlier?.Dispose();
        _earlier = null;
        foreach (var file in _files)
        {
            file.Dispose();
        }

        _files.Clear();
        _followed = Profile;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
