using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Application;
using Melange.Core;
using Melange.IO;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.Expressions;
using Melange.Results.Measurements;
using Melange.Results.Spectra;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Hierarchy;

namespace Melange.App.ViewModels;

/// <summary>How much of a run its results show.</summary>
public enum ResultsState
{
    Complete,

    /// <summary>The run goes on and there is more to come.</summary>
    Running,

    /// <summary>The run was cancelled or failed; the results stop where it did.</summary>
    Unfinished,
}

/// <summary>Where results come from.</summary>
public enum ResultsSource
{
    /// <summary>The last run of a profile in this session.</summary>
    LastRun,

    /// <summary>A run kept in the project, opened again.</summary>
    EarlierRun,

    /// <summary>A result file that is not one of the project's runs.</summary>
    File,
}

/// <summary>The results of one run or file: its analyses as plots, and the dataset they read from.</summary>
public sealed class ProfileResults : IDisposable
{
    public ProfileResults(string profile, Dataset dataset, DateTimeOffset finished, SourceMap? sourceMap = null, ToleranceRuns? tolerance = null)
    {
        Profile = profile;
        Dataset = dataset;
        Finished = finished;
        SourceMap = sourceMap ?? SourceMap.Empty;
        var pyramids = new PyramidCache();
        Plots = [.. dataset.Plots.Select(p => new PlotViewModel(p, pyramids) { Tolerance = tolerance, PortImpedances = dataset.PortImpedances })];
    }

    /// <summary>The profile that ran; the file's name for a result file.</summary>
    public string Profile { get; }

    public ResultsSource Source { get; internal init; }

    public ResultsState State { get; internal set; }

    public Dataset Dataset { get; }

    public DateTimeOffset Finished { get; }

    /// <summary>How the run's netlist maps back to the schematic: its nodes to nets, its elements to parts.</summary>
    public SourceMap SourceMap { get; internal set; }

    public IReadOnlyList<PlotViewModel> Plots { get; }

    public void Dispose() => Dataset.Dispose();
}

/// <summary>
/// The one results view: the last results of the picked profile, plotted the way they were last looked at, or an
/// earlier run or a result file the user opened (see <c>ResultsViewModel.Opened.cs</c>). A re-run replaces the data and
/// keeps the traces (and the plot's zoom); the traces are saved per profile in the project file. Results older than the
/// circuit or the profile are marked stale.
/// </summary>
public sealed partial class ResultsViewModel : ObservableObject, IDisposable
{
    private readonly SchematicEditorViewModel _editor;
    private readonly RunViewModel _run;
    private readonly Dictionary<string, ProfileResults> _results = new(StringComparer.OrdinalIgnoreCase);
    private PlotViewModel? _watched;
    private bool _restoring;

    /// <summary>The nets and parts renamed since the run began: its results have the old names.</summary>
    private readonly List<NamePairs> _renamedDuringRun = [];

    public ResultsViewModel(SchematicEditorViewModel editor, RunViewModel run)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _run = run ?? throw new ArgumentNullException(nameof(run));
        _followed = Profile;
        run.RunFinished += (_, e) =>
        {
            if (e.Result.Dataset is { } dataset)
            {
                e.KeepsDataset = true;
                Show(e.Profile, dataset, e.Result.Netlist.Artifact.SourceMap, e.Result.Netlist.Artifact.Tolerance, e.Result.IsPartial ? ResultsState.Unfinished : ResultsState.Complete);
            }
            else
            {
                UpdateStale();
            }
        };
        run.RunLive += (_, e) => OnLive(e);
        run.RunEnded += (_, _) =>
        {
            EndLive();
            _renamedDuringRun.Clear();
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
        editor.NamesChanged += (_, e) => FollowNames(e.Renamed);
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

    /// <summary>The results that are shown: the opened ones, else the picked profile's; null before it has run in this session.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResults), nameof(Plots), nameof(HasSeveralPlots), nameof(Title), nameof(Measurements), nameof(HasMeasurements), nameof(Spreads), nameof(HasSpreads), nameof(CanCompare), nameof(IsLive), nameof(IsUnfinished), nameof(StatusText))]
    public partial ProfileResults? Current { get; private set; }

    /// <summary>The run's measurements (<c>.meas</c>), a row per measurement and step.</summary>
    public IReadOnlyList<MeasurementRow> Measurements => Current is { } results
        ? MeasurementRow.From(results.Dataset.Measurements, results.Plots.FirstOrDefault(p => p.HasScale)?.Plot, [.. _comparedResults.Select(r => r.Dataset.Measurements)])
        : [];

    /// <summary>The measurements of a tolerance analysis over all its runs, a row each; empty for other results.</summary>
    public IReadOnlyList<SpreadRow> Spreads => HasSpreads ? SpreadRow.From(Current!.Dataset.Measurements) : [];

    public bool HasSpreads => HasMeasurements && Current!.Dataset.Plots.Any(p => p.IsStepped && p.Steps.All(s => s.Parameters.Keys.Any(PlotViewModel.IsRunNumber)));

    public bool HasMeasurements => Current?.Dataset.Measurements.Count > 0;

    public bool HasResults => Current is not null;

    public IReadOnlyList<PlotViewModel> Plots => Current?.Plots ?? [];

    public bool HasSeveralPlots => Plots.Count > 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedAnalysis), nameof(StatusText))]
    public partial PlotViewModel? SelectedPlot { get; set; }

    /// <summary>The one of <see cref="Plots"/> that is shown, as itself or as its spectrum.</summary>
    public PlotViewModel? SelectedAnalysis
    {
        get => SelectedPlot?.Waveform;
        set
        {
            if (value is not null && !ReferenceEquals(value, SelectedAnalysis))
            {
                SelectedPlot = value;
            }
        }
    }

    /// <summary>Which profile and when, such as "Transient, 14:02".</summary>
    public string Title => Current is { } results
        ? results.Source == ResultsSource.File ? results.Profile
            : results.State == ResultsState.Running ? $"{results.Profile}, running"
            : results.Source == ResultsSource.EarlierRun ? $"{results.Profile}, {ComparisonChoice.When(results.Finished)}"
            : $"{results.Profile}, {results.Finished.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)}"
        : _editor.Session.ActiveProfile is { } profile ? $"{profile.Name}: not run yet" : "No simulation profile";

    /// <summary>One line for the status bar: what is shown; null for nothing.</summary>
    public string? StatusText => Current is null ? null
        : SelectedPlot is not { } plot ? Title
        : $"{Title} · {plot.Name} · {plot.Plot.Vectors.Count + plot.Plot.Digital.Count} {(plot.Plot.Vectors.Count + plot.Plot.Digital.Count == 1 ? "vector" : "vectors")}";

    /// <summary>The circuit or the profile changed since these results were made.</summary>
    [ObservableProperty]
    public partial bool IsStale { get; private set; }

    /// <summary>The picked profile, whose last results are shown unless others were opened.</summary>
    public string? Profile => _editor.Session.ActiveProfile?.Name;

    /// <summary>Raised when the plot should fit its traces: results of another profile were shown.</summary>
    public event EventHandler? FitRequested;

    /// <summary>Raised when something was probed on the schematic and its trace plotted; the window shows the results.</summary>
    public event EventHandler? Probed;

    /// <summary>
    /// Shows new results of a profile, plotted like the ones they replace. With the run's source map, vectors are
    /// named after the user's nets and parts, and the schematic can be probed.
    /// </summary>
    public void Show(string profile, Dataset dataset, SourceMap? sourceMap = null, ToleranceRuns? tolerance = null, ResultsState state = ResultsState.Complete, (double From, double To)? xRange = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(dataset);
        sourceMap = _renamedDuringRun.Aggregate(sourceMap, (map, names) => map?.WithNames(names.Nets, names.Parts));
        var results = new ProfileResults(profile, dataset, DateTimeOffset.Now, sourceMap, tolerance) { State = state };
        if (state == ResultsState.Running)
        {
            results.Plots[0].Follow(xRange);
        }

        NameVectors(results);
        _results.Remove(profile, out var old);
        _results[profile] = results;

        var layout = _editor.Session.PlotLayoutOf(profile) ?? (old is null ? null : LayoutOf(SelectedPlotOf(old)));
        Restore(results, layout);
        if (old?.State == ResultsState.Running)
        {
            ContinueLive(old, results);
        }

        var isPicked = string.Equals(profile, Profile, StringComparison.OrdinalIgnoreCase);
        if (old is not null && ReferenceEquals(_opened, old))
        {
            Opened = isPicked ? null : results;
        }
        else if (isPicked && old?.State != ResultsState.Running)
        {
            // A new run is what the user wants to see now; but what was opened while it ran stays.
            Opened = null;
        }

        if (ReferenceEquals(_opened, results) || (_opened is null && isPicked))
        {
            var wasShown = Current is not null && ReferenceEquals(Current, old);
            Current = results;
            SelectedPlot = ShownPlot(results, layout);
            if (!wasShown)
            {
                FitRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        old?.Dispose();
        ListComparisons();
        UpdateStale();
    }

    private static void NameVectors(ProfileResults results)
    {
        foreach (var plot in results.Plots)
        {
            plot.Rename(name => DisplayNameOf(results.SourceMap, name, plot.Plot.Kind == AnalysisKind.Noise));
        }
    }

    /// <summary>
    /// Nets or parts have other names now: shows the results there are under those too, so that measurements, expressions and what is
    /// plotted go on without another run. A result file is of some other circuit and keeps its names.
    /// </summary>
    private void FollowNames(NamePairs names)
    {
        if (_run.IsRunning)
        {
            _renamedDuringRun.Add(names);
        }

        _restoring = true; // the session has changed the saved names itself
        try
        {
            foreach (var results in _results.Values.Append(_opened).Append(_earlier).OfType<ProfileResults>().Where(r => r.Source != ResultsSource.File).Distinct())
            {
                results.SourceMap = results.SourceMap.WithNames(names.Nets, names.Parts);
                foreach (var plot in results.Plots)
                {
                    plot.RenameInTexts(name => DisplayNameOf(results.SourceMap, name, plot.Plot.Kind == AnalysisKind.Noise), names.In);
                }
            }

            if (Current?.Source != ResultsSource.File && SelectedPlot is { } shown && !ReferenceEquals(shown, shown.Waveform))
            {
                shown.RenameInTexts(name => shown.Waveform.Find(name)?.DisplayName, names.In);
            }
        }
        finally
        {
            _restoring = false;
        }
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

            if (results.Source != ResultsSource.File)
            {
                foreach (var each in results.Plots.Where(p => p.HasScale))
                {
                    each.SetNamedExpressions(NamedExpressions);
                }
            }

            if (layout is null)
            {
                plot.PlotDefault();
                return;
            }

            if (plot.CanUseLogX && layout.Spectrum is null)
            {
                plot.XLogarithmic = layout.XLogarithmic;
            }

            plot.StackedAxes = layout.StackedAxes;
            plot.IsNyquist = layout.Nyquist;
            plot.RestoreExpressions(layout.Expressions);
            foreach (var name in layout.Vectors)
            {
                if (plot.FindSaved(name) is { } vector)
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

    /// <summary>The plot a layout asks for: one of the results, or its spectrum.</summary>
    private PlotViewModel? ShownPlot(ProfileResults results, PlotLayout? layout)
    {
        var plot = results.Plots.FirstOrDefault(p => p.Name == layout?.Plot) ?? results.Plots.FirstOrDefault();
        if (plot is null || layout?.Spectrum is not { } saved || !plot.CanShowSpectrum)
        {
            return plot;
        }

        _restoring = true;
        try
        {
            var spectrum = plot.ShowSpectrum(new SpectrumSettings(Enum.TryParse<SpectrumWindow>(saved.Window, out var window) ? window : default, saved.Start, saved.Stop, saved.Fundamental));
            spectrum.CopyTraces(plot);
            spectrum.XLogarithmic = layout.XLogarithmic;
            return spectrum;
        }
        finally
        {
            _restoring = false;
        }
    }

    /// <summary>What a layout calls a trace: by the user's names of nets and parts, which stay right when one is renamed.</summary>
    private static string SavedName(VectorItemViewModel item) => item.IsExpression ? item.Name : item.DisplayName;

    /// <summary>The traces of a plot; null for a table of values, which has none, so a sweep made of it later plots the default.</summary>
    private static PlotLayout? LayoutOf(PlotViewModel? plot) =>
        plot is not { HasScale: true } ? null : new PlotLayout(plot.Waveform.Name, [.. plot.Legend.Concat(plot.Waveform.Legend.Where(v => v.Vector.Kind == VectorKind.Digital && !plot.Legend.Contains(v))).Select(SavedName)], plot.XLogarithmic)
        {
            Expressions = [.. plot.Expressions.Where(e => ExpressionNames.Split(e).Name is null)],
            StackedAxes = plot.StackedAxes,
            Nyquist = plot.ShowsNyquist,
            Spectrum = plot.Spectrum?.Settings is { } s ? new SpectrumLayout(s.Window.ToString(), s.Start, s.Stop, s.Fundamental) : null,
        };

    partial void OnSelectedPlotChanged(PlotViewModel? value)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnPlotChanged;
            _watched.Replaced -= OnPlotReplaced;
            _watched.ExpressionRenamed -= OnExpressionRenamed;
            _watched.HoveredVector = null;
        }

        _editor.TraceHighlight = null;

        _watched = value;
        if (value is not null)
        {
            value.PropertyChanged += OnPlotChanged;
            value.Replaced += OnPlotReplaced;
            value.ExpressionRenamed += OnExpressionRenamed;
            SaveLayout();
        }
    }

    /// <summary>The project's named expressions, as text.</summary>
    private IReadOnlyList<string> NamedExpressions => [.. _editor.Session.Project.Expressions.Select(e => ExpressionNames.Join(e.Name, e.Formula))];

    private void OnExpressionRenamed(object? sender, ExpressionRenamedEventArgs e)
    {
        if (Current?.Source != ResultsSource.File)
        {
            _editor.Session.RenameExpression(e.Name, e.NewName);
            ShareNamedExpressions(sender as PlotViewModel, (e.Name, e.NewName));
        }
    }

    /// <summary>
    /// Names belong to the project: one given in a plot is there for the plots of every profile. A result file is of some
    /// other circuit, so its names stay with it.
    /// </summary>
    private void SaveNamedExpressions()
    {
        if (_restoring || Current is not { } results || results.Source == ResultsSource.File || SelectedPlot is not { } plot)
        {
            return;
        }

        _editor.Session.SetExpressions([.. plot.Expressions.Select(ExpressionNames.Split).Where(e => e.Name is not null).Select(e => new NamedExpression(e.Name!, e.Formula))]);
        ShareNamedExpressions(plot);
    }

    /// <summary>Gives every other plot of the project the named expressions there are now.</summary>
    private void ShareNamedExpressions(PlotViewModel? from, (string From, string To)? renamed = null)
    {
        var names = NamedExpressions;
        _restoring = true;
        try
        {
            foreach (var plot in _results.Values.Append(_opened).OfType<ProfileResults>().Where(r => r.Source != ResultsSource.File).Distinct().SelectMany(r => r.Plots))
            {
                if (!ReferenceEquals(plot, from))
                {
                    plot.SetNamedExpressions(names, renamed);
                }
            }
        }
        finally
        {
            _restoring = false;
        }
    }

    private void OnPlotReplaced(object? sender, PlotViewModel other) => SelectedPlot = other;

    private void OnPlotChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlotViewModel.Expressions))
        {
            SaveNamedExpressions();
        }

        if (e.PropertyName is nameof(PlotViewModel.Traces) or nameof(PlotViewModel.Lanes) or nameof(PlotViewModel.XLogarithmic) or nameof(PlotViewModel.StackedAxes) or nameof(PlotViewModel.IsNyquist) or nameof(PlotViewModel.Expressions))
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
    /// net's voltage or digital signal, a part its current.
    /// </summary>
    /// <returns>Why nothing could be plotted, for the status line; null when a trace was plotted.</returns>
    public string? Probe(ObjectId id)
    {
        if (_editor.Signals.IsDigitalPart(id))
        {
            return $"{(_editor.Sheet?.Find(id) as ComponentInstance)?.Designator} is digital and has no current to plot. Probe the nets at its pins.";
        }

        if (Current?.Source == ResultsSource.File)
        {
            // A file is of some other circuit; the schematic's own results are what is probed.
            Opened = null;
            Follow();
        }

        if (Current is not { } results)
        {
            return Profile is { } profile ? $"Run {profile} first (F5), then probe." : "Add a simulation profile and run it first, then probe.";
        }

        var plot = SelectedPlot is { HasScale: true } selected ? selected : results.Plots.FirstOrDefault(p => p.HasScale);
        if (plot is null)
        {
            return $"{results.Profile} has no curves to plot; probe a transient, AC or DC sweep.";
        }

        if (plot.Plot.Kind == AnalysisKind.TransferFunction)
        {
            return "A transfer function has a gain and two resistances, not the voltages and currents of the circuit.";
        }

        if (plot.Plot.Kind == AnalysisKind.SParameters)
        {
            return "S-parameters are between the RF ports. Pick them in the list next to the plot.";
        }

        // What a part adds to the noise is V(R1), like a net's voltage elsewhere.
        var isNoise = plot.Plot.Kind == AnalysisKind.Noise;
        var map = results.SourceMap;
        string? vector;
        switch (_editor.Sheet?.Find(id))
        {
            case Wire or NetLabel or Port or BusTap:
                if (_editor.Checks?.Connectivity.BusOf(id) is { } bus && !isNoise)
                {
                    return ProbeBus(bus, plot, map);
                }

                if (_editor.Checks?.Connectivity.NetsOf(id) is not [var net, ..])
                {
                    return null;
                }

                if (net.IsGround)
                {
                    return "That is ground: 0 V by definition.";
                }

                if (isNoise)
                {
                    return "Noise results are of the output and of the parts. Probe a part to see what it adds.";
                }

                vector = SignalOf(net, plot, map)?.Name;
                if (vector is null)
                {
                    return $"These results have no voltage for {net.Name}. Run again (F5) to include it.";
                }

                break;
            case ComponentInstance component:
                // An earlier run of another version of the circuit has no map; its parts most likely had the names they have now.
                var element = map.ElementOf(_editor.Path, id)?.Element ?? (map.Elements.IsEmpty && _editor.Path.IsRoot ? component.Designator : null);
                if (element is null)
                {
                    return _editor.Checks?.Connectivity.NetsOf(id) is { Length: > 0 } nets && nets.All(n => n.IsGround)
                        ? "That is ground: 0 V by definition."
                        : $"{component.Designator} was not in the netlist of this run. Run again (F5).";
                }

                // A transistor's is that of its collector or drain. A subcircuit has one per pin (Ix(X1:OUT)); its first pin stands for it.
                vector = plot.Find(isNoise ? $"V({element})" : $"I({element})")?.Name
                    ?? (isNoise ? null : (plot.Find($"Ic({element})") ?? plot.Find($"Id({element})"))?.Name)
                    ?? plot.Vectors.FirstOrDefault(v => IsPinOf(v.Name, element))?.Name;
                if (vector is null)
                {
                    return isNoise ? $"{component.Designator} adds no noise in these results." : $"These results have no current for {component.Designator}.";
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

    /// <summary>The voltage or digital signal of a net. Inside a block, of the net of that block: the same sheet has other voltages in another one.</summary>
    private VectorItemViewModel? SignalOf(Net net, PlotViewModel plot, SourceMap map)
    {
        var node = map.NodeOf(_editor.Path, net.Key)?.Node ?? net.Name;
        return plot.Find($"V({node})") ?? plot.Find($"D({node})");
    }

    /// <summary>Plots a bus as a number, in a lane.</summary>
    private string? ProbeBus(Bus bus, PlotViewModel plot, SourceMap map)
    {
        var signals = bus.Nets.Select(n => (Net: n, Signal: n.IsGround ? null : SignalOf(n, plot, map))).ToList();
        if (signals.Find(s => !s.Net.IsGround && s.Signal is null).Net is { } missing)
        {
            return $"These results have no voltage for {missing.Name}. Run again (F5) to include it.";
        }

        if (plot.ShowBusOf([.. signals.Select(s => s.Signal)]) is { } problem)
        {
            return problem;
        }

        SelectedPlot = plot;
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
        var isNoise = SelectedPlot?.Plot.Kind == AnalysisKind.Noise;
        if (!isNoise && IsOfNet(kind))
        {
            if (map.NodeOf(inner) is not { } node || _editor.Checks?.Connectivity is not { } connectivity)
            {
                return null;
            }

            // The net can have another name on the sheet that is shown: a port of its block, or a global net.
            var sheet = _editor.Sheet?.Id;
            var net = connectivity.Nets.FirstOrDefault(n => (n.Sheet is null || n.Sheet == sheet) && map.NodeOf(_editor.Path, n.Key)?.Node == node.Node);
            if (net is null)
            {
                return BlockTowards(node.Path);
            }

            // A net of pins alone has no wires to light; light its parts instead.
            return net.Objects.Length > 0 ? net.Objects.ToHashSet() : net.Pins.Select(p => p.Component).ToHashSet();
        }

        if (isNoise && map.ElementOf(inner) is null && NoiseSummary.DetailOf(inner) is var (part, _))
        {
            inner = part;
        }

        if ((!isNoise && !kind.StartsWith('I')) || ElementOf(map, kind, inner) is not ({ } element, _))
        {
            return null;
        }

        return !element.Path.Equals(_editor.Path) ? BlockTowards(element.Path)
            : _editor.Sheet?.Find(element.Component) is not null ? new HashSet<ObjectId> { element.Component }
            : null;
    }

    /// <summary>The block on the shown sheet that something deeper is in; null when it is not below this sheet.</summary>
    private HashSet<ObjectId>? BlockTowards(BlockPath path)
    {
        var here = _editor.Path.Blocks;
        return path.Blocks.Length > here.Length && path.Blocks.Take(here.Length).SequenceEqual(here) ? [path.Blocks[here.Length]] : null;
    }

    /// <summary>The element a current is of, and the pin for the current of a block's pin (<c>Ix(x1:in)</c>).</summary>
    private static (ElementInfo? Element, string? Pin) ElementOf(SourceMap map, string kind, string name)
    {
        var last = name.LastIndexOf(SourceMap.PathSeparator);
        return kind.Equals("Ix", StringComparison.OrdinalIgnoreCase) && last > 0
            ? (map.ElementOf(name[..last]), name[(last + 1)..])
            : (map.ElementOf(name), null);
    }

    /// <summary>Whether a vector is the current of one of the element's own pins, not of a block inside it.</summary>
    private static bool IsPinOf(string vector, string element) =>
        vector.StartsWith($"Ix({element}:", StringComparison.OrdinalIgnoreCase) &&
        vector.IndexOf(SourceMap.PathSeparator, element.Length + 4) < 0;

    /// <summary>
    /// A vector's name in the user's names: <c>V(n001)</c> as <c>V(Vin+)</c>, <c>I(R_1)</c> as <c>I(1)</c>,
    /// <c>V(x1:mid)</c> as <c>V(X1:mid)</c>; null to keep it. In noise results <c>V(r1)</c> is of a part, not a net.
    /// </summary>
    private static string? DisplayNameOf(SourceMap map, string vector, bool isNoise)
    {
        if (Split(vector) is not (var kind, var inner))
        {
            return null;
        }

        if (isNoise)
        {
            // LTspice writes these with a small v; elsewhere it is a V.
            var shown = kind.ToUpperInvariant();
            return NoiseSummary.IsTotal(vector) ? $"{shown}({inner})"
                : map.ElementOf(inner) is { } part ? $"{shown}({part.DisplayName})"
                : NoiseSummary.DetailOf(inner) is var (owner, source) && map.ElementOf(owner) is { } whole ? $"{shown}({whole.DisplayName}.{source})"
                : null;
        }

        string? name = null;
        if (IsOfNet(kind))
        {
            // At the top level the simulator's upper and lower case is left alone; block names are always put right.
            name = map.NodeOf(inner) is { } node && (!node.Path.IsRoot || !string.Equals(node.DisplayName, node.Node, StringComparison.Ordinal)) ? node.DisplayName : null;
        }
        else if (kind.StartsWith('I') && ElementOf(map, kind, inner) is ({ } element, var pin) &&
            (!element.Path.IsRoot || !string.Equals(element.DisplayName, element.Element, StringComparison.OrdinalIgnoreCase)))
        {
            name = element.DisplayName + (pin is null ? "" : SourceMap.PathSeparator + pin);
        }

        return name is null || name == inner ? null : $"{kind}({name})";
    }

    /// <summary>Whether <c>V(...)</c> or <c>D(...)</c> is about a net.</summary>
    private static bool IsOfNet(string kind) => kind is "V" or "v" or "D" or "d";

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
        if (_restoring || Current is not { Source: ResultsSource.LastRun } results || SelectedPlot is not { } plot || !results.Plots.Contains(plot.Waveform))
        {
            return;
        }

        if (LayoutOf(plot) is { } layout && _editor.Session.FindProfile(results.Profile) is not null)
        {
            if (plot.IsLive && _editor.Session.PlotLayoutOf(results.Profile) is { Spectrum: { } spectrum } saved)
            {
                // The spectrum comes back when the run ends.
                layout = layout with { Spectrum = spectrum, XLogarithmic = saved.XLogarithmic };
            }

            _editor.Session.SetPlotLayout(results.Profile, layout);
        }
    }

    /// <summary>Follows the picked profile and checks whether the results still match the circuit.</summary>
    private void Follow()
    {
        var profile = Profile;
        if (!string.Equals(profile, _followed, StringComparison.OrdinalIgnoreCase))
        {
            // Picking another profile asks for its results.
            _followed = profile;
            Opened = null;
        }

        ShowCurrent(_opened ?? (profile is not null && _results.TryGetValue(profile, out var r) ? r : null));
        OnPropertyChanged(nameof(Title));
        UpdateStale();
    }

    private void ShowCurrent(ProfileResults? results)
    {
        if (ReferenceEquals(results, Current))
        {
            return;
        }

        CloseComparison();
        Current = results;
        SelectedPlot = results is null ? null : SelectedPlotOf(results);
        ListComparisons();
        FitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateStale() =>
        IsStale = Current is { Source: ResultsSource.LastRun } results && _run.Runs.IsStale(_editor.Session, results.Profile, running: results.State == ResultsState.Running);

    private void Clear()
    {
        _editor.TraceHighlight = null;
        CloseComparison();
        _runs = [];
        Comparison = ComparisonChoice.None;
        Current = null;
        SelectedPlot = null;
        foreach (var results in _results.Values)
        {
            results.Dispose();
        }

        _results.Clear();
        ClearOpened();
        IsStale = false;
        OnPropertyChanged(nameof(Title));
    }

    public void Dispose() => Clear();
}
