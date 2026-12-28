namespace Melange.Application.Commands;

/// <summary>
/// A user action: what menus, toolbars, the command palette and key bindings show for it. The
/// front end supplies what it does; the same ids can back the MCP tools later
/// (docs/architecture/10-automation-mcp.md).
/// </summary>
/// <param name="Id">Stable id, "area.action" (e.g. "file.open"); key bindings are stored by it.</param>
/// <param name="Title">What menus and the palette show.</param>
/// <param name="Category">Groups commands in the palette and the keyboard settings ("File", "View").</param>
/// <param name="DefaultShortcuts">Default key gestures (see <see cref="Shortcut"/>); empty for none.</param>
/// <param name="Icon">An icon name from the theme's icon set ("FolderOpen"), or null.</param>
public sealed record CommandInfo(string Id, string Title, string Category, IReadOnlyList<string> DefaultShortcuts, string? Icon = null)
{
    public CommandInfo(string id, string title, string category, string? defaultShortcut = null, string? icon = null)
        : this(id, title, category, defaultShortcut is null ? [] : [defaultShortcut], icon)
    {
    }

    /// <summary>
    /// A key that does this while the view the command is about has the keyboard, such as <c>W</c> for a wire on the
    /// schematic; null for none. The view handles it, so it is shown like a shortcut but cannot be changed.
    /// </summary>
    public string? ViewKey { get; init; }
}
