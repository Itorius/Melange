using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Melange.App.ViewModels;

namespace Melange.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private static string? DroppedFile(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p is not null);

    private void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = DroppedFile(e) is null ? DragDropEffects.None : DragDropEffects.Copy;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && DroppedFile(e) is { } path)
        {
            await viewModel.OpenAsync(path).ConfigureAwait(true);
        }
    }

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    private void OnZoomToFit(object? sender, RoutedEventArgs e) => Plot.AutoScale();
}
