using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.IO;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.ViewModels;

/// <summary>The results of one profile's last run: its analyses as plots, and the dataset they read from.</summary>
public sealed class ProfileResults : IDisposable
{
    public ProfileResults(string profile, Dataset dataset, DateTimeOffset finished)
    {
        Profile = profile;
        Dataset = dataset;
        Finished = finished;
        var pyramids = new PyramidCache();
        Plots = [.. dataset.Plots.Select(p => new PlotViewModel(p, pyramids))];
    }

    public string Profile { get; }

    public Dataset Dataset { get; }

    public DateTimeOffset Finished { get; }

    public IReadOnlyList<PlotViewModel> Plots { get; }

    public void Dispose() => Dataset.Dispose();
}

/// <summary>
/// The simulation results beside the schematic (M4): the last results of the picked profile, plotted the way they
/// were last looked at. A re-run replaces the data and keeps the traces (and the plot's zoom); the traces are saved
/// per profile in the project file. Results older than the circuit or the profile are marked stale.
/// </summary>
public sealed partial class RunResultsViewModel : ObservableObject, IDisposable
{
    private readonly SchematicEditorViewModel _editor;
    private readonly RunViewModel _run;
    private readonly Dictionary<string, ProfileResults> _results = new(StringComparer.OrdinalIgnoreCase);
    private PlotViewModel? _watched;
    private bool _restoring;

    public RunResultsViewModel(SchematicEditorViewModel editor, RunViewModel run)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _run = run ?? throw new ArgumentNullException(nameof(run));
        run.RunFinished += (_, e) =>
        {
            if (e.Result.Dataset is { } dataset)
            {
                e.KeepsDataset = true;
                Show(e.Profile, dataset);
            }
            else
            {
                UpdateStale();
            }
        };
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SchematicEditorViewModel.Session))
            {
                // Another project: its results are not these.
                Clear();
            }
            else if (e.PropertyName is nameof(SchematicEditorViewModel.Sheet) or nameof(SchematicEditorViewModel.CanUndo))
            {
                Follow();
            }
        };
    }

    /// <summary>The picked profile's results; null before it has run in this session.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResults), nameof(Plots), nameof(HasSeveralPlots), nameof(Title))]
    public partial ProfileResults? Current { get; private set; }

    public bool HasResults => Current is not null;

    public IReadOnlyList<PlotViewModel> Plots => Current?.Plots ?? [];

    public bool HasSeveralPlots => Plots.Count > 1;

    [ObservableProperty]
    public partial PlotViewModel? SelectedPlot { get; set; }

    /// <summary>Which profile and when, such as "Transient, 14:02".</summary>
    public string Title => Current is { } results
        ? $"{results.Profile}, {results.Finished.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)}"
        : _editor.Session.ActiveProfile is { } profile ? $"{profile.Name}: not run yet" : "No simulation profile";

    /// <summary>The circuit or the profile changed since these results were made.</summary>
    [ObservableProperty]
    public partial bool IsStale { get; private set; }

    /// <summary>The profile whose results are shown: the picked one.</summary>
    public string? Profile => _editor.Session.ActiveProfile?.Name;

    /// <summary>Raised when the plot should fit its traces: results of another profile were shown.</summary>
    public event EventHandler? FitRequested;

    /// <summary>Shows new results of a profile, plotted like the ones they replace.</summary>
    public void Show(string profile, Dataset dataset)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(dataset);
        var results = new ProfileResults(profile, dataset, DateTimeOffset.Now);
        _results.Remove(profile, out var old);
        _results[profile] = results;

        var layout = _editor.Session.PlotLayoutOf(profile) ?? (old is null ? null : LayoutOf(old, SelectedPlotOf(old)));
        Restore(results, layout);
        if (string.Equals(profile, Profile, StringComparison.OrdinalIgnoreCase))
        {
            var wasShown = Current is not null && ReferenceEquals(Current, old);
            Current = results;
            SelectedPlot = results.Plots.FirstOrDefault(p => p.Name == layout?.Plot) ?? results.Plots.FirstOrDefault();
            if (!wasShown)
            {
                FitRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        old?.Dispose();
        UpdateStale();
    }

    private static PlotViewModel? SelectedPlotOf(ProfileResults results) => results.Plots.FirstOrDefault(p => p.Legend.Count > 0) ?? results.Plots.FirstOrDefault();

    private void Restore(ProfileResults results, PlotLayout? layout)
    {
        _restoring = true;
        try
        {
            var plot = results.Plots.FirstOrDefault(p => p.Name == layout?.Plot) ?? results.Plots.FirstOrDefault();
            if (plot is null)
            {
                return;
            }

            if (layout is null)
            {
                plot.PlotDefault();
                return;
            }

            if (plot.CanUseLogX)
            {
                plot.XLogarithmic = layout.XLogarithmic;
            }

            foreach (var name in layout.Vectors)
            {
                if (plot.Find(name) is { } vector)
                {
                    vector.IsPlotted = true;
                }
            }
        }
        finally
        {
            _restoring = false;
        }
    }

    private static PlotLayout? LayoutOf(ProfileResults results, PlotViewModel? plot) =>
        plot is null ? null : new PlotLayout(plot.Name, [.. plot.Legend.Select(v => v.Name)], plot.XLogarithmic);

    partial void OnSelectedPlotChanged(PlotViewModel? value)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnPlotChanged;
        }

        _watched = value;
        if (value is not null)
        {
            value.PropertyChanged += OnPlotChanged;
            SaveLayout();
        }
    }

    private void OnPlotChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlotViewModel.Traces) or nameof(PlotViewModel.XLogarithmic))
        {
            SaveLayout();
        }
    }

    /// <summary>Remembers the shown traces in the project, so the next run and the next session plot them again.</summary>
    private void SaveLayout()
    {
        if (_restoring || Current is not { } results || SelectedPlot is not { } plot || !results.Plots.Contains(plot))
        {
            return;
        }

        if (LayoutOf(results, plot) is { } layout && _editor.Session.FindProfile(results.Profile) is not null)
        {
            _editor.Session.SetPlotLayout(results.Profile, layout);
        }
    }

    /// <summary>Follows the picked profile and checks whether the results still match the circuit.</summary>
    private void Follow()
    {
        var profile = Profile;
        var results = profile is not null && _results.TryGetValue(profile, out var r) ? r : null;
        if (!ReferenceEquals(results, Current))
        {
            Current = results;
            SelectedPlot = results is null ? null : SelectedPlotOf(results);
            FitRequested?.Invoke(this, EventArgs.Empty);
        }

        OnPropertyChanged(nameof(Title));
        UpdateStale();
    }

    private void UpdateStale() =>
        IsStale = Current is { } results && _run.Runs.IsStale(_editor.Session, results.Profile);

    private void Clear()
    {
        Current = null;
        SelectedPlot = null;
        foreach (var results in _results.Values)
        {
            results.Dispose();
        }

        _results.Clear();
        IsStale = false;
        OnPropertyChanged(nameof(Title));
    }

    public void Dispose() => Clear();
}
