using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Controls.Plotting;
using Melange.Controls.Theme;
using Melange.Core.Units;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.Expressions;
using Melange.Results.Measurements;
using Melange.Results.Spectra;

namespace Melange.App.ViewModels;

/// <summary>
/// One analysis of the open result: which of its vectors are plotted, or for results without an
/// x axis (operating point, transfer function) the table of values.
/// </summary>
public sealed partial class PlotViewModel : ObservableObject
{
    private readonly PyramidCache _pyramids;
    private readonly List<VectorItemViewModel> _all;
    private readonly List<VectorItemViewModel> _expressions = [];
    private int _loading;
    private int _measuring;

    public PlotViewModel(Plot plot, PyramidCache pyramids)
        : this(plot, pyramids, null, null)
    {
    }

    private PlotViewModel(Plot plot, PyramidCache pyramids, PlotViewModel? waveform, SpectrumPlot? spectrum)
    {
        ArgumentNullException.ThrowIfNull(plot);
        ArgumentNullException.ThrowIfNull(pyramids);
        Plot = plot;
        Waveform = waveform ?? this;
        Spectrum = spectrum;
        SpectrumForm = waveform?.SpectrumForm;
        _pyramids = pyramids;
        _all = [.. plot.Vectors.Select(v => new VectorItemViewModel(v, OnVectorChanged))];
        Vectors = [.. _all];
        XLogarithmic = plot.IsLogScale;
        Tolerance = waveform?.Tolerance;
        UpdateSteps();

        if (plot.Scale is null)
        {
            Rows = [.. plot.Vectors.Select(v => new ValueRow(v.Name, Format(v)))];
        }
    }

    public Plot Plot { get; private set; }

    public string Name => Plot.Name;

    /// <summary>False for results that are a list of values rather than curves.</summary>
    public bool HasScale => Plot.Scale is not null;

    public string XUnit => Plot.Scale?.Unit ?? "";

    /// <summary>The unit of the plotted traces when they share one, else empty.</summary>
    [ObservableProperty]
    public partial string YUnit { get; private set; } = "";

    /// <summary>The expressions, then the vectors, whose name contains <see cref="Filter"/>.</summary>
    public ObservableCollection<VectorItemViewModel> Vectors { get; }

    /// <summary>The plotted vectors, in the order they were added.</summary>
    public ObservableCollection<VectorItemViewModel> Legend { get; } = [];

    public IReadOnlyList<ValueRow> Rows { get; } = [];

    /// <summary>The runs of a stepped analysis, to choose which are drawn; empty when not stepped.</summary>
    public IReadOnlyList<StepItemViewModel> Steps { get; private set; } = [];

    /// <summary>Lists the plot's steps; those listed before stay the same items.</summary>
    private void UpdateSteps()
    {
        if (!HasCurvePerStep(Plot))
        {
            return;
        }

        IsToleranceRun = AreToleranceRuns(Plot);
        foreach (var (item, step) in Steps.Zip(Plot.Steps))
        {
            item.Step = step;
        }

        if (Steps.Count < Plot.Steps.Count)
        {
            Steps = [.. Steps, .. Plot.Steps.Skip(Steps.Count).Select(s => new StepItemViewModel(s, IsToleranceRun ? Colors.Transparent : TracePalette.Colors[s.Index % TracePalette.Colors.Count], OnStepsChanged))];
        }
    }

    public bool IsStepped => Steps.Count > 0;

    /// <summary>The samples of each curve: one per step, or all.</summary>
    private IReadOnlyList<StepRange> Ranges => IsStepped || Plot.Scale is not { } scale || !Plot.IsStepped ? Plot.Steps
        : [new StepRange(0, 0, scale.Length, new Dictionary<string, double>())];

    /// <summary>
    /// Whether the steps are curves of their own. Those of an operating point are single values over the stepped parameter,
    /// which together make one curve.
    /// </summary>
    private static bool HasCurvePerStep(Plot plot) => plot.IsStepped && plot.Scale is not null && plot.Steps.Any(s => s.Count > 1);

    /// <summary>
    /// With one vector plotted, each step gets its own colour and the legend lists the steps; with
    /// several, the colours tell the vectors apart instead.
    /// </summary>
    [ObservableProperty]
    public partial bool ColoursBySteps { get; private set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    /// <summary>The vector whose trace or legend entry is under the pointer (its <see cref="VectorItemViewModel.Name"/>); null for none.</summary>
    [ObservableProperty]
    public partial string? HoveredVector { get; set; }

    /// <summary>A logarithmic x axis; on by default for log sweeps (AC by decade or octave).</summary>
    [ObservableProperty]
    public partial bool XLogarithmic { get; set; }

    /// <summary>Whether the x axis can be logarithmic: the scale is positive.</summary>
    public bool CanUseLogX => Plot.Scale is { Length: > 0 } scale && Plot.Steps.All(s => s.Count == 0 || (scale[s.Start] > 0 && scale[s.Start + s.Count - 1] > 0));

    /// <summary>The unit of the right axis: degrees when complex (AC) vectors are plotted, else empty.</summary>
    [ObservableProperty]
    public partial string Y2Unit { get; private set; } = "";

    /// <summary>AC results as magnitude over phase in two panes (a Bode plot), rather than in one with two axes.</summary>
    [ObservableProperty]
    public partial bool StackedAxes { get; set; } = true;

    /// <summary>Whether there are phases to show: the results are complex.</summary>
    public bool HasPhase => Plot.IsComplex && HasScale;

    /// <summary>Whether the two measurement cursors are shown.</summary>
    [ObservableProperty]
    public partial bool ShowCursors { get; set; }

    /// <summary>The vector the cursors read (its <see cref="VectorItemViewModel.Name"/>), set by the view; null for none.</summary>
    [ObservableProperty]
    public partial string? CursorVector { get; set; }

    /// <summary>
    /// Bandwidth and stability margins of the vector the cursors read, a row per selected step. Empty while the cursors
    /// are hidden and for results without a phase.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResponse))]
    public partial IReadOnlyList<ResponseRow> Response { get; private set; } = [];

    public bool HasResponse => Response.Count > 0;

    /// <summary>Whether the phase was turned by 180° for the margins, because the loop gain was measured with its sign turned around.</summary>
    [ObservableProperty]
    public partial bool IsResponseInverted { get; private set; }

    /// <summary>The totals of a noise analysis, a row per selected step.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<NoiseRow> NoiseRows { get; private set; } = [];

    private IReadOnlyList<NoiseSummary>? _noise;

    /// <summary>Completes when <see cref="Response"/> is up to date (for tests).</summary>
    public Task Measured { get; private set; } = Task.CompletedTask;

    /// <summary>What the plot control draws; a new list on every change.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PlotTrace> Traces { get; private set; } = [];

    /// <summary>Shown over the plot while traces load or when nothing is plotted.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; } = "Check a vector on the left to plot it.";

    /// <summary>Completes when every trace that was asked for is plotted (for tests).</summary>
    public Task Loaded { get; private set; } = Task.CompletedTask;

    /// <summary>A vector by the simulator's name, or an expression by its text.</summary>
    public VectorItemViewModel? Find(string name) =>
        _all.Find(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)) ??
        _expressions.Find(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The expressions, as written, in the order they were added.</summary>
    public IReadOnlyList<string> Expressions => [.. _expressions.Select(e => e.Name)];

    /// <summary>What is typed in the expression box.</summary>
    [ObservableProperty]
    public partial string ExpressionText { get; set; } = "";

    /// <summary>What could be typed in the expression box at the caret: the results' vectors and the functions.</summary>
    public Completion Complete(string text, int caret, bool all) =>
        Completion.Of(text, caret, [.. Waveform._all.Select(v => v.DisplayName)], TraceExpression.Functions, all);

    /// <summary>What is wrong with <see cref="ExpressionText"/>, after trying to add it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpressionProblem))]
    public partial string? ExpressionProblem { get; private set; }

    public bool HasExpressionProblem => ExpressionProblem is not null;

    /// <summary>The expression being changed in the box; null when the box adds a new one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingExpression))]
    public partial VectorItemViewModel? EditedExpression { get; private set; }

    public bool IsEditingExpression => EditedExpression is not null;

    /// <summary>Adds the expression in the box and plots it, or replaces the one being edited; keeps the text and says why when it is not valid.</summary>
    [RelayCommand]
    private void SubmitExpression()
    {
        if (string.IsNullOrWhiteSpace(ExpressionText))
        {
            CancelExpression();
            return;
        }

        if (!TraceExpression.TryParse(ExpressionText, Waveform.Plot, out var expression, out var problem, Waveform.FindForUser))
        {
            ExpressionProblem = problem!.Message;
            return;
        }

        var edited = EditedExpression;
        var item = FindForUserItem(expression!.Text) ?? _expressions.Find(e => string.Equals(e.Name, expression.Text, StringComparison.OrdinalIgnoreCase));
        if (item is null || item.HasProblem)
        {
            var at = edited is not null ? _expressions.IndexOf(edited) : _expressions.Count;
            item = ItemOf(expression);
            _expressions.Insert(Math.Max(at, 0), item);
        }

        if (edited is not null && !ReferenceEquals(edited, item))
        {
            // Its trace keeps its colour and place in the legend.
            var place = Legend.IndexOf(edited);
            if (place >= 0 && !Legend.Contains(item))
            {
                item.Color = edited.Color;
                Legend[place] = item;
            }

            _expressions.Remove(edited);
            edited.IsPlotted = false;
        }

        item.IsPlotted = true;
        CancelExpression();
        OnExpressionsChanged();
    }

    /// <summary>Empties the box and leaves the expression being edited as it is.</summary>
    [RelayCommand]
    private void CancelExpression()
    {
        EditedExpression = null;
        ExpressionText = "";
        ExpressionProblem = null;
    }

    [RelayCommand]
    private void EditExpression(VectorItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ExpressionText = item.Name;
        EditedExpression = item;
        ExpressionProblem = item.Problem;
    }

    [RelayCommand]
    private void RemoveExpression(VectorItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_expressions.Remove(item))
        {
            if (ReferenceEquals(EditedExpression, item))
            {
                CancelExpression();
            }

            item.IsPlotted = false;
            OnExpressionsChanged();
        }
    }

    /// <summary>
    /// Adds expressions saved with a layout, not plotted yet. One these results cannot evaluate is kept, marked with
    /// the reason, so it works again once the circuit has its nets back.
    /// </summary>
    public void RestoreExpressions(IEnumerable<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        foreach (var text in texts.Where(t => !string.IsNullOrWhiteSpace(t) && Find(t.Trim()) is null))
        {
            _expressions.Add(TraceExpression.TryParse(text, Waveform.Plot, out var expression, out var problem, Waveform.FindForUser)
                ? ItemOf(expression!)
                : new VectorItemViewModel(Missing(text.Trim()), OnVectorChanged)
                {
                    Expression = text.Trim(),
                    References = [],
                    Problem = problem!.Message,
                });
        }

        OnExpressionsChanged();
    }

    private VectorItemViewModel ItemOf(TraceExpression expression) => new(Spectrum?.Transform(expression.Vector) ?? expression.Vector, OnVectorChanged)
    {
        Expression = expression.Text,
        References = [.. expression.References.Select(r => r.Name)],
    };

    /// <summary>A vector by the name the user sees, else by the simulator's.</summary>
    private VectorItemViewModel? FindForUserItem(string name) =>
        _all.Find(v => string.Equals(v.DisplayName, name, StringComparison.OrdinalIgnoreCase)) ??
        _all.Find(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

    private ResultVector? FindForUser(string name) =>
        FindForUserItem(name)?.Vector ?? (string.Equals(Plot.Scale?.Name, name, StringComparison.OrdinalIgnoreCase) ? Plot.Scale : null);

    private ResultVector Missing(string name) => new(name, VectorKind.Other, new MissingValues(Plot.PointCount));

    private void OnExpressionsChanged()
    {
        OnFilterChanged(Filter);
        OnPropertyChanged(nameof(Expressions));
    }

    /// <summary>Stands in for the values of an expression these results cannot evaluate: all gaps.</summary>
    private sealed class MissingValues(int length) : IVectorStorage
    {
        public int Length => length;

        public bool IsComplex => false;

        public double GetReal(int index) => double.NaN;

        public System.Numerics.Complex GetComplex(int index) => new(double.NaN, 0);
    }

    /// <summary>Shows the vectors under the names <paramref name="displayName"/> gives (null keeps a name); before plotting, so the traces carry them.</summary>
    public void Rename(Func<string, string?> displayName)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        foreach (var item in _all)
        {
            item.DisplayName = displayName(item.Name) ?? item.Name;
        }
    }

    /// <summary>Plots the output node when the result has one: <c>V(out)</c>, or the noise there.</summary>
    public void PlotDefault()
    {
        if (HasScale && Find(NoiseSummary.OutputOf(Plot)?.Name ?? "V(out)") is { } output)
        {
            output.IsPlotted = true;
        }
    }

    [RelayCommand]
    private void SelectAllSteps(bool selected)
    {
        foreach (var step in Steps)
        {
            step.IsSelected = selected;
        }
    }

    private void OnStepsChanged()
    {
        if (Legend.Count > 0)
        {
            Loaded = RefreshAsync();
        }
    }

    partial void OnFilterChanged(string value)
    {
        Vectors.Clear();
        var text = value.Trim();
        foreach (var item in _expressions.Concat(_all).Where(v => v.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || v.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase)))
        {
            Vectors.Add(item);
        }
    }

    private void OnVectorChanged(VectorItemViewModel item)
    {
        if (!HasScale)
        {
            return;
        }

        if (item.IsPlotted && !Legend.Contains(item))
        {
            item.Color = TracePalette.Next(Legend.Select(v => v.Color));
            Legend.Add(item);
        }
        else if (!item.IsPlotted)
        {
            Legend.Remove(item);
        }

        Loaded = RefreshAsync();
    }

    /// <param name="growing">The same traces with more points: what is shown stays until they are ready.</param>
    private async Task RefreshAsync(bool growing = false)
    {
        var shown = Legend.Where(v => !v.IsHidden).ToList();
        _loading++;
        if (!growing)
        {
            Message = shown.Count == 0 ? null : "Loading...";
        }

        string? failure = null;
        try
        {
            var bySteps = IsStepped && !IsToleranceRun && Legend.Count == 1;
            var steps = IsStepped ? Steps.Where(s => s.IsSelected).ToList() : null;
            var spread = (ShowsEveryRun, PickedRun);
            var traces = new List<PlotTrace>();
            foreach (var item in shown)
            {
                MinMaxPyramid pyramid;
                MinMaxPyramid? phase;
                try
                {
                    (pyramid, phase) = await PyramidsOf(item).ConfigureAwait(true);
                }
                catch (Exception e) when (e is IOException or RawFormatException or ObjectDisposedException or UnauthorizedAccessException)
                {
                    // Plot the others, and say which one is missing.
                    failure = $"Could not read {item.DisplayName}: {e.Message}";
                    continue;
                }

                if (IsToleranceRun)
                {
                    traces.AddRange(SpreadOf(item, pyramid, phase));
                    continue;
                }

                // Steps are drawn separately so the end of one run is not joined to the start of the next.
                var runs = steps?.Select(s => (s.Step, Color: bySteps ? s.Color : item.Color, Label: $"{item.DisplayName} {s.Label}"))
                    ?? Ranges.Select(s => (Step: s, item.Color, Label: item.DisplayName));
                foreach (var (step, color, label) in runs)
                {
                    traces.AddRange(TracesOf(item.Name, label, color, pyramid, phase, step));
                }
            }

            var compared = Compared;
            var (overlay, note) = compared is null || traces.Count == 0 ? ([], null) : await CompareAsync(compared, shown, bySteps).ConfigureAwait(true);

            // A later change may have finished first; only the newest list counts.
            if (shown.SequenceEqual(Legend.Where(v => !v.IsHidden)) && ReferenceEquals(compared, Compared) && spread == (ShowsEveryRun, PickedRun) && (steps is null || steps.SequenceEqual(Steps.Where(s => s.IsSelected))))
            {
                _comparedTraces.Clear();
                _comparedTraces.UnionWith(overlay);
                Traces = [.. traces, .. overlay];
                ComparisonNote = note;
                ColoursBySteps = bySteps;
                var units = shown.Select(v => UnitOf(v.Vector)).Distinct().ToList();
                YUnit = units.Count == 1 ? units[0] : "";
                Y2Unit = shown.Any(v => v.Vector.IsComplex) ? "°" : "";
            }
        }
        finally
        {
            if (--_loading == 0)
            {
                Message = failure ?? (Legend.Count == 0 ? "Check a vector on the left to plot it." : null);
            }
        }
    }

    partial void OnShowCursorsChanged(bool value) => Measured = MeasureAsync();

    partial void OnCursorVectorChanged(string? value) => Measured = MeasureAsync();

    partial void OnTracesChanged(IReadOnlyList<PlotTrace> value) => Measured = MeasureAsync();

    private async Task MeasureAsync()
    {
        var measuring = ++_measuring;
        if (IsLive)
        {
            // Numbers about a part of the analysis would be misleading; they come when the run ends.
            return;
        }

        IReadOnlyList<FrequencyResponse> measured = [];
        IReadOnlyList<Distortion?> distortion = [];
        var unit = "";
        var steps = MeasuredSteps;
        if (ShowCursors && HasPhase && CursorVector is { } name && Legend.FirstOrDefault(v => v.Name == name) is { Vector.IsComplex: true } item)
        {
            IReadOnlyList<StepRange> ranges = IsStepped ? [.. steps.Select(s => s.Step)] : Plot.Steps;
            try
            {
                measured = await Task.Run(() => FrequencyResponse.Measure(Plot.Scale!, item.Vector, ranges)).ConfigureAwait(true);
            }
            catch (Exception e) when (e is IOException or RawFormatException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // The plot itself says which vector could not be read.
            }
        }

        if (Spectrum is { } spectrum && DistortionItem is { } shown && spectrum.WaveformOf(shown.Vector) is { } waveform)
        {
            unit = waveform.Unit;
            try
            {
                distortion = await Task.Run(() => Distortion.Measure(spectrum, waveform)).ConfigureAwait(true);
            }
            catch (Exception e) when (e is IOException or RawFormatException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // The plot itself says which vector could not be read.
            }
        }

        if (_noise is null && Plot.Kind == AnalysisKind.Noise)
        {
            try
            {
                _noise = await Task.Run(() => NoiseSummary.Measure(Plot)).ConfigureAwait(true);
            }
            catch (Exception e) when (e is IOException or RawFormatException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // The plot itself says which vector could not be read.
            }
        }

        // Only the newest request counts.
        if (measuring == _measuring)
        {
            OnPropertyChanged(nameof(DistortionItem));
            DistortionRows = IsStepped
                ? [.. steps.Where(s => s.Step.Index < distortion.Count).Select(s => DistortionRow.Of(s.Label, distortion[s.Step.Index], unit))]
                : [.. distortion.Select(d => DistortionRow.Of("", d, unit))];
            NoiseRows = [.. (_noise ?? [])
                .Where(n => !IsStepped || steps.Any(s => s.Step.Index == n.Step.Index))
                .Select(n => NoiseRow.Of(IsStepped ? Steps[n.Step.Index].Label : "", n, v => Find(v.Name)?.DisplayName ?? v.Name))];
            Response = [.. measured.Select((r, i) => ResponseRow.Of(IsStepped ? steps[i].Label : "", r))];
            IsResponseInverted = measured.Any(r => r.IsInverted && (r.PhaseMargin ?? r.GainMargin) is not null);
        }
    }

    private static string UnitOf(ResultVector vector) => vector.IsComplex ? "dB" : vector.Unit;

    private static string Format(ResultVector vector)
    {
        if (vector.Length == 0)
        {
            return "";
        }

        var value = vector.IsComplex ? vector.GetComplex(0).Magnitude : vector[0];
        return EngineeringNotation.FormatDisplay(value, null, 6) + vector.Unit;
    }
}
