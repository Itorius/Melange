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

    /// <summary>Whether the shown gesture is the view's own key (<see cref="Melange.Application.Commands.CommandInfo.ViewKey"/>), which a menu must not take from text boxes.</summary>
    public static readonly AttachedProperty<bool> ShowsViewKeyProperty =
        AvaloniaProperty.RegisterAttached<Cmd, Control, bool>("ShowsViewKey");

    static Cmd() =>
        // Views made later, such as the panes of the workbench, are wired when they are shown.
        IdProperty.Changed.AddClassHandler<Control>((control, _) =>
        {
            control.AttachedToVisualTree -= OnAttached;
            control.AttachedToVisualTree += OnAttached;
        });

    private Cmd()
    {
    }

    public static string? GetId(Control control) => control.GetValue(IdProperty);

    public static void SetId(Control control, string? value) => control.SetValue(IdProperty, value);

    public static bool GetShowsViewKey(Control control) => control.GetValue(ShowsViewKeyProperty);

    public static void SetShowsViewKey(Control control, bool value) => control.SetValue(ShowsViewKeyProperty, value);

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control control && CommandRouter.For(control) is { } router)
        {
            router.Wire(control);
        }
    }
}
