using Avalonia.Controls;
using Avalonia.Input;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>The box that adds and edits the trace expressions of a <see cref="PlotViewModel"/>.</summary>
public sealed partial class ExpressionBox : UserControl
{
    public ExpressionBox()
    {
        InitializeComponent();
        CompletionBehavior.Attach(Text, (text, caret, all) => (DataContext as PlotViewModel)?.Complete(text, caret, all) ?? Completion.None);
        Text.KeyDown += (_, e) =>
        {
            if (DataContext is not PlotViewModel plot || e.Key is not (Key.Enter or Key.Escape))
            {
                return;
            }

            (e.Key == Key.Enter ? plot.SubmitExpressionCommand : plot.CancelExpressionCommand).Execute(null);
            e.Handled = true;
        };
    }

    public void FocusText()
    {
        Text.Focus();
        Text.SelectAll();
    }

    /// <summary>Puts the keyboard in the box with the first characters selected, to type over them.</summary>
    public void FocusText(int selected)
    {
        Text.Focus();
        (Text.SelectionStart, Text.SelectionEnd) = (0, selected);
    }
}
