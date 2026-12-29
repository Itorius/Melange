using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Settings;
using Melange.Controls.Plotting;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App.Tests;

/// <summary>
/// The main window in light and dark, saved to TestResults/screenshots (uploaded by CI) and
/// checked for the theme's colours.
/// </summary>
public sealed class ScreenshotTests
{
    /// <summary>The whole window after a run, at the sizes and in the themes people use.</summary>
    [Theory]
    [InlineData("Light", 1440, 900)]
    [InlineData("Dark", 1440, 900)]
    [InlineData("Light", 1920, 1040)]
    [InlineData("Dark", 1920, 1040)]
    public Task A_run_leaves_room_for_the_plot(string variantName, int width, int height) => Headless.RunAsync(async () =>
    {
        var folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var window = new MainWindow { Width = width, Height = height, RequestedThemeVariant = variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark };
            window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
            window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend { WithCurrent = true }, FakeBackend.Installation));
            window.Show();
            var (session, _) = RcProject.Create(folder);
            Assert.Null(await window.OpenProjectAsync(session.Path!));
            await window.Run.RunCommand.ExecuteAsync(null);
            await window.Results.SelectedPlot!.Loaded;
            window.Results.SelectedPlot.ShowCursors = true;
            window.Settle();

            using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
            Screenshots.Save(frame, $"run-{width}-{variantName.ToLowerInvariant()}");
            var area = window.Named<WaveformPlot>("Plot").PlotArea;
            Assert.True(area.Width > 340 && area.Height > 200, $"The plot is only {area.Width:0} by {area.Height:0}.");
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Waveform_view(string variantName) => Headless.RunAsync(async () =>
    {
        var variant = variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        using var services = App.ConfigureServices();
        var window = new MainWindow { Width = 1200, Height = 760, RequestedThemeVariant = variant };
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        await window.Results.SelectedPlot!.Loaded;
        foreach (var vector in window.Results.SelectedPlot.Vectors.Take(2))
        {
            vector.IsPlotted = true;
        }

        window.Results.SelectedPlot.ShowCursors = true;
        window.Settle();

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, $"waveform-{variantName.ToLowerInvariant()}");

        var plot = window.Named<WaveformPlot>("Plot");
        var inside = plot.TranslatePoint(new Point(plot.PlotArea.Left + 3, plot.PlotArea.Bottom - 3), window)!.Value;
        Assert.Equal(Token("MelangePlotBackgroundColor", variant), PixelAt(frame, inside.X, inside.Y));
        // The activity rail runs down the left edge.
        Assert.Equal(Token("MelangeBackgroundColor", variant), PixelAt(frame, 2, window.Bounds.Height - 2));
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Empty_window(string variantName) => Headless.RunAsync(() =>
    {
        var variant = variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = new MainWindow { Width = 1200, Height = 760, RequestedThemeVariant = variant };
        using var services = App.ConfigureServices();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        window.Settle();

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, $"empty-{variantName.ToLowerInvariant()}");

        Assert.Equal(Token("MelangeBackgroundColor", variant), PixelAt(frame, 2, window.Bounds.Height - 2));
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Start_page_with_a_toast(string variantName) => Headless.RunAsync(() =>
    {
        var variant = variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = new MainWindow { Width = 1200, Height = 760, RequestedThemeVariant = variant };
        using var services = App.ConfigureServices();
        var settings = new SettingsService(new SettingsStore(Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json")));
        settings.Update(s =>
        {
            s.AddRecentFile(Fixtures.LTspice("ac.raw"));
            s.AddRecentFile(Fixtures.LTspice("tran.raw"));
        });
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window), settings);
        vm.Notifications.Error("Could not open tran.net", "No installed simulator backend recognises this file.");
        vm.Notifications.Success("Settings saved");
        window.DataContext = vm;
        window.Show();
        window.Settle();

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, $"start-{variantName.ToLowerInvariant()}");
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Simulation_pane(string variantName) => Headless.RunAsync(() =>
    {
        var variant = variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = new MainWindow { Width = 1200, Height = 760, RequestedThemeVariant = variant };
        using var services = App.ConfigureServices();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        window.Simulation.AddSweepCommand.Execute(null);
        window.Simulation.AddMeasurementCommand.Execute(null);
        window.Commands.Execute(Commands.AppCommands.ShowSimulation);
        window.Settle();

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, $"simulation-{variantName.ToLowerInvariant()}");
        Assert.Equal(Token("MelangeBackgroundColor", variant), PixelAt(frame, 2, window.Bounds.Height - 2));
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Bode_plot_in_two_panes_or_one(string variantName) => Headless.RunAsync(async () =>
    {
        var variant = variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = new MainWindow { Width = 1200, Height = 760, RequestedThemeVariant = variant };
        using var services = App.ConfigureServices();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        await vm.OpenAsync(Fixtures.LTspice("ac.raw"));
        await window.Results.SelectedPlot!.Loaded;
        window.Settle();
        var plot = window.GetVisualDescendants().OfType<WaveformPlot>().Single(p => p.IsEffectivelyVisible);
        Assert.True(plot.IsStacked);
        Assert.True(window.Commands.Execute(Commands.AppCommands.ToggleCursors));
        await window.Results.SelectedPlot.Measured;
        window.Settle();
        Assert.Single(window.Results.SelectedPlot.Response);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, $"bode-{variantName.ToLowerInvariant()}");
        }

        Assert.True(window.Commands.Execute(Commands.AppCommands.ToggleBodePanes));
        window.Settle();
        Assert.False(plot.IsStacked);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, $"bode-one-pane-{variantName.ToLowerInvariant()}");
        }

        window.Close();
    });

    private static Color Token(string key, ThemeVariant variant)
    {
        Assert.True(Avalonia.Application.Current!.TryGetResource(key, variant, out var value));
        return Assert.IsType<Color>(value);
    }

    private static unsafe Color PixelAt(WriteableBitmap bitmap, double x, double y)
    {
        using var buffer = bitmap.Lock();
        var pixel = ((uint*)buffer.Address)[((int)y * buffer.RowBytes / 4) + (int)x];
        byte r = (byte)(pixel >> 16), g = (byte)(pixel >> 8), b = (byte)pixel;
        if (buffer.Format == PixelFormat.Rgba8888)
        {
            (r, b) = (b, r);
        }

        return Color.FromRgb(r, g, b);
    }
}
