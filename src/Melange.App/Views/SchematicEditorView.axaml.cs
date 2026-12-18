using Avalonia.Controls;
using Melange.App.ViewModels;
using Melange.Controls.Schematic;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="SchematicEditorViewModel"/> and passes the canvas's edits to it.</summary>
public sealed partial class SchematicEditorView : UserControl
{
    public SchematicEditorView()
    {
        InitializeComponent();
        Canvas.EditRequested += (_, e) => (DataContext as SchematicEditorViewModel)?.Apply(e.Edit);
        Canvas.DoubleTapped += (_, e) =>
        {
            if (Canvas.Selection.Count == 1 && Canvas.ActiveTool is Melange.Controls.Schematic.Tools.SelectTool)
            {
                (DataContext as SchematicEditorViewModel)?.RequestInspect();
                e.Handled = true;
            }
        };
        Canvas.PropertyChanged += (_, e) =>
        {
            if (e.Property == SchematicCanvas.PointerPositionProperty || e.Property == SchematicCanvas.ToolHintProperty || e.Property == SchematicCanvas.ToolProperty)
            {
                UpdateStatus();
            }
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SchematicEditorViewModel editor)
            {
                editor.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(SchematicEditorViewModel.Error))
                    {
                        UpdateStatus();
                    }
                };
            }

            UpdateStatus();
        };
        UpdateStatus();
    }

    /// <summary>The canvas, for commands that act on it (zoom to fit).</summary>
    public SchematicCanvas SchematicCanvas => Canvas;

    private void UpdateStatus()
    {
        ToolText.Text = Canvas.ActiveTool.Name;
        PositionText.Text = Canvas.PointerPosition is { } p ? $"X {p.X}  Y {p.Y}" : "";
        HintText.Text = (DataContext as SchematicEditorViewModel)?.Error ?? Canvas.ToolHint;
    }
}
