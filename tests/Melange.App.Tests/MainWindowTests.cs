using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Application.Settings;
using Melange.Controls.Plotting;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App.Tests;

public sealed class MainWindowTests
{
    [Fact]
    public Task The_window_has_the_Melange_icon() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();

        Assert.NotNull(window.Icon);
        using var icon = AssetLoader.Open(new Uri("avares://Melange/Assets/melange.ico"));
        var header = new byte[6];
        icon.ReadExactly(header);
        Assert.Equal(new byte[] { 0, 0, 1, 0 }, header[..4]);
        Assert.True(BitConverter.ToUInt16(header, 4) >= 5, "The icon should hold sizes from 16 to 256 px.");
    });

    [Fact]
    public Task An_opened_file_shows_its_vectors_and_plots_the_output() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();

        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        window.UpdateLayout();

        Assert.Equal("tran.raw - Melange", window.Title);
        await window.Results.SelectedPlot!.Loaded;
        window.UpdateLayout();
        Assert.Equal(5, window.Named<ListBox>("VectorList").ItemCount);
        Assert.Equal(1, window.Named<ItemsControl>("LegendItems").ItemCount);
        var plot = window.Named<WaveformPlot>("Plot");
        Assert.True(plot.IsEffectivelyVisible);
        Assert.Equal("V(out)", Assert.Single(plot.Traces!).Name);
        Assert.Equal(0, plot.XRange.Min);
        Assert.Equal(500e-6, plot.XRange.Max, 9);
        Assert.False(window.Named<ScrollViewer>("ValueView").IsVisible);
        window.Close();
    });

    [Fact]
    public Task An_operating_point_is_shown_as_a_table() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();

        await vm.OpenAsync(Fixtures.LTspice("op.raw"));
        window.UpdateLayout();

        var table = window.Named<ItemsControl>("ValueTable");
        Assert.True(window.Named<ScrollViewer>("ValueView").IsVisible);
        Assert.Equal(window.Results.SelectedPlot!.Rows.Count, table.ItemCount);
        Assert.False(window.Named<WaveformPlot>("Plot").IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task An_error_is_shown_as_a_toast_until_dismissed() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();

        await vm.OpenAsync(Fixtures.LTspice("tran.net"));

        var toasts = window.Named<ItemsControl>("Toasts");
        var toast = Assert.Single(vm.Notifications.Toasts);
        Assert.Equal(NotificationSeverity.Error, toast.Severity);
        Assert.Equal("Could not open tran.net", toast.Title);
        Assert.Equal(1, toasts.ItemCount);
        Assert.Contains(toasts.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Could not open tran.net" && t.IsEffectivelyVisible);
        Assert.True(window.Named<Border>("UnreadBadge").IsEffectivelyVisible);

        // Errors stay put; the close button takes the toast away but keeps it in the list.
        vm.Notifications.ExpireDue();
        Assert.Single(vm.Notifications.Toasts);
        window.Named<ItemsControl>("Toasts").GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("toast-close")).Command!.Execute(toast);
        Assert.Empty(vm.Notifications.Toasts);
        Assert.Single(vm.Notifications.History);

        // A later successful open withdraws the error.
        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        Assert.Empty(vm.Notifications.History);
        window.Close();
    });

    [Fact]
    public Task The_status_bar_says_what_is_open() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        var status = window.Named<TextBlock>("StatusText");
        Assert.Equal("Ready", status.Text);

        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        window.Settle();

        Assert.Equal($"tran.raw · {window.Results.SelectedPlot!.Name} · 5 vectors", status.Text);
        window.Close();
    });

    [Fact]
    public Task The_start_page_lists_recent_files_and_hides_once_a_result_is_open() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var settings = new SettingsService(new SettingsStore(Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json")));
        settings.Update(s => s.AddRecentFile(Fixtures.LTspice("tran.raw")));
        var window = new MainWindow();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window), settings);
        window.DataContext = vm;
        window.Show();

        Assert.True(window.Named<StartPage>("StartPage").IsEffectivelyVisible);
        var open = window.Named<Button>("StartOpen");
        Assert.Same(window.Commands.CommandFor(AppCommands.Open), open.Command);
        var recent = window.Named<ItemsControl>("StartRecent");
        Assert.Equal(1, recent.ItemCount);
        var button = recent.GetVisualDescendants().OfType<Button>().Single();
        Assert.Contains(button.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "tran.raw");

        await ((IAsyncRelayCommand)button.Command!).ExecuteAsync(button.CommandParameter);
        await window.Results.SelectedPlot!.Loaded;
        window.Settle();
        Assert.False(window.Named<StartPage>("StartPage").IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task The_bell_opens_the_list_and_marks_it_read() => Headless.RunAsync(() =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        vm.Notifications.Warning("Simulator not found", "Install LTspice to run simulations.");
        Assert.Equal(1, vm.UnreadNotifications);

        Assert.True(window.Commands.Execute(AppCommands.Notifications));
        window.Settle();

        Assert.True(window.Named<Button>("NotificationsButton").Flyout!.IsOpen);
        Assert.Equal(0, vm.UnreadNotifications);
        Assert.False(window.Named<Border>("UnreadBadge").IsVisible);
        window.Close();
    });
}
