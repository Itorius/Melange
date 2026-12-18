using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Melange.App.Views;

/// <summary>
/// A small modal question with a few answers, such as "Save changes to rc?" with Save, Don't save and Cancel.
/// The first answer is the default (Enter); Esc and closing the window give the last one.
/// </summary>
public sealed class ChoiceDialog : Window
{
    private int _answer;

    public ChoiceDialog(string title, string message, string? detail, IReadOnlyList<string> answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        if (answers.Count == 0)
        {
            throw new ArgumentException("A dialog needs at least one answer.", nameof(answers));
        }

        _answer = answers.Count - 1;
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MinWidth = 360;
        MaxWidth = 520;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < answers.Count; i++)
        {
            var index = i;
            var button = new Button { Content = answers[i], IsDefault = i == 0, IsCancel = i == answers.Count - 1, Name = $"Answer{i}" };
            if (i == 0)
            {
                button.Classes.Add("accent");
            }

            button.Click += (_, _) =>
            {
                _answer = index;
                Close(index);
            };
            buttons.Children.Add(button);
        }

        var body = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        body.Children.Add(new TextBlock { Text = message, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(detail))
        {
            body.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
        }

        buttons.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(buttons);
        Content = body;
    }

    /// <summary>Shows the question over <paramref name="owner"/> and returns the index of the answer.</summary>
    public static async Task<int> AskAsync(Window owner, string title, string message, string? detail, params string[] answers)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var dialog = new ChoiceDialog(title, message, detail, answers);
        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return dialog._answer;
    }
}
