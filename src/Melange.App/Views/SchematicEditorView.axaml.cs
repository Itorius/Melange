using Avalonia.Controls;
using Avalonia.Interactivity;
using Melange.App.ViewModels;
using Melange.Controls.Schematic;
using Melange.Core;
using Melange.Schematic;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="SchematicEditorViewModel"/> and passes the canvas's edits to it.</summary>
public sealed partial class SchematicEditorView : UserControl
{
    public SchematicEditorView()
    {
        InitializeComponent();
        Canvas.EditRequested += (_, e) => (DataContext as SchematicEditorViewModel)?.Apply(e.Edit);
        Canvas.ProbeRequested += (_, id) => (DataContext as SchematicEditorViewModel)?.Probe(id);
        Canvas.ProbeTargetOf = id => (DataContext as SchematicEditorViewModel)?.Signals.ProbeTargetOf(id);
        Canvas.DoubleTapped += (_, e) =>
        {
            if (Canvas.Selection.Count == 1 && Canvas.ActiveTool is Melange.Controls.Schematic.Tools.SelectTool)
            {
                // A double click opens a block, and shows the properties of anything else.
                if (_editor?.OpenBlock(Canvas.Selection.First()) == false)
                {
                    _editor.RequestInspect();
                }

                e.Handled = true;
            }
        };
        Canvas.PropertyChanged += (_, e) =>
        {
            if (e.Property == SchematicCanvas.SheetProperty)
            {
                OnSheetChanged(e.OldValue as Sheet, e.NewValue as Sheet);
            }

            if (e.Property == SchematicCanvas.ToolProperty)
            {
                UpdateTools();
            }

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
        UpdateTools();
    }

    /// <summary>Names the transistors before their menu is first opened.</summary>
    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Commands.CommandRouter.For(this) is { } router && TransistorMenu.Flyout is MenuFlyout menu)
        {
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                router.Wire(item);
            }
        }
    }

    private SchematicEditorViewModel? _editor;

    /// <summary>Marks the button of the tool in use, and closes the list of ICs once one is being placed.</summary>
    private void UpdateTools()
    {
        var tool = Canvas.ActiveTool;
        ToolSelect.Classes.Set("active", tool == Canvas.SelectTool);
        ToolWire.Classes.Set("active", tool == Canvas.WireTool);
        ToolLabel.Classes.Set("active", tool == Canvas.NetLabelTool);
        ToolGround.Classes.Set("active", tool == Canvas.GroundTool);
        ToolBusTap.Classes.Set("active", tool == Canvas.BusTapTool);
        ToolPort.Classes.Set("active", tool == Canvas.PortTool);
        ToolTextButton.Classes.Set("active", tool == Canvas.TextTool);
        ToolDirective.Classes.Set("active", tool == Canvas.DirectiveTool);
        ToolProbe.Classes.Set("active", tool == Canvas.ProbeTool);
        var part = (tool as Melange.Controls.Schematic.Tools.PlaceTool)?.Part;
        foreach (var button in new[] { PartR, PartC, PartL, PartD, PartV, PartI })
        {
            var command = Commands.Cmd.GetId(button);
            button.Classes.Set("active", part is { } placed && Commands.AppCommands.BasicParts.Any(p => p.Command == command && placed == SchematicEditorViewModel.BasicPart(p.Part)));
        }

        if (part is not null)
        {
            IcMenu.Flyout?.Hide();
        }
    }

    private void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SchematicEditorViewModel.Error) or nameof(SchematicEditorViewModel.NetName))
        {
            UpdateStatus();
        }
    }

    /// <summary>Where each sheet was scrolled to, so that going into a block and back does not lose the place.</summary>
    private readonly Dictionary<ObjectId, SheetView> _views = [];

    private void OnSheetChanged(Sheet? old, Sheet? sheet)
    {
        if (old?.Id == sheet?.Id)
        {
            return;
        }

        if (old is not null)
        {
            _views[old.Id] = Canvas.View;
        }

        if (sheet is not null && _views.TryGetValue(sheet.Id, out var view))
        {
            Canvas.View = view;
        }
        else if (old is not null)
        {
            Canvas.ZoomToFit();
        }
    }

    /// <summary>The sheets to show, adding one, and placing one here as a block.</summary>
    private void OnSheetMenu(object? sender, RoutedEventArgs e)
    {
        if (_editor is not { } editor)
        {
            return;
        }

        static MenuItem Item(string header, Action? click)
        {
            var item = new MenuItem { Header = header.Replace("_", "__", StringComparison.Ordinal), IsEnabled = click is not null };
            item.Click += (_, _) => click?.Invoke();
            return item;
        }

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var sheet in editor.Sheets)
        {
            var item = Item(sheet.Name, () => editor.ShowSheet(sheet.Id));
            item.ToggleType = MenuItemToggleType.Radio;
            item.IsChecked = sheet.IsCurrent;
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Add sheet", editor.AddSheet));
        var blocks = new MenuItem { Header = "Place as block" };
        foreach (var sheet in editor.Sheets.Where(s => s.CanPlace))
        {
            blocks.Items.Add(Item(sheet.Name, () => Place(sheet.Id)));
        }

        if (blocks.Items.Count == 0)
        {
            blocks.Items.Add(Item("Add a sheet with ports (H) first, then place it here", null));
        }

        menu.Items.Add(blocks);
        menu.ShowAt(SheetMenuButton);
    }

    private void OnIcsOpened(object? sender, EventArgs e)
    {
        if (_editor is not { } editor)
        {
            return;
        }

        if (IcList.DataContext is not LibraryPaneViewModel { OnlyIcs: true } list || !ReferenceEquals(list.Catalog, editor.Library))
        {
            IcList.DataContext = list = new LibraryPaneViewModel(editor, onlyIcs: true);
        }

        NoIcs.IsVisible = list.IsEmpty && list.Query.Length == 0;
        IcList.IsVisible = !NoIcs.IsVisible;
        IcList.FocusSearch();
    }

    private void Place(ObjectId sheet)
    {
        _editor?.StartPlacing(sheet);
        Canvas.Focus();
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
