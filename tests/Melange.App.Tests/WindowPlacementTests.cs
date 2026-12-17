using Avalonia.Controls;
using Melange.App.Services;
using Melange.App.Views;
using Melange.Application.Settings;

namespace Melange.App.Tests;

public sealed class WindowPlacementTests
{
    [Fact]
    public Task A_window_is_restored_to_its_saved_size_and_state() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();

        WindowPlacements.Restore(window, new WindowPlacement(50, 60, 1000, 700, IsMaximized: true));

        Assert.Equal(1000, window.Width);
        Assert.Equal(700, window.Height);
        Assert.Equal(WindowState.Maximized, window.WindowState);
    });

    [Fact]
    public Task Without_a_saved_placement_the_window_keeps_its_defaults() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();

        WindowPlacements.Restore(window, null);

        Assert.Equal(1200, window.Width);
        Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);
    });

    [Fact]
    public Task A_maximized_window_keeps_its_normal_bounds() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 900, Height = 600 };
        var previous = new WindowPlacement(10, 20, 1100, 720, IsMaximized: false);
        window.WindowState = WindowState.Maximized;

        var captured = WindowPlacements.Capture(window, previous);

        Assert.Equal(previous with { IsMaximized = true }, captured);
    });
}
