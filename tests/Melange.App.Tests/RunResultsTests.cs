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
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

public sealed class RunResultsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static MainWindow Window()
    {
        var window = new MainWindow { Width = 1400, Height = 800 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend { WithCurrent = true }, FakeBackend.Installation));
        window.Show();
        return window;
    }

    private static async Task RunAsync(MainWindow window)
    {
        await window.Run.RunCommand.ExecuteAsync(null);
        await (window.RunResults.SelectedPlot?.Loaded ?? Task.CompletedTask);
        window.Settle();
    }

    private static string[] Legend(MainWindow window) => [.. window.RunResults.SelectedPlot!.Legend.Select(v => v.Name)];

    [Fact]
    public Task Run_add_a_trace_rerun_and_the_trace_is_still_there() => Headless.RunAsync(async () =>
    {
        var window = Window();
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        Assert.False(window.Workbench.IsVisible(WorkbenchIds.SimulationResults));

        await RunAsync(window);

        Assert.True(window.Workbench.IsVisible(WorkbenchIds.SimulationResults));
        Assert.Equal(["V(out)"], Legend(window));
        Assert.False(window.RunResults.IsStale);

        window.RunResults.SelectedPlot!.Find("I(R1)")!.IsPlotted = true;
        await window.RunResults.SelectedPlot.Loaded;
        window.Settle();
        Assert.Equal(["V(out)", "I(R1)"], window.Editor.Session.PlotLayoutOf("Transient")!.Vectors);

        // Changing the circuit marks the results out of date.
        var part = window.Editor.Sheet!.Get<ComponentInstance>(r1.Id);
        window.Editor.Apply(new SetProperty(window.Editor.Sheet.Id, part.Id, "value", "2k"));
        window.Settle();
        Assert.True(window.RunResults.IsStale);

        var first = window.RunResults.Current;
        await RunAsync(window);

        Assert.NotSame(first, window.RunResults.Current);
        Assert.Equal(["V(out)", "I(R1)"], Legend(window));
        Assert.False(window.RunResults.IsStale);
        var plot = window.GetVisualDescendants().OfType<RunResultsView>().Single().GetVisualDescendants().OfType<WaveformPlot>().Single();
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
        window.RunResults.SelectedPlot!.Find("V(out)")!.IsPlotted = false;
        window.RunResults.SelectedPlot.Find("I(R1)")!.IsPlotted = true;
        await window.RunResults.SelectedPlot.Loaded;
        window.Editor.Session.Save();
        window.Close();

        var reopened = Window();
        Assert.Null(await reopened.OpenProjectAsync(session.Path!));
        Assert.Null(reopened.RunResults.Current);
        Assert.Equal(["I(R1)"], reopened.Editor.Session.PlotLayoutOf("Transient")!.Vectors);

        await RunAsync(reopened);
        Assert.Equal(["I(R1)"], Legend(reopened));
        reopened.Close();
    });
}
