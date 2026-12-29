using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="FieldViewModel"/>. Enter or leaving a typed field applies it; Esc puts it back.</summary>
public sealed partial class FieldView : UserControl
{
    public FieldView()
    {
        InitializeComponent();
        CompletionBehavior.Attach(TypedText, (text, caret, all) => (DataContext as FieldViewModel)?.Complete(text, caret, all) ?? Completion.None);
        AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, (_, e) => FieldOf(e.Source)?.Commit(), RoutingStrategies.Bubble);
    }

    private FieldViewModel? FieldOf(object? source) => source is TextBox ? DataContext as FieldViewModel : null;

    private void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        // While names are suggested, the keys are the list's.
        if (FieldOf(e.Source) is not { } field || CompletionBehavior.IsOpen(TypedText))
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
}
