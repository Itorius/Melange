using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App.Tests;

public sealed class CommandTests
{
    [Fact]
    public Task Every_menu_item_and_icon_button_runs_a_registered_command() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();
        var registry = window.Commands.Registry;
        var leaves = window.GetLogicalDescendants().OfType<MenuItem>()
            // Open recent and Open example are submenus of files, not actions of their own.
            .Where(m => m.Name is not ("RecentMenu" or "ExamplesMenu") && !m.Items.OfType<MenuItem>().Any())
            .ToList();
        var iconButtons = window.GetLogicalDescendants().OfType<Button>().Cast<Control>()
            .Concat(window.GetLogicalDescendants().OfType<ToggleButton>())
            .Where(b => b.Classes.Contains("icon"))
            .ToList();
        Assert.NotEmpty(leaves);
        Assert.NotEmpty(iconButtons);

        foreach (var control in leaves.Cast<Control>().Concat(iconButtons))
        {
            var id = Cmd.GetId(control);
            Assert.True(id is not null && registry.Find(id) is not null, $"{control.GetType().Name} '{(control as MenuItem)?.Header ?? control.Name}' has no registered command.");
        }

        Assert.Equal(registry.All.Select(c => c.Id).Order(), window.Commands.HandledIds.Order());
    });

    [Fact]
    public Task Menus_and_tooltips_show_the_current_shortcut() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        var open = window.GetLogicalDescendants().OfType<MenuItem>().Single(m => Cmd.GetId(m) == AppCommands.Open);
        var fit = window.Named<Button>("ZoomToFitButton");

        Assert.Equal(Gestures.ToKeyGesture("Ctrl+O"), open.InputGesture);
        Assert.Equal($"Zoom to fit ({Gestures.Display("Home")})", ToolTip.GetTip(fit));

        window.Commands.Registry.SetShortcut(AppCommands.Open, "Ctrl+Shift+O");
        window.Commands.Registry.SetShortcut(AppCommands.ZoomToFit, "F");

        Assert.Equal(Gestures.ToKeyGesture("Ctrl+Shift+O"), open.InputGesture);
        Assert.Equal($"Zoom to fit ({Gestures.Display("F")})", ToolTip.GetTip(fit));
        window.Close();
    });

    [Fact]
    public Task A_key_runs_its_command_but_not_while_typing() => Headless.RunAsync(async () =>
    {
        using var services = App.ConfigureServices();
        var window = new MainWindow();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        await window.Results.SelectedPlot!.Loaded;
        window.UpdateLayout();
        window.Named<Avalonia.Controls.Control>("Plot").Focus();

        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.None);
        Assert.True(window.Results.SelectedPlot.ShowCursors);

        var filter = window.Named<TextBox>("VectorFilter");
        filter.Focus();
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.None);
        Assert.True(window.Results.SelectedPlot.ShowCursors);

        // A rebound command answers to its new key only.
        window.Commands.Registry.SetShortcut(AppCommands.ToggleCursors, "X");
        window.Named<Avalonia.Controls.Control>("Plot").Focus();
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.None);
        Assert.True(window.Results.SelectedPlot.ShowCursors);
        window.KeyPressQwerty(PhysicalKey.X, RawInputModifiers.None);
        Assert.False(window.Results.SelectedPlot.ShowCursors);
        window.Close();
    });

    [Fact]
    public void Shortcut_overrides_are_saved_in_the_settings()
    {
        var folder = Directory.CreateTempSubdirectory("melange-commands-").FullName;
        try
        {
            var store = new SettingsStore(Path.Combine(folder, SettingsStore.FileName));
            var registry = AppCommands.CreateRegistry();
            CommandSettings.Bind(registry, new SettingsService(store));

            registry.SetShortcut(AppCommands.ToggleLogX, "Ctrl+L");

            Assert.Equal("Ctrl+L", store.Load().Settings.KeyBindings[AppCommands.ToggleLogX]);
            var restarted = AppCommands.CreateRegistry();
            CommandSettings.Bind(restarted, new SettingsService(store));
            Assert.Equal(AppCommands.ToggleLogX, restarted.CommandFor("Ctrl+L"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, "Ctrl+O", KeyModifiers.Control)]
    [InlineData(true, "Ctrl+O", KeyModifiers.Meta)]
    [InlineData(true, "Meta+O", KeyModifiers.Control)]
    public void Ctrl_is_Cmd_on_macOS(bool mac, string shortcut, KeyModifiers expected)
    {
        var before = Gestures.IsMacOS;
        Gestures.IsMacOS = mac;
        try
        {
            Assert.Equal(new KeyGesture(Key.O, expected), Gestures.ToKeyGesture(shortcut));
            Assert.Equal(shortcut, Gestures.FromKey(Key.O, expected));
        }
        finally
        {
            Gestures.IsMacOS = before;
        }
    }

    [Fact]
    public void Default_shortcuts_do_not_conflict() => Assert.Empty(AppCommands.CreateRegistry().Conflicts());
}
