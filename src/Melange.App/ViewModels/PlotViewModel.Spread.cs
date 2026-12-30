using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Controls.Plotting;
using Melange.Core.Units;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.ViewModels;

/// <summary>
/// The runs of a tolerance analysis (Monte Carlo, worst case): the nominal curve with a band from the lowest to the highest
/// values of all runs, or every run as a thin line; and one run that can be picked to see its curve and part values.
/// </summary>
public sealed partial class PlotViewModel
{
    /// <summary>How strongly a run among many is drawn.</summary>
    private const byte RunAlpha = 80;

    /// <summary>Whether the steps are the runs of a tolerance analysis.</summary>
    public bool IsToleranceRun { get; private set; }

    /// <summary>The values of the parts in each run; null when they are not known (a result file opened by itself).</summary>
    public ToleranceRuns? Tolerance { get; init; }

    /// <summary>Whether every run is drawn as a line instead of a band around all.</summary>
    [ObservableProperty]
    public partial bool ShowsEveryRun { get; set; }

    /// <summary>The run drawn on top of the band; the nominal one for none.</summary>
    public StepItemViewModel? PickedRun
    {
        get => field ?? (IsToleranceRun ? Steps[0] : null);
        set
        {
            if (value is not null && !ReferenceEquals(value, PickedRun))
            {
                field = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PickedValues));
                Loaded = RefreshAsync();
            }
        }
    }

    /// <summary>What the list of steps is called.</summary>
    public string StepsTitle => IsToleranceRun ? "Runs" : "Steps";

    /// <summary>What is drawn, such as "Band of 100 runs around the nominal one".</summary>
    public string SpreadText
    {
        get
        {
            var runs = (Steps.Count - 1).ToString("N0", CultureInfo.CurrentCulture);
            return ShowsEveryRun || ShowsNyquist ? $"{runs} runs, and the nominal one on top" : $"Lowest to highest of {runs} runs around the nominal one";
        }
    }

    /// <summary>The part values of <see cref="PickedRun"/>, such as "R1 1.0092k (+0.92%)".</summary>
    public string PickedValues => Tolerance is not { } runs || PickedRun is not { Step.Index: > 0 } run || run.Step.Index >= runs.Count ? ""
        : string.Join("   ", runs.Parts.Select(p =>
        {
            var deviation = p.Deviations[run.Step.Index];
            var percent = (deviation * 100).ToString("+0.##;-0.##;0", CultureInfo.CurrentCulture) + "%";
            return p.Nominal is { } nominal
                ? $"{p.DisplayName}\u00A0{EngineeringNotation.FormatDisplay(nominal * (1 + deviation), null, 5)}\u00A0({percent})"
                : $"{p.DisplayName}\u00A0{percent}";
        }));

    /// <summary>The runs to work numbers out for: of a tolerance analysis only the nominal and the picked one.</summary>
    private List<StepItemViewModel> MeasuredSteps =>
        [.. Steps.Where(s => IsToleranceRun ? s.Step.Index == 0 || ReferenceEquals(s, PickedRun) : s.IsSelected)];

    private static bool AreToleranceRuns(Plot plot) =>
        HasCurvePerStep(plot) && plot.Steps.All(s => s.Parameters.Count == 1 && IsRunNumber(s.Parameters.Keys.First()));

    /// <summary>Whether a parameter counts the runs of a tolerance analysis.</summary>
    internal static bool IsRunNumber(string parameter) => parameter.Equals(ToleranceRuns.RunParameter, StringComparison.OrdinalIgnoreCase);

    partial void OnShowsEveryRunChanged(bool value)
    {
        OnPropertyChanged(nameof(SpreadText));
        Loaded = RefreshAsync();
    }

    /// <summary>A vector of a tolerance analysis: the nominal run, with the others as a band or as thin lines behind it.</summary>
    private IEnumerable<PlotTrace> SpreadOf(VectorItemViewModel item, MinMaxPyramid values, MinMaxPyramid? phase, PlotAxis axis)
    {
        var nominal = Steps[0];
        var others = Steps.Where(s => s.IsSelected && s.Step.Index > 0).ToList();
        var runs = ShowsEveryRun ? [] : others.Select(s => (s.Step.Start, s.Step.Count)).Prepend((nominal.Step.Start, nominal.Step.Count)).ToList();
        foreach (var trace in TracesOf(item.Name, $"{item.DisplayName} {nominal.Label}", item.Color, values, phase, nominal.Step, axis, band: runs, onTop: true))
        {
            yield return trace;
        }

        var thin = Color.FromArgb(RunAlpha, item.Color.R, item.Color.G, item.Color.B);
        foreach (var run in ShowsEveryRun ? others : [])
        {
            foreach (var trace in TracesOf(item.Name, $"{item.DisplayName} {run.Label}", thin, values, phase, run.Step, axis, thickness: 1))
            {
                yield return trace;
            }
        }

        if (PickedRun is { Step.Index: > 0 } picked)
        {
            foreach (var trace in TracesOf(item.Name, $"{item.DisplayName} {picked.Label}", item.Color, values, phase, picked.Step, axis, thickness: 1, onTop: true))
            {
                yield return trace;
            }
        }
    }
}
