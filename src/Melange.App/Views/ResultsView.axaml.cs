using Avalonia.Controls;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="ResultsViewModel"/>; fits the plot when another profile's results are shown.</summary>
public sealed partial class ResultsView : UserControl
{
    private ResultsViewModel? _viewModel;

    public ResultsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.FitRequested -= OnFitRequested;
            }

            _viewModel = DataContext as ResultsViewModel;
            if (_viewModel is not null)
            {
                _viewModel.FitRequested += OnFitRequested;
            }
        };

        // Pointing at a vector in the list lights up its net or part on the schematic, as pointing at its trace does.
        VectorList.PointerMoved += (_, e) => SetHovered(PlotView.VectorUnder(e));
        VectorList.PointerExited += (_, _) => SetHovered(null);
    }

    private void SetHovered(string? vector)
    {
        if (_viewModel?.SelectedPlot is { } plot)
        {
            plot.HoveredVector = vector;
        }
    }

    private void OnFitRequested(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(PlotView.AutoScaleAll, Avalonia.Threading.DispatcherPriority.Background);

    /// <summary>Measurements go beside the plot where both have room, else below it.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var beside = e.NewSize.Width >= 1000;
        DockPanel.SetDock(MeasurementPanel, beside ? Avalonia.Controls.Dock.Right : Avalonia.Controls.Dock.Bottom);
        MeasurementPanel.MaxWidth = beside ? 340 : double.PositiveInfinity;
        MeasurementPanel.BorderThickness = beside ? new Avalonia.Thickness(1, 0, 0, 0) : new Avalonia.Thickness(0, 1, 0, 0);
        MeasurementPanel.Padding = beside ? new Avalonia.Thickness(10, 0, 0, 0) : new Avalonia.Thickness(0, 6, 0, 0);
    }
}
