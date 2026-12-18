using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Commands;
using Melange.Application.Settings;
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
            var settings = services.GetRequiredService<SettingsService>();
            RequestedThemeVariant = SettingsService.ToThemeVariant(settings.Current.Theme);
            settings.Changed += (_, _) => RequestedThemeVariant = SettingsService.ToThemeVariant(settings.Current.Theme);

            var registry = services.GetRequiredService<CommandRegistry>();
            CommandSettings.Bind(registry, settings);

            var window = new MainWindow(registry);
            window.UseSettings(settings);
            WindowPlacements.Restore(window, settings.Current.Window);
            var viewModel = ActivatorUtilities.CreateInstance<MainWindowViewModel>(services, new StorageFileDialogs(window));
            window.DataContext = viewModel;
            if (!window.Workbench.Restore(settings.Current.DockLayout) && window.Workbench.RestoreWarning is { } warning)
            {
                viewModel.Notifications.Warning("Window layout reset", warning);
            }

            window.Closing += (_, _) => settings.Update(s =>
            {
                s.Window = WindowPlacements.Capture(window, s.Window);
                s.DockLayout = window.Workbench.Save();
            });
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
        services.AddSingleton(_ => new SettingsService(new SettingsStore(SettingsStore.DefaultPath())));
        services.AddSingleton(_ => AppCommands.CreateRegistry());
        return services.BuildServiceProvider();
    }
}
