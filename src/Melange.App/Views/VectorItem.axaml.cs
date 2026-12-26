using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>One row of a results list: a vector, or an expression with its edit and remove buttons.</summary>
public sealed partial class VectorItem : UserControl
{
    public VectorItem() => InitializeComponent();

    /// <summary>The plot whose list this row is in: the one of the expression box beside the list.</summary>
    private ExpressionBox? Box => this.GetVisualAncestors().OfType<DockPanel>()
        .Select(p => p.Children.OfType<ExpressionBox>().FirstOrDefault()).FirstOrDefault(b => b is not null);

    private void OnEdit(object? sender, RoutedEventArgs e)
    {
        if (DataContext is VectorItemViewModel item && Box is { DataContext: PlotViewModel plot } box)
        {
            plot.EditExpressionCommand.Execute(item);
            box.FocusText();
        }
    }

    private void OnRemove(object? sender, RoutedEventArgs e)
    {
        if (DataContext is VectorItemViewModel item && Box?.DataContext is PlotViewModel plot)
        {
            plot.RemoveExpressionCommand.Execute(item);
        }
    }
}
