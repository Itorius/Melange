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
        Canvas.ProbeRequested += (_, id) => (DataContext as SchematicEditorViewModel)?.Probe(id);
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
            if (_editor is not null)
            {
                _editor.PropertyChanged -= OnEditorChanged;
                _editor.RevealRequested -= OnRevealRequested;
                _editor.LibraryUpdated -= OnLibraryUpdated;
            }

            _editor = DataContext as SchematicEditorViewModel;
            if (_editor is not null)
            {
                _editor.PropertyChanged += OnEditorChanged;
                _editor.RevealRequested += OnRevealRequested;
                _editor.LibraryUpdated += OnLibraryUpdated;
            }

            UpdateStatus();
        };
        UpdateStatus();
    }

    private SchematicEditorViewModel? _editor;

    private void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SchematicEditorViewModel.Error) or nameof(SchematicEditorViewModel.NetName))
        {
            UpdateStatus();
        }
    }

    private void OnLibraryUpdated(object? sender, EventArgs e) => Canvas.RefreshLibrary();

    private void OnRevealRequested(object? sender, IReadOnlyList<Melange.Core.ObjectId> ids) => Canvas.Reveal(ids);

    /// <summary>The canvas, for commands that act on it (zoom to fit).</summary>
    public SchematicCanvas SchematicCanvas => Canvas;

    private void UpdateStatus()
    {
        ToolText.Text = Canvas.ActiveTool.Name;
        PositionText.Text = Canvas.PointerPosition is { } p ? $"X {p.X}  Y {p.Y}" : "";
        NetText.Text = _editor?.NetName is { } net ? $"Net {net}" : "";
        HintText.Text = (DataContext as SchematicEditorViewModel)?.Error ?? Canvas.ToolHint;
    }
}
