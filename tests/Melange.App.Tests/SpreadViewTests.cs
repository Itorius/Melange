using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Melange.Analysis;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.Tests;

public sealed class SpreadViewTests : IDisposable
{
    private const int Runs = 40;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static double Tau(int run) => 1e-3 * (1 + (run == 0 ? 0 : 0.2 * Math.Sin(run)));

    private static Dictionary<string, double> Run(int run) => new() { [ToleranceRuns.RunParameter] = run };

    /// <summary>An RC circuit charging, with another time constant in every run.</summary>
    private static Plot Charging()
    {
        const int points = 301;
        var t = Enumerable.Range(0, points * (Runs + 1)).Select(i => i % points * 1e-5).ToArray();
        return new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage(t)),
            [new ResultVector("V(out)", VectorKind.Voltage, new FakeBackend.Storage([.. t.Select((x, i) => 1 - Math.Exp(-x / Tau(i / points)))]))],
            [.. Enumerable.Range(0, Runs + 1).Select(s => new StepRange(s, s * points, points, Run(s)))], isComplex: false);
    }

    private static async Task SettleAsync(MainWindow window)
    {
        Task loaded, measured;
        do
        {
            await (loaded = window.Results.SelectedPlot!.Loaded);
            await (measured = window.Results.SelectedPlot!.Measured);
            window.Settle();
        }
        while (loaded != window.Results.SelectedPlot!.Loaded || measured != window.Results.SelectedPlot!.Measured);
    }

    [Fact]
    public Task A_tolerance_run_shows_its_spread() => Headless.RunAsync(async () =>
    {
        var backend = new FakeBackend
        {
            Results = _ => Charging(),
            Measured = _ => [.. Enumerable.Range(0, Runs + 1).Select(r => new MeasuredValue("rise", r, r == 7 ? null : 2.2 * Tau(r)))],
        };
        var window = new MainWindow { Width = 1900, Height = 1000 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([backend]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.Show();
        Assert.Null(await window.OpenProjectAsync(RcProject.Create(_folder).Session.Path!));
        var profile = window.Editor.Session.ActiveProfile!;
        window.Editor.Session.Execute(new UpdateProfile(profile.Name, profile with { Tolerance = new ToleranceSettings(ToleranceMode.MonteCarlo) { Runs = Runs } }));

        await window.Run.RunCommand.ExecuteAsync(null);
        var results = window.Results;
        var plot = results.SelectedPlot!;
        await SettleAsync(window);

        // One line, the nominal run, with a band of all runs.
        Assert.True(plot.IsToleranceRun);
        Assert.False(plot.ColoursBySteps);
        var line = Assert.Single(plot.Traces);
        Assert.Equal((0, Runs + 1), (line.Start, line.Band.Count));
        Assert.Equal("nominal", plot.PickedRun!.Label);
        Assert.Equal("", plot.PickedValues);

        var row = Assert.Single(results.Spreads);
        Assert.True(results.HasSpreads);
        Assert.Equal(("rise", "2.2m", "failed in 1"), (row.Name, row.Nominal, row.Failed));
        Assert.EndsWith("(run 11)", row.Lowest, StringComparison.Ordinal);
        Assert.EndsWith("(run 33)", row.Highest, StringComparison.Ordinal);

        // One run on top, with its part values.
        plot.PickedRun = plot.Steps[5];
        await SettleAsync(window);
        Assert.Equal([0, plot.Steps[5].Step.Start], plot.Traces.Select(t => t.Start));
        Assert.Contains("R1\u00A0", plot.PickedValues, StringComparison.Ordinal);
        Assert.Contains("%", plot.PickedValues, StringComparison.Ordinal);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "tolerance-spread");
        }

        // Every run as a line; the nominal one stays first and is drawn on top.
        plot.ShowsEveryRun = true;
        await SettleAsync(window);
        Assert.Equal(Runs + 2, plot.Traces.Count);
        Assert.Empty(plot.Traces[0].Band);
        Assert.Equal([0, plot.Steps[5].Step.Start], plot.Traces.Where(t => t.OnTop).Select(t => t.Start));
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "tolerance-every-run");
        }

        // The spectrum keeps what was picked, and lists the distortion of the two runs.
        plot.IsSpectrum = true;
        await SettleAsync(window);
        var spectrum = results.SelectedPlot!;
        Assert.True(spectrum.IsToleranceRun);
        Assert.True(spectrum.ShowsEveryRun);
        Assert.Equal("run 5", spectrum.PickedRun!.Label);
        Assert.NotEqual("", spectrum.PickedValues);
        Assert.Equal(2, spectrum.DistortionRows.Count);

        // A run that is left out no longer widens the band.
        spectrum.IsSpectrum = false;
        plot = results.SelectedPlot!;
        plot.ShowsEveryRun = false;
        plot.Steps[3].IsSelected = false;
        await SettleAsync(window);
        Assert.Equal(Runs, plot.Traces[0].Band.Count);
    });

    [Fact]
    public Task The_steps_of_an_operating_point_make_one_curve() => Headless.RunAsync(async () =>
    {
        double[] r = [0, 1, 2, 3];
        var plot = new PlotViewModel(new Plot("Operating Point", AnalysisKind.OperatingPoint, new ResultVector(ToleranceRuns.RunParameter, VectorKind.Other, new FakeBackend.Storage(r)),
            [new ResultVector("V(out)", VectorKind.Voltage, new FakeBackend.Storage([5, 5.1, 4.9, 5.05]))],
            [.. Enumerable.Range(0, 4).Select(s => new StepRange(s, s, 1, Run(s)))], isComplex: false), new PyramidCache());

        plot.Find("V(out)")!.IsPlotted = true;
        await plot.Loaded;

        Assert.False(plot.IsStepped);
        Assert.False(plot.IsToleranceRun);
        Assert.Equal(4, Assert.Single(plot.Traces).Count);
    });

    /// <summary>ngspice runs each step by itself, so one can fail and the others are there.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(0, false)]
    [InlineData(5, false)]
    public Task A_step_without_results_leaves_the_others_to_look_at(int failed, bool isTolerance) => Headless.RunAsync(async () =>
    {
        const int points = 301;
        var steps = new List<StepRange>();
        for (var (s, start) = (0, 0); s <= Runs; s++)
        {
            var count = s == failed ? 0 : points;
            steps.Add(new StepRange(s, start, count, isTolerance ? Run(s) : new Dictionary<string, double> { ["R"] = s }));
            start += count;
        }

        var t = Enumerable.Range(0, points * Runs).Select(i => i % points * 1e-5).ToArray();
        var plot = new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage(t)),
            [new ResultVector("V(out)", VectorKind.Voltage, new FakeBackend.Storage([.. t.Select(x => 1 - Math.Exp(-x / 1e-3))]))], steps, isComplex: false);
        var window = new MainWindow { Width = 1900, Height = 1000 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.Show();
        window.Results.OpenFile(new Dataset("x.raw", "t", [plot]));
        var shown = window.Results.SelectedPlot!;
        shown.Vectors.Single(v => v.Name == "V(out)").IsPlotted = true;
        shown.ShowCursors = true;
        await SettleAsync(window);

        Assert.Equal(isTolerance, shown.IsToleranceRun);
        Assert.Equal(Runs + 1, shown.Steps.Count);
        Assert.NotEmpty(shown.Traces);
        Assert.Null(shown.Message);
        shown.ShowsEveryRun = true;
        await SettleAsync(window);
        if (isTolerance)
        {
            shown.PickedRun = shown.Steps[failed];
            await SettleAsync(window);
        }

        Assert.Null(shown.Message);
        Assert.NotNull(window.CaptureRenderedFrame());
        window.Close();
    });
}
