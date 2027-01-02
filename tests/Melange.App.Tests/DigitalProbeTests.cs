using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Controls.Schematic;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

/// <summary>What the probe shows over digital nets, buses and logic parts.</summary>
public sealed class DigitalProbeTests
{
    private static Wire Wire(int x1, int x2) => new(ObjectId.NewId(), new GridPoint(x1, 0), new GridPoint(x2, 0));

    private static ComponentInstance Part(string kind, string designator, int x, int y = 0) =>
        new(ObjectId.NewId(), ComponentRef.Parse($"melange-basic:{kind}"), designator, new GridPoint(x, y));

    private static async Task<MainWindow> OpenAsync(string sample)
    {
        var window = new MainWindow { Width = 1440, Height = 900 };
        window.Show();
        Assert.Null(await window.OpenProjectAsync(Path.Combine(Fixtures.Root(), "samples", sample, sample + ".mproj")));
        window.Settle();
        return window;
    }

    private static ProbeTarget PointAt(MainWindow window, int x, int y)
    {
        var canvas = window.Named<SchematicCanvas>("Canvas");
        window.MouseMove(canvas.TranslatePoint(canvas.View.ToScreen(new GridPoint(x, y)), window)!.Value);
        return canvas.ProbeTarget;
    }

    [Fact]
    public Task The_pointer_tells_digital_nets_from_voltages_and_shows_no_current_of_a_logic_part() => Headless.RunAsync(async () =>
    {
        var window = await OpenAsync("gate-driver");
        window.Named<SchematicCanvas>("Canvas").Focus();
        window.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.None);

        // From the flip-flop to the inverter; the timer's output, which has a resistor; the inverter; that resistor.
        Assert.Equal(ProbeTarget.Digital, PointAt(window, 160, 80));
        Assert.Equal(ProbeTarget.Voltage, PointAt(window, 160, 300));
        Assert.Equal(ProbeTarget.Nothing, PointAt(window, 240, 80));
        Assert.Equal(ProbeTarget.Current, PointAt(window, -32, 352));

        // Before any run, a click on a logic part says that it has no current, not to run first.
        var inverter = window.Editor.Sheet!.Components.Single(c => c.Designator == "A3");
        Assert.Equal("A3 is digital and has no current to plot. Probe the nets at its pins.", window.Results.Probe(inverter.Id));
        window.Close();
    });

    [Fact]
    public Task A_bus_is_digital_and_a_block_with_a_voltage_at_a_pin_has_a_current() => Headless.RunAsync(async () =>
    {
        var window = await OpenAsync("decade-counter");
        var (editor, sheet) = (window.Editor, window.Editor.Sheet!);
        var bus = sheet.Wires.First(w => editor.Checks!.Connectivity.BusOf(w.Id) is not null);

        Assert.Equal(ProbeTarget.Digital, editor.Signals.ProbeTargetOf(bus.Id));
        Assert.Null(editor.Signals.ProbeTargetOf(sheet.Components.Single(c => c.Designator == "X1").Id));
        window.Close();
    });

    [Fact]
    public Task A_net_of_a_bus_is_digital_next_to_resistors_as_long_as_it_has_logic() => Headless.RunAsync(async () =>
    {
        // The bits of the counter go to the resistors of the converter, so to the simulator they are voltages.
        var window = await OpenAsync("decade-counter");
        var (editor, top) = (window.Editor, window.Editor.Sheet!);
        window.Named<SchematicCanvas>("Canvas").Focus();
        window.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.None);
        Assert.Equal(ProbeTarget.Digital, PointAt(window, 272, 80));
        Assert.Equal(ProbeTarget.Digital, PointAt(window, 304, 64));
        Assert.Equal(ProbeTarget.Voltage, PointAt(window, 640, 0));
        Assert.All(top.Taps, t => Assert.Equal(ProbeTarget.Digital, editor.Signals.ProbeTargetOf(t.Id)));

        // The same nets inside both blocks; the steps of the ladder are voltages.
        foreach (var name in new[] { "X1", "X2" })
        {
            editor.ShowSheet(top.Id);
            Assert.True(editor.OpenBlock(top.Components.Single(c => c.Designator == name).Id));
            Assert.All(editor.Sheet!.Taps, t => Assert.Equal(ProbeTarget.Digital, editor.Signals.ProbeTargetOf(t.Id)));
        }

        Assert.Null(editor.Signals.ProbeTargetOf(editor.Sheet!.Wires.Single(w => w.B == new GridPoint(576, 0)).Id));

        // Without the counter and the gate, only the resistors are left on the bus.
        editor.ShowSheet(top.Id);
        editor.Apply(new RemoveObjects(top.Id, [.. top.Components.Where(c => c.Designator is "X1" or "A1").Select(c => c.Id)]));
        window.Settle();
        Assert.All(top.Taps, t => Assert.Null(editor.Signals.ProbeTargetOf(t.Id)));
        window.Close();
    });

    [Fact]
    public Task A_block_is_digital_when_all_of_its_nets_are() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        var editor = window.Editor;
        var main = editor.Sheet!;
        window.Commands.Execute(Commands.AppCommands.AddSheet);
        var inner = editor.Sheet!;
        var input = new Port(ObjectId.NewId(), new GridPoint(-64, 0), "in", PortDirection.Input);
        var inside = Part("inverter", "A1", 0);
        editor.Apply(new AddObjects(inner.Id, [input, Wire(-64, 0), inside, Wire(80, 160), new Port(ObjectId.NewId(), new GridPoint(160, 0), "out", PortDirection.Output)]));

        // Not used anywhere yet, so its nets are not known; the part is digital all the same.
        Assert.Equal(ProbeTarget.Nothing, editor.Signals.ProbeTargetOf(inside.Id));

        editor.ShowSheet(main.Id);
        var block = new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(inner.Id), "X1", new GridPoint(160, 0));
        var output = Wire(320, 400);
        editor.Apply(new AddObjects(main.Id, [Part("inverter", "A1", 0), Wire(80, 160), block, output, Part("inverter", "A2", 400)]));
        window.Settle();
        Assert.Equal(ProbeTarget.Digital, editor.Signals.ProbeTargetOf(output.Id));
        Assert.Equal(ProbeTarget.Nothing, editor.Signals.ProbeTargetOf(block.Id));
        Assert.True(editor.OpenBlock(block.Id));
        Assert.Equal(ProbeTarget.Digital, editor.Signals.ProbeTargetOf(input.Id));

        // With a resistor at the output, that net is a voltage and the block has a current there.
        editor.ShowSheet(main.Id);
        editor.Apply(new AddObjects(main.Id, [Part("resistor", "R1", 352)]));
        window.Settle();
        Assert.Null(editor.Signals.ProbeTargetOf(output.Id));
        Assert.Null(editor.Signals.ProbeTargetOf(block.Id));
        window.Close();
    });
}
