using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Melange.Application.Commands;
using Melange.Controls;

namespace Melange.App.Commands;

/// <summary>
/// Runs the registered commands for one window: holds what each command does, wires the window's
/// menu items and buttons marked with <c>Cmd.Id</c>, and turns key presses into commands
/// using the registry's current shortcuts.
/// </summary>
public sealed class CommandRouter
{
    private readonly Dictionary<string, ICommand> _handlers = new(StringComparer.Ordinal);
    private readonly List<Control> _wired = [];

    public CommandRouter(CommandRegistry registry)
    {
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
        Registry.Changed += (_, _) => Refresh();
    }

    public CommandRegistry Registry { get; }

    /// <summary>
    /// The router of the window <paramref name="control"/> is in, or of the window that owns it
    /// (a floating pane's window, say) or shows it (a menu, which has a window of its own on a desktop); null when there is none.
    /// </summary>
    public static CommandRouter? For(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        for (var top = TopLevel.GetTopLevel(control); top is not null; top = top is PopupRoot popup ? popup.ParentTopLevel : (top as Window)?.Owner)
        {
            if (top is ICommandHost host)
            {
                return host.Commands;
            }
        }

        return null;
    }

    /// <summary>The ids that have something to run.</summary>
    public IReadOnlyCollection<string> HandledIds => _handlers.Keys;

    public void Handle(string id, ICommand command)
    {
        if (Registry.Find(id) is null)
        {
            throw new ArgumentException($"{id} is not a registered command.", nameof(id));
        }

        _handlers[id] = command ?? throw new ArgumentNullException(nameof(command));
    }

    public ICommand? CommandFor(string id) => _handlers.GetValueOrDefault(id);

    public bool CanExecute(string id) => _handlers.TryGetValue(id, out var command) && command.CanExecute(null);

    /// <summary>Runs <paramref name="id"/> if it can run now; returns whether it did.</summary>
    public bool Execute(string id)
    {
        if (!CanExecute(id))
        {
            return false;
        }

        _handlers[id].Execute(null);
        return true;
    }

    /// <summary>Finds every control under <paramref name="root"/> with a <c>Cmd.Id</c> and wires it.</summary>
    public void Wire(ILogical root)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach (var control in root.GetSelfAndLogicalDescendants().OfType<Control>().Where(c => Cmd.GetId(c) is not null))
        {
            if (!_wired.Contains(control))
            {
                _wired.Add(control);
            }

            Apply(control);
        }
    }

    /// <summary>
    /// Runs the command bound to a key press. Keys without Ctrl, Alt or Meta are left to a focused
    /// text box, so typing "c" in a filter does not toggle the cursors.
    /// </summary>
    public bool TryHandle(Key key, KeyModifiers modifiers, IInputElement? focused)
    {
        if (Gestures.FromKey(key, modifiers) is not { } shortcut)
        {
            return false;
        }

        if (focused is TextBox && Shortcut.IsPlainKey(shortcut))
        {
            return false;
        }

        return Registry.CommandFor(shortcut) is { } id && Execute(id);
    }

    private void Refresh()
    {
        foreach (var control in _wired)
        {
            Apply(control);
        }
    }

    private void Apply(Control control)
    {
        var id = Cmd.GetId(control)!;
        var info = Registry.Find(id) ?? throw new InvalidOperationException($"{control.GetType().Name} refers to the unknown command {id}.");
        var shortcut = Registry.ShownShortcut(id);
        switch (control)
        {
            case MenuItem item:
                item.Header ??= info.Title;
                Cmd.SetShowsViewKey(item, Registry.PrimaryShortcut(id) is null && shortcut is not null);
                item.InputGesture = Gestures.ToKeyGesture(shortcut);
                // A check menu item toggles its own bound state; giving it the command too would toggle twice.
                if (item.ToggleType == MenuItemToggleType.None)
                {
                    item.Command = CommandFor(id);
                }

                if (info.Icon is { } icon && item.Icon is null && control.TryFindResource("Icon." + icon, out var data) && data is Avalonia.Media.Geometry geometry)
                {
                    item.Icon = new Icon { Data = geometry };
                }

                break;
            case ToggleButton toggle:
                ToolTip.SetTip(toggle, Tip(info.Title, shortcut));
                break;
            case Button button:
                ToolTip.SetTip(button, Tip(info.Title, shortcut));
                button.Command = CommandFor(id);
                break;
            default:
                break;
        }
    }

    private static string Tip(string title, string? shortcut) =>
        shortcut is null ? title : $"{title} ({Gestures.Display(shortcut)})";
}
