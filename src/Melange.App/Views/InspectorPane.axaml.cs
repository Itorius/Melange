using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
        TapNetsBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Inspector?.CommitTapNets();
                e.Handled = true;
            }
        };
        CommitOnLeaving(TapGroup, () => Inspector?.CommitTapNets());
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

    /// <summary>Puts the keyboard in the name of the new row, once it is there.</summary>
    private void OnAddParameter(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(
        () => SheetParameterList.GetVisualDescendants().OfType<TextBox>().LastOrDefault(b => b.Classes.Contains("parameterName"))?.Focus(),
        DispatcherPriority.Loaded);

    /// <summary>Puts the keyboard in the first field (the inspect command, E or a double click on a part).</summary>
    public void FocusFirstField()
    {
        var first = this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Classes.Contains("parameter") && c.IsEffectivelyVisible)
            ?? (Control)(Inspector?.HasPort == true ? PortNameBox : Inspector?.HasLabel == true ? LabelNameBox : Inspector?.HasTap == true ? TapNetsBox : Inspector?.HasSheet == true ? FirstSheetField() : DesignatorBox);
        first.Focus();
        (first as TextBox)?.SelectAll();
    }

    private Control FirstSheetField() =>
        SheetParameterList.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(b => b.Classes.Contains("parameterValue")) ?? (Control)AddParameterButton;

    /// <summary>Applies the row that has the field, of the part, of the sheet or of a coupling; null when it is in none.</summary>
    private static Action? CommitOf(object? source) =>
        (source as Control)?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).FirstOrDefault(c => c is ParameterRowViewModel or SheetParameterRowViewModel or CouplingRowViewModel) switch
        {
            ParameterRowViewModel row => row.Commit,
            SheetParameterRowViewModel row => row.Commit,
            CouplingRowViewModel row => row.Commit,
            _ => null,
        };

    private void OnParameterKeyDown(object? sender, KeyEventArgs e)
    {
        // Enter takes a suggestion first.
        if (e.Key == Key.Enter && e.Source is not Button && !(e.Source is TextBox box && CompletionBehavior.IsOpen(box)) && CommitOf(e.Source) is { } commit)
        {
            commit();
            e.Handled = true;
        }
    }

    private void OnParameterLostFocus(object? sender, RoutedEventArgs e) => CommitOf(e.Source)?.Invoke();
}
