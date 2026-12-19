using Avalonia.Controls;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>The results document: the plot, or the table of values for an operating point.</summary>
public sealed partial class ResultsView : UserControl
{
    private MainWindowViewModel? _viewModel;

    public ResultsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.ZoomToFitRequested -= OnZoomToFitRequested;
            }

            _viewModel = DataContext as MainWindowViewModel;
            if (_viewModel is not null)
            {
                _viewModel.ZoomToFitRequested += OnZoomToFitRequested;
            }
        };
    }

    private void OnZoomToFitRequested(object? sender, EventArgs e) => PlotView.AutoScale();
}
