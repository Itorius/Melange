using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Melange.App.ViewModels;
using Melange.Results.Digital;

namespace Melange.App.Views;

/// <summary>One row of a results list: a vector, or an expression with its edit and remove buttons.</summary>
public sealed partial class VectorItem : UserControl
{
    public VectorItem()
    {
        InitializeComponent();
        ItemMenu.Opening += (_, e) =>
        {
            if (DataContext is not VectorItemViewModel item || Box?.DataContext is not PlotViewModel plot)
            {
                e.Cancel = true;
                return;
            }

            // A vector of the results has nothing to edit.
            EditItem.IsVisible = NameExpression.IsVisible = RemoveItem.IsVisible = item.IsExpression;
            var format = PlotViewModel.FormatOf(item);
            ShowAsLogic.IsVisible = plot.CanShowAsLogic(item);
            ShowBus.IsVisible = item.IsPlotted && plot.CanShowBus && LogicLane.Of(item.Vector) is not null;
            BusFormats.IsVisible = format is not null;
            (Hexadecimal.IsChecked, Decimal.IsChecked, Binary.IsChecked) = (format == BusFormat.Hexadecimal, format == BusFormat.Decimal, format == BusFormat.Binary);
            var hasLogic = ShowAsLogic.IsVisible || ShowBus.IsVisible || BusFormats.IsVisible;
            LogicSeparator.IsVisible = hasLogic && item.IsExpression;
            e.Cancel = !hasLogic && !item.IsExpression;
            NameExpression.Header = DataContext is VectorItemViewModel { IsNamed: true } ? "Rename…" : "Name…";
        };
    }

    /// <summary>The plot whose list this row is in: the one of the expression box beside the list.</summary>
    private ExpressionBox? Box => this.GetVisualAncestors().OfType<DockPanel>()
        .Select(p => p.Children.OfType<ExpressionBox>().FirstOrDefault()).FirstOrDefault(b => b is not null);

    private void OnShowAsLogic(object? sender, RoutedEventArgs e)
    {
        if (DataContext is VectorItemViewModel item && Box?.DataContext is PlotViewModel plot)
        {
            _ = plot.ShowAsLogicAsync(item);
        }
    }

    private void OnShowBus(object? sender, RoutedEventArgs e) => (Box?.DataContext as PlotViewModel)?.ShowBus();

    private void OnHexadecimal(object? sender, RoutedEventArgs e) => SetFormat(BusFormat.Hexadecimal);

    private void OnDecimal(object? sender, RoutedEventArgs e) => SetFormat(BusFormat.Decimal);

    private void OnBinary(object? sender, RoutedEventArgs e) => SetFormat(BusFormat.Binary);

    private void SetFormat(BusFormat format)
    {
        if (DataContext is VectorItemViewModel item && Box?.DataContext is PlotViewModel plot)
        {
            plot.SetFormat(item, format);
        }
    }

    private void OnEdit(object? sender, RoutedEventArgs e)
    {
        if (DataContext is VectorItemViewModel item && Box is { DataContext: PlotViewModel plot } box)
        {
            plot.EditExpressionCommand.Execute(item);
            box.FocusText();
        }
    }

    /// <summary>The name is typed in the expression box, before the formula.</summary>
    private void OnName(object? sender, RoutedEventArgs e)
    {
        if (DataContext is VectorItemViewModel item && Box is { DataContext: PlotViewModel plot } box)
        {
            var length = plot.StartNaming(item);
            box.FocusText(length);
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
