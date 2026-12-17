using Melange.Application.Commands;

namespace Melange.App.Commands;

/// <summary>
/// The app's commands and their default shortcuts, close to KiCad and Altium where those have
/// one (docs/architecture/11-design-system.md). Every user action is one of these.
/// </summary>
public static class AppCommands
{
    public const string Open = "file.open";
    public const string Exit = "file.exit";
    public const string ZoomToFit = "view.zoomToFit";
    public const string FrameTime = "view.frameTime";
    public const string ToggleCursors = "plot.toggleCursors";
    public const string ToggleLogX = "plot.toggleLogX";
    public const string CommandPalette = "view.commandPalette";
    public const string ShortcutSheet = "help.shortcuts";

    public static IReadOnlyList<CommandInfo> All { get; } =
    [
        new(Open, "Open results…", "File", "Ctrl+O", "FolderOpen"),
        new(Exit, "Exit", "File", "Ctrl+Q"),
        new(ZoomToFit, "Zoom to fit", "View", "Home", "Scan"),
        new(FrameTime, "Show frame time", "View", "F12"),
        new(ToggleCursors, "Measurement cursors", "Plot", "C", "Crosshair"),
        new(ToggleLogX, "Logarithmic x axis", "Plot", "L"),
        new(CommandPalette, "Command palette", "View", ["Ctrl+Shift+P", "Ctrl+K"], "Search"),
        new(ShortcutSheet, "Keyboard shortcuts", "Help", ["Shift+OemQuestion", "Ctrl+F1"], "Keyboard"),
    ];

    /// <summary>A registry with every app command.</summary>
    public static CommandRegistry CreateRegistry()
    {
        var registry = new CommandRegistry();
        foreach (var command in All)
        {
            registry.Register(command);
        }

        return registry;
    }
}
