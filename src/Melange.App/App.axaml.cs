using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Simulation;
using Melange.Simulators.LTspice;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App;

public sealed class App : Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = ConfigureServices();
            var window = new MainWindow();
            var viewModel = ActivatorUtilities.CreateInstance<MainWindowViewModel>(services, new StorageFileDialogs(window));
            window.DataContext = viewModel;
            desktop.MainWindow = window;
            desktop.Exit += (_, _) =>
            {
                viewModel.Dispose();
                services.Dispose();
            };

            // "Melange run.raw" opens the file at start.
            if (desktop.Args is [var path, ..])
            {
                _ = viewModel.OpenAsync(path);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>The composition root: simulator backends and application services.</summary>
    internal static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton(HostEnvironment.Current);
        services.AddSingleton<ISimulatorBackend>(sp => new LTspiceBackend(sp.GetRequiredService<HostEnvironment>()));
        services.AddSingleton(sp => new SimulatorRegistry(sp.GetServices<ISimulatorBackend>()));
        return services.BuildServiceProvider();
    }
}
