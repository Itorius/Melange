using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.ViewModels;

/// <summary>A vector or a trace expression in the side panel: checking it plots it.</summary>
public sealed partial class VectorItemViewModel(ResultVector vector, Action<VectorItemViewModel> changed) : ObservableObject
{
    public ResultVector Vector { get; private set; } = vector;

    /// <summary>Goes on with the same vector when it has more points (during a run).</summary>
    public void Grow(ResultVector longer)
    {
        Vector = longer;
        _phase = null;
    }

    /// <summary>The simulator's name for the vector, such as <c>V(n001)</c>; what layouts and lookups use.</summary>
    public string Name => Vector.Name;

    /// <summary>The name shown: the simulator's, or one in the user's net and part names (<c>V(Vin+)</c>).</summary>
    [ObservableProperty]
    public partial string DisplayName { get; set; } = vector.Name;

    /// <summary>The expression this is, or null for a vector of the results.</summary>
    public string? Expression { get; init; }

    public bool IsExpression => Expression is not null;

    /// <summary>The simulator's names of the vectors this shows: its own, or those its expression uses.</summary>
    public IReadOnlyList<string> References { get; init; } = [vector.Name];

    /// <summary>Why an expression has no values in these results (a net that is gone, say); null when it has.</summary>
    public string? Problem { get; init; }

    public bool HasProblem => Problem is not null;

    /// <summary>The continuous phase of an AC vector, in degrees; the same vector every time, so its pyramid is kept.</summary>
    public ResultVector Phase(IReadOnlyList<StepRange> steps) => _phase ??= ContinuousPhase.Of(Vector, steps);

    private ResultVector? _phase;

    public string Unit => Vector.Unit;

    [ObservableProperty]
    public partial bool IsPlotted { get; set; }

    /// <summary>Plotted, but hidden from the legend.</summary>
    [ObservableProperty]
    public partial bool IsHidden { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Brush))]
    public partial Color Color { get; set; } = Colors.Transparent;

    public IBrush Brush => new SolidColorBrush(Color);

    /// <summary>Hides or shows the trace (from the legend).</summary>
    [RelayCommand]
    private void ToggleHidden() => IsHidden = !IsHidden;

    partial void OnIsPlottedChanged(bool value)
    {
        if (!value)
        {
            IsHidden = false;
        }

        changed(this);
    }

    partial void OnIsHiddenChanged(bool value) => changed(this);
}
