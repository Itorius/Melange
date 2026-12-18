using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App.Tests;

public sealed class CommandPaletteTests
{
    [Fact]
    public Task The_palette_finds_and_runs_a_command_from_the_keyboard() => Headless.RunAsync(async () =>
    {
        var (window, vm, services) = await OpenTran();
        using (services)
        using (vm)
        {
            // Ctrl+Shift+P, which is Cmd+Shift+P on macOS.
            var primary = Gestures.IsMacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPressQwerty(PhysicalKey.P, primary | RawInputModifiers.Shift);
            Assert.True(window.PaletteViewModel.IsOpen);

            window.PaletteViewModel.Query = "cursors";
            Assert.Equal("Measurement cursors", window.PaletteViewModel.Selected!.Title);
            Assert.Equal(Gestures.Display("C"), window.PaletteViewModel.Selected.Shortcut);

            var box = window.FindControl<CommandPalette>("Palette")!.FindControl<TextBox>("QueryBox")!;
            box.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

            Assert.False(window.PaletteViewModel.IsOpen);
            Assert.True(vm.SelectedPlot!.ShowCursors);
            window.Close();
        }
    });

    [Fact]
    public Task Escape_closes_the_palette_and_arrows_move_the_selection() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();
        window.Show();
        window.PaletteViewModel.Open();
        window.UpdateLayout();
        var box = window.FindControl<CommandPalette>("Palette")!.FindControl<TextBox>("QueryBox")!;
        box.Focus();
        var first = window.PaletteViewModel.Selected;

        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.NotEqual(first, window.PaletteViewModel.Selected);
        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        Assert.Equal(first, window.PaletteViewModel.Selected);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(window.PaletteViewModel.IsOpen);
        window.Close();
    });

    [Fact]
    public Task Commands_that_cannot_run_are_listed_but_do_not_run() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();
        var palette = window.PaletteViewModel;

        palette.Open();
        palette.Query = "zoom to fit";

        var item = palette.Items.First();
        Assert.Equal("Zoom to fit", item.Title);
        Assert.False(item.IsEnabled);
        palette.Selected = item;
        Assert.False(palette.RunSelected());
        Assert.True(palette.IsOpen);
        // The palette does not list itself; everything else is there.
        palette.Query = "";
        Assert.Equal(window.Commands.Registry.All.Count - 1, palette.Items.Count);
        Assert.DoesNotContain(palette.Items, i => i.Title == "Command palette");
    });

    [Fact]
    public Task Recent_files_are_in_the_palette() => Headless.RunAsync(() =>
    {
        var router = new CommandRouter(AppCommands.CreateRegistry());
        string? opened = null;
        var palette = new CommandPaletteViewModel(router, () => ["/data/run1/tran.raw", "/data/ac.raw"], p => opened = p);

        palette.Open();
        palette.Query = "tran";

        var item = Assert.Single(palette.Items);
        Assert.Equal("Open recent: tran.raw", item.Title);
        Assert.True(palette.RunSelected());
        Assert.Equal("/data/run1/tran.raw", opened);
    });

    [Fact]
    public Task The_shortcut_sheet_lists_every_command() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();
        window.Show();

        window.KeyPressQwerty(PhysicalKey.Slash, RawInputModifiers.Shift);

        Assert.True(window.SheetViewModel.IsOpen);
        var rows = window.SheetViewModel.Groups.SelectMany(g => g.Rows).ToList();
        Assert.Equal(window.Commands.Registry.All.Select(c => c.Title).Order(), rows.Select(r => r.Title).Order());
        Assert.Contains(rows, r => r.Title == "Open results…" && r.Shortcuts == Gestures.Display("Ctrl+O"));
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Palette_screenshot(string variantName) => Headless.RunAsync(async () =>
    {
        var (window, vm, services) = await OpenTran(variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark);
        using (services)
        using (vm)
        {
            window.PaletteViewModel.Open();
            window.PaletteViewModel.Query = "o";
            window.UpdateLayout();
            using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
            Screenshots.Save(frame, $"palette-{variantName.ToLowerInvariant()}");
            window.Close();
        }
    });

    private static async Task<(MainWindow Window, MainWindowViewModel Vm, ServiceProvider Services)> OpenTran(ThemeVariant? variant = null)
    {
        var services = App.ConfigureServices();
        var window = new MainWindow { Width = 1200, Height = 760, RequestedThemeVariant = variant ?? ThemeVariant.Default };
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        await vm.SelectedPlot!.Loaded;
        window.UpdateLayout();
        return (window, vm, services);
    }
}
