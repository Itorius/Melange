using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Melange.App.ViewModels;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="LibraryPaneViewModel"/>. Enter in the search box or the list, a double click or Place starts placing; a click on a category, or Enter, Space, Left and Right, shows or hides its parts.</summary>
public sealed partial class LibraryPane : UserControl
{
    public LibraryPane()
    {
        InitializeComponent();
        SearchBox.KeyDown += OnKeyDown;

        // Before the list itself, which takes the arrow keys.
        PartList.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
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
        else if (e.Key is Key.Down or Key.Up && ReferenceEquals(sender, SearchBox) && DataContext is LibraryPaneViewModel pane)
        {
            pane.SelectNextPart(forward: e.Key == Key.Down);
            e.Handled = true;
        }
        else if (ReferenceEquals(sender, PartList) && DataContext is LibraryPaneViewModel { SelectedRow: LibraryCategoryItem category } list
            && e.Key is Key.Enter or Key.Space or Key.Left or Key.Right)
        {
            list.SetExpanded(category, e.Key switch { Key.Right => true, Key.Left => false, _ => !category.IsExpanded });
            e.Handled = true;
        }
    }

    private void OnTapped(object? sender, TappedEventArgs e) => ToggleCategory(e);

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        // The second of two quick clicks arrives only as a double tap; on a category it is a click like any other.
        if (!ToggleCategory(e) && (e.Source as StyledElement)?.DataContext is LibraryPartItem && (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is null)
        {
            (DataContext as LibraryPaneViewModel)?.PlaceSelected();
        }
    }

    private bool ToggleCategory(TappedEventArgs e)
    {
        if (DataContext is not LibraryPaneViewModel pane || (e.Source as StyledElement)?.DataContext is not LibraryCategoryItem category)
        {
            return false;
        }

        pane.SetExpanded(category, !category.IsExpanded);
        return true;
    }

    private void OnEditPart(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryPaneViewModel pane && (sender as StyledElement)?.DataContext is LibraryPartItem part)
        {
            pane.Edit(part);
        }
    }

    private void OnUpdatePart(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryPaneViewModel pane && (sender as StyledElement)?.DataContext is LibraryPartItem part)
        {
            pane.Update(part);
        }
    }

    private void OnRemovePart(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryPaneViewModel pane && (sender as StyledElement)?.DataContext is LibraryPartItem part)
        {
            _ = pane.RemoveAsync(part);
        }
    }

    private void OnPlace(object? sender, RoutedEventArgs e) => (DataContext as LibraryPaneViewModel)?.PlaceSelected();
}
