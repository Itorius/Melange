using System.Runtime.InteropServices;
using Avalonia;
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
using Melange.Simulation.CodeBlocks;
using Melange.Simulation.Provisioning;
using Melange.Simulation.VerilogA;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App;

public sealed class App : Avalonia.Application
{
    static App()
    {
        // A tooltip that opens under the pointer (at the edge of the screen, say) would take the click meant for what is below it.
        Control.LoadedEvent.AddClassHandler<ToolTip>((tip, _) =>
        {
            if (tip.Parent is Popup popup)
            {
                popup.IsHitTestVisible = false;
            }
        });

        // Avalonia leaves out only a tip that is null; an empty text, such as the hint of a field without one, would open an empty box.
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((control, e) => e.Cancel |= IsBlank(ToolTip.GetTip(control)));
        ToolTip.TipProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (IsBlank(e.NewValue) && ToolTip.GetIsOpen(control))
            {
                ToolTip.SetIsOpen(control, false);
            }
        });
    }

    private static bool IsBlank(object? tip) => tip is string text && string.IsNullOrWhiteSpace(text);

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
            var host = services.GetRequiredService<HostEnvironment>();
            var installer = services.GetRequiredService<SimulatorInstaller>();
            var setup = new SimulatorSetupViewModel(
                "LTspice", LTspiceDownloads.Page, "Download it from Analog Devices, install it and come back.",
                LTspiceDownloads.For(host.Os, RuntimeInformation.OSArchitecture),
                installer.InstallAsync);
            var ngspiceSetup = new SimulatorSetupViewModel(
                "ngspice", NgspiceDownloads.Page, "Install it with your package manager, or from its download page, and come back.",
                NgspiceDownloads.For(host.Os, RuntimeInformation.OSArchitecture),
                installer.InstallAsync);
            var openVafSetup = new SimulatorSetupViewModel(
                "OpenVAF", OpenVafDownloads.Page, host.Os == HostOs.MacOS ? "Build it from its source, and set where it is here." : "Download OpenVAF-Reloaded from its page, unpack it, and set its folder here.",
                OpenVafDownloads.For(host.Os, RuntimeInformation.OSArchitecture),
                installer.InstallAsync);
            var cppDownload = CppDownloads.For(host.Os, RuntimeInformation.OSArchitecture);
            var cppSetup = new SimulatorSetupViewModel(cppDownload?.DisplayName ?? "a C++ compiler", CppDownloads.Page(host.Os), CppDownloads.Advice(host.Os), cppDownload, installer.InstallAsync);
            var verilatorSetup = new SimulatorSetupViewModel(
                "Verilator", VerilatorDownloads.Page, VerilatorDownloads.Advice(host.Os),
                VerilatorDownloads.For(host.Os, RuntimeInformation.OSArchitecture),
                installer.InstallAsync);
            var ghdlSetup = new SimulatorSetupViewModel(
                "GHDL", GhdlDownloads.Page, GhdlDownloads.Advice(host.Os),
                GhdlDownloads.For(host.Os, RuntimeInformation.OSArchitecture),
                installer.InstallAsync);
            window.UseSettings(settings, setup, ngspiceSetup, openVafSetup, cppSetup, verilatorSetup, ghdlSetup);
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

            window.UseAgents(services.GetRequiredService<SimulatorRegistry>(), settings);
            window.UseUpdates(new UpdatesViewModel(services.GetRequiredService<IAppUpdater>(), settings));

            // Copies of changed projects every two minutes; after a crash, they are offered back at the next start.
            window.Autosave = new AutosaveStore(AppFolders.State());
            window.Opened += OfferRecovery;
            async void OfferRecovery(object? sender, EventArgs e)
            {
                window.Opened -= OfferRecovery;
                await window.OfferRecoveryAsync().ConfigureAwait(true);
            }

            var libraries = new InstalledLibraries(window, host, settings);
            _ = libraries.AddAsync();
            _ = window.UseModelsAsync();
            setup.Installed += async (_, _) =>
            {
                await libraries.AddAsync().ConfigureAwait(true);
                viewModel.Notifications.Success("LTspice is installed", libraries.HasLTspice
                    ? "Simulations run on it, and its parts are in the Library pane."
                    : "Start LTspice once so that it unpacks its parts. Melange lists them when you come back.");
            };
            ngspiceSetup.Installed += (_, _) => viewModel.Notifications.Success("ngspice is installed", "Projects run on it when it is picked in their Simulation pane.");
            // LTspice may have been installed, or started for the first time, while another window was in front.
            window.Activated += (_, _) =>
            {
                _ = libraries.AddAsync();
                if (window.SettingsPage.IsOpen)
                {
                    _ = window.SettingsPage.RefreshSimulatorsAsync();
                }
            };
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
        services.AddSingleton<ISimulatorBackend>(sp => new NgspiceBackend(sp.GetRequiredService<HostEnvironment>(), null, KnownSimulators.LibraryModels));
        services.AddSingleton(_ => new SimulatorInstaller(SimulatorInstaller.CreateClient(), Path.Combine(AppFolders.State(), "downloads")));
        services.AddSingleton(sp => new SimulatorRegistry(sp.GetServices<ISimulatorBackend>()));
        services.AddSingleton(_ => new SettingsService(new SettingsStore(SettingsStore.DefaultPath())));
        services.AddSingleton(_ => AppCommands.CreateRegistry());
        services.AddSingleton(_ => ExampleProjects.Installed());
        services.AddSingleton<IAppUpdater>(_ => new VelopackUpdater(VelopackUpdater.DefaultUrl));
        return services.BuildServiceProvider();
    }
}
