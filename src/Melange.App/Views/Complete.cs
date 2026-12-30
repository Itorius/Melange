using Avalonia;
using Avalonia.Controls;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary><c>views:Complete.With</c> gives a text box in a template suggestions while typing.</summary>
public static class Complete
{
    public static readonly AttachedProperty<Func<string, int, bool, Completion>?> WithProperty =
        AvaloniaProperty.RegisterAttached<TextBox, Func<string, int, bool, Completion>?>("With", typeof(Complete));

    static Complete() => WithProperty.Changed.AddClassHandler<TextBox>((box, e) =>
    {
        // The box keeps its suggestions and asks whatever is bound at the time.
        if (e.OldValue is null && e.NewValue is not null && !CompletionBehavior.IsAttached(box))
        {
            CompletionBehavior.Attach(box, (text, caret, all) => GetWith(box)?.Invoke(text, caret, all) ?? Completion.None);
        }
    });

    public static Func<string, int, bool, Completion>? GetWith(TextBox box) => (box ?? throw new ArgumentNullException(nameof(box))).GetValue(WithProperty);

    public static void SetWith(TextBox box, Func<string, int, bool, Completion>? value) => (box ?? throw new ArgumentNullException(nameof(box))).SetValue(WithProperty, value);
}
