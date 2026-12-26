using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.Analysis;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Controls.Plotting;
using Melange.IO;
using Melange.Netlist;
using Melange.Results;

namespace Melange.App.Tests;

public sealed class LivePlotTests : IDisposable
{
    private const int Points = 1000;
    private const double Stop = 5e-3;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>The first points of a ringing step response, in runs of <see cref="Points"/>.</summary>
    private static Plot Ringing(int count, bool tolerance = false)
    {
        var t = Enumerable.Range(0, count).Select(i => i % Points * Stop / (Points - 1)).ToArray();
        double Out(int i) => 1 - (Math.Exp(-t[i] / 1e-3) * Math.Cos(2 * Math.PI * (2000 + (100 * (i / Points))) * t[i]));
        return new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage(t)),
            [
                new ResultVector("V(out)", VectorKind.Voltage, new FakeBackend.Storage([.. t.Select((_, i) => Out(i))])),
                new ResultVector("I(R1)", VectorKind.Current, new FakeBackend.Storage([.. t.Select((_, i) => (1 - Out(i)) * 1e-3)])),
            ],
            [.. Enumerable.Range(0, (count + Points - 1) / Points).Select(s => new StepRange(s, s * Points, Math.Min(Points, count - (s * Points)),
                tolerance ? new Dictionary<string, double> { [ToleranceRuns.RunParameter] = s } : new Dictionary<string, double>()))], isComplex: false);
    }

    private async Task<MainWindow> WindowAsync(FakeBackend backend, SimulationProfile? profile = null)
    {
        var window = new MainWindow { Width = 1400, Height = 800 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([backend]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.Show();
        Assert.Null(await window.OpenProjectAsync(RcProject.Create(_folder).Session.Path!));
        window.Editor.Session.UpsertProfile(profile ?? new SimulationProfile("Transient", new Tran(new Core.Units.Time(Stop))));
        return window;
    }

    /// <summary>Lets the UI work until <paramref name="done"/>.</summary>
    private static async Task UntilAsync(MainWindow window, Func<bool> done)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 500, "It did not happen within 10 seconds.");
            await Task.Delay(20);
            window.Settle();
        }
    }

    private static int Drawn(MainWindow window) =>
        window.GetVisualDescendants().OfType<RunResultsView>().SingleOrDefault()?.GetVisualDescendants().OfType<WaveformPlot>().Single().Traces?.Sum(t => t.Count) ?? 0;

    private static WaveformPlot PlotOf(MainWindow window) =>
        window.GetVisualDescendants().OfType<RunResultsView>().Single().GetVisualDescendants().OfType<WaveformPlot>().Single();

    [Fact]
    public Task The_plot_grows_during_the_run_and_keeps_what_was_picked() => Headless.RunAsync(async () =>
    {
        var backend = new FakeBackend { Live = [Ringing(200), Ringing(450), Ringing(700)], Results = _ => Ringing(Points) };
        var window = await WindowAsync(backend);
        var results = window.RunResults;
        var run = window.Run.RunCommand.ExecuteAsync(null);
        Assert.False(results.HasResults);

        backend.Release();
        await UntilAsync(window, () => Drawn(window) == 200);
        Assert.True(window.Workbench.IsVisible(WorkbenchIds.SimulationResults));
        Assert.True(results.IsLive);
        Assert.False(results.IsStale);
        Assert.Equal("Transient, running", results.Title);
        var plot = results.SelectedPlot!;
        Assert.Equal(["V(out)"], plot.Legend.Select(v => v.Name));

        // The axis already has its final length.
        Assert.Equal(new AxisRange(0, Stop), PlotOf(window).XRange);
        Assert.False(plot.CanShowSpectrum);
        Assert.Equal(199.0 / (Points - 1) * 100, window.Run.Percent, 6);

        // Another trace, an expression, cursors on the second trace, and something half typed.
        plot.Find("I(R1)")!.IsPlotted = true;
        plot.ExpressionText = "integ(V(out))";
        plot.SubmitExpressionCommand.Execute(null);
        plot.ExpressionText = "V(out)*";
        plot.Filter = "V";
        plot.ShowCursors = true;
        await UntilAsync(window, () => Drawn(window) == 600);
        PlotOf(window).CursorTrace = PlotOf(window).Traces![1];

        backend.Release();
        await UntilAsync(window, () => Drawn(window) == 3 * 450);
        Assert.Same(plot, results.SelectedPlot);
        Assert.Equal("V(out)*", plot.ExpressionText);
        Assert.Equal("I(R1)", PlotOf(window).EffectiveCursorTrace!.Name);
        var integral = plot.Find("integ(V(out))")!.Vector;
        Assert.Equal(450, integral.Length);
        Assert.InRange(integral[449], 0.8 * plot.Plot.Scale![449], 1.2 * plot.Plot.Scale[449]);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "live-plot");
        }

        backend.Release();
        await UntilAsync(window, () => Drawn(window) == 3 * 700);

        backend.Release();
        await run;
        await UntilAsync(window, () => Drawn(window) == 3 * Points);
        var final = results.SelectedPlot!;
        Assert.NotSame(plot, final);
        Assert.False(results.IsLive);
        Assert.False(results.IsUnfinished);
        Assert.False(results.IsStale);
        Assert.Equal(["V(out)", "I(R1)", "integ(V(out))"], final.Legend.Select(v => v.Name));
        Assert.Equal(("V(out)*", "V", true), (final.ExpressionText, final.Filter, final.ShowCursors));
        Assert.Equal("I(R1)", PlotOf(window).EffectiveCursorTrace!.Name);
        Assert.True(final.CanShowSpectrum);
        Assert.Null(final.ExpectedXRange);
        window.Close();
    });

    [Fact]
    public Task A_zoomed_view_stays_while_the_plot_grows() => Headless.RunAsync(async () =>
    {
        var backend = new FakeBackend { Live = [Ringing(400), Ringing(800)], Results = _ => Ringing(Points) };
        var window = await WindowAsync(backend);
        var run = window.Run.RunCommand.ExecuteAsync(null);
        backend.Release();
        await UntilAsync(window, () => Drawn(window) == 400);
        var middle = PlotOf(window).TranslatePoint(PlotOf(window).PlotArea.Center, window)!.Value;
        window.MouseWheel(middle, new Vector(0, 3));
        window.Settle();
        var zoomed = PlotOf(window).XRange;
        Assert.True(zoomed.Span < Stop * 0.7);

        backend.Release();
        await UntilAsync(window, () => Drawn(window) == 800);
        Assert.Equal(zoomed, PlotOf(window).XRange);
        backend.Release();
        await run;
        await UntilAsync(window, () => Drawn(window) == Points);
        Assert.Equal(zoomed, PlotOf(window).XRange);
        window.Close();
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_run_that_stops_keeps_what_it_had(bool cancelled) => Headless.RunAsync(async () =>
    {
        // Cancelled without a result file, or failed with one that has more than was plotted.
        var backend = new FakeBackend { Live = [Ringing(300)], Hang = cancelled, FailsWithResults = !cancelled, Results = _ => Ringing(350) };
        var window = await WindowAsync(backend);
        var run = window.Run.RunCommand.ExecuteAsync(null);
        backend.Release();
        await UntilAsync(window, () => Drawn(window) == 300);

        backend.Release();
        if (cancelled)
        {
            window.Run.CancelCommand.Execute(null);
        }

        await run;
        await UntilAsync(window, () => Drawn(window) == (cancelled ? 300 : 350));
        Assert.False(window.RunResults.IsLive);
        Assert.True(window.RunResults.IsUnfinished);
        Assert.False(window.RunResults.IsStale);
        Assert.StartsWith("Transient, ", window.RunResults.Title, StringComparison.Ordinal);
        Assert.True(window.RunResults.SelectedPlot!.CanShowSpectrum);
        Assert.True(window.Named<Avalonia.Controls.Border>("UnfinishedMarker").IsEffectivelyVisible);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "live-unfinished");
        }

        window.Close();
    });

    [Fact]
    public Task A_tolerance_run_gets_its_band_as_runs_come_in() => Headless.RunAsync(async () =>
    {
        var backend = new FakeBackend { Live = [Ringing(500, true), Ringing(2500, true), Ringing(5500, true)], Results = _ => Ringing(8000, true) };
        var window = await WindowAsync(backend, new SimulationProfile("Transient", new Tran(new Core.Units.Time(Stop))) { Tolerance = new ToleranceSettings(ToleranceMode.MonteCarlo) { Runs = 7 } });
        var run = window.Run.RunCommand.ExecuteAsync(null);
        backend.Release();
        await UntilAsync(window, () => Drawn(window) == 500);
        var plot = window.RunResults.SelectedPlot!;
        Assert.False(plot.IsToleranceRun);

        backend.Release();
        await UntilAsync(window, () => plot.Traces is [{ Band.Count: 3 }]);
        Assert.True(plot.IsToleranceRun);
        Assert.Equal((2 + (499.0 / 999)) / 8 * 100, window.Run.Percent, 6);
        plot.PickedRun = plot.Steps[1];

        backend.Release();
        await UntilAsync(window, () => plot.Traces is [{ Band.Count: 6 }, { Count: Points }]);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "live-tolerance");
        }

        backend.Release();
        await run;
        await UntilAsync(window, () => window.RunResults.SelectedPlot!.Traces is [{ Band.Count: 8 }, _]);
        Assert.Equal(1, window.RunResults.SelectedPlot!.PickedRun!.Step.Index);
        window.Close();
    });

    [Fact]
    public Task A_saved_spectrum_comes_back_when_the_run_ends() => Headless.RunAsync(async () =>
    {
        var backend = new FakeBackend { Live = [Ringing(400)], Results = _ => Ringing(Points) };
        var window = await WindowAsync(backend);
        window.Editor.Session.SetPlotLayout("Transient", new PlotLayout("Transient Analysis", ["V(out)"], true) { Spectrum = new SpectrumLayout("Hann", null, null, null) });
        var run = window.Run.RunCommand.ExecuteAsync(null);
        backend.Release();
        await UntilAsync(window, () => Drawn(window) == 400);
        window.RunResults.SelectedPlot!.Find("I(R1)")!.IsPlotted = true;
        Assert.False(window.RunResults.SelectedPlot.IsSpectrum);

        backend.Release();
        await run;
        await UntilAsync(window, () => window.RunResults.SelectedPlot!.IsSpectrum && !window.RunResults.IsLive);
        Assert.Equal(["V(out)", "I(R1)"], window.RunResults.SelectedPlot!.Legend.Select(v => v.Name));
        Assert.True(window.RunResults.SelectedPlot.XLogarithmic);
        window.Close();
    });

    [Fact]
    public Task Turned_off_only_the_complete_results_are_shown() => Headless.RunAsync(async () =>
    {
        var backend = new FakeBackend { Live = [Ringing(400)], Results = _ => Ringing(Points) };
        var window = await WindowAsync(backend);
        window.Run.FollowsRuns = () => false;
        var run = window.Run.RunCommand.ExecuteAsync(null);
        backend.Release();
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(20);
            window.Settle();
            Assert.False(window.RunResults.HasResults);
        }

        backend.Release();
        await run;
        await UntilAsync(window, () => Drawn(window) == Points);
        window.Close();
    });
}
