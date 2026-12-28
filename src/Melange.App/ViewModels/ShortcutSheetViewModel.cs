using CommunityToolkit.Mvvm.ComponentModel;
using Melange.App.Commands;

namespace Melange.App.ViewModels;

/// <summary>A command and its shortcuts, for the shortcut sheet.</summary>
public sealed record ShortcutRow(string Title, string Shortcuts);

/// <summary>A category of the shortcut sheet.</summary>
public sealed record ShortcutGroup(string Category, IReadOnlyList<ShortcutRow> Rows);

/// <summary>The shortcut sheet: every command with its current shortcuts, by category.</summary>
public sealed partial class ShortcutSheetViewModel(CommandRouter router) : ObservableObject
{
    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<ShortcutGroup> Groups { get; private set; } = [];

    public void Open()
    {
        Groups = [.. router.Registry.All
            .GroupBy(c => c.Category)
            .Select(g => new ShortcutGroup(g.Key, [.. g.Select(c => new ShortcutRow(
                c.Title,
                string.Join("   ", (router.Registry.ShortcutsFor(c.Id) is { Count: > 0 } set ? set : c.ViewKey is { } key ? [key] : []).Select(Gestures.Display)) is { Length: > 0 } keys ? keys : "—"))]))];
        IsOpen = true;
    }

    public void Close() => IsOpen = false;
}
