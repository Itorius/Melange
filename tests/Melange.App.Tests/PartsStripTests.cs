using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Library.Basic;
using Melange.Library.Sources;
using Melange.Library.Symbols;
using Melange.Schematic;

namespace Melange.App.Tests;

/// <summary>The strip of tools and parts above the schematic, and the pointers for probing.</summary>
public sealed class PartsStripTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private async Task<MainWindow> WindowAsync()
    {
        var window = new MainWindow { Width = 1440, Height = 900 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.Show();
        Assert.Null(await window.OpenProjectAsync(RcProject.Create(_folder).Session.Path!));
        window.Settle();
        return window;
    }

    private static void Press(MainWindow window, string button)
    {
        var control = window.Named<Button>(button);
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.Settle();
    }

    private static Point At(MainWindow window, GridPoint point)
    {
        var canvas = window.Named<SchematicCanvas>("Canvas");
        return canvas.TranslatePoint(canvas.View.ToScreen(point), window)!.Value;
    }

    [Fact]
    public Task Buttons_pick_tools_and_basic_parts() => Headless.RunAsync(async () =>
    {
        var window = await WindowAsync();
        Press(window, "ToolWire");
        Assert.IsType<WireTool>(window.Editor.Tool);
        Assert.True(window.Named<SchematicCanvas>("Canvas").IsKeyboardFocusWithin);
        Press(window, "ToolProbe");
        Assert.IsType<ProbeTool>(window.Editor.Tool);
        Press(window, "ToolSelect");
        Assert.Null(window.Editor.Tool);

        var before = window.Editor.Sheet!.Objects.Values.OfType<ComponentInstance>().Count();
        Press(window, "PartC");
        Assert.IsType<PlaceTool>(window.Editor.Tool);
        var at = At(window, new GridPoint(240, 240));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.Settle();
        var parts = window.Editor.Sheet!.Objects.Values.OfType<ComponentInstance>().ToList();
        Assert.Equal(before + 1, parts.Count);
        Assert.Contains(parts, p => p.Definition.ToString() == $"{BasicLibrary.SourceId}:capacitor" && p.Position == new GridPoint(240, 240));
        window.Close();
    });

    [Fact]
    public Task The_pointer_shows_what_a_probe_would_plot() => Headless.RunAsync(async () =>
    {
        var window = await WindowAsync();
        var canvas = window.Named<SchematicCanvas>("Canvas");
        var wire = At(window, new GridPoint(150, 64));
        var part = At(window, canvas.Sheet!.Objects.Values.OfType<ComponentInstance>().First(c => c.Designator == "R1").Position + new GridPoint(0, 32));
        var ground = At(window, canvas.Sheet.Objects.Values.OfType<ComponentInstance>().First(c => c.Designator == "G1").Position);

        // Between the parts, so that it is in view at any zoom.
        var empty = At(window, new GridPoint(75, 180));

        // With Alt in the select tool, and at once when the key goes down or up without moving.
        window.MouseMove(wire);
        Assert.Equal(ProbeTarget.None, canvas.ProbeTarget);
        window.MouseMove(wire, RawInputModifiers.Alt);
        Assert.Equal(ProbeTarget.Voltage, canvas.ProbeTarget);
        window.MouseMove(wire);
        Assert.Equal(ProbeTarget.None, canvas.ProbeTarget);
        canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.AltLeft, RawInputModifiers.Alt);
        Assert.Equal(ProbeTarget.Voltage, canvas.ProbeTarget);
        window.KeyReleaseQwerty(PhysicalKey.AltLeft, RawInputModifiers.None);
        Assert.Equal(ProbeTarget.None, canvas.ProbeTarget);

        Press(window, "ToolProbe");
        window.MouseMove(wire);
        Assert.Equal(ProbeTarget.Voltage, canvas.ProbeTarget);
        window.MouseMove(part);
        Assert.Equal(ProbeTarget.Current, canvas.ProbeTarget);
        window.MouseMove(ground);
        Assert.Equal(ProbeTarget.Nothing, canvas.ProbeTarget);
        window.MouseMove(empty);
        Assert.Equal(ProbeTarget.Nothing, canvas.ProbeTarget);
        window.Close();
    });

    [Fact]
    public Task The_transistor_menu_names_its_parts_and_places_one() => Headless.RunAsync(async () =>
    {
        var window = await WindowAsync();
        // Before it opens: on a desktop the menu is in a window of its own, which these tests do not have.
        var items = ((MenuFlyout)window.Named<Button>("TransistorMenu").Flyout!).Items.OfType<MenuItem>().ToList();
        Assert.Equal(["NPN transistor", "PNP transistor", "N-channel MOSFET", "P-channel MOSFET"], items.Select(i => i.Header));
        Assert.All(items, i => Assert.NotNull(i.Command));

        // Each has an icon of its own once the menu is open.
        Press(window, "TransistorMenu");
        Assert.Equal(4, items.Select(i => Assert.IsType<Melange.Controls.Icon>(i.Icon).Data).Distinct().Count());
        Screenshots.Save(window.CaptureRenderedFrame()!, "transistor-menu");
        items[2].Command!.Execute(null);
        Assert.Equal($"{BasicLibrary.SourceId}:nmos", Assert.IsType<PlaceTool>(window.Editor.Tool).Part.ToString());
        window.Close();
    });

    [Fact]
    public Task No_popup_opens_while_a_wire_is_drawn_or_a_part_is_dragged() => Headless.RunAsync(async () =>
    {
        var window = await WindowAsync();
        var canvas = window.Named<SchematicCanvas>("Canvas");
        Press(window, "ToolWire");
        Click(new GridPoint(240, 240));
        foreach (var x in new[] { 256, 288, 320 })
        {
            // The loose end under the pointer is marked, but says nothing until it is left there.
            window.MouseMove(At(window, new GridPoint(x, 272)));
            Assert.Contains(canvas.DisplayedSheet!.Objects.Values.OfType<Wire>(), w => w.B == new GridPoint(x, 272));
            Assert.False(ToolTip.GetIsOpen(canvas));
        }

        // Twice on the same point ends it; then its end can be asked about.
        Click(new GridPoint(320, 272));
        Click(new GridPoint(320, 272));
        Press(window, "ToolSelect");
        window.MouseMove(At(window, new GridPoint(320, 272)));
        Assert.True(ToolTip.GetIsOpen(canvas));

        // The part's pins come loose while it is dragged over the pointer.
        window.MouseMove(At(window, new GridPoint(200, 90)));
        window.MouseDown(At(window, new GridPoint(200, 90)), MouseButton.Left);
        for (var y = 98; y < 200; y += 8)
        {
            window.MouseMove(At(window, new GridPoint(200, y)), RawInputModifiers.LeftMouseButton);
            Assert.False(ToolTip.GetIsOpen(canvas));
        }

        window.MouseUp(At(window, new GridPoint(200, 194)), MouseButton.Left);
        window.Close();

        void Click(GridPoint at)
        {
            window.MouseMove(At(window, at));
            window.MouseDown(At(window, at), MouseButton.Left);
            window.MouseUp(At(window, at), MouseButton.Left);
            window.Settle();
        }
    });

    [Fact]
    public Task Select_all_takes_the_whole_sheet() => Headless.RunAsync(async () =>
    {
        var window = await WindowAsync();
        Assert.True(window.Commands.Execute(AppCommands.SelectAll));
        window.Settle();
        Assert.Equal(window.Editor.Sheet!.Objects.Count, window.Editor.Selection.Count);
        window.Close();
    });

    [Fact]
    public Task Ics_come_from_the_simulators_library_and_the_menu_says_when_there_are_none() => Headless.RunAsync(async () =>
    {
        var window = await WindowAsync();
        Press(window, "IcMenu");
        var flyout = (Flyout)window.Named<Button>("IcMenu").Flyout!;
        var content = (Panel)flyout.Content!;
        Assert.True(content.Named<TextBlock>("NoIcs").IsVisible);
        flyout.Hide();
        window.Settle();

        window.Editor.Library.Add(new Ics());
        window.Settle();
        Press(window, "IcMenu");
        Assert.False(content.Children.OfType<TextBlock>().Single().IsVisible);
        var pane = (LibraryPaneViewModel)content.Named<LibraryPane>("IcList").DataContext!;
        Assert.Equal(["LT1001"], pane.Parts.Select(p => p.Title));
        window.Close();
    });

    private sealed class Ics : ILibrarySource
    {
        public string Id => "ics";

        public string DisplayName => "LTspice";

        public IReadOnlyList<PartInfo>? ImmediateParts { get; } =
        [
            new("ics", "res", "A resistor", PartCategories.Passives),
            new("ics", "OpAmps/LT1001", "Precision op amp", "OpAmps"),
        ];

        public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ComponentDefinition? LoadDefinition(string name) => null;

        public SymbolDefinition? LoadSymbol(string name) => null;
    }
}
