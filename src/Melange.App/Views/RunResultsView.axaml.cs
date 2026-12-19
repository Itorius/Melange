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
    }

    private void OnFitRequested(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(RunPlotView.AutoScale, Avalonia.Threading.DispatcherPriority.Background);
}
