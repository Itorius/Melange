using Melange.Controls.Export;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>What is shown, for a file: the legend of a picture, and the samples as CSV.</summary>
public sealed partial class PlotViewModel
{
    /// <summary>Whether there is something to draw.</summary>
    public bool HasPicture => HasScale && Traces.Count + Lanes.Count > 0;

    /// <summary>Whether there are values to write: plotted traces, or a table.</summary>
    public bool HasCsv => HasScale ? Legend.Any(v => !v.IsHidden && !v.HasProblem) && ExportedRuns.Count > 0 : _all.Count > 0;

    /// <summary>The legend as on screen: the traces, or the runs when they have the colours.</summary>
    public IReadOnlyList<PlotLegendEntry> PictureLegend
    {
        get
        {
            var shown = Legend.Where(v => !v.IsHidden).ToList();
            IReadOnlyList<PlotLegendEntry> own = ColoursBySteps && shown.Count == 1
                ? [.. Steps.Where(s => s.IsSelected).Select(s => new PlotLegendEntry($"{shown[0].DisplayName}  {s.Label}", s.Color))]
                : [.. shown.Select(v => new PlotLegendEntry(v.DisplayName, v.Color))];
            return [.. own, .. ComparedKeys.Select(k => new PlotLegendEntry($"{k.Label} (dashed)", k.Color))];
        }
    }

    /// <summary>What the screen says about the traces next to the legend.</summary>
    public IReadOnlyList<string> PictureNotes =>
    [
        .. ShowsBode && !StackedAxes ? ["Dashed: phase, on the right axis"] : Array.Empty<string>(),
        .. !HasPhase && Legend.Where(v => v.AxisNote.StartsWith("right", StringComparison.Ordinal)).Select(v => v.DisplayName).ToList() is { Count: > 0 } right ? [$"On the right axis: {string.Join(", ", right)}"] : Array.Empty<string>(),
        .. HasCriticalPoint ? ["Faint: at negative frequencies. The dashed circle is a gain of 1"] : ShowsNyquist ? ["The grid is the impedance as a multiple of the port's"] : Array.Empty<string>(),
        .. HasCriticalNote ? [CriticalNote] : Array.Empty<string>(),
        .. IsToleranceRun ? [SpreadText] : Array.Empty<string>(),
        .. ComparisonNote is { } note ? [note] : Array.Empty<string>(),
    ];

    /// <summary>The runs that go in the CSV: those chosen, and of a tolerance analysis all, since the band is made of all.</summary>
    private IReadOnlyList<StepRange> ExportedRuns => IsStepped ? [.. Steps.Where(s => IsToleranceRun || s.IsSelected).Select(s => s.Step)] : Ranges;

    /// <summary>
    /// Writes what is shown now as CSV: every sample of the plotted traces, not only those in view, or the table of values.
    /// Of a Nyquist plot or Smith chart, the real and imaginary parts instead of magnitude and phase.
    /// What to write is fixed at once, on the UI thread; the action can run on any other.
    /// </summary>
    public Action<Stream> PrepareCsv()
    {
        if (Plot.Scale is not { } scale)
        {
            var values = _all.Select(v => new CsvCurve(v.DisplayName, v.Vector)).ToList();
            return output => CsvExport.WriteValues(output, values);
        }

        var steps = Plot.Steps;
        var shown = Legend.Where(v => !v.IsHidden && !v.HasProblem).Select(v => (v.DisplayName, v.Vector, Item: v)).ToList();
        var runs = ExportedRuns;
        var cartesian = ShowsNyquist;
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Melange.Netlist.ToleranceRuns.RunParameter] = "run" };
        return output => CsvExport.WriteCurves(output, scale,
            [.. shown.Select(v => new CsvCurve(v.DisplayName, v.Vector, v.Vector.IsComplex && !cartesian ? v.Item.Phase(steps) : null, cartesian))], runs, names);
    }
}
