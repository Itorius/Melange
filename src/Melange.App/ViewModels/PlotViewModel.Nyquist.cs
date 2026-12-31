using CommunityToolkit.Mvvm.ComponentModel;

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
    public partial bool IsNyquist { get; set; }

    /// <summary>Whether the traces are drawn in the complex plane instead of over the frequency.</summary>
    public bool ShowsNyquist => IsNyquist && HasPhase;

    /// <summary>Whether magnitude and phase are drawn over the frequency.</summary>
    public bool ShowsBode => HasPhase && !IsNyquist;

    /// <summary>Whether the runs of a tolerance analysis can be drawn as a band; in the complex plane they are always lines.</summary>
    public bool CanShowBand => IsToleranceRun && !ShowsNyquist;

    /// <summary>The point that the curve of a stable loop does not go around: -1, or 1 for a loop gain measured inverted.</summary>
    public double CriticalPoint => IsResponseInverted ? 1 : -1;

    /// <summary>Whether to say why +1 is marked and not -1.</summary>
    public bool HasCriticalNote => ShowsNyquist && IsResponseInverted;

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
                : ShowsNyquist ? item.Vector.IsComplex ? "" : "not in a Nyquist plot"
                : axes.Of(item) switch { Melange.Controls.Plotting.PlotAxis.Right => "right axis", Melange.Controls.Plotting.PlotAxis.Below => "below", _ => "" };
        }
    }
}
