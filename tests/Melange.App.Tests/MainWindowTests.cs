using Avalonia.Controls;
using Avalonia.Platform;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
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
    public Task An_opened_file_shows_its_title_and_plots() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        using var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();

        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        window.UpdateLayout();

        Assert.Equal("tran.raw - Melange", window.Title);
        var plots = window.FindControl<ItemsControl>("PlotList");
        Assert.NotNull(plots);
        Assert.True(plots.IsEffectivelyVisible);
        Assert.Equal(1, plots.ItemCount);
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
