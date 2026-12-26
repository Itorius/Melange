using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Controls.Plotting;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Core.Geometry;
using Melange.Schematic;

namespace Melange.App.Tests;

/// <summary>Cross-probing (M4, #113): click the schematic to plot, point at a trace to find it on the schematic.</summary>
public sealed class RunProbeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static MainWindow Window(string current = "I(R1)")
    {
        var window = new MainWindow { Width = 1400, Height = 800 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend { WithCurrent = true, CurrentName = current }, FakeBackend.Installation));
        window.Show();
        return window;
    }

    private static async Task LoadedAsync(MainWindow window)
    {
        await (window.RunResults.SelectedPlot?.Loaded ?? Task.CompletedTask);
        window.Settle();
    }

    private static string[] Legend(MainWindow window) => [.. window.RunResults.SelectedPlot!.Legend.Select(v => v.DisplayName)];

    private static SchematicCanvas Canvas(MainWindow window) => window.GetVisualDescendants().OfType<SchematicCanvas>().Single();

    /// <summary>Clicks the canvas at a sheet point, as the user would.</summary>
    private static void Click(MainWindow window, GridPoint at, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var canvas = Canvas(window);
        var point = canvas.TranslatePoint(canvas.View.ToScreen(at), window)!.Value;
        window.MouseMove(point, modifiers);
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
        window.Settle();
    }

    [Fact]
    public Task Probing_a_net_and_a_part_plots_their_traces_and_hovering_a_trace_lights_its_net() => Headless.RunAsync(async () =>
    {
        var window = Window();
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        window.Settle();
        var sheet = window.Editor.Sheet!;
        var outWire = sheet.Objects.Values.OfType<Wire>().Single(w => w.A == new GridPoint(100, 64));
        var outLabel = sheet.Objects.Values.OfType<NetLabel>().Single();
        var inWire = sheet.Objects.Values.OfType<Wire>().Single(w => w.A == new GridPoint(0, 0));

        // Before a run there is nothing to plot from.
        Click(window, new GridPoint(150, 64), RawInputModifiers.Alt);
        Assert.Equal("Run Transient first (F5), then probe.", window.Editor.Error);

        await window.Run.RunCommand.ExecuteAsync(null);
        await LoadedAsync(window);
        window.RunResults.SelectedPlot!.Find("V(out)")!.IsPlotted = false;
        await LoadedAsync(window);
        Assert.Empty(Legend(window));
        window.Workbench.Hide(WorkbenchIds.SimulationResults);
        window.Settle();

        // Alt+click a wire of the out net in the select tool: its voltage is plotted, and the results come up.
        Click(window, new GridPoint(150, 64), RawInputModifiers.Alt);
        await LoadedAsync(window);
        Assert.Equal(["V(out)"], Legend(window));
        Assert.Null(window.Editor.Error);
        Assert.True(window.Workbench.IsVisible(WorkbenchIds.SimulationResults));
        Assert.Empty(window.Editor.Selection);

        // The probe tool (B): a click on R1 plots its current.
        Canvas(window).Focus();
        window.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.None);
        Assert.IsType<ProbeTool>(Canvas(window).ActiveTool);
        Click(window, r1.Position + new GridPoint(0, 32));
        await LoadedAsync(window);
        Assert.Equal(["V(out)", "I(R1)"], Legend(window));

        // A net the results have no voltage for, and ground, say why in the status line.
        window.Editor.Probe(inWire.Id);
        Assert.StartsWith("These results have no voltage for", window.Editor.Error);
        window.Editor.Probe(sheet.Objects.Values.OfType<ComponentInstance>().First(c => c.Designator == "G1").Id);
        Assert.Equal("That is ground: 0 V by definition.", window.Editor.Error);

        // Pointing at the V(out) trace lights the out net on the schematic; at I(R1), the resistor.
        var plot = window.RunResults.SelectedPlot!;
        var waveform = window.GetVisualDescendants().OfType<RunResultsView>().Single().GetVisualDescendants().OfType<WaveformPlot>().Single();
        var area = waveform.PlotArea;
        var onTrace = new Point(new AxisMapping(waveform.XRange, area.Left, area.Right).ToPixel(1e-3), new AxisMapping(waveform.YRange, area.Bottom, area.Top).ToPixel(0.5));
        window.MouseMove(waveform.TranslatePoint(onTrace, window)!.Value);
        Assert.Equal("V(out)", waveform.HoveredTrace?.Name);
        Assert.Equal("V(out)", plot.HoveredVector);
        Assert.Equal(new HashSet<Melange.Core.ObjectId> { outWire.Id, outLabel.Id }, window.Editor.Highlight.ToHashSet());
        Assert.Equal(window.Editor.Highlight, Canvas(window).Highlight);
        window.Settle();
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "probe-hover-net");
        }

        plot.HoveredVector = "I(R1)";
        Assert.Equal([r1.Id], window.Editor.Highlight);
        plot.HoveredVector = null;
        Assert.Empty(window.Editor.Highlight);
        window.Close();
    });

    [Fact]
    public Task Traces_are_named_after_the_users_parts() => Headless.RunAsync(async () =>
    {
        // A resistor called "load" is Rload in the netlist, so the simulator reports I(Rload).
        var window = Window(current: "I(Rload)");
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        window.Editor.Apply(new Melange.Schematic.Editing.SetDesignator(window.Editor.Sheet!.Id, r1.Id, "load"));
        await window.Run.RunCommand.ExecuteAsync(null);
        await LoadedAsync(window);
        Assert.Equal("Rload", window.RunResults.Current!.SourceMap.Elements.Values.Single(e => e.Component == r1.Id).Element);

        window.Editor.Probe(r1.Id);
        await LoadedAsync(window);
        Assert.Equal(["V(out)", "I(load)"], Legend(window));
        Assert.Equal(["V(out)", "I(Rload)"], window.Editor.Session.PlotLayoutOf("Transient")!.Vectors);
        var plot = window.GetVisualDescendants().OfType<RunResultsView>().Single().GetVisualDescendants().OfType<WaveformPlot>().Single();
        Assert.Contains(plot.Traces!, t => t.Label == "I(load)");

        window.RunResults.SelectedPlot!.Filter = "load";
        Assert.Equal(["I(Rload)"], window.RunResults.SelectedPlot.Vectors.Select(v => v.Name));
        window.Close();
    });

    [Fact]
    public Task Draw_run_and_probe_in_one_window() => Headless.RunAsync(async () =>
    {
        // M4 is done when an RC filter is drawn, run and probed in one window. The parts come from the RC sample;
        // the wire from R1 to C1 is drawn with the wire tool, the run starts with F5 and the probe is an Alt+click.
        var window = Window();
        Assert.True(await window.NewProjectAsync());
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        window.Settle();
        var (rc, _) = RcProject.Create(Path.Combine(_folder, "source"));
        // The sample sits off the 16 grid the tools snap to (x = 100, 200); move it onto the grid, without the out wire.
        static GridPoint OnGrid(GridPoint p) => new(p.X / 16 * 16, p.Y);
        var parts = rc.Schematic.Sheets[0].Objects.Values.Where(o => o is not Wire w || w.A != new GridPoint(100, 64)).Select(o => o switch
        {
            ComponentInstance c => c with { Position = OnGrid(c.Position) },
            Wire w => w with { A = OnGrid(w.A), B = OnGrid(w.B) },
            NetLabel l => l with { Anchor = OnGrid(l.Anchor) },
            _ => o,
        }).ToList();
        window.Editor.Apply(new Melange.Schematic.Editing.AddObjects(window.Editor.Sheet!.Id, [.. parts]));
        window.Editor.Session.Execute(new AddProfile(rc.Project.Profiles[0]));
        window.Editor.Session.Save(Path.Combine(_folder, "drawn", "drawn.mproj"));
        window.Settle();

        Canvas(window).Focus();
        window.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.None);
        Assert.IsType<WireTool>(Canvas(window).ActiveTool);
        Click(window, new GridPoint(96, 64));
        Assert.True(((WireTool)Canvas(window).ActiveTool).IsDrawing, window.Editor.Error ?? "not drawing");
        Click(window, new GridPoint(192, 64));
        Assert.False(((WireTool)Canvas(window).ActiveTool).IsDrawing);
        var drawn = Assert.Single(window.Editor.Sheet!.Objects.Values.OfType<Wire>(), w => w.Segment.Contains(new GridPoint(144, 64)));
        Assert.Equal("out", window.Editor.Checks!.NetOf(drawn.Id)!.Name);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.Settle();

        window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
        await window.Run.LastRun!;
        await LoadedAsync(window);
        Assert.Equal(["V(out)"], Legend(window));
        window.RunResults.SelectedPlot!.Find("V(out)")!.IsPlotted = false;
        await LoadedAsync(window);

        Click(window, new GridPoint(144, 64), RawInputModifiers.Alt);
        await LoadedAsync(window);
        Assert.Equal(["V(out)"], Legend(window));
        Assert.Null(window.Editor.Error);
        window.Close();
    });
}
