using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application.Commands;
using Melange.Application.Settings;
using Melange.Simulation;
using Melange.Simulation.CodeBlocks;
using Melange.Simulation.Provisioning;
using Melange.Simulators.LTspice;

namespace Melange.App.Tests;

public sealed class SettingsPageTests
{
    private static SettingsService TempSettings() =>
        new(new SettingsStore(Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json")));

    private static (SettingsViewModel Page, CommandRegistry Registry, SettingsService Settings) Page()
    {
        var registry = AppCommands.CreateRegistry();
        var settings = TempSettings();
        CommandSettings.Bind(registry, settings);
        return (new SettingsViewModel(registry, settings), registry, settings);
    }

    private static ShortcutRowViewModel Row(SettingsViewModel page, string id) => page.Shortcuts.Single(r => r.Id == id);

    [Fact]
    public void Theme_and_interface_size_are_saved_at_once()
    {
        var path = Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json");
        var settings = new SettingsService(new SettingsStore(path));
        var page = new SettingsViewModel(AppCommands.CreateRegistry(), settings);
        Assert.Equal(ThemePreference.System, page.Theme);
        Assert.Equal("100 %", page.UiScalePercent);

        page.Theme = ThemePreference.Dark;
        page.UiScale = 1.25;

        Assert.Equal(ThemePreference.Dark, settings.Current.Theme);
        Assert.Equal(1.25, settings.Current.UiScale);
        Assert.Equal("125 %", page.UiScalePercent);
        var reloaded = new SettingsViewModel(AppCommands.CreateRegistry(), new SettingsService(new SettingsStore(path)));
        Assert.Equal(ThemePreference.Dark, reloaded.Theme);
        Assert.Equal(1.25, reloaded.UiScale);
    }

    [Fact]
    public void The_LTspice_location_is_saved_and_empty_means_find_it()
    {
        var path = Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json");
        var settings = new SettingsService(new SettingsStore(path));
        var page = new SettingsViewModel(AppCommands.CreateRegistry(), settings);
        Assert.Equal("", page.LTspice.Executable);

        page.LTspice.Executable = @" D:\Tools\LTspice\LTspice.exe ";
        Assert.Equal(@"D:\Tools\LTspice\LTspice.exe", new SettingsService(new SettingsStore(path)).Current.LTspiceExecutable);

        page.LTspice.Executable = "";
        Assert.Null(settings.Current.LTspiceExecutable);
    }

    private const string Installed = @"C:\Program Files\ADI\LTspice\LTspice.exe";

    private static SimulatorInstallation LTspiceAt(string path, string source) => new("ltspice", path, "24.1.9", source);

    [Theory]
    [InlineData("", LTspiceLocator.KnownLocationSource, "Found LTspice 24.1.9 at:", false)]
    [InlineData(Installed, LTspiceLocator.ConfiguredSource, "Using LTspice 24.1.9 at:", false)]
    [InlineData(@"D:\Wrong", LTspiceLocator.KnownLocationSource, "LTspice is not at this location. Using LTspice 24.1.9, found at:", true)]
    [InlineData("", null, "LTspice was not found. Enter where it is above.", true)]
    [InlineData(@"D:\Wrong", null, "LTspice is not at this location, and was not found elsewhere.", true)]
    public void The_settings_say_which_LTspice_is_used(string entered, string? source, string status, bool isProblem)
    {
        var found = source is null ? null : LTspiceAt(Installed, source);
        var page = new SettingsViewModel(AppCommands.CreateRegistry(), TempSettings(), (id, _) => Task.FromResult(id == "ltspice" ? found : null));
        page.LTspice.Executable = entered;
        Assert.Null(page.LTspice.Status);

        page.Open();

        Assert.Equal(status, page.LTspice.Status);
        Assert.Equal(found?.Executable, page.LTspice.Location);
        Assert.Equal(isProblem, page.LTspice.HasProblem);
    }

    [Fact]
    public Task A_new_LTspice_location_is_looked_up_at_once_and_an_older_search_does_not_replace_it() => Headless.RunAsync(async () =>
    {
        var searches = new List<TaskCompletionSource<SimulatorInstallation?>>();
        var page = new SettingsViewModel(AppCommands.CreateRegistry(), TempSettings(), (id, _) =>
        {
            if (id != "ltspice")
            {
                return Task.FromResult<SimulatorInstallation?>(null);
            }

            searches.Add(new TaskCompletionSource<SimulatorInstallation?>());
            return searches[^1].Task;
        });
        page.Open();
        page.LTspice.Executable = @"D:\LTspice.exe";
        Assert.Equal(2, searches.Count);

        searches[1].SetResult(LTspiceAt(@"D:\LTspice.exe", LTspiceLocator.ConfiguredSource));
        searches[0].SetResult(LTspiceAt(Installed, LTspiceLocator.KnownLocationSource));
        await Task.WhenAll(searches.Select(s => s.Task));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(@"D:\LTspice.exe", page.LTspice.Location);
    });

    [Fact]
    public void Ngspice_is_no_problem_until_a_wrong_place_is_entered()
    {
        var settings = TempSettings();
        var page = new SettingsViewModel(AppCommands.CreateRegistry(), settings, (_, _) => Task.FromResult<SimulatorInstallation?>(null));
        page.Open();
        Assert.Equal("ngspice was not found. Enter where it is above.", page.Ngspice.Status);
        Assert.False(page.Ngspice.HasProblem);

        page.Ngspice.Executable = @" D:\Spice64 ";

        Assert.Equal(@"D:\Spice64", settings.Current.NgspiceExecutable);
        Assert.Null(settings.Current.LTspiceExecutable);
        Assert.True(page.Ngspice.HasProblem);
    }

    [Fact]
    public void OpenVAF_can_be_entered_and_is_no_problem_when_missing()
    {
        var settings = TempSettings();
        var page = new SettingsViewModel(AppCommands.CreateRegistry(), settings, (_, _) => Task.FromResult<SimulatorInstallation?>(null));
        page.Open();
        Assert.False(page.OpenVaf.HasProblem);

        page.OpenVaf.Executable = @" D:\OpenVAF ";

        Assert.Equal(@"D:\OpenVAF", settings.Current.OpenVafExecutable);
        Assert.True(page.OpenVaf.HasProblem);
    }

    [Fact]
    public async Task A_compiler_that_does_not_work_is_reported_and_another_is_offered()
    {
        var found = new SimulatorInstallation("cpp", "/usr/bin/g++", "13.3.0", "PATH") { Problem = "it could not make a small library: no cmath" };
        var setup = new SimulatorSetupViewModel(
            "w64devkit", CppDownloads.Page(HostOs.Windows), "", CppDownloads.For(HostOs.Windows, Architecture.X64), (_, _, _) => Task.FromResult(new InstallResult(InstallStatus.Finished)));
        var settings = TempSettings();
        var page = new SettingsViewModel(AppCommands.CreateRegistry(), settings, (id, _) => Task.FromResult(id == "cpp" ? found : null), cppSetup: setup);

        await page.RefreshSimulatorsAsync();
        Assert.True(page.Cpp.HasProblem);
        Assert.Equal("C++ compiler 13.3.0 does not work with ngspice: it could not make a small library: no cmath. It is at:", page.Cpp.Status);
        Assert.True(setup.IsOffered);
        Assert.Equal("Install w64devkit 2.12.1", setup.InstallText);
        Assert.Contains("(69 MB) from github.com and unpack it to your programs, where it takes 762 MB.", setup.Explanation, StringComparison.Ordinal);

        found = found with { Problem = null };
        await page.RefreshSimulatorsAsync();
        Assert.False(page.Cpp.HasProblem);
        Assert.Equal("Found C++ compiler 13.3.0 at:", page.Cpp.Status);
        Assert.False(setup.IsOffered);

        page.Cpp.Executable = " /opt/gcc ";
        Assert.Equal("/opt/gcc", settings.Current.CppCompilerExecutable);
    }

    [Fact]
    public void Who_built_a_program_is_told_when_it_was_not_its_authors()
    {
        var setup = new SimulatorSetupViewModel(
            "Verilator", VerilatorDownloads.Page, "", VerilatorDownloads.For(HostOs.Windows, Architecture.X64), (_, _, _) => Task.FromResult(new InstallResult(InstallStatus.Finished)));

        Assert.Equal(
            "Melange can download Verilator 5.054 (5 MB) from files.pythonhosted.org and unpack it to your programs. It is free, open-source software of the Verilator project, in a build by dau-dev, which is not part of it.",
            setup.Explanation);
    }

    [Fact]
    public void GHDL_is_from_its_own_project_and_its_path_is_kept()
    {
        var setup = new SimulatorSetupViewModel(
            "GHDL", GhdlDownloads.Page, "", GhdlDownloads.For(HostOs.Windows, Architecture.X64), (_, _, _) => Task.FromResult(new InstallResult(InstallStatus.Finished)));
        Assert.Equal("Melange can download GHDL 6.1.0 (23 MB) from github.com and unpack it to your programs. It is free, open-source software of the GHDL project, under the GNU General Public License, version 2 or later.", setup.Explanation);

        var path = Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json");
        var page = new SettingsViewModel(AppCommands.CreateRegistry(), new SettingsService(new SettingsStore(path)), ghdlSetup: setup);
        page.Ghdl.Executable = " /opt/ghdl ";
        Assert.Equal("/opt/ghdl", new SettingsService(new SettingsStore(path)).Current.GhdlExecutable);
    }

    [Fact]
    public void Where_Melange_installs_no_compiler_it_says_how_to_get_one()
    {
        Assert.Null(CppDownloads.For(HostOs.Linux, Architecture.X64));
        var setup = new SimulatorSetupViewModel("a C++ compiler", CppDownloads.Page(HostOs.Linux), CppDownloads.Advice(HostOs.Linux), null, (_, _, _) => throw new InvalidOperationException());

        Assert.False(setup.HasDownload);
        Assert.StartsWith("Melange cannot install a C++ compiler on this computer. Your package manager has one: sudo apt install g++", setup.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Plotting_during_a_run_is_on_until_turned_off()
    {
        var path = Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json");
        var page = new SettingsViewModel(AppCommands.CreateRegistry(), new SettingsService(new SettingsStore(path)));
        Assert.True(page.PlotDuringRuns);

        page.PlotDuringRuns = false;

        Assert.False(new SettingsService(new SettingsStore(path)).Current.PlotDuringRuns);
    }

    [Theory]
    [InlineData("1000", "1000", "2048", "2048")]
    [InlineData("1", "50", "1", "16")]
    [InlineData("1e9", "10000", "1e9", "16384")]
    [InlineData("often", "250", "", "512")]
    public Task How_the_plot_follows_a_run_can_be_set(string interval, string keptInterval, string limit, string keptLimit) => Headless.RunAsync(() =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json");
        var window = new MainWindow { Width = 1100, Height = 760 };
        window.UseSettings(new SettingsService(new SettingsStore(path)));
        window.Show();
        window.SettingsPage!.OpenSimulators();
        window.Settle();
        var (first, second) = (Box("PlotIntervalBox"), Box("PlotLimitBox"));
        Assert.Equal(("250", "512"), (first.Text, second.Text));

        first.Focus();
        first.Text = interval;
        second.Focus();
        second.Text = limit;
        first.Focus();
        window.Settle();

        Assert.Equal((keptInterval, keptLimit), (first.Text, second.Text));

        // The same again, when what is kept does not change.
        second.Focus();
        second.Text = limit;
        first.Focus();
        first.Text = interval;
        second.Focus();
        window.Settle();

        // The boxes show what is kept, and the next run uses it.
        Assert.Equal((keptInterval, keptLimit), (first.Text, second.Text));
        var kept = new SettingsService(new SettingsStore(path)).Current;
        Assert.Equal((keptInterval, keptLimit), ($"{kept.PlotInterval}", $"{kept.PlotLimit}"));
        var options = window.Run.LiveOptions!();
        Assert.Equal((true, kept.PlotInterval, kept.PlotLimit), (options.LiveResults, (int)options.LiveInterval.TotalMilliseconds, (int)(options.LiveMaxBytes >> 20)));

        window.SettingsPage.PlotDuringRuns = false;
        window.Settle();
        Assert.False(first.IsEffectivelyEnabled);
        Assert.False(window.Run.LiveOptions!().LiveResults);
        window.Close();

        TextBox Box(string name) => window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == name);
    });

    [Theory]
    [InlineData(3.0, 1.5)]
    [InlineData(0.5, 0.9)]
    public void The_interface_size_stays_in_range(double asked, double kept)
    {
        var (page, _, settings) = Page();

        page.UiScale = asked;

        Assert.Equal(kept, page.UiScale);
        Assert.Equal(kept, settings.Current.UiScale);
    }

    [Fact]
    public void A_recorded_key_becomes_the_shortcut_and_is_saved()
    {
        var (page, registry, settings) = Page();
        var open = Row(page, AppCommands.Open);

        page.StartRecordingCommand.Execute(open);
        Assert.True(open.IsRecording);
        Assert.Equal("Press a key…", open.ShortcutText);
        Assert.False(page.Record(null));
        Assert.True(page.IsRecording);

        Assert.True(page.Record("Ctrl+Shift+O"));

        Assert.False(page.IsRecording);
        Assert.Equal("Ctrl+Shift+O", registry.PrimaryShortcut(AppCommands.Open));
        Assert.Equal(Gestures.Display("Ctrl+Shift+O"), open.ShortcutText);
        Assert.True(open.IsOverridden);
        Assert.True(page.HasOverrides);
        Assert.Equal("Ctrl+Shift+O", settings.Current.KeyBindings[AppCommands.Open]);
    }

    [Fact]
    public void A_shortcut_used_twice_is_marked_on_both_commands()
    {
        var (page, _, _) = Page();

        page.StartRecordingCommand.Execute(Row(page, AppCommands.Open));
        page.Record("Ctrl+Q");

        Assert.Equal("Also used by Exit", Row(page, AppCommands.Open).Conflict);
        Assert.Equal("Also used by Open…", Row(page, AppCommands.Exit).Conflict);

        page.ResetShortcutCommand.Execute(Row(page, AppCommands.Open));
        Assert.False(Row(page, AppCommands.Open).HasConflict);
        Assert.False(Row(page, AppCommands.Exit).HasConflict);
        Assert.Equal(Gestures.Display("Ctrl+O"), Row(page, AppCommands.Open).ShortcutText);
    }

    [Fact]
    public void Shortcuts_can_be_removed_and_all_reset()
    {
        var (page, registry, settings) = Page();

        page.ClearShortcutCommand.Execute(Row(page, AppCommands.ZoomToFit));
        Assert.Equal("Not set", Row(page, AppCommands.ZoomToFit).ShortcutText);
        Assert.False(Row(page, AppCommands.ZoomToFit).IsSet);
        page.StartRecordingCommand.Execute(Row(page, AppCommands.Exit));
        page.CancelRecordingCommand.Execute(null);
        Assert.False(page.IsRecording);
        Assert.Equal(Gestures.Display("Ctrl+Q"), Row(page, AppCommands.Exit).ShortcutText);

        page.ResetAllShortcutsCommand.Execute(null);

        Assert.Empty(registry.Overrides);
        Assert.Empty(settings.Current.KeyBindings);
        Assert.False(page.HasOverrides);
        Assert.Equal(Gestures.Display("Home"), Row(page, AppCommands.ZoomToFit).ShortcutText);
    }

    [Fact]
    public void The_filter_matches_titles_categories_and_keys()
    {
        var (page, registry, _) = Page();

        page.Filter = "cursor";
        Assert.Equal([AppCommands.ToggleCursors], page.Shortcuts.Select(r => r.Id));

        page.Filter = "help";
        Assert.Equal([AppCommands.ShortcutSheet, AppCommands.CheckForUpdates, AppCommands.RestartToUpdate], page.Shortcuts.Select(r => r.Id));

        page.Filter = "";
        Assert.Equal(registry.All.Count, page.Shortcuts.Count);
    }

    [Fact]
    public Task The_settings_open_over_the_window_and_record_keys_before_the_window_runs_them() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();
        var settings = TempSettings();
        CommandSettings.Bind(window.Commands.Registry, settings);
        window.UseSettings(settings);
        window.Show();

        Assert.True(window.Commands.Execute(AppCommands.Settings));
        window.Settle();
        Assert.True(window.SettingsPage.IsOpen);
        window.SettingsPage.Section = SettingsViewModel.Sections[3];
        window.Settle();
        var view = window.GetVisualDescendants().OfType<SettingsView>().Single();
        Assert.Same(window.SettingsPage, view.DataContext);
        window.Named<TextBox>("ShortcutFilter").Focus();
        window.TypeKeys("zoom");
        Assert.Equal("zoom", window.SettingsPage.Filter);
        window.SettingsPage.Filter = "";
        window.Settle();

        // Record a new shortcut for Zoom to fit: the page takes the key before the window runs it.
        var row = window.SettingsPage.Shortcuts.Single(r => r.Id == AppCommands.ZoomToFit);
        window.SettingsPage.StartRecordingCommand.Execute(row);
        view.Named<TextBox>("ShortcutFilter").Focus();
        // Ctrl+Shift+P (Cmd+Shift+P on macOS) would open the palette.
        var primary = Gestures.IsMacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.KeyPressQwerty(PhysicalKey.P, primary | RawInputModifiers.Shift);
        Assert.False(window.PaletteViewModel.IsOpen);
        Assert.Equal(Shortcut.Normalize("Ctrl+Shift+P"), window.Commands.Registry.PrimaryShortcut(AppCommands.ZoomToFit));
        Assert.NotNull(row.Conflict);

        // Esc ends a recording first, and closes the settings the next time.
        window.SettingsPage.StartRecordingCommand.Execute(row);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(window.SettingsPage.IsRecording);
        Assert.True(window.SettingsPage.IsOpen);
        // Keys the settings do not use stay out of the window behind them.
        window.SettingsPage.Section = SettingsViewModel.Sections[0];
        window.Settle();
        view.Named<Button>("CloseSettings").Focus();
        window.KeyPressQwerty(PhysicalKey.N, primary);
        Assert.True(window.SettingsPage.IsOpen);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.Settle();
        Assert.False(window.SettingsPage.IsOpen);
        Assert.False(view.IsEffectivelyVisible);

        window.SettingsPage.UiScale = 1.25;
        var scale = Assert.IsType<ScaleTransform>(window.Named<LayoutTransformControl>("ScaleRoot").LayoutTransform);
        Assert.Equal(1.25, scale.ScaleX);
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Settings_page(string variantName) => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1200, Height = 760, RequestedThemeVariant = variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark };
        var settings = TempSettings();
        CommandSettings.Bind(window.Commands.Registry, settings);
        window.UseSettings(settings);
        var installation = LTspiceAt(Installed, LTspiceLocator.KnownLocationSource);
        window.FindSimulator = (id, _) => Task.FromResult(new SimulatorChoice(new FakeBackend(), id == "ltspice" ? installation : null));
        window.Show();
        window.Commands.Execute(AppCommands.Settings);
        var page = window.SettingsPage;
        page.StartRecordingCommand.Execute(page.Shortcuts.Single(r => r.Id == AppCommands.Open));
        page.Record("Ctrl+Q");
        window.Settle();

        using (var appearance = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(appearance, $"settings-appearance-{variantName.ToLowerInvariant()}");
        }

        page.Section = SettingsViewModel.Sections[1];
        Assert.Equal(Installed, window.Named<SimulatorSettingsView>("LTspiceSettings").Named<SelectableTextBlock>("LocationText").Text);
        using (var simulators = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(simulators, $"settings-simulators-{variantName.ToLowerInvariant()}");
        }

        page.LTspice.Executable = @"D:\Wrong";
        window.Settle();
        using (var wrong = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(wrong, $"settings-simulators-wrong-{variantName.ToLowerInvariant()}");
        }

        page.Section = SettingsViewModel.Sections[3];
        window.Settle();
        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, $"settings-{variantName.ToLowerInvariant()}");
        window.Close();
    });
}
