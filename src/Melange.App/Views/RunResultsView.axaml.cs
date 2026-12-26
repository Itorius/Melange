using Avalonia.Controls;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="RunResultsViewModel"/>; fits the plot when another profile's results are shown.</summary>
public sealed partial class RunResultsView : UserControl
{
    private RunResultsViewModel? _viewModel;

    public RunResultsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.FitRequested -= OnFitRequested;
            }

            _viewModel = DataContext as RunResultsViewModel;
            if (_viewModel is not null)
            {
                _viewModel.FitRequested += OnFitRequested;
            }
        };

        // Pointing at a vector in the list lights up its net or part on the schematic, as pointing at its trace does.
        RunVectorList.PointerMoved += (_, e) => SetHovered(PlotView.VectorUnder(e));
        RunVectorList.PointerExited += (_, _) => SetHovered(null);
    }

    private void SetHovered(string? vector)
    {
        if (_viewModel?.SelectedPlot is { } plot)
        {
            plot.HoveredVector = vector;
        }
    }

    private void OnFitRequested(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(RunPlotView.AutoScale, Avalonia.Threading.DispatcherPriority.Background);
}
