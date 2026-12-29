using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows an <see cref="InspectorViewModel"/>. Enter or leaving a field applies it; Esc puts it back.</summary>
public sealed partial class InspectorPane : UserControl
{
    public InspectorPane()
    {
        InitializeComponent();
        DesignatorBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Inspector?.CommitDesignator();
                e.Handled = true;
            }
        };
        PortNameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Inspector?.CommitPortName();
                e.Handled = true;
            }
        };
        LabelNameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Inspector?.CommitLabelName();
                e.Handled = true;
            }
        };
        CommitOnLeaving(LabelGroup, () => Inspector?.CommitLabelName());
        CommitOnLeaving(PortGroup, () => Inspector?.CommitPortName());
        CommitOnLeaving(DesignatorGroup, () => Inspector?.CommitDesignator());
        AddHandler(KeyDownEvent, OnParameterKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, OnParameterLostFocus, RoutingStrategies.Bubble);
    }

    private InspectorViewModel? Inspector => DataContext as InspectorViewModel;

    /// <summary>Applies a name when the keyboard leaves it and its options, so that they can still be changed after typing.</summary>
    private static void CommitOnLeaving(Panel group, Action commit) => group.AddHandler(LostFocusEvent, (_, e) =>
    {
        if (e.NewFocusedElement is not Visual next || !group.IsVisualAncestorOf(next))
        {
            commit();
        }
    });

    /// <summary>Puts the keyboard in the first field (the inspect command, E or a double click on a part).</summary>
    public void FocusFirstField()
    {
        var first = this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Classes.Contains("parameter") && c.IsEffectivelyVisible)
            ?? (Control)(Inspector?.HasPort == true ? PortNameBox : Inspector?.HasLabel == true ? LabelNameBox : DesignatorBox);
        first.Focus();
        (first as TextBox)?.SelectAll();
    }

    private static ParameterRowViewModel? RowOf(object? source) =>
        (source as Control)?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).OfType<ParameterRowViewModel>().FirstOrDefault();

    private void OnParameterKeyDown(object? sender, KeyEventArgs e)
    {
        if (RowOf(e.Source) is not { } row || e.Source is not Control)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            row.Commit();
            e.Handled = true;
        }
    }

    private void OnParameterLostFocus(object? sender, RoutedEventArgs e) => RowOf(e.Source)?.Commit();
}
