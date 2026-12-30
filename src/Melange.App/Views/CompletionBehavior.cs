using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>
/// Suggestions under a text box while typing: Up and Down choose, Enter, Tab or a click takes one, Esc closes the list.
/// Down in an empty box shows everything. The keyboard stays in the text box.
/// </summary>
internal sealed class CompletionBehavior
{
    private readonly TextBox _box;
    private readonly Func<string, int, bool, Completion> _complete;
    private readonly Popup _popup;
    private readonly ListBox _list;
    private Completion _completion = Completion.None;
    private bool _applying;

    private CompletionBehavior(TextBox box, Func<string, int, bool, Completion> complete)
    {
        _box = box;
        _complete = complete;
        _list = new ListBox { Focusable = false, MaxHeight = 220, MinWidth = 140, Classes = { "completions" } };
        _popup = new Popup
        {
            PlacementTarget = box,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            VerticalOffset = 2,
            Child = new Border { Classes = { "completions" }, Child = _list },
        };
        ((ISetLogicalParent)_popup).SetParent(box);
        box.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        box.LostFocus += (_, _) => Close();
        box.DetachedFromVisualTree += (_, _) => Close();
        box.PropertyChanged += (_, e) =>
        {
            // The text changes before the caret moves, so look once both are done.
            if (e.Property == TextBox.TextProperty && !_applying && box.IsKeyboardFocusWithin)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => Suggest(all: false));
            }
        };

        // Pressed rather than selected, so the list never takes the keyboard from the box.
        _list.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is string item)
            {
                Accept(item);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private static readonly AttachedProperty<CompletionBehavior?> InstanceProperty =
        AvaloniaProperty.RegisterAttached<CompletionBehavior, TextBox, CompletionBehavior?>("Instance");

    /// <summary>Gives a text box suggestions; the function gets the text, the caret and whether to list everything.</summary>
    public static void Attach(TextBox box, Func<string, int, bool, Completion> complete) => box.SetValue(InstanceProperty, new CompletionBehavior(box, complete));

    public static bool IsAttached(TextBox box) => box.GetValue(InstanceProperty) is not null;

    /// <summary>Whether the box shows suggestions, which then get Enter and Esc.</summary>
    public static bool IsOpen(TextBox box) => box.GetValue(InstanceProperty)?._popup.IsOpen == true;

    /// <summary>What the box suggests now (for tests).</summary>
    internal static IReadOnlyList<string> ItemsOf(TextBox box) => IsOpen(box) ? box.GetValue(InstanceProperty)!._completion.Items : [];

    private void Suggest(bool all)
    {
        if (!_box.IsKeyboardFocusWithin)
        {
            return;
        }

        _completion = _complete(_box.Text ?? "", _box.CaretIndex, all);
        if (_completion.Items.Count == 0)
        {
            Close();
            return;
        }

        _list.ItemsSource = _completion.Items;
        _list.SelectedIndex = 0;
        _popup.IsOpen = true;
    }

    private void Close() => _popup.IsOpen = false;

    private void Accept(string item)
    {
        var (text, caret) = _completion.Apply(_box.Text ?? "", item);
        _applying = true;
        try
        {
            _box.Text = text;
            _box.CaretIndex = _box.SelectionStart = _box.SelectionEnd = caret;
        }
        finally
        {
            _applying = false;
        }

        Close();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (!_popup.IsOpen)
        {
            if (e.Key == Key.Down)
            {
                Suggest(all: true);
                e.Handled = _popup.IsOpen;
            }

            return;
        }

        switch (e.Key)
        {
            case Key.Down or Key.Up:
                var count = _completion.Items.Count;
                _list.SelectedIndex = (_list.SelectedIndex + (e.Key == Key.Down ? 1 : count - 1)) % count;
                _list.ScrollIntoView(_list.SelectedIndex);
                break;
            case Key.Enter or Key.Tab when _list.SelectedItem is string item:
                Accept(item);
                break;
            case Key.Escape:
                Close();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
