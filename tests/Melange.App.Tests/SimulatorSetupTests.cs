using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application.Settings;
using Melange.Simulation;
using Melange.Simulation.CodeBlocks;
using Melange.Simulation.Provisioning;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.App.Tests;

public sealed class SimulatorSetupTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("melange-setup-");

    public void Dispose() => _folder.Delete(recursive: true);

    /// <summary>An installer that waits in each stage until the test ends it.</summary>
    private sealed class FakeInstall
    {
        public bool IsInstalled { get; set; }

        public IProgress<InstallProgress>? Progress { get; private set; }

        public CancellationToken Token { get; private set; }

        public TaskCompletionSource<InstallResult> End { get; private set; } = new();

        public SimulatorSetupViewModel Page(HostOs os = HostOs.Windows) => new(
            "LTspice", LTspiceDownloads.Page, "Download it.",
            LTspiceDownloads.For(os, Architecture.X64),
            (_, progress, token) =>
            {
                (Progress, Token, End) = (progress, token, new());
                token.Register(() => End.TrySetResult(new InstallResult(InstallStatus.Cancelled)));
                return End.Task;
            });

        /// <summary>The window's settings page, looking for LTspice where this says.</summary>
        public SettingsViewModel Settings(SimulatorSetupViewModel setup) => new(AppCommands.CreateRegistry(), null, (id, _) => Task.FromResult(id == "ltspice" ? Installation : null), setup);

        public SimulatorInstallation? Installation => IsInstalled ? new("ltspice", "LTspice.exe", "26.2.1", LTspiceLocator.KnownLocationSource) : null;
    }

    private SettingsService Settings() => new(new SettingsStore(Path.Combine(_folder.FullName, "settings.json")));

    [Fact]
    public Task The_settings_install_LTspice_when_it_is_missing() => Headless.RunAsync(async () =>
    {
        var fake = new FakeInstall();
        var setup = fake.Page();
        var installed = 0;
        setup.Installed += (_, _) => installed++;
        var window = new MainWindow { Width = 1200, Height = 760 };
        window.FindSimulator = (id, _) => Task.FromResult(new SimulatorChoice(new LTspiceBackend(), id == "ltspice" ? fake.Installation : null));
        window.UseSettings(Settings(), setup);
        window.Show();
        Assert.True(window.Commands.Execute(AppCommands.SimulatorSettings));
        window.Settle();
        Assert.True(window.SettingsPage.ShowsSimulators);
        var view = window.Named<SimulatorSettingsView>("LTspiceSettings");
        Assert.True(view.Named<Button>("Install").IsEffectivelyVisible);
        Assert.False(view.Named<Button>("CancelInstall").IsEffectivelyVisible);
        Save(window, "settings-ltspice-missing");

        var install = setup.InstallCommand.ExecuteAsync(null);
        fake.Progress!.Report(new InstallProgress(InstallStage.Downloading, 30_000_000, 60_000_000));
        await Task.Yield();
        window.Settle();
        Assert.Equal("Downloading LTspice · 30 of 60 MB", setup.Status);
        Assert.Equal(50, setup.Percent);
        Assert.False(view.Named<Button>("Install").IsEffectivelyVisible);
        Assert.True(view.Named<Button>("CancelInstall").IsEffectivelyVisible);
        Save(window, "settings-ltspice-downloading");

        fake.Progress.Report(new InstallProgress(InstallStage.Installing));
        await Task.Yield();
        window.Settle();
        Assert.False(view.Named<Button>("CancelInstall").IsEffectivelyVisible);

        fake.IsInstalled = true;
        fake.End.SetResult(new InstallResult(InstallStatus.Finished));
        await install;
        window.Settle();
        Assert.Equal(1, installed);
        Assert.False(setup.IsOffered);
        Assert.Null(setup.Outcome);
        Assert.False(view.Named<Button>("Install").IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task Cancelling_offers_it_again_and_a_failure_says_why() => Headless.RunAsync(async () =>
    {
        var fake = new FakeInstall();
        var setup = fake.Page();
        await fake.Settings(setup).RefreshSimulatorsAsync();

        var install = setup.InstallCommand.ExecuteAsync(null);
        Assert.False(setup.InstallCommand.CanExecute(null));
        setup.CancelCommand.Execute(null);
        await install;
        Assert.True(fake.Token.IsCancellationRequested);
        Assert.True(setup.IsOffered);
        Assert.Null(setup.Outcome);
        Assert.True(setup.InstallCommand.CanExecute(null));

        install = setup.InstallCommand.ExecuteAsync(null);
        fake.End.SetResult(new InstallResult(InstallStatus.Failed, "No network."));
        await install;
        Assert.Equal("No network.", setup.Outcome);

        install = setup.InstallCommand.ExecuteAsync(null);
        fake.End.SetResult(new InstallResult(InstallStatus.Finished));
        await install;
        Assert.Contains("still does not find LTspice", setup.Outcome, StringComparison.Ordinal);
    });

    [Fact]
    public Task Nothing_is_offered_when_LTspice_is_there_or_there_is_no_installer() => Headless.RunAsync(async () =>
    {
        var installed = new FakeInstall { IsInstalled = true };
        var there = installed.Page();
        await installed.Settings(there).RefreshSimulatorsAsync();
        Assert.False(there.IsOffered);

        var missing = new FakeInstall();
        var linux = missing.Page(HostOs.Linux);
        await missing.Settings(linux).RefreshSimulatorsAsync();
        Assert.True(linux.IsOffered);
        Assert.False(linux.HasDownload);
        Assert.False(linux.InstallCommand.CanExecute(null));
    });

    [Fact]
    public Task Ngspice_is_unpacked_instead_of_installed() => Headless.RunAsync(async () =>
    {
        IProgress<InstallProgress>? told = null;
        var end = new TaskCompletionSource<InstallResult>();
        var isInstalled = false;
        var setup = new SimulatorSetupViewModel("ngspice", NgspiceDownloads.Page, "Use a package manager.", NgspiceDownloads.For(HostOs.Windows, Architecture.X64), (_, progress, _) =>
        {
            told = progress;
            return end.Task;
        });
        var window = new MainWindow { Width = 1200, Height = 760 };
        window.FindSimulator = (id, _) => Task.FromResult(new SimulatorChoice(new NgspiceBackend(), id == "ltspice" || isInstalled ? new(id, id + ".exe", "47", NgspiceLocator.KnownLocationSource) : null));
        window.UseSettings(Settings(), null, setup);
        window.Show();
        window.Commands.Execute(AppCommands.SimulatorSettings);
        window.Settle();
        var view = window.Named<SimulatorSettingsView>("NgspiceSettings");
        Assert.True(view.Named<Button>("Install").IsEffectivelyVisible);
        Assert.Equal("Install ngspice 47", setup.InstallText);
        Assert.Contains("(13 MB) from downloads.sourceforge.net and unpack it", setup.Explanation, StringComparison.Ordinal);
        Save(window, "settings-ngspice-missing");

        var install = setup.InstallCommand.ExecuteAsync(null);
        told!.Report(new InstallProgress(InstallStage.Unpacking));
        await Task.Yield();
        window.Settle();
        Assert.Equal("Unpacking ngspice…", setup.Status);

        isInstalled = true;
        end.SetResult(new InstallResult(InstallStatus.Finished));
        await install;
        Assert.False(setup.IsOffered);
        Assert.Equal("Found ngspice 47 at:", window.SettingsPage.Ngspice.Status);
        window.Close();
    });

    [Fact]
    public Task The_settings_offer_a_compiler() => Headless.RunAsync(async () =>
    {
        var setup = new SimulatorSetupViewModel(
            "w64devkit", CppDownloads.Page(HostOs.Windows), "", CppDownloads.For(HostOs.Windows, Architecture.X64), (_, _, _) => Task.FromResult(new InstallResult(InstallStatus.Finished)));
        var window = new MainWindow { Width = 1200, Height = 760 };
        window.FindSimulator = (_, _) => Task.FromResult(new SimulatorChoice(new LTspiceBackend(), null));
        window.UseSettings(Settings(), cppSetup: setup);
        window.Show();
        window.Commands.Execute(AppCommands.SimulatorSettings);
        await window.SettingsPage!.RefreshSimulatorsAsync(); // This computer can have one.
        setup.IsMissing = true;
        window.Settle();
        var view = window.Named<SimulatorSettingsView>("CppSettings");
        view.BringIntoView();
        window.Settle();

        Assert.True(view.Named<Button>("Install").IsEffectivelyVisible);
        Save(window, "settings-cpp");
        window.Close();
    });

    [Fact]
    public Task Verilator_is_beside_the_compiler_with_how_to_get_it() => Headless.RunAsync(async () =>
    {
        var setup = new SimulatorSetupViewModel(
            "Verilator", VerilatorDownloads.Page, VerilatorDownloads.Advice(HostOs.Linux), VerilatorDownloads.For(HostOs.Linux, Architecture.X64), (_, _, _) => throw new InvalidOperationException());
        var window = new MainWindow { Width = 1100, Height = 1000 };
        window.Show();
        window.UseSettings(Settings(), verilatorSetup: setup);
        window.Commands.Execute(AppCommands.SimulatorSettings);
        await window.SettingsPage!.RefreshSimulatorsAsync(); // This computer can have one.
        setup.IsMissing = true;
        window.Settle();

        var view = window.Named<SimulatorSettingsView>("VerilatorSettings");
        view.BringIntoView();
        window.Settle();
        Assert.True(view.IsEffectivelyVisible);
        Assert.StartsWith("Melange cannot install Verilator on this computer. Your package manager has it", setup.Explanation, StringComparison.Ordinal);
        Save(window, "settings-verilator");
        window.Close();
    });

    [Fact]
    public Task GHDL_is_beside_Verilator_with_how_to_get_it() => Headless.RunAsync(async () =>
    {
        var setup = new SimulatorSetupViewModel(
            "GHDL", GhdlDownloads.Page, GhdlDownloads.Advice(HostOs.Linux), GhdlDownloads.For(HostOs.Linux, Architecture.X64), (_, _, _) => throw new InvalidOperationException());
        var window = new MainWindow { Width = 1100, Height = 1000 };
        window.Show();
        window.UseSettings(Settings(), ghdlSetup: setup);
        window.Commands.Execute(AppCommands.SimulatorSettings);
        await window.SettingsPage!.RefreshSimulatorsAsync(); // This computer can have one.
        setup.IsMissing = true;
        window.Settle();

        var view = window.Named<SimulatorSettingsView>("GhdlSettings");
        view.BringIntoView();
        window.Settle();
        Assert.True(view.IsEffectivelyVisible);
        Assert.StartsWith("Melange cannot install GHDL on this computer. Your package manager has it", setup.Explanation, StringComparison.Ordinal);
        Save(window, "settings-ghdl");
        window.Close();
    });

    [Fact]
    public Task Parts_appear_once_LTspice_has_unpacked_its_library() => Headless.RunAsync(async () =>
    {
        var library = Path.Combine(_folder.FullName, "LTspice", "lib");
        var exe = Path.Combine(_folder.FullName, "Programs", "ADI", "LTspice", "LTspice.exe");
        var host = new HostEnvironment(HostOs.Windows, File.Exists, Directory.Exists, _folder.FullName, null, null, null, null, _ => null);
        var window = new MainWindow { Width = 1200, Height = 760 };
        window.Show();
        var libraries = new InstalledLibraries(window, host, Settings(), Path.Combine(_folder.FullName, "state"));

        await libraries.AddAsync();
        Assert.False(libraries.HasLTspice);
        Assert.NotNull(window.Editor.Library.Find("ltspice:res"));
        Assert.Null(window.Editor.Library.FindSymbol("ltspice:res"));

        // Installed, not started yet.
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        await File.WriteAllTextAsync(exe, "", TestContext.Current.CancellationToken);
        await libraries.AddAsync();
        Assert.False(libraries.HasLTspice);

        Directory.CreateDirectory(Path.Combine(library, "sym"));
        await File.WriteAllTextAsync(
            Path.Combine(library, "sym", "res.asy"),
            "Version 4\nSymbolType CELL\nLINE Normal 16 88 16 96\nSYMATTR Prefix R\nPIN 16 16 NONE 0\nPINATTR PinName A\nPINATTR SpiceOrder 1\nPIN 16 96 NONE 0\nPINATTR PinName B\nPINATTR SpiceOrder 2\n",
            TestContext.Current.CancellationToken);
        await libraries.AddAsync();
        await libraries.AddAsync();

        Assert.True(libraries.HasLTspice);
        Assert.NotNull(window.Editor.Library.FindSymbol("ltspice:res"));
        Assert.Contains(window.Editor.Library.Parts, p => p.Reference == "ltspice:res");
        window.Close();
    });

    private static void Save(MainWindow window, string name)
    {
        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, name);
    }
}
