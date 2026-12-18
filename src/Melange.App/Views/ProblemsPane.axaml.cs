using Avalonia.Controls;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="ProblemsViewModel"/>.</summary>
public sealed partial class ProblemsPane : UserControl
{
    public ProblemsPane()
    {
        InitializeComponent();
        ProblemList.Tapped += (_, _) => OnSelectionChanged(null, null);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs? e)
    {
        if (ProblemList.SelectedItem is ProblemItem item)
        {
            (DataContext as ProblemsViewModel)?.Show(item);
        }
    }
}
