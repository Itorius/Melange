using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="SimulationPaneViewModel"/>. Enter or leaving a typed field applies it; Esc puts it back.</summary>
public sealed partial class SimulationPane : UserControl
{
    public SimulationPane()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, OnFieldLostFocus, RoutingStrategies.Bubble);
    }

    /// <summary>Puts the keyboard in the profile picker (the show command).</summary>
    public void FocusFirstField() => ProfilePicker.Focus();

    private static FieldViewModel? FieldOf(object? source) =>
        source is TextBox box ? box.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).OfType<FieldViewModel>().FirstOrDefault() : null;

    private void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (FieldOf(e.Source) is not { } field)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            field.Commit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            field.Revert();
            e.Handled = true;
        }
    }

    private void OnFieldLostFocus(object? sender, RoutedEventArgs e) => FieldOf(e.Source)?.Commit();
}
