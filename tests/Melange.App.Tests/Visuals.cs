using Avalonia;
using Avalonia.Controls;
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
