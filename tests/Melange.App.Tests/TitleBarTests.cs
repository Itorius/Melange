using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.Shell;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App.Tests;

public sealed class TitleBarTests
{
    private static MainWindow Window(TitleBarLayout layout)
    {
        var window = new MainWindow(AppCommands.CreateRegistry(), layout);
        window.Show();
        window.Settle();
        return window;
    }

    [Fact]
    public Task On_Windows_the_menu_and_title_are_drawn_in_the_title_bar() => Headless.RunAsync(() =>
    {
        var window = Window(TitleBarLayout.Windows);

        Assert.True(window.ExtendClientAreaToDecorationsHint);
        Assert.Equal(40, window.ExtendClientAreaTitleBarHeightHint);
        var bar = window.Named<Border>("TitleBar");
        Assert.True(window.Named<Menu>("MainMenu").IsEffectivelyVisible);
        Assert.True(window.Named<Image>("TitleIcon").IsEffectivelyVisible);
        Assert.True(window.Named<TextBlock>("TitleText").IsEffectivelyVisible);
        // The title is drawn once, by the top bar; the system's drawn decorations keep only their buttons.
        var decorations = Avalonia.Controls.Chrome.WindowDrawnDecorations.GetTitleBarDecorations(window);
        Assert.False(decorations.HasFlag(Avalonia.Controls.Chrome.TitleBarDecorations.Title));
        Assert.True(decorations.HasFlag(Avalonia.Controls.Chrome.TitleBarDecorations.CloseButton));
        // Room on the right for the system's minimize, maximize and close buttons.
        var search = window.Named<Button>("SearchBox");
        Assert.True(search.TranslatePoint(new(search.Bounds.Width, 0), bar)!.Value.X <= bar.Bounds.Width - 140);
        Assert.Null(NativeMenu.GetMenu(window));
        window.Close();
    });

    [Fact]
    public Task On_macOS_the_menu_moves_to_the_menu_bar() => Headless.RunAsync(() =>
    {
        var window = Window(TitleBarLayout.MacOS);

        Assert.True(window.ExtendClientAreaToDecorationsHint);
        Assert.False(window.Named<Menu>("MainMenu").IsVisible);
        Assert.False(window.Named<Image>("TitleIcon").IsVisible);
        var search = window.Named<Button>("SearchBox");
        Assert.True(search.TranslatePoint(new(0, 0), window)!.Value.X >= 78);

        var menu = NativeMenu.GetMenu(window)!;
        Assert.Equal(["File", "View", "Help"], menu.Items.OfType<NativeMenuItem>().Select(i => i.Header));
        var file = menu.Items.OfType<NativeMenuItem>().First().Menu!.Items.OfType<NativeMenuItem>().ToList();
        var open = file.Single(i => i.Header == "Open...");
        Assert.Equal(Gestures.ToKeyGesture("Ctrl+O"), open.Gesture);
        Assert.Same(window.Commands.CommandFor(AppCommands.Open), open.Command);
        Assert.NotNull(file.Single(i => i.Header == "Open recent").Menu);

        var view = menu.Items.OfType<NativeMenuItem>().ElementAt(1).Menu!.Items.OfType<NativeMenuItem>().ToList();
        var cursors = view.Single(i => i.Header == "Measurement cursors");
        Assert.Equal(MenuItemToggleType.CheckBox, cursors.ToggleType);
        Assert.Contains(view, i => i.Header == "Reset layout");

        window.Commands.Registry.SetShortcut(AppCommands.Open, "Ctrl+Shift+O");
        Assert.Equal(Gestures.ToKeyGesture("Ctrl+Shift+O"), open.Gesture);
        window.Close();
    });

    [Fact]
    public Task On_Linux_the_native_title_bar_stays() => Headless.RunAsync(() =>
    {
        var window = Window(TitleBarLayout.Linux);

        Assert.False(window.ExtendClientAreaToDecorationsHint);
        Assert.True(window.Named<Menu>("MainMenu").IsEffectivelyVisible);
        Assert.False(window.Named<TextBlock>("TitleText").IsVisible);
        Assert.False(window.Named<Image>("TitleIcon").IsVisible);
        Assert.True(window.Named<Button>("SearchBox").IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task The_search_box_opens_the_palette_and_shows_its_shortcut() => Headless.RunAsync(() =>
    {
        var window = Window(TitleBarLayout.Windows);
        var search = window.Named<Button>("SearchBox");
        var shortcut = window.Named<TextBlock>("SearchShortcut");

        Assert.Equal(Gestures.Display("Ctrl+Shift+P"), shortcut.Text);
        search.Command!.Execute(null);
        Assert.True(window.PaletteViewModel.IsOpen);

        window.Commands.Registry.SetShortcut(AppCommands.CommandPalette, "F1");
        Assert.Equal(Gestures.Display("F1"), shortcut.Text);
        window.Close();
    });

    [Theory]
    [InlineData("_File", "File")]
    [InlineData("Open _recent", "Open recent")]
    [InlineData("Snake__case", "Snake_case")]
    [InlineData(null, "")]
    public void Native_headers_lose_their_access_keys(string? header, string text) =>
        Assert.Equal(text, NativeMenus.Text(header));

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Drawn_title_bar(string variantName) => Headless.RunAsync(() =>
    {
        var window = new MainWindow(AppCommands.CreateRegistry(), TitleBarLayout.Windows)
        {
            Width = 1200,
            Height = 760,
            RequestedThemeVariant = variantName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark,
        };
        using var services = App.ConfigureServices();
        using var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        window.Settle();

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, $"titlebar-{variantName.ToLowerInvariant()}");
        Assert.Equal("Untitled - Melange", window.Named<TextBlock>("TitleText").Text);
        window.Close();
    });
}
