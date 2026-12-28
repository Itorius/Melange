using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Controls.Plotting;
using Melange.Controls.Theme;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.ViewModels;

/// <summary>
/// Another run drawn over a plot: every plotted vector and expression that the other run has too, dashed in the same colour.
/// </summary>
public sealed partial class PlotViewModel
{
    /// <summary>How strongly the other run is drawn; the shown run stays in front.</summary>
    private const byte ComparedAlpha = 170;

    // Kept by the waveform, so that its spectrum compares with the same run.
    private PlotViewModel? _compared;
    private string _comparedLabel = "";

    /// <summary>The traces of the other run in <see cref="Traces"/>; they read from its file.</summary>
    private readonly HashSet<PlotTrace> _comparedTraces = [];

    /// <summary>The plot of the other run that is drawn over this one; null for none.</summary>
    public PlotViewModel? Compared => Waveform._compared is not { } other ? null
        : Spectrum is null ? other
        : other.CanShowSpectrum ? other.ShowSpectrum(Spectrum.Settings)
        : null;

    /// <summary>Which plotted traces the other run does not have, and what the dashed lines are; null when nothing is compared.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasComparisonNote))]
    public partial string? ComparisonNote { get; private set; }

    public bool HasComparisonNote => ComparisonNote is not null;

    /// <summary>
    /// Draws another run over this plot, or none. When this returns, nothing reads from the run compared with before, so
    /// its results can be closed.
    /// </summary>
    /// <param name="other">The same analysis of the other run.</param>
    /// <param name="label">What to call that run, such as "14:02".</param>
    public void CompareWith(PlotViewModel? other, string label = "")
    {
        if (ReferenceEquals(other, Waveform._compared) && label == Waveform._comparedLabel)
        {
            return;
        }

        (Waveform._compared, Waveform._comparedLabel) = (other, label);
        foreach (var view in new[] { Waveform, Waveform._spectrumView }.OfType<PlotViewModel>())
        {
            if (view._comparedTraces.Count > 0)
            {
                view.Traces = [.. view.Traces.Where(t => !view._comparedTraces.Contains(t))];
                view._comparedTraces.Clear();
            }

            view.ComparisonNote = null;
            view.Loaded = view.RefreshAsync();
        }
    }

    /// <summary>The other run's traces of <paramref name="shown"/>, and the note about them.</summary>
    private async Task<(List<PlotTrace> Traces, string? Note)> CompareAsync(PlotViewModel other, List<VectorItemViewModel> shown, bool bySteps, Axes axes)
    {
        var label = Waveform._comparedLabel;
        var traces = new List<PlotTrace>();
        var missing = new List<string>();
        other.RestoreExpressions(_expressions.Where(e => e.IsNamed || shown.Contains(e)).Select(v => v.Source));
        foreach (var item in shown)
        {
            if (other.Find(item.Name) is not { HasProblem: false } match || match.Vector.IsComplex != item.Vector.IsComplex)
            {
                missing.Add(item.DisplayName);
                continue;
            }

            try
            {
                var (values, phase) = await other.PyramidsOf(match).ConfigureAwait(true);
                foreach (var step in other.Ranges.Where(s => other.IsToleranceRun ? s.Index == 0 : IsToleranceRun || s.Index >= Steps.Count || Steps[s.Index].IsSelected))
                {
                    var color = bySteps ? TracePalette.Colors[step.Index % TracePalette.Colors.Count] : item.Color;
                    var name = other.IsStepped ? $"{item.DisplayName} {other.Steps[step.Index].Label}" : item.DisplayName;
                    traces.AddRange(TracesOf(item.Name, $"{name} ({label})", Color.FromArgb(ComparedAlpha, color.R, color.G, color.B), values, phase, step, axes.Of(item), dashed: true));
                }
            }
            catch (Exception e) when (e is IOException or RawFormatException or ObjectDisposedException or UnauthorizedAccessException)
            {
                missing.Add(item.DisplayName);
            }
        }

        var note = traces.Count > 0 ? $"Dashed: {label}" : null;
        if (missing.Count > 0)
        {
            note = note is null ? $"Not in the run of {label}: {string.Join(", ", missing)}" : $"{note}, which has no {string.Join(", ", missing)}";
        }

        return (traces, note);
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
