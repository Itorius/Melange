using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Melange.App.Tests;

internal static class Visuals
{
    /// <summary>
    /// The control named <paramref name="name"/> shown anywhere under <paramref name="root"/>.
    /// Panes of the workbench are templated views with name scopes of their own, which
    /// <c>FindControl</c> on the window does not see.
    /// </summary>
    public static T Named<T>(this Visual root, string name)
        where T : Control
    {
        Settle(root);
        return root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
            ?? throw new InvalidOperationException($"No {typeof(T).Name} named {name} is shown.");
    }

    /// <summary>
    /// Types as Windows does: each character is a key press first, and becomes text only if nothing handled that press.
    /// (<c>KeyTextInput</c> alone gives the text to the field in any case.) A brace is typed with AltGr, which is Ctrl+Alt.
    /// </summary>
    public static void TypeKeys(this TopLevel window, string text)
    {
        foreach (var c in text)
        {
            var handled = false;
            void OnKey(object? sender, KeyEventArgs e) => handled = e.Handled;
            window.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Bubble, handledEventsToo: true);
            var (key, physical) = c switch
            {
                >= '0' and <= '9' => (Key.D0 + (c - '0'), PhysicalKey.Digit0 + (c - '0')),
                >= 'a' and <= 'z' => (Key.A + (c - 'a'), PhysicalKey.A + (c - 'a')),
                '.' => (Key.OemPeriod, PhysicalKey.Period),
                '{' => (Key.B, PhysicalKey.B),
                '}' => (Key.N, PhysicalKey.N),
                _ => throw new ArgumentOutOfRangeException(nameof(text), c, "No key for this character."),
            };
            window.KeyPress(key, c is '{' or '}' ? RawInputModifiers.Control | RawInputModifiers.Alt : RawInputModifiers.None, physical, c.ToString());
            window.RemoveHandler(InputElement.KeyDownEvent, OnKey);
            if (!handled)
            {
                window.KeyTextInput(c.ToString());
            }

            Settle(window);
        }
    }

    /// <summary>
    /// Runs queued UI work and lays out until nothing changes: Dock builds pane contents in a
    /// posted job, after the layout pass that makes room for them.
    /// </summary>
    public static void Settle(this Visual root)
    {
        var top = TopLevel.GetTopLevel(root);
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            top?.UpdateLayout();
        }
    }
}
