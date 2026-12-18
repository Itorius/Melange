using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.Application.Commands;
using Avalonia.Platform.Storage;
using Melange.App.ViewModels;

namespace Melange.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
        : this(AppCommands.CreateRegistry())
    {
    }

    public MainWindow(CommandRegistry registry)
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        Commands = new CommandRouter(registry);
        Commands.Handle(AppCommands.Open, new RelayCommand(() => ViewModel?.OpenCommand.Execute(null)));
        Commands.Handle(AppCommands.Exit, new RelayCommand(Close));
        Commands.Handle(AppCommands.ZoomToFit, new RelayCommand(Plot.AutoScale, () => ViewModel?.SelectedPlot?.HasScale == true));
        Commands.Handle(AppCommands.FrameTime, new RelayCommand(() => Plot.ShowFrameTime = !Plot.ShowFrameTime));
        Commands.Handle(AppCommands.ToggleCursors, new RelayCommand(
            () => ViewModel!.SelectedPlot!.ShowCursors = !ViewModel.SelectedPlot.ShowCursors,
            () => ViewModel?.SelectedPlot?.HasScale == true));
        Commands.Handle(AppCommands.ToggleLogX, new RelayCommand(
            () => ViewModel!.SelectedPlot!.XLogarithmic = !ViewModel.SelectedPlot.XLogarithmic,
            () => ViewModel?.SelectedPlot?.CanUseLogX == true));
        PaletteViewModel = new CommandPaletteViewModel(
            Commands,
            () => ViewModel?.RecentFiles ?? (IReadOnlyList<string>)[],
            path => ViewModel?.OpenRecentCommand.Execute(path));
        Palette.DataContext = PaletteViewModel;
        Commands.Handle(AppCommands.CommandPalette, new RelayCommand(PaletteViewModel.Open));
        SheetViewModel = new ShortcutSheetViewModel(Commands);
        Sheet.DataContext = SheetViewModel;
        Commands.Handle(AppCommands.ShortcutSheet, new RelayCommand(SheetViewModel.Open));
        Commands.Wire(this);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
    }

    /// <summary>What this window's commands do, and its shortcuts.</summary>
    public CommandRouter Commands { get; }

    public CommandPaletteViewModel PaletteViewModel { get; }

    public ShortcutSheetViewModel SheetViewModel { get; }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && Commands.TryHandle(e.Key, e.KeyModifiers, FocusManager?.GetFocusedElement()))
        {
            e.Handled = true;
        }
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


}
