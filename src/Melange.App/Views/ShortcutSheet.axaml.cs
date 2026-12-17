using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Melange.App.ViewModels;

namespace Melange.App.Views;

public sealed partial class ShortcutSheet : UserControl
{
    public ShortcutSheet()
    {
        InitializeComponent();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsVisible)
            {
                Dispatcher.UIThread.Post(() => Focus());
            }
        };
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            (DataContext as ShortcutSheetViewModel)?.Close();
            e.Handled = true;
        }
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!Box.IsPointerOver)
        {
            (DataContext as ShortcutSheetViewModel)?.Close();
        }
    }
}
