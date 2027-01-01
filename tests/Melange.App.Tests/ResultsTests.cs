using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Controls.Plotting;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

public sealed class ResultsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static MainWindow Window(IReadOnlyList<MeasuredValue>? measurements = null) => Window(new FakeBackend { WithCurrent = true, Measurements = measurements ?? [] });

    private static MainWindow Window(FakeBackend backend)
    {
        var window = new MainWindow { Width = 1400, Height = 800 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.Show();
        return window;
    }

    private static async Task RunAsync(MainWindow window)
    {
        await window.Run.RunCommand.ExecuteAsync(null);
        await (window.Results.SelectedPlot?.Loaded ?? Task.CompletedTask);
        window.Settle();
    }

    private static string[] Legend(MainWindow window) => [.. window.Results.SelectedPlot!.Legend.Select(v => v.Name)];

    [Fact]
    public Task Run_add_a_trace_rerun_and_the_trace_is_still_there() => Headless.RunAsync(async () =>
    {
        var window = Window();
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        Assert.False(window.Workbench.IsVisible(WorkbenchIds.Results));

        await RunAsync(window);

        Assert.True(window.Workbench.IsVisible(WorkbenchIds.Results));
        Assert.Equal(["V(out)"], Legend(window));
        Assert.False(window.Results.IsStale);

        window.Results.SelectedPlot!.Find("I(R1)")!.IsPlotted = true;
        await window.Results.SelectedPlot.Loaded;
        window.Settle();
        Assert.Equal(["V(out)", "I(R1)"], window.Editor.Session.PlotLayoutOf("Transient")!.Vectors);

        // Changing the circuit marks the results out of date.
        var part = window.Editor.Sheet!.Get<ComponentInstance>(r1.Id);
        window.Editor.Apply(new SetProperty(window.Editor.Sheet.Id, part.Id, "value", "2k"));
        window.Settle();
        Assert.True(window.Results.IsStale);

        var first = window.Results.Current;
        await RunAsync(window);

        Assert.NotSame(first, window.Results.Current);
        Assert.Equal(["V(out)", "I(R1)"], Legend(window));
        Assert.False(window.Results.IsStale);
        var plot = window.GetVisualDescendants().OfType<ResultsView>().Single().GetVisualDescendants().OfType<WaveformPlot>().Single();
        Assert.Equal(2, plot.Traces!.Count);

        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "results-beside-schematic");
        }

        window.Close();
    });

    [Fact]
    public Task The_traces_are_saved_with_the_project() => Headless.RunAsync(async () =>
    {
        var window = Window();
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        window.Results.SelectedPlot!.Find("V(out)")!.IsPlotted = false;
        window.Results.SelectedPlot.Find("I(R1)")!.IsPlotted = true;
        await window.Results.SelectedPlot.Loaded;
        window.Editor.Session.Save();
        window.Close();

        var reopened = Window();
        Assert.Null(await reopened.OpenProjectAsync(session.Path!));
        Assert.Null(reopened.Results.Current);
        Assert.Equal(["I(R1)"], reopened.Editor.Session.PlotLayoutOf("Transient")!.Vectors);

        await RunAsync(reopened);
        Assert.Equal(["I(R1)"], Legend(reopened));
        reopened.Close();
    });

    [Fact]
    public Task Measurements_are_listed_beside_the_plot() => Headless.RunAsync(async () =>
    {
        var window = Window([new MeasuredValue("rise", null, 2.197e-3), new MeasuredValue("t50", null, 0.5, At: 7.03e-4), new MeasuredValue("never", null, null)]);
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        Assert.False(window.Results.HasMeasurements);

        await RunAsync(window);

        Assert.True(window.Results.HasMeasurements);
        var panel = window.GetVisualDescendants().OfType<Avalonia.Controls.Border>().Single(b => b.Name == "MeasurementPanel");
        Assert.True(panel.IsEffectivelyVisible);
        Assert.Equal(
            [new MeasurementRow("rise", "", "2.197m", "", false), new MeasurementRow("t50", "", "500m", "at 703µs", false), new MeasurementRow("never", "", "Failed", "", true)],
            window.Results.Measurements);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "measurements-beside-plot");
        }

        window.Close();
    });

    [Fact]
    public void Stepped_measurements_are_labelled_with_their_step_values_and_AC_values_in_dB()
    {
        var steps = new[] { 500.0, 1000 }.Select((r, i) => new StepRange(i, i * 2, 2, new Dictionary<string, double> { ["Rv"] = r })).ToList();
        var frequency = new ResultVector("frequency", VectorKind.Frequency, new FakeBackend.Storage([1, 10, 1, 10]));
        var plot = new Plot("AC Analysis", AnalysisKind.Ac, frequency, [], steps, true, true);

        var rows = MeasurementRow.From(
        [
            new MeasuredValue("gain", 1, -6.99, 1000, -63.43),
            new MeasuredValue("corner", 0, -3.01, 318.3, -45),
            new MeasuredValue("gain", 0, -0.04, 1000, -5.71),
        ], plot);

        Assert.Equal(
        [
            new MeasurementRow("gain", "Rv=500", "-0.04 dB, -5.7°", "at 1kHz", false),
            new MeasurementRow("gain", "Rv=1k", "-6.99 dB, -63.4°", "at 1kHz", false),
            new MeasurementRow("corner", "Rv=500", "-3.01 dB, -45°", "at 318.3Hz", false),
        ], rows);
    }

    [Fact]
    public Task An_expression_typed_in_the_box_survives_a_rerun_and_a_reopen() => Headless.RunAsync(async () =>
    {
        var window = Window();
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);

        var view = window.GetVisualDescendants().OfType<ResultsView>().Single();
        var box = view.GetVisualDescendants().OfType<ExpressionBox>().Single();
        box.FocusText();
        window.KeyTextInput("V(out)*I(R1)");
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.None);
        await window.Results.SelectedPlot!.Loaded;
        window.Settle();
        Assert.Equal(["V(out)", "V(out)*I(R1)"], Legend(window));

        // Its row has buttons to edit and remove it while the pointer is on it.
        var row = view.GetVisualDescendants().OfType<VectorItem>().First(i => i.DataContext is VectorItemViewModel { IsExpression: true });
        var remove = row.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Single(b => b.Name == "RemoveExpression");
        Assert.False(remove.IsEffectivelyVisible);
        window.MouseMove(row.TranslatePoint(new Avalonia.Point(20, 10), window)!.Value, Avalonia.Input.RawInputModifiers.None);
        window.Settle();
        Assert.True(remove.IsEffectivelyVisible);

        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "expressions");
        }

        // Its hover lights what it is made of: the net's objects and the part.
        window.Results.SelectedPlot.HoveredVector = "V(out)*I(R1)";
        var part = window.Editor.Sheet!.Components.Single(c => c.Designator == "R1");
        Assert.Contains(part.Id, window.Editor.TraceHighlight!);
        Assert.True(window.Editor.TraceHighlight!.Count > 1);
        window.Results.SelectedPlot.HoveredVector = null;

        await RunAsync(window);
        Assert.Equal(["V(out)", "V(out)*I(R1)"], Legend(window));

        // Kept when it is not plotted, too.
        window.Results.SelectedPlot!.Find("V(out)*I(R1)")!.IsPlotted = false;
        await window.Results.SelectedPlot.Loaded;
        window.Editor.Session.Save();
        var (reopened, _) = DocumentSession.Open(session.Path!);
        var layout = reopened!.PlotLayoutOf("Transient")!;
        Assert.Equal(["V(out)"], layout.Vectors);
        Assert.Equal(["V(out)*I(R1)"], layout.Expressions);

        window.Close();
    });

    /// <summary>An RC circuit whose net "n001" the simulator kept as a digital signal.</summary>
    private static Plot WithDigital(bool inputIsDigital, bool hasStates = true)
    {
        var wave = new LogicWave.Builder();
        wave.Add(0, LogicState.Low);
        wave.Add(0.4e-3, LogicState.High);
        wave.Add(1.5e-3, LogicState.Unknown);
        ResultVector Voltage(string name, params double[] values) => new(name, VectorKind.Voltage, new FakeBackend.Storage(values));
        return new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage([0, 1e-3, 2e-3])),
            [Voltage("V(out)", 0, 0.5, 0.75), .. inputIsDigital ? (ResultVector[])[] : [Voltage("V(n001)", 0, 5, 5)]], [new StepRange(0, 0, 3, new Dictionary<string, double>())], false)
        {
            Digital = inputIsDigital ? [new DigitalSignal("n001", 5, [hasStates ? wave.Build() : LogicWave.Empty])] : [],
        };
    }

    [Fact]
    public Task A_digital_net_is_probed_and_the_layout_finds_it_as_either_signal() => Headless.RunAsync(async () =>
    {
        var isDigital = true;
        var backend = new FakeBackend { Results = _ => WithDigital(isDigital) };
        var window = Window(backend);
        Assert.Null(await window.OpenProjectAsync(RcProject.Create(_folder).Session.Path!));
        await RunAsync(window);
        var input = window.Editor.Sheet!.Objects.Values.OfType<Wire>().Single(w => w.A == new Core.Geometry.GridPoint(0, 0));

        Assert.Null(window.Results.Probe(input.Id));
        await window.Results.SelectedPlot!.Loaded;
        window.Settle();

        var name = Assert.Single(Legend(window), n => n.StartsWith("D(", StringComparison.Ordinal));
        Assert.Contains(name, window.Editor.Session.PlotLayoutOf("Transient")!.Vectors);

        // The next run has the net as a voltage, as LTspice would.
        isDigital = false;
        await RunAsync(window);
        Assert.Contains("V" + name[1..], Legend(window));

        isDigital = true;
        await RunAsync(window);
        Assert.Contains(name, Legend(window));
    });
}
