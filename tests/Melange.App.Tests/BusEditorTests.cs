using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Melange.App.ViewModels;
using Melange.App.Workbench;
using Melange.App.Views;
using Melange.Controls.Schematic;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

/// <summary>Drawing a bus, taking nets off it and connecting it to a block.</summary>
public sealed class BusEditorTests
{
    private static NetLabel Label(string name, int x, int y) => new(ObjectId.NewId(), new GridPoint(x, y), name);

    private static Wire Wire(int x1, int y1, int x2, int y2) => new(ObjectId.NewId(), new GridPoint(x1, y1), new GridPoint(x2, y2));

    [Fact]
    public Task Tap_a_bus_change_the_tap_and_connect_a_block() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        var editor = window.Editor;
        var canvas = window.Named<SchematicCanvas>("Canvas");
        var main = editor.Sheet!;

        // A block with a bus at each side.
        window.Commands.Execute(Commands.AppCommands.AddSheet);
        var inner = editor.Sheet!;
        editor.RenameSheet(inner.Id, "Register");
        editor.Apply(new AddObjects(inner.Id,
        [
            new Port(ObjectId.NewId(), new GridPoint(64, 64), "in[3:0]", PortDirection.Input), Wire(64, 64, 128, 64),
            new Port(ObjectId.NewId(), new GridPoint(320, 64), "out[3:0]", PortDirection.Output), Wire(256, 64, 320, 64),
        ]));
        editor.ShowSheet(main.Id);
        var block = new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(inner.Id), "X1", new GridPoint(320, 64));
        var bus = Wire(64, 64, 320, 64);
        var single = Wire(144, 80, 144, 256);
        editor.Apply(new AddObjects(main.Id, [block, bus, Label("D[3:0]", 64, 64), single, Wire(480, 64, 640, 64), Label("Q[3:0]", 640, 64), Wire(224, 80, 224, 256)]));
        window.Settle();
        Assert.Equal(["in[3:0]", "out[3:0]"], editor.Catalog.FindSymbol(block.Definition.ToString())!.Pins.Select(p => p.Name));

        canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.U, RawInputModifiers.None);
        window.Settle();
        foreach (var x in new[] { 128, 208 })
        {
            var at = canvas.TranslatePoint(canvas.View.ToScreen(new GridPoint(x, 64)), window)!.Value;
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
        }

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.Settle();
        Assert.Equal(["3", "2"], editor.Sheet!.Taps.OrderBy(t => t.BusEnd.X).Select(t => t.Nets));
        Assert.DoesNotContain(editor.Checks!.Diagnostics, d => d.Code.StartsWith("connectivity.", StringComparison.Ordinal));

        // The bus is shown as one, with the wires at its taps.
        editor.Selection = new HashSet<ObjectId> { bus.Id };
        window.Settle();
        Assert.Equal("D[3:0]", editor.NetName);
        Assert.Contains(single.Id, editor.HighlightedNet);
        editor.Selection = new HashSet<ObjectId> { single.Id };
        window.Settle();
        Assert.Equal("D[3]", editor.NetName);
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "bus-editor");

        // The Inspector changes what a tap takes, and refuses what is no net.
        var tap = editor.Sheet!.Taps.MinBy(t => t.BusEnd.X)!;
        editor.Selection = new HashSet<ObjectId> { tap.Id };
        var inspector = new InspectorViewModel(editor);
        Assert.True(inspector.HasTap);
        inspector.TapNets = "1";
        inspector.CommitTapNets();
        Assert.Equal("1", editor.Sheet!.Get<BusTap>(tap.Id).Nets);
        Assert.Equal("D[1]", editor.Checks!.NetOf(single.Id)!.Name);
        inspector.TapNets = "x";
        inspector.CommitTapNets();
        Assert.Equal("1", inspector.TapNets);
        window.Close();
    });
}
