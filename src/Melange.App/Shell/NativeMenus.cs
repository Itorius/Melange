using Avalonia.Controls;
using Avalonia.Input;

namespace Melange.App.Shell;

/// <summary>
/// Copies a window's <see cref="Menu"/> into a <see cref="NativeMenu"/> for the macOS menu bar,
/// so there is one menu to maintain. Items keep their header, shortcut, command, check state and
/// enabled state; submenus filled from an items source are rebuilt each time they open.
/// </summary>
public static class NativeMenus
{
    /// <param name="menu">The window's menu, already wired to its commands.</param>
    /// <param name="itemsFor">
    /// The items of a submenu filled from an items source, such as recent files; null for an item
    /// whose submenu is its own child items.
    /// </param>
    public static NativeMenu FromMenu(Menu menu, Func<MenuItem, IEnumerable<NativeMenuItemBase>?> itemsFor)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(itemsFor);
        var native = new NativeMenu();
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            native.Items.Add(Convert(item, itemsFor));
        }

        return native;
    }

    /// <summary>A header with its access-key underscore removed: "_File" is "File", "__" is "_".</summary>
    public static string Text(object? header) =>
        (header?.ToString() ?? string.Empty).Replace("__", "\u0001", StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace('\u0001', '_');

    /// <summary>The menu bar runs its shortcuts before the window sees the key, so a view's own key (Cmd+C, W) is left out.</summary>
    private static KeyGesture? GestureOf(MenuItem item) => Commands.Cmd.GetShowsViewKey(item) ? null : item.InputGesture;

    private static NativeMenuItemBase Convert(MenuItem item, Func<MenuItem, IEnumerable<NativeMenuItemBase>?> itemsFor)
    {
        var native = new NativeMenuItem(Text(item.Header))
        {
            Gesture = GestureOf(item),
            Command = item.Command,
            CommandParameter = item.CommandParameter,
            IsEnabled = item.IsEnabled,
        };

        if (item.ToggleType != MenuItemToggleType.None)
        {
            native.ToggleType = item.ToggleType == MenuItemToggleType.Radio ? MenuItemToggleType.Radio : MenuItemToggleType.CheckBox;
            native.IsChecked = item.IsChecked;
            // A check item binds its own state; clicking the native one flips it the same way.
            item.PropertyChanged += (_, e) =>
            {
                if (e.Property == MenuItem.IsCheckedProperty)
                {
                    native.IsChecked = item.IsChecked;
                }
                else if (e.Property == InputElement.IsEnabledProperty)
                {
                    native.IsEnabled = item.IsEnabled;
                }
            };
            native.Click += (_, _) => item.IsChecked = !item.IsChecked;
        }
        else
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.Property == MenuItem.InputGestureProperty)
                {
                    native.Gesture = GestureOf(item);
                }
                else if (e.Property == InputElement.IsEnabledProperty)
                {
                    native.IsEnabled = item.IsEnabled;
                }
            };
        }

        if (itemsFor(item) is { } dynamicItems)
        {
            var submenu = new NativeMenu();
            void Fill(IEnumerable<NativeMenuItemBase> children)
            {
                submenu.Items.Clear();
                foreach (var child in children)
                {
                    submenu.Items.Add(child);
                }
            }

            submenu.NeedsUpdate += (_, _) => Fill(itemsFor(item) ?? []);
            Fill(dynamicItems);

            native.Menu = submenu;
        }
        else if (item.Items.Count > 0)
        {
            var submenu = new NativeMenu();
            foreach (var child in item.Items)
            {
                submenu.Items.Add(child switch
                {
                    MenuItem childItem => Convert(childItem, itemsFor),
                    _ => new NativeMenuItemSeparator(),
                });
            }

            native.Menu = submenu;
        }

        return native;
    }
}
