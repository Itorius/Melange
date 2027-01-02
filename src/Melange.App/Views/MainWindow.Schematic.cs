using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.App.ViewModels;
using Melange.App.Workbench;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Library.Basic;
using Melange.Library.Sources;

namespace Melange.App.Views;

/// <summary>The commands of the Edit menu and of the strip above the schematic, which act on its canvas.</summary>
public sealed partial class MainWindow
{
    private void InitializeSchematicCommands()
    {
        // The canvas has these keys itself; menus and buttons press them for it.
        const KeyModifiers control = KeyModifiers.Control;
        HandleKey(AppCommands.Paste, Key.V, control, needsSelection: false);
        HandleKey(AppCommands.SelectAll, Key.A, control, needsSelection: false);
        HandleKey(AppCommands.Cut, Key.X, control);
        HandleKey(AppCommands.Copy, Key.C, control);
        HandleKey(AppCommands.Duplicate, Key.D, control);
        HandleKey(AppCommands.Delete, Key.Delete, KeyModifiers.None);
        HandleKey(AppCommands.Rotate, Key.R, KeyModifiers.None);
        HandleKey(AppCommands.MirrorX, Key.X, KeyModifiers.None);
        HandleKey(AppCommands.MirrorY, Key.Y, KeyModifiers.None);

        HandleTool(AppCommands.SelectTool, _ => null);
        HandleTool(AppCommands.WireTool, c => c.WireTool);
        HandleTool(AppCommands.LabelTool, c => c.NetLabelTool);
        HandleTool(AppCommands.GroundTool, c => c.GroundTool);
        HandleTool(AppCommands.BusTapTool, c => c.BusTapTool);
        HandleTool(AppCommands.PortTool, c => c.PortTool);
        HandleTool(AppCommands.TextTool, c => c.TextTool);
        HandleTool(AppCommands.DirectiveTool, c => c.DirectiveTool);
        HandleTool(AppCommands.ProbeTool, c => c.ProbeTool);

        foreach (var (command, part) in AppCommands.BasicParts)
        {
            Commands.Handle(command, new RelayCommand(() => Editor.StartPlacing(new PartInfo(BasicLibrary.SourceId, part))));
        }
    }

    private void HandleKey(string id, Key key, KeyModifiers modifiers, bool needsSelection = true)
    {
        var command = new RelayCommand(
            () => OnCanvas(canvas => canvas.PressToolKey(key, modifiers)),
            () => !needsSelection || Editor.Selection.Count > 0 || Editor.Tool is PlaceTool);
        Commands.Handle(id, command);
        if (needsSelection)
        {
            Editor.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(SchematicEditorViewModel.Selection) or nameof(SchematicEditorViewModel.Tool))
                {
                    command.NotifyCanExecuteChanged();
                }
            };
        }
    }

    private void HandleTool(string id, Func<SchematicCanvas, SchematicTool?> tool) =>
        Commands.Handle(id, new RelayCommand(() => OnCanvas(canvas => Editor.Tool = tool(canvas))));

    /// <summary>Shows the schematic, does something with its canvas and gives it the keyboard.</summary>
    private void OnCanvas(Action<SchematicCanvas> action)
    {
        Workbench.Show(WorkbenchIds.SchematicDocument);
        WhenShown<SchematicEditorView>(view =>
        {
            action(view.SchematicCanvas);
            view.SchematicCanvas.Focus();
        });
    }
}
