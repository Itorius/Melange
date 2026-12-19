using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Melange.App.ViewModels;
using Melange.Controls.Plotting;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="PlotViewModel"/>: used by the Results document and the simulation results beside the schematic.</summary>
public sealed partial class PlotView : UserControl
{
    private string? _overTrace;
    private string? _overLegend;

    public PlotView()
    {
        InitializeComponent();

        // The trace under the pointer, on the plot or in the legend, so the schematic can light up its net.
        Plot.PropertyChanged += (_, e) =>
        {
            if (e.Property == WaveformPlot.HoveredTraceProperty)
            {
                _overTrace = Plot.HoveredTrace?.Name;
                UpdateHovered();
            }
        };
        LegendItems.PointerMoved += (_, e) =>
        {
            _overLegend = VectorUnder(e);
            UpdateHovered();
        };
        LegendItems.PointerExited += (_, _) =>
        {
            _overLegend = null;
            UpdateHovered();
        };
        DataContextChanged += (_, _) => (_overTrace, _overLegend) = (null, null);
    }

    /// <summary>Fits the plot to its traces.</summary>
    public void AutoScale() => Plot.AutoScale();

    /// <summary>The vector whose item is under the pointer in a list of <see cref="VectorItemViewModel"/>s; null for none.</summary>
    internal static string? VectorUnder(PointerEventArgs e) =>
        (e.Source as StyledElement)?.DataContext is VectorItemViewModel item ? item.Name : null;

    private void UpdateHovered()
    {
        if (DataContext is PlotViewModel plot)
        {
            plot.HoveredVector = _overLegend ?? _overTrace;
        }
    }
}
