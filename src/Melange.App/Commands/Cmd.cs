using Avalonia;
using Avalonia.Controls;

namespace Melange.App.Commands;

/// <summary>
/// <c>cmd:Cmd.Id="file.open"</c> ties a menu item or button to a registered command:
/// <see cref="CommandRouter.Wire"/> gives it the command, the title, the shortcut and the icon.
/// </summary>
public sealed class Cmd : AvaloniaObject
{
    public static readonly AttachedProperty<string?> IdProperty =
        AvaloniaProperty.RegisterAttached<Cmd, Control, string?>("Id");

    private Cmd()
    {
    }

    public static string? GetId(Control control) => control.GetValue(IdProperty);

    public static void SetId(Control control, string? value) => control.SetValue(IdProperty, value);
}
