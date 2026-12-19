using Avalonia.Controls;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="ViewModels.PlotViewModel"/>: used by the Results document and the simulation results beside the schematic.</summary>
public sealed partial class PlotView : UserControl
{
    public PlotView() => InitializeComponent();

    /// <summary>Fits the plot to its traces.</summary>
    public void AutoScale() => Plot.AutoScale();
}
