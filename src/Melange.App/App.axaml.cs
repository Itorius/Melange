using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Autosave;
using Melange.Application.Commands;
using Melange.Application.Settings;
using Melange.Simulation;
using Melange.Simulators.LTspice;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App;

public sealed class App : Avalonia.Application
{
    // A tooltip that opens under the pointer (at the edge of the screen, say) would take the click meant for what is below it.
    static App() => Control.LoadedEvent.AddClassHandler<ToolTip>((tip, _) =>
    {
        if (tip.Parent is Popup popup)
        {
            popup.IsHitTestVisible = false;
        }
    });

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

            window.UseUpdates(new UpdatesViewModel(services.GetRequiredService<IAppUpdater>(), settings));

            // Copies of changed projects every two minutes; after a crash, they are offered back at the next start.
            window.Autosave = new AutosaveStore(AppFolders.State());
            window.Opened += OfferRecovery;
            async void OfferRecovery(object? sender, EventArgs e)
            {
                window.Opened -= OfferRecovery;
                await window.OfferRecoveryAsync().ConfigureAwait(true);
            }

            _ = InstalledLibraries.AddAsync(window, services.GetRequiredService<HostEnvironment>(), settings.Current);
            desktop.Exit += (_, _) =>
            {
                window.Results.Dispose();
                services.Dispose();
            };

            // "Melange run.raw" or "Melange rc.mproj" opens the file at start.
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
        services.AddSingleton<IAppUpdater>(sp => new VelopackUpdater(
            VelopackUpdater.DefaultUrl,
            SecretProtection.Unprotect(sp.GetRequiredService<SettingsService>().Current.UpdateToken)));
        return services.BuildServiceProvider();
    }
}
