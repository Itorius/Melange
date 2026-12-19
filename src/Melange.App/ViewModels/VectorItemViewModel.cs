using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>A vector in the side panel: checking it plots it.</summary>
public sealed partial class VectorItemViewModel(ResultVector vector, Action<VectorItemViewModel> changed) : ObservableObject
{
    public ResultVector Vector { get; } = vector;

    /// <summary>The simulator's name for the vector, such as <c>V(n001)</c>; what layouts and lookups use.</summary>
    public string Name => Vector.Name;

    /// <summary>The name shown: the simulator's, or one in the user's net and part names (<c>V(Vin+)</c>).</summary>
    [ObservableProperty]
    public partial string DisplayName { get; set; } = vector.Name;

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
