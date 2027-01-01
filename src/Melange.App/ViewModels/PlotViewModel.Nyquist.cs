using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Controls.Plotting;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>The complex plane as another way to look at AC results: the same traces, drawn as a Nyquist plot.</summary>
public sealed partial class PlotViewModel
{
    /// <summary>Whether a Nyquist plot was asked for; it is shown when the results are complex (<see cref="ShowsNyquist"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNyquist))]
    [NotifyPropertyChangedFor(nameof(ShowsBode))]
    [NotifyPropertyChangedFor(nameof(CanShowBand))]
    [NotifyPropertyChangedFor(nameof(SpreadText))]
    [NotifyPropertyChangedFor(nameof(HasCriticalNote))]
    [NotifyPropertyChangedFor(nameof(HasCriticalPoint))]
    public partial bool IsNyquist { get; set; }

    /// <summary>Whether the traces are drawn in the complex plane instead of over the frequency.</summary>
    public bool ShowsNyquist => IsNyquist && HasPhase;

    /// <summary>The impedances of the ports of S-parameters, which the grid of their Smith chart is about; empty when not known.</summary>
    public IReadOnlyList<double> PortImpedances { get; init; } = [];

    /// <summary>S-parameters in the complex plane are a Smith chart, and other results a Nyquist plot, for which this is null.</summary>
    public SmithChart? Smith => Plot.Kind == AnalysisKind.SParameters ? field ??= new SmithChart(PortImpedances) : null;

    /// <summary>What the complex plane is called for these results.</summary>
    public string ComplexPlaneName => Smith is null ? "_Nyquist plot" : "S_mith chart";

    /// <summary>Whether the Nyquist plot is shown, with the point that matters for stability.</summary>
    public bool HasCriticalPoint => ShowsNyquist && Smith is null;

    /// <summary>Whether magnitude and phase are drawn over the frequency.</summary>
    public bool ShowsBode => HasPhase && !IsNyquist;

    /// <summary>Whether the runs of a tolerance analysis can be drawn as a band; in the complex plane they are always lines.</summary>
    public bool CanShowBand => IsToleranceRun && !ShowsNyquist;

    /// <summary>The point that the curve of a stable loop does not go around: -1, or 1 for a loop gain measured inverted.</summary>
    public double CriticalPoint => IsResponseInverted ? 1 : -1;

    /// <summary>Whether to say why +1 is marked and not -1.</summary>
    public bool HasCriticalNote => HasCriticalPoint && IsResponseInverted;

    /// <summary>What to say when <see cref="HasCriticalNote"/>.</summary>
    public string CriticalNote => "This loop gain was measured inverted, so the point to stay clear of is +1 instead of -1.";

    private Axes? _axes;

    partial void OnIsNyquistChanged(bool value)
    {
        UpdateAxisNotes();
        Measured = MeasureAsync();
    }

    private void UpdateAxisNotes()
    {
        foreach (var item in Legend)
        {
            item.AxisNote = item.IsHidden || _axes is not { } axes ? ""
                : ShowsNyquist ? !item.Vector.IsComplex || (Smith is not null && item.Vector.Unit.Length > 0) ? Smith is null ? "not in a Nyquist plot" : "not in a Smith chart" : ""
                : axes.Of(item) switch { PlotAxis.Right => "right axis", PlotAxis.Below => "below", _ => "" };
        }
    }
}
