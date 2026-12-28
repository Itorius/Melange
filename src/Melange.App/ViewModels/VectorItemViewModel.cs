using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.Expressions;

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
    [NotifyPropertyChangedFor(nameof(Tip))]
    public partial string DisplayName { get; set; } = vector.Name;

    /// <summary>The expression this is, or null for a vector of the results.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tip))]
    public partial string? Expression { get; set; }

    public bool IsExpression => Expression is not null;

    /// <summary>Whether the expression has a name of its own (<see cref="Name"/>), which others can use.</summary>
    public bool IsNamed { get; init; }

    /// <summary>The expression as typed, with its name: <c>gain = V(out)/V(in)</c>.</summary>
    public string Source => ExpressionNames.Join(IsNamed ? Name : null, Expression ?? Name);

    /// <summary>What the name stands for.</summary>
    public string Tip => IsNamed ? Source : DisplayName;

    /// <summary>The expression over the waveform, before a spectrum is taken of it; what other expressions read.</summary>
    public ResultVector? Evaluated { get; private set; }

    /// <summary>The simulator's names of the vectors this shows: its own, or those its expression uses.</summary>
    public IReadOnlyList<string> References { get; private set; } = [vector.Name];

    /// <summary>Why an expression has no values in these results (a net that is gone, say); null when it has.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; private set; }

    public bool HasProblem => Problem is not null;

    /// <summary>Takes the values of an expression that was worked out again.</summary>
    /// <param name="shown">What to plot.</param>
    /// <param name="evaluated">The values other expressions read; null when there are none.</param>
    /// <param name="references">The simulator's vectors it is made of.</param>
    /// <param name="problem">Why there are no values.</param>
    public void SetValues(ResultVector shown, ResultVector? evaluated, IReadOnlyList<string> references, string? problem)
    {
        Grow(shown);
        (Evaluated, References, Problem) = (evaluated, references, problem);
    }

    /// <summary>The continuous phase of an AC vector, in degrees; the same vector every time, so its pyramid is kept.</summary>
    public ResultVector Phase(IReadOnlyList<StepRange> steps) => _phase ??= ContinuousPhase.Of(Vector, steps);

    private ResultVector? _phase;

    public string Unit => Vector.Unit;

    /// <summary>Which axis the trace is on when it is not the left one, for the legend: "right axis" or "below".</summary>
    [ObservableProperty]
    public partial string AxisNote { get; set; } = "";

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
