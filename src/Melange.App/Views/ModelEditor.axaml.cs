using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows the text editor of a <see cref="ProjectModelsViewModel"/> over the window. Ctrl+Enter applies, Esc closes without changes.</summary>
public sealed partial class ModelEditor : UserControl
{
    private IInputElement? _focusedBefore;

    public ModelEditor()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKey, RoutingStrategies.Tunnel);
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty)
            {
                return;
            }

            if (IsVisible)
            {
                _focusedBefore = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                Dispatcher.UIThread.Post(() => ModelText.Focus());
            }
            else
            {
                _focusedBefore?.Focus();
                _focusedBefore = null;
            }
        };
    }

    private ProjectModelsViewModel? Models => DataContext as ProjectModelsViewModel;

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        // A click beside the box does not throw away changes.
        if (!Box.IsPointerOver && Models is { IsChanged: false } models)
        {
            models.CancelCommand.Execute(null);
        }
    }

    private void OnPreviewKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Models?.CancelCommand.Execute(null);
            e.Handled = true;
        }
        else if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta })
        {
            Models?.ApplyCommand.Execute(null);
            e.Handled = true;
        }
    }
}
