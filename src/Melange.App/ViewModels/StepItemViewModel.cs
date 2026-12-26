using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Core.Units;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>One run of a stepped analysis, in the step selector and the legend.</summary>
public sealed partial class StepItemViewModel(StepRange step, Color color, Action changed) : ObservableObject
{
    /// <summary>The step's points; the last step of a run that is going on gets more.</summary>
    public StepRange Step { get; internal set; } = step;

    /// <summary>The step's parameter values (<c>R=1k</c>), or its number when the log had none.</summary>
    public string Label { get; } = LabelOf(step);

    public static string LabelOf(StepRange step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Parameters.Count == 0 ? "Step " + (step.Index + 1).ToString(CultureInfo.InvariantCulture)
            : string.Join(", ", step.Parameters.Select(p => PlotViewModel.IsRunNumber(p.Key) ? RunName((int)p.Value) : $"{p.Key}={EngineeringNotation.FormatDisplay(p.Value, null, 6)}"));
    }

    /// <summary>A run of a tolerance analysis by its number; the first has the nominal values.</summary>
    public static string RunName(int run) => run == 0 ? "nominal" : "run " + run.ToString(CultureInfo.InvariantCulture);

    public Color Color { get; } = color;

    public IBrush Brush { get; } = new SolidColorBrush(color);

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;

    partial void OnIsSelectedChanged(bool value) => changed();
}
