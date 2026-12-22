using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Core;
using Melange.IO;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Schematic;

namespace Melange.App.ViewModels;

/// <summary>The results of one profile's last run: its analyses as plots, and the dataset they read from.</summary>
public sealed class ProfileResults : IDisposable
{
    public ProfileResults(string profile, Dataset dataset, DateTimeOffset finished, SourceMap? sourceMap = null)
    {
        Profile = profile;
        Dataset = dataset;
        Finished = finished;
        SourceMap = sourceMap ?? SourceMap.Empty;
        var pyramids = new PyramidCache();
        Plots = [.. dataset.Plots.Select(p => new PlotViewModel(p, pyramids))];
    }

    public string Profile { get; }

    public Dataset Dataset { get; }

    public DateTimeOffset Finished { get; }

    /// <summary>How the run's netlist maps back to the schematic: its nodes to nets, its elements to parts.</summary>
    public SourceMap SourceMap { get; }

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
                Show(e.Profile, dataset, e.Result.Netlist.Artifact.SourceMap);
            }
            else
            {
                UpdateStale();
            }
        };
        editor.ProbeRequested += (_, id) =>
        {
            if (Probe(id) is { } why)
            {
                editor.ShowError(why);
            }
            else
            {
                editor.ClearError();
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
    [NotifyPropertyChangedFor(nameof(HasResults), nameof(Plots), nameof(HasSeveralPlots), nameof(Title), nameof(Measurements), nameof(HasMeasurements))]
    public partial ProfileResults? Current { get; private set; }

    /// <summary>The run's measurements (<c>.meas</c>), a row per measurement and step.</summary>
    public IReadOnlyList<MeasurementRow> Measurements => Current is { } results
        ? MeasurementRow.From(results.Dataset.Measurements, results.Plots.FirstOrDefault(p => p.HasScale)?.Plot)
        : [];

    public bool HasMeasurements => Current?.Dataset.Measurements.Count > 0;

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

    /// <summary>Raised when something was probed on the schematic and its trace plotted; the window shows the results.</summary>
    public event EventHandler? Probed;

    /// <summary>
    /// Shows new results of a profile, plotted like the ones they replace. With the run's source map, vectors are
    /// named after the user's nets and parts, and the schematic can be probed.
    /// </summary>
    public void Show(string profile, Dataset dataset, SourceMap? sourceMap = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(dataset);
        var results = new ProfileResults(profile, dataset, DateTimeOffset.Now, sourceMap);
        foreach (var plot in results.Plots)
        {
            plot.Rename(name => DisplayNameOf(results.SourceMap, name));
        }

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

            plot.StackedAxes = layout.StackedAxes;
            plot.RestoreExpressions(layout.Expressions);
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
        plot is null ? null : new PlotLayout(plot.Name, [.. plot.Legend.Select(v => v.Name)], plot.XLogarithmic) { Expressions = [.. plot.Expressions], StackedAxes = plot.StackedAxes };

    partial void OnSelectedPlotChanged(PlotViewModel? value)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnPlotChanged;
            _watched.HoveredVector = null;
        }

        _editor.TraceHighlight = null;

        _watched = value;
        if (value is not null)
        {
            value.PropertyChanged += OnPlotChanged;
            SaveLayout();
        }
    }

    private void OnPlotChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlotViewModel.Traces) or nameof(PlotViewModel.XLogarithmic) or nameof(PlotViewModel.StackedAxes) or nameof(PlotViewModel.Expressions))
        {
            SaveLayout();
        }
        else if (e.PropertyName == nameof(PlotViewModel.HoveredVector))
        {
            _editor.TraceHighlight = sender is PlotViewModel { HoveredVector: { } name } plot ? ObjectsOf(plot.Find(name)?.References ?? [name]) : null;
        }
    }

    /// <summary>
    /// Plots what <paramref name="id"/> carries in the shown results (cross-probing): a wire, label or port plots its
    /// net's voltage, a part its current.
    /// </summary>
    /// <returns>Why nothing could be plotted, for the status line; null when a trace was plotted.</returns>
    public string? Probe(ObjectId id)
    {
        if (Current is not { } results)
        {
            return Profile is { } profile ? $"Run {profile} first (F5), then probe." : "Add a simulation profile and run it first, then probe.";
        }

        var plot = SelectedPlot is { HasScale: true } selected ? selected : results.Plots.FirstOrDefault(p => p.HasScale);
        if (plot is null)
        {
            return $"{results.Profile} has no curves to plot; probe a transient, AC or DC sweep.";
        }

        var map = results.SourceMap;
        string? vector;
        switch (_editor.Sheet?.Find(id))
        {
            case Wire or NetLabel or Port:
                if (_editor.Checks?.NetOf(id) is not { } net)
                {
                    return null;
                }

                if (net.IsGround)
                {
                    return "That is ground: 0 V by definition.";
                }

                var node = map.Nodes.Values.FirstOrDefault(n => n.Net == net.Key)?.Node ?? net.Name;
                vector = plot.Find($"V({node})")?.Name;
                if (vector is null)
                {
                    return $"These results have no voltage for {net.Name}. Run again (F5) to include it.";
                }

                break;
            case ComponentInstance component:
                var element = map.Elements.Values.FirstOrDefault(e => e.Component == id)?.Element;
                if (element is null)
                {
                    return _editor.Checks?.Connectivity.NetsOf(id) is { Length: > 0 } nets && nets.All(n => n.IsGround)
                        ? "That is ground: 0 V by definition."
                        : $"{component.Designator} was not in the netlist of this run. Run again (F5).";
                }

                // A subcircuit has a current per pin (Ix(X1:OUT)); its first pin stands for it.
                vector = plot.Find($"I({element})")?.Name
                    ?? plot.Vectors.FirstOrDefault(v => v.Name.StartsWith($"Ix({element}:", StringComparison.OrdinalIgnoreCase))?.Name;
                if (vector is null)
                {
                    return $"These results have no current for {component.Designator}.";
                }

                break;
            default:
                return null;
        }

        SelectedPlot = plot;
        plot.Find(vector)!.IsPlotted = true;
        Probed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    /// <summary>The schematic objects several vectors are about (those of an expression); null for none.</summary>
    private HashSet<ObjectId>? ObjectsOf(IReadOnlyList<string> vectors)
    {
        var objects = vectors.SelectMany(v => ObjectsOf(v) ?? (IEnumerable<ObjectId>)[]).ToHashSet();
        return objects.Count > 0 ? objects : null;
    }

    /// <summary>The schematic objects a vector is about: its net's wires and labels, or its part; null for none.</summary>
    public IReadOnlySet<ObjectId>? ObjectsOf(string vector)
    {
        if (Current is not { } results || Split(vector) is not (var kind, var inner))
        {
            return null;
        }

        var map = results.SourceMap;
        if (kind.Equals("V", StringComparison.OrdinalIgnoreCase))
        {
            if (map.NodeOf(inner) is not { } node || _editor.Checks?.Connectivity.FindNet(node.Net) is not { } net)
            {
                return null;
            }

            // A net of pins alone has no wires to light; light its parts instead.
            return net.Objects.Length > 0 ? net.Objects.ToHashSet() : net.Pins.Select(p => p.Component).ToHashSet();
        }

        return kind.StartsWith('I') && map.ComponentOf(inner.Split(':')[0]) is { } part && _editor.Sheet?.Find(part) is not null
            ? new HashSet<ObjectId> { part }
            : null;
    }

    /// <summary>A vector's name in the user's names: <c>V(n001)</c> as <c>V(Vin+)</c>, <c>I(R_1)</c> as <c>I(1)</c>; null to keep it.</summary>
    private string? DisplayNameOf(SourceMap map, string vector)
    {
        if (Split(vector) is not (var kind, var inner))
        {
            return null;
        }

        if (kind.Equals("V", StringComparison.OrdinalIgnoreCase))
        {
            return map.NodeOf(inner) is { } node && !string.Equals(node.DisplayName, node.Node, StringComparison.Ordinal)
                ? $"{kind}({node.DisplayName})"
                : null;
        }

        var parts = inner.Split(':', 2);
        return kind.StartsWith('I') && map.ComponentOf(parts[0]) is { } id && _editor.Sheet?.Find(id) is ComponentInstance component &&
            !string.Equals(component.Designator, parts[0], StringComparison.OrdinalIgnoreCase)
            ? $"{kind}({component.Designator}{(parts.Length > 1 ? ":" + parts[1] : "")})"
            : null;
    }

    /// <summary><c>V(out)</c> as ("V", "out"); null for a name of another shape.</summary>
    private static (string Kind, string Inner)? Split(string vector)
    {
        var open = vector.IndexOf('(', StringComparison.Ordinal);
        return open > 0 && vector.EndsWith(')') && vector.IndexOf(',', StringComparison.Ordinal) < 0
            ? (vector[..open], vector[(open + 1)..^1])
            : null;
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
        _editor.TraceHighlight = null;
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
