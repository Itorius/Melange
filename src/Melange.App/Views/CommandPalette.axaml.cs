using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Melange.App.ViewModels;

namespace Melange.App.Views;

public sealed partial class CommandPalette : UserControl
{
    public CommandPalette()
    {
        InitializeComponent();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsVisible)
            {
                Dispatcher.UIThread.Post(() => QueryBox.Focus());
            }
        };
    }

    private CommandPaletteViewModel? ViewModel => DataContext as CommandPaletteViewModel;

    private void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                vm.Move(1);
                break;
            case Key.Up:
                vm.Move(-1);
                break;
            case Key.Enter:
                vm.RunSelected();
                break;
            case Key.Escape:
                vm.Close();
                break;
            default:
                return;
        }

        Results.ScrollIntoView(vm.Selected!);
        e.Handled = true;
    }

    private void OnResultTapped(object? sender, TappedEventArgs e) => ViewModel?.RunSelected();

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!Box.IsPointerOver)
        {
            ViewModel?.Close();
        }
    }
}
