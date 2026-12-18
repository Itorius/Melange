using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="LibraryPaneViewModel"/>. Enter in the search box or the list, a double click or Place starts placing.</summary>
public sealed partial class LibraryPane : UserControl
{
    public LibraryPane()
    {
        InitializeComponent();
        SearchBox.KeyDown += OnKeyDown;
        PartList.KeyDown += OnKeyDown;
        PreviewCanvas.PropertyChanged += (_, e) =>
        {
            if (e.Property == Melange.Controls.Schematic.SchematicCanvas.SheetProperty || e.Property == BoundsProperty)
            {
                PreviewCanvas.ZoomToFit();
            }
        };
    }

    /// <summary>Puts the keyboard in the search box (the place-part command).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (DataContext as LibraryPaneViewModel)?.PlaceSelected() == true)
        {
            e.Handled = true;
        }
        else if (e.Key is Key.Down or Key.Up && ReferenceEquals(sender, SearchBox) && DataContext is LibraryPaneViewModel pane && pane.Parts.Count > 0)
        {
            var index = pane.Selected is null ? -1 : pane.Parts.IndexOf(pane.Selected);
            pane.Selected = pane.Parts[Math.Clamp(index + (e.Key == Key.Down ? 1 : -1), 0, pane.Parts.Count - 1)];
            e.Handled = true;
        }
    }

    private void OnPlace(object? sender, RoutedEventArgs e) => (DataContext as LibraryPaneViewModel)?.PlaceSelected();
}
