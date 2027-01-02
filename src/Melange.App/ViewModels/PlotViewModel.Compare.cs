using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Controls.Plotting;
using Melange.Controls.Theme;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.ViewModels;

/// <summary>The same analysis of another run, and what to call that run, such as "14:02".</summary>
public sealed record ComparedPlot(PlotViewModel Plot, string Label);

/// <summary>The colour one of several compared runs is drawn in.</summary>
public sealed record ComparedRunKey(string Label, Color Color)
{
    public IBrush Brush { get; } = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color);
}

/// <summary>
/// Other runs drawn over a plot, dashed: every plotted vector and expression that the other run has too. One run has the
/// colours of the shown one; of several, each has a colour of its own, so that they can be told apart.
/// </summary>
public sealed partial class PlotViewModel
{
    /// <summary>How strongly the other run is drawn; the shown run stays in front.</summary>
    private const byte ComparedAlpha = 170;

    // Kept by the waveform, so that its spectrum compares with the same runs.
    private IReadOnlyList<ComparedPlot> _compared = [];

    /// <summary>The traces of the other runs in <see cref="Traces"/>; they read from their files.</summary>
    private readonly HashSet<PlotTrace> _comparedTraces = [];

    /// <summary>The plots of the other runs that are drawn over this one.</summary>
    public IReadOnlyList<ComparedPlot> Compared => Spectrum is null ? Waveform._compared
        : [.. Waveform._compared.Where(c => c.Plot.CanShowSpectrum).Select(c => c with { Plot = c.Plot.ShowSpectrum(Spectrum.Settings) })];

    /// <summary>The colour of each run when several are drawn; empty for one or none.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ComparedRunKey> ComparedKeys { get; private set; } = [];

    /// <summary>Which plotted traces the other run does not have, and what the dashed lines are; null when nothing is compared.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasComparisonNote))]
    public partial string? ComparisonNote { get; private set; }

    public bool HasComparisonNote => ComparisonNote is not null;

    /// <summary>
    /// Draws other runs over this plot, or none. When this returns, nothing reads from the runs compared with before, so
    /// their results can be closed.
    /// </summary>
    public void CompareWith(IReadOnlyList<ComparedPlot> others)
    {
        ArgumentNullException.ThrowIfNull(others);
        if (others.SequenceEqual(Waveform._compared))
        {
            return;
        }

        Waveform._compared = others;
        foreach (var view in new[] { Waveform, Waveform._spectrumView }.OfType<PlotViewModel>())
        {
            if (view._comparedTraces.Count > 0)
            {
                view.Traces = [.. view.Traces.Where(t => !view._comparedTraces.Contains(t))];
                view._comparedTraces.Clear();
            }

            // They keep nothing open, since they are read once.

            view.ComparisonNote = null;
            view.ComparedKeys = [];
            view.Loaded = view.RefreshAsync();
        }
    }

    /// <summary>The other runs' traces of <paramref name="shown"/>, the note about them, and their colours when they are several.</summary>
    private async Task<(List<PlotTrace> Traces, List<PlotLane> Lanes, string? Note, IReadOnlyList<ComparedRunKey> Keys)> CompareAsync(IReadOnlyList<ComparedPlot> others, List<VectorItemViewModel> shown, bool bySteps, Axes axes)
    {
        if (others is [var only])
        {
            var (traces, lanes, note) = await CompareAsync(only, shown, bySteps, axes, null).ConfigureAwait(true);
            return (traces, lanes, note, []);
        }

        var all = new List<PlotTrace>();
        var allLanes = new List<PlotLane>();
        var notes = new List<string>();
        var keys = new List<ComparedRunKey>();
        foreach (var other in others)
        {
            var color = TracePalette.Next(shown.Select(v => v.Color).Concat(keys.Select(k => k.Color)));
            var (traces, lanes, note) = await CompareAsync(other, shown, bySteps, axes, color).ConfigureAwait(true);
            keys.Add(new ComparedRunKey(other.Label, color));
            all.AddRange(traces);
            allLanes.AddRange(lanes);
            if (note is not null)
            {
                notes.Add(note);
            }
        }

        return (all, allLanes, notes.Count > 0 ? string.Join("\n", notes) : null, keys);
    }

    /// <param name="compared">The other run.</param>
    /// <param name="shown">What is plotted.</param>
    /// <param name="bySteps">Whether the steps have colours of their own.</param>
    /// <param name="axes">The axis of each unit.</param>
    /// <param name="runColor">The run's own colour; null to use the colours of what is plotted.</param>
    private async Task<(List<PlotTrace> Traces, List<PlotLane> Lanes, string? Note)> CompareAsync(ComparedPlot compared, List<VectorItemViewModel> shown, bool bySteps, Axes axes, Color? runColor)
    {
        var (other, label) = compared;
        var traces = new List<PlotTrace>();
        var lanes = new List<PlotLane>();
        var missing = new List<string>();
        other.RestoreExpressions(_expressions.Where(e => e.IsNamed || shown.Contains(e)).Select(v => v.Source));
        foreach (var item in shown)
        {
            if ((item.IsExpression ? other.Find(item.Name) : other.FindSaved(item.Name)) is not { HasProblem: false } match || match.Vector.IsComplex != item.Vector.IsComplex || other.IsLane(match) != IsLane(item))
            {
                missing.Add(item.DisplayName);
                continue;
            }

            try
            {
                var steps = other.Ranges.Where(s => other.IsToleranceRun ? s.Index == 0 : IsToleranceRun || s.Index >= Steps.Count || Steps[s.Index].IsSelected).ToList();
                if (IsLane(item))
                {
                    var color = runColor ?? item.Color;
                    lanes.AddRange(await other.ComparedLanesOf(match, item, steps, Color.FromArgb(ComparedAlpha, color.R, color.G, color.B), label).ConfigureAwait(true));
                    continue;
                }

                var (values, phase) = await other.PyramidsOf(match).ConfigureAwait(true);
                foreach (var step in steps)
                {
                    var color = runColor ?? (bySteps ? TracePalette.Colors[step.Index % TracePalette.Colors.Count] : item.Color);
                    var name = other.IsStepped ? $"{item.DisplayName} {other.Steps[step.Index].Label}" : item.DisplayName;
                    traces.AddRange(TracesOf(item.Name, $"{name} ({label})", Color.FromArgb(ComparedAlpha, color.R, color.G, color.B), values, phase, step, axes.Of(item), dashed: true));
                }
            }
            catch (Exception e) when (e is IOException or RawFormatException or ObjectDisposedException or UnauthorizedAccessException)
            {
                missing.Add(item.DisplayName);
            }
        }

        var note = traces.Count > 0 && runColor is null ? $"Dashed: {label}" : null;
        if (missing.Count > 0)
        {
            note = note is null ? $"Not in the run of {label}: {string.Join(", ", missing)}" : $"{note}, which has no {string.Join(", ", missing)}";
        }

        return (traces, lanes, note);
    }

    private async Task<(MinMaxPyramid Values, MinMaxPyramid? Phase)> PyramidsOf(VectorItemViewModel item)
    {
        var complex = item.Vector.IsComplex;
        var values = await _pyramids.GetAsync(new TraceSamples(Plot.Scale!, item.Vector, complex ? TraceQuantity.MagnitudeDb : TraceQuantity.Real)).ConfigureAwait(true);
        return (values, complex ? await _pyramids.GetAsync(new TraceSamples(Plot.Scale!, item.Phase(Plot.Steps))).ConfigureAwait(true) : null);
    }

    /// <summary>One step of a vector as traces: its values, and for AC its phase on the right axis (or in its own pane).</summary>
    private static IEnumerable<PlotTrace> TracesOf(string name, string label, Color color, MinMaxPyramid values, MinMaxPyramid? phase, StepRange step, PlotAxis axis, bool dashed = false, double thickness = 1.5, IReadOnlyList<(int Start, int Count)>? band = null, bool onTop = false)
    {
        var phaseTrace = phase is null ? null : new PlotTrace(name, color, phase, step.Start, step.Count)
        {
            Label = label + " phase",
            Axis = PlotAxis.Right,
            Dashed = true,
            Thickness = 1,
            Band = band ?? [],
            OnTop = onTop,
        };
        yield return new PlotTrace(name, color, values, step.Start, step.Count) { Label = label, Axis = axis, Paired = phaseTrace, Dashed = dashed, Thickness = thickness, Band = band ?? [], OnTop = onTop };
        if (phaseTrace is not null)
        {
            yield return phaseTrace;
        }
    }
}
