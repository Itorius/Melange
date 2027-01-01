using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Controls.Plotting;
using Melange.Controls.Theme;
using Melange.Core.Units;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.Digital;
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
    private int _loading;
    private int _refreshes;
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
        _all = [.. VectorsOf(plot).Select(v => new VectorItemViewModel(v, OnVectorChanged))];
        Vectors = [.. _all];
        XLogarithmic = plot.IsLogScale;
        Tolerance = waveform?.Tolerance;
        UpdateSteps();

        if (plot.Scale is null)
        {
            Rows = plot.Kind == AnalysisKind.TransferFunction ? [.. TransferRow.Values(plot)] : [.. VectorsOf(plot).Select(v => new ValueRow(v.Name, Format(v)))];
        }
        else if (plot.Kind == AnalysisKind.TransferFunction)
        {
            TransferRows = [.. plot.Steps.Select(s => TransferRow.Of(plot, s))];
        }
    }

    public Plot Plot { get; private set; }

    /// <summary>The vectors of a plot and then its digital signals.</summary>
    internal static IEnumerable<ResultVector> VectorsOf(Plot plot) => plot.Vectors.Concat(plot.Digital.Select(d => plot.Find(d.Name)!));

    public string Name => Plot.Name;

    /// <summary>False for results that are a list of values rather than curves.</summary>
    public bool HasScale => Plot.Scale is not null;

    public string XUnit => Plot.Scale?.Unit ?? "";

    /// <summary>The unit of the left axis: that of the first plotted trace.</summary>
    [ObservableProperty]
    public partial string YUnit { get; private set; } = "";

    /// <summary>The expressions, then the vectors, whose name contains <see cref="Filter"/>.</summary>
    public ObservableCollection<VectorItemViewModel> Vectors { get; }

    /// <summary>The plotted vectors, in the order they were added.</summary>
    public ObservableCollection<VectorItemViewModel> Legend { get; } = [];

    public IReadOnlyList<ValueRow> Rows { get; } = [];

    /// <summary>The values of each step of a transfer function; empty when not stepped.</summary>
    public IReadOnlyList<TransferRow> TransferRows { get; } = [];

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

    /// <summary>The unit of the right axis: degrees when complex (AC) vectors are plotted, else the second unit plotted.</summary>
    [ObservableProperty]
    public partial string Y2Unit { get; private set; } = "";

    /// <summary>The unit of the plot below: the third one; empty when more units share it.</summary>
    [ObservableProperty]
    public partial string Y3Unit { get; private set; } = "";

    /// <summary>AC results as magnitude over phase in two panes (a Bode plot), rather than in one with two axes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTwoPanes))]
    public partial bool StackedAxes { get; set; } = true;

    /// <summary>Whether there are phases to show: the results are complex.</summary>
    public bool HasPhase => Plot.IsComplex && HasScale;

    /// <summary>Whether the right axis has a pane of its own. Only a Bode plot's phase does; a second unit shares the plot.</summary>
    public bool ShowsTwoPanes => StackedAxes && HasPhase;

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
    [NotifyPropertyChangedFor(nameof(CriticalPoint))]
    [NotifyPropertyChangedFor(nameof(HasCriticalNote))]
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

    /// <summary>Shows the vectors under the names <paramref name="displayName"/> gives (null keeps a name); before plotting, so the traces carry them.</summary>
    public void Rename(Func<string, string?> displayName)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        foreach (var item in _all)
        {
            item.DisplayName = displayName(item.Name) ?? item.Name;
        }
    }

    /// <summary>
    /// A vector by the name the user sees or the simulator's, or an expression by its text; what a layout names. A net that is digital in
    /// one simulator and a voltage in the other, or was so in an earlier run, is found as what it is here.
    /// </summary>
    public VectorItemViewModel? FindSaved(string name) => FindForUserItem(name) ?? Find(name) ?? (OtherKind(name) is { } other ? FindForUserItem(other) : null);

    /// <summary><c>V(clk)</c> for <c>D(clk)</c> and the other way around; null for anything else.</summary>
    private static string? OtherKind(string name) => name.Length > 3 && name[1] == '(' && name[^1] == ')'
        ? name[0] switch { 'V' or 'v' => $"D{name[1..]}", 'D' or 'd' => $"V{name[1..]}", _ => null }
        : null;

    /// <summary>Plots the output node when the result has one: <c>V(out)</c>, or the noise there; the gain of a transfer function; S11 and S21.</summary>
    public void PlotDefault()
    {
        if (HasScale && Plot.Kind == AnalysisKind.SParameters)
        {
            foreach (var parameter in new[] { Find("S11"), Find("S21"), Find(SParameterVectors.NoiseFigure) }.OfType<VectorItemViewModel>())
            {
                parameter.IsPlotted = true;
            }

            return;
        }

        if (HasScale && Find(Plot.Kind == AnalysisKind.TransferFunction ? TransferFunctionVectors.Gain : NoiseSummary.OutputOf(Plot)?.Name ?? "V(out)") is { } output)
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
        var refresh = ++_refreshes;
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
            var axes = AxesOf([.. shown.Where(v => !IsLane(v))]);
            var traces = new List<PlotTrace>();
            var lanes = new List<PlotLane>();
            foreach (var item in shown)
            {
                MinMaxPyramid pyramid;
                MinMaxPyramid? phase;
                try
                {
                    if (IsLane(item))
                    {
                        lanes.AddRange(await LanesOf(item, bySteps).ConfigureAwait(true));
                        continue;
                    }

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
                    traces.AddRange(SpreadOf(item, pyramid, phase, axes.Of(item)));
                    continue;
                }

                // Steps are drawn separately so the end of one run is not joined to the start of the next.
                var runs = steps?.Select(s => (s.Step, Color: bySteps ? s.Color : item.Color, Label: $"{item.DisplayName} {s.Label}"))
                    ?? Ranges.Select(s => (Step: s, item.Color, Label: item.DisplayName));
                foreach (var (step, color, label) in runs)
                {
                    traces.AddRange(TracesOf(item.Name, label, color, pyramid, phase, step, axes.Of(item)));
                }
            }

            var compared = Compared;
            var (overlay, overlaid, note, keys) = compared.Count == 0 || traces.Count + lanes.Count == 0 ? ([], [], null, []) : await CompareAsync(compared, shown, bySteps, axes).ConfigureAwait(true);

            // A later change may have finished first; only the newest list counts. The same
            // vectors can have other values by then, when an expression was changed.
            if (refresh == _refreshes && shown.SequenceEqual(Legend.Where(v => !v.IsHidden)) && compared.SequenceEqual(Compared) && spread == (ShowsEveryRun, PickedRun) && (steps is null || steps.SequenceEqual(Steps.Where(s => s.IsSelected))))
            {
                _comparedTraces.Clear();
                _comparedTraces.UnionWith(overlay);
                Lanes = [.. lanes, .. overlaid];
                Traces = [.. traces, .. overlay];
                ComparisonNote = note;
                ComparedKeys = keys;
                ColoursBySteps = bySteps;
                (YUnit, Y2Unit, Y3Unit) = (axes.Left, axes.Right, axes.Below);
                _axes = axes;
                UpdateAxisNotes();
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
        if ((ShowCursors || ShowsNyquist) && HasPhase && CursorVector is { } name && Legend.FirstOrDefault(v => v.Name == name) is { Vector.IsComplex: true } item)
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
            Response = !ShowCursors ? [] : [.. measured.Select((r, i) => ResponseRow.Of(IsStepped ? steps[i].Label : "", r))];
            IsResponseInverted = Smith is null && measured.Any(r => r.IsInverted && (r.PhaseMargin ?? r.GainMargin) is not null);
        }
    }

    /// <summary>Which axis each unit has, and the axes' units.</summary>
    private sealed record Axes(string Left, string Right, string Below, IReadOnlyDictionary<string, PlotAxis> OfUnit)
    {
        public PlotAxis Of(VectorItemViewModel item) => OfUnit.GetValueOrDefault(UnitOf(item.Vector));
    }

    /// <summary>
    /// The first unit goes on the left axis and the second on the right one, so a voltage and a current can be compared; a
    /// third gets a plot of its own below. The magnitude and phase of AC results always have the first two.
    /// </summary>
    private static Axes AxesOf(IReadOnlyList<VectorItemViewModel> shown)
    {
        var isBode = shown.Any(v => v.Vector.IsComplex);
        var units = (isBode ? ["dB", "°"] : Array.Empty<string>()).Concat(shown.Select(v => UnitOf(v.Vector))).Distinct().ToList();
        return new Axes(
            units.ElementAtOrDefault(0) ?? "",
            units.ElementAtOrDefault(1) ?? "",
            units.Count == 3 ? units[2] : "",
            units.Select((unit, i) => (unit, i)).ToDictionary(u => u.unit, u => u.i switch { 0 => PlotAxis.Left, 1 => PlotAxis.Right, _ => PlotAxis.Below }));
    }

    private static string UnitOf(ResultVector vector) => vector.IsComplex ? "dB" : vector.Unit;

    private static string Format(ResultVector vector)
    {
        if (vector.Length == 0)
        {
            return "";
        }

        if (vector.Storage is DigitalStorage digital)
        {
            return digital.StateAt(0) switch
            {
                LogicState.Unknown => "unknown",
                LogicState.HighImpedance => "high impedance",
                var state => state?.ToText() ?? "",
            };
        }

        var value = vector.IsComplex ? vector.GetComplex(0).Magnitude : vector[0];
        return EngineeringNotation.FormatDisplay(value, null, 6) + vector.Unit;
    }
}
