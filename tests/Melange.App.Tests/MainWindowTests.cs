using Avalonia.Controls;
using Avalonia.Platform;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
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
        using var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();

        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        window.UpdateLayout();

        Assert.Equal("tran.raw - Melange", window.Title);
        await vm.SelectedPlot!.Loaded;
        window.UpdateLayout();
        Assert.Equal(5, window.FindControl<ListBox>("VectorList")!.ItemCount);
        Assert.Equal(1, window.FindControl<ItemsControl>("LegendItems")!.ItemCount);
        var plot = window.FindControl<WaveformPlot>("Plot")!;
        Assert.True(plot.IsEffectivelyVisible);
        Assert.Equal("V(out)", Assert.Single(plot.Traces!).Name);
        Assert.Equal(0, plot.XRange.Min);
        Assert.Equal(500e-6, plot.XRange.Max, 9);
        Assert.False(window.FindControl<ScrollViewer>("ValueView")!.IsVisible);
        window.Close();
    });

    [Fact]
    public Task An_operating_point_is_shown_as_a_table() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        using var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();

        await vm.OpenAsync(Fixtures.LTspice("op.raw"));
        window.UpdateLayout();

        var table = window.FindControl<ItemsControl>("ValueTable")!;
        Assert.True(window.FindControl<ScrollViewer>("ValueView")!.IsVisible);
        Assert.Equal(vm.SelectedPlot!.Rows.Count, table.ItemCount);
        Assert.False(window.FindControl<WaveformPlot>("Plot")!.IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task An_error_is_shown_in_the_banner() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        using var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();

        await vm.OpenAsync(Fixtures.LTspice("tran.net"));
        window.UpdateLayout();

        Assert.True(window.FindControl<Border>("ErrorBanner")!.IsEffectivelyVisible);
        Assert.Contains("tran.net", window.FindControl<TextBlock>("ErrorText")!.Text, StringComparison.Ordinal);
        window.Close();
    });
}
