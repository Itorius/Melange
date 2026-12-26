using Avalonia.Controls;
using Avalonia.Input;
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

    private static SheetTab? TabOf(object? sender) => (sender as Control)?.DataContext as SheetTab;

    private void OnSheetClick(object? sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { } tab)
        {
            _editor?.ShowSheet(tab.Id);
        }
    }

    private void OnPlaceSheet(object? sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { } tab)
        {
            Place(tab.Id);
        }
    }

    private void OnDeleteSheet(object? sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { } tab)
        {
            _editor?.RemoveSheet(tab.Id);
        }
    }

    private void OnRenameSheet(object? sender, RoutedEventArgs e) => Rename(TabOf(sender));

    private void OnSheetDoubleTapped(object? sender, TappedEventArgs e)
    {
        Rename(TabOf(sender));
        e.Handled = true;
    }

    private void Rename(SheetTab? tab)
    {
        // Showing the sheet made new buttons, so find the one of the sheet now.
        var index = _editor?.Sheets.ToList().FindIndex(s => s.Id == tab?.Id) ?? -1;
        if (tab is null || index < 0 || SheetTabs.ContainerFromIndex(index) is not { } anchor)
        {
            return;
        }

        var box = new TextBox { Name = "SheetNameBox", Text = tab.Name, MinWidth = 160 };
        var flyout = new Flyout { Content = box };
        box.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                flyout.Hide();
                if (e.Key == Key.Enter)
                {
                    _editor?.RenameSheet(tab.Id, box.Text ?? "");
                }

                e.Handled = true;
            }
        };
        flyout.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        flyout.ShowAt(anchor);
    }

    private void OnPlaceBlock(object? sender, RoutedEventArgs e)
    {
        var tabs = _editor?.Sheets.Where(s => s.CanPlace).ToList() ?? [];
        var menu = new MenuFlyout();
        foreach (var tab in tabs)
        {
            var item = new MenuItem { Header = tab.Name.Replace("_", "__", StringComparison.Ordinal) };
            item.Click += (_, _) => Place(tab.Id);
            menu.Items.Add(item);
        }

        if (tabs.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "Add a sheet with ports (H) first, then place it here", IsEnabled = false });
        }

        menu.ShowAt(PlaceBlockButton);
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
