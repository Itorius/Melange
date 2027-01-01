using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Melange.App.ViewModels;
using Melange.Controls.Schematic;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="PartEditorViewModel"/> over the window. Ctrl+Enter saves, Esc closes.</summary>
public sealed partial class PartEditor : UserControl
{
    private IInputElement? _focusedBefore;
    private PartEditorViewModel? _part;

    public PartEditor()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnUnusedKey, RoutingStrategies.Bubble);
        PreviewCanvas.PropertyChanged += (_, e) =>
        {
            if (e.Property == SchematicCanvas.SheetProperty || e.Property == BoundsProperty)
            {
                PreviewCanvas.ZoomToFit();
            }
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty)
            {
                return;
            }

            if (IsVisible)
            {
                _focusedBefore = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                Dispatcher.UIThread.Post(() => SourceText.Focus());
            }
            else
            {
                _focusedBefore?.Focus();
                _focusedBefore = null;
            }
        };
        DataContextChanged += (_, _) =>
        {
            _part?.LineRequested -= OnLineRequested;
            _part = DataContext as PartEditorViewModel;
            _part?.LineRequested += OnLineRequested;
        };
    }

    private void OnLineRequested(object? sender, int line)
    {
        // The selected line, which the text box scrolls to.
        var text = SourceText.Text ?? "";
        var start = 0;
        for (var i = 1; i < line && text.IndexOf('\n', start) is >= 0 and var end; i++)
        {
            start = end + 1;
        }

        var last = text.IndexOfAny(['\r', '\n'], start);
        SourceText.Focus();
        SourceText.SelectionStart = start;
        SourceText.SelectionEnd = last < 0 ? text.Length : last;
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        // A click beside the box does not throw away changes.
        if (!Box.IsPointerOver && _part is { IsChanged: false } part)
        {
            part.CancelCommand.Execute(null);
        }
    }

    private void OnPreviewKey(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta })
        {
            if (_part?.SaveCommand.CanExecute(null) == true)
            {
                _part.SaveCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    // After the fields, so that Esc closes an open list first.
    private void OnUnusedKey(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Escape)
        {
            _part?.CancelCommand.Execute(null);
            e.Handled = true;
        }
    }
}
