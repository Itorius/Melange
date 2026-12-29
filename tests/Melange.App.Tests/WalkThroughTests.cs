using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Melange.Analysis;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Controls.Plotting;
using Melange.Controls.Schematic;
using Melange.Core.Geometry;
using Melange.IO;
using Melange.Schematic;

namespace Melange.App.Tests;

/// <summary>
/// The way from an empty project to named results, with the mouse and the keyboard only: draw an RC filter from the
/// strip, shape its source, measure a picked signal, run, probe onto two axes, name an expression, and find it all
/// again after reopening.
/// </summary>
public sealed class WalkThroughTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public Task From_an_empty_project_to_named_results() => Headless.RunAsync(async () =>
    {
        var file = Path.Combine(_folder, "rc.mproj");
        var window = Window();
        Assert.True(await window.NewProjectAsync());
        Click(window, window.Named<Button>("RailProject"));
        window.Workbench.Show(Workbench.WorkbenchIds.Project);
        window.Workbench.Show(Workbench.WorkbenchIds.SchematicDocument);
        window.Settle();

        // The filter.
        Place(window, "PartV", new GridPoint(96, 96));
        Place(window, "PartR", new GridPoint(208, 96));
        Place(window, "PartC", new GridPoint(320, 160));
        Place(window, "ToolGround", new(96, 160), new(320, 224));
        Wire(window, new(96, 96), new(208, 96));
        Wire(window, new(208, 160), new(320, 160));
        Click(window, window.Named<Button>("ToolLabel"));
        ClickSheet(window, new(272, 160));
        Type(window, "out");
        Escape(window);
        Assert.Null(window.Editor.Error);
        Assert.Equal(["C1", "R1", "V1"], Parts(window).Select(p => p.Designator).Where(d => d[0] is 'V' or 'R' or 'C').Order());
        Assert.Equal("out", window.Editor.Sheet!.Objects.Values.OfType<NetLabel>().Single().Name);

        // Its values.
        Click(window, window.Named<Button>("ToolSelect"));
        SetValue(window, new(208, 128), "1k");
        SetValue(window, new(320, 192), "1u");
        Assert.Empty(window.Problems.Items);

        // Its source.
        ClickSheet(window, new(96, 128));
        Assert.Equal("V1", window.Inspector.Component?.Designator);
        Click(window, window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("waveform") && b.IsEffectivelyVisible));
        window.Named<ComboBox>("KindBox").SelectedIndex = 1;
        window.Settle();
        Screenshots.Save(window.CaptureRenderedFrame()!, "walk-1-waveform");
        Click(window, window.Named<Button>("ApplyWaveform"));
        Assert.Equal("PULSE(0 1 0 1u 1u 0.5m 1m)", Parts(window).Single(p => p.Designator == "V1").Properties["value"]);

        // What to run, and a measurement of a picked wire.
        window.Workbench.Show(Workbench.WorkbenchIds.Simulation);
        window.Settle();
        if (window.Editor.Session.ActiveProfile is null)
        {
            window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        }

        window.Simulation.AddMeasurementCommand.Execute(null);
        window.Named<TabControl>("Tabs").SelectedItem = window.Named<TabItem>("MeasureTab");
        window.Settle();
        var field = window.GetVisualDescendants().OfType<FieldView>().Single(f => f.IsEffectivelyVisible && f.DataContext is FieldViewModel { Key: "vector" });
        Click(window, field.Named<Control>("PickButton"));
        ClickSheet(window, new(240, 160));
        Assert.Equal("V(out)", ((RangeMeasurement)window.Editor.Session.ActiveProfile!.Measurements.Single()).Vector);
        Screenshots.Save(window.CaptureRenderedFrame()!, "walk-2-measure");

        window.Editor.Session.Save(file);
        await RunAsync(window);
        await RunAsync(window);
        Assert.Contains("PULSE(0 1 0 1u 1u 500u 1m)", Netlist(), StringComparison.Ordinal);

        // A voltage and a current, each on its axis.
        var plot = window.Results.SelectedPlot!;
        foreach (var plotted in plot.Vectors.Where(v => v.IsPlotted).ToList())
        {
            plotted.IsPlotted = false;
        }

        await plot.Loaded;
        Click(window, window.Named<Button>("ToolProbe"));
        ClickSheet(window, new(240, 160));
        ClickSheet(window, new(208, 128));
        Escape(window);
        await plot.Loaded;
        window.Settle();
        Assert.Equal([("V(out)", PlotAxis.Left), ("I(R1)", PlotAxis.Right)], plot.Traces.Select(t => (t.Label, t.Axis)));

        // A formula with a name.
        var box = window.GetVisualDescendants().OfType<ExpressionBox>().Single(b => b.IsEffectivelyVisible).GetVisualDescendants().OfType<TextBox>().First(b => b.IsEffectivelyVisible);
        box.Focus();
        window.KeyTextInput("power = V(out)*I(R1)");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await plot.Loaded;
        window.Settle();
        Assert.Equal(["V(out)", "I(R1)", "power"], plot.Legend.Select(v => v.DisplayName));
        Screenshots.Save(window.CaptureRenderedFrame()!, "walk-3-results");
        window.Editor.Session.Save(file);
        window.Close();

        // Another day.
        window = Window();
        Assert.Null(await window.OpenProjectAsync(file));
        window.Settle();
        Assert.Equal([new NamedExpression("power", "V(out)*I(R1)")], window.Editor.Session.Project.Expressions);
        var runs = window.Project.Groups.Single(g => g.Kind == ProjectNodeKind.Simulations).Children.Single().Children;
        Assert.Equal(2, runs.Count);
        window.Project.Open(runs[1]);
        for (var i = 0; i < 100 && window.Results.SelectedPlot is null; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        await window.Results.SelectedPlot!.Loaded;
        window.Settle();
        Assert.True(runs[1].IsCurrent);
        Assert.Equal(["V(out)", "I(R1)", "power"], window.Results.SelectedPlot!.Legend.Select(v => v.DisplayName));
        Screenshots.Save(window.CaptureRenderedFrame()!, "walk-4-reopened");
        window.Close();
    });

    private static MainWindow Window()
    {
        var window = new MainWindow { Width = 1440, Height = 900 };
        var backend = new FakeBackend { WithCurrent = true, ReadsResults = true };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([backend]), new StorageFileDialogs(window));
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.Show();
        return window;
    }

    private static async Task RunAsync(MainWindow window)
    {
        await window.Run.RunCommand.ExecuteAsync(null);
        window.Settle();
        Assert.True(window.Results.SelectedPlot is not null, string.Join('\n', window.Problems.Items.Select(p => p.ToString())) + window.Run.LastRunText);
        await window.Results.SelectedPlot!.Loaded;
        window.Settle();
    }

    private string Netlist() =>
        File.ReadAllText(Directory.EnumerateFiles(_folder, "netlist.net", SearchOption.AllDirectories).First());

    private static IEnumerable<ComponentInstance> Parts(MainWindow window) => window.Editor.Sheet!.Objects.Values.OfType<ComponentInstance>();

    private static void Place(MainWindow window, string button, params GridPoint[] at)
    {
        Click(window, window.Named<Button>(button));
        foreach (var point in at)
        {
            ClickSheet(window, point);
        }

        Escape(window);
    }

    private static void Wire(MainWindow window, GridPoint from, GridPoint to)
    {
        Click(window, window.Named<Button>("ToolWire"));
        ClickSheet(window, from);
        ClickSheet(window, to);
        Escape(window);
    }

    /// <summary>Selects a part and types its value: E goes to the Inspector's first field.</summary>
    private static void SetValue(MainWindow window, GridPoint part, string value)
    {
        ClickSheet(window, part);
        window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.None);
        window.Settle();
        window.KeyTextInput(value);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.Settle();
    }

    private static void Type(MainWindow window, string text)
    {
        var prompt = TopLevel.GetTopLevel(Assert.IsType<TextBox>(window.FocusManager!.GetFocusedElement()))!;
        prompt.KeyTextInput(text);
        prompt.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.Settle();
    }

    private static void Escape(MainWindow window)
    {
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.Settle();
    }

    private static void Click(MainWindow window, Control control) =>
        Click(window, control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value);

    private static void ClickSheet(MainWindow window, GridPoint at)
    {
        var canvas = window.Named<SchematicCanvas>("Canvas");
        Click(window, canvas.TranslatePoint(canvas.View.ToScreen(at), window)!.Value);
    }

    private static void Click(MainWindow window, Point at)
    {
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.Settle();
    }
}
