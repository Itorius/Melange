using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Results;
using Melange.Schematic.Editing;
using Melange.Simulation;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App.Tests;

public sealed class CompareRunsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));
    private readonly List<string> _runs = [];
    private Func<int, Plot> _results = n => Rc(n == 0 ? 1e-3 : 0.5e-3, withCurrent: n > 0);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static Plot Rc(double tau, bool withCurrent = true, int steps = 1, AnalysisKind kind = AnalysisKind.Transient)
    {
        const int points = 501;
        var t = Enumerable.Range(0, points * steps).Select(i => i % points * 1e-5).ToArray();
        var v = new FakeBackend.Storage([.. t.Select((x, i) => 1 - Math.Exp(-x / tau * (1 + (i / points))))]);
        var current = new ResultVector("I(R1)", VectorKind.Current, new FakeBackend.Storage([.. t.Select(x => Math.Exp(-x / tau) * 1e-3)]));
        return new Plot("Transient Analysis", kind, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage(t)),
            [new ResultVector("V(out)", VectorKind.Voltage, v), .. withCurrent ? [current] : (ResultVector[])[]],
            [.. Enumerable.Range(0, steps).Select(s => new StepRange(s, s * points, points, new Dictionary<string, double> { ["k"] = s + 1 }))], isComplex: false);
    }

    /// <summary>Which run a file is of, in the order they ran.</summary>
    private int RunOf(ResultFiles files)
    {
        var folder = Path.GetDirectoryName(files.Raw[0])!;
        if (!_runs.Contains(folder))
        {
            _runs.Add(folder);
        }

        return _runs.IndexOf(folder);
    }

    private MainWindow Window()
    {
        var backend = new FakeBackend
        {
            ReadsResults = true,
            Results = files => _results(RunOf(files)),
            Measured = files => [new MeasuredValue("rise", null, RunOf(files) == 0 ? 2e-3 : 1.1e-3)],
        };
        var window = new MainWindow { Width = 1900, Height = 1000 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([backend]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.Show();
        return window;
    }

    private static async Task SettleAsync(MainWindow window)
    {
        Task compared, loaded;
        do
        {
            await window.Log.RefreshAsync();
            await (compared = window.Results.ComparisonLoaded);
            await (loaded = window.Results.SelectedPlot!.Loaded);
            window.Settle();
        }
        while (compared != window.Results.ComparisonLoaded || loaded != window.Results.SelectedPlot!.Loaded);
    }

    private static async Task RunAsync(MainWindow window)
    {
        await window.Run.RunCommand.ExecuteAsync(null);
        await SettleAsync(window);
    }

    private static string[] Dashed(PlotViewModel plot) => [.. plot.Traces.Where(t => t.Dashed).Select(t => t.Name)];

    [Fact]
    public Task The_run_before_is_drawn_dashed_and_follows_the_next_run() => Headless.RunAsync(async () =>
    {
        var window = Window();
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        var results = window.Results;
        Assert.False(results.CanCompare);

        window.Editor.Apply(new SetProperty(window.Editor.Sheet!.Id, r1.Id, "value", "500"));
        await RunAsync(window);
        Assert.True(results.CanCompare);
        Assert.Empty(Dashed(results.SelectedPlot!));
        results.SelectedPlot!.Find("I(R1)")!.IsPlotted = true;
        results.SelectedPlot.ExpressionText = "2*V(out)";
        results.SelectedPlot.SubmitExpressionCommand.Execute(null);

        results.Comparison = results.Comparisons.Single(c => c.IsRunBefore);
        await SettleAsync(window);

        // The current was not in the first run, and the plot says so; the expression is worked out on the other run's values.
        var plot = results.SelectedPlot;
        Assert.Equal(["V(out)", "2*V(out)"], Dashed(plot));
        Assert.Contains("I(R1)", plot.ComparisonNote, StringComparison.Ordinal);
        var other = plot.Traces.First(t => t.Dashed);
        Assert.Equal(plot.Find("V(out)")!.Color.R, other.Color.R);
        Assert.Equal(1 - Math.Exp(-1), other.Source.Y(100), 9);
        Assert.Contains("R1 changed", results.ComparisonText, StringComparison.Ordinal);
        var row = Assert.Single(results.Measurements);
        Assert.Equal(("1.1m", "2m", "-45%"), (row.Value, row.Compared, row.Difference));
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "compare-runs");
        }

        // The spectrum compares with the same run.
        plot.IsSpectrum = true;
        await SettleAsync(window);
        Assert.Equal(["V(out)", "2*V(out)"], Dashed(results.SelectedPlot!));
        results.SelectedPlot!.IsSpectrum = false;

        // Another run: "the run before" is now the second one, which has the current too.
        await RunAsync(window);
        Assert.Equal(_runs[1], results.ComparedRun!.Folder);
        Assert.Equal(["V(out)", "I(R1)", "2*V(out)"], Dashed(results.SelectedPlot!).Order(StringComparer.Ordinal).OrderBy(n => n.StartsWith('2')).ThenBy(n => n.StartsWith('I')));
        Assert.Contains("no changes", results.ComparisonText, StringComparison.Ordinal);

        results.Comparison = ComparisonChoice.None;
        await SettleAsync(window);
        Assert.Empty(Dashed(results.SelectedPlot!));
        Assert.Null(results.ComparisonText);
        Assert.Equal("", results.Measurements[0].Compared);
        window.Close();
    });

    [Fact]
    public Task A_run_from_the_history_can_be_compared_and_then_deleted() => Headless.RunAsync(async () =>
    {
        var window = Window();
        window.Log.ConfirmDelete = null;
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        await RunAsync(window);
        var results = window.Results;

        window.Log.SelectedRun = window.Log.Runs[0];
        window.Log.CompareRunOfListCommand.Execute(null);
        await SettleAsync(window);
        Assert.False(results.IsComparing);

        window.Log.SelectedRun = window.Log.Runs.Single(r => r.Record.Folder == _runs[0]);
        window.Log.CompareRunOfListCommand.Execute(null);
        await SettleAsync(window);
        Assert.Equal(_runs[0], results.ComparedRun!.Folder);
        Assert.Equal(["V(out)"], Dashed(results.SelectedPlot!));

        await window.Log.DeleteRunCommand.ExecuteAsync(null);
        await SettleAsync(window);
        Assert.False(Directory.Exists(_runs[0]));
        Assert.False(results.IsComparing);
        Assert.Empty(Dashed(results.SelectedPlot!));
        Assert.True(results.Comparison!.IsNone);
        window.Close();
    });

    [Fact]
    public Task An_earlier_run_opens_in_the_results_view_until_the_profile_runs_again() => Headless.RunAsync(async () =>
    {
        _results = _ => Rc(1e-3);
        var window = Window();
        window.Log.ConfirmDelete = null;
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        await RunAsync(window);
        var results = window.Results;
        var last = results.Current;
        results.SelectedPlot!.Find("I(R1)")!.IsPlotted = true;

        var first = window.Log.Runs.Single(r => r.Record.Folder == _runs[0]);
        window.Log.SelectedRun = first;
        await window.Log.OpenResultsCommand.ExecuteAsync(null);
        await SettleAsync(window);

        // Shown like the last one, and still tied to the circuit it is of; what is changed in it does not touch the profile.
        Assert.Equal(ResultsSource.EarlierRun, results.Current!.Source);
        Assert.Equal(_runs[0], results.ShownRunFolder);
        Assert.Equal(["V(out)", "I(R1)"], results.SelectedPlot!.Legend.Select(v => v.Name));
        Assert.Null(results.Probe(r1.Id));
        Assert.Contains(r1.Id, results.ObjectsOf("I(R1)")!);
        Assert.False(results.IsStale);
        results.SelectedPlot.Find("I(R1)")!.IsPlotted = false;
        await SettleAsync(window);
        Assert.Equal(["V(out)", "I(R1)"], window.Editor.Session.PlotLayoutOf("Transient")!.Vectors);

        // The last run is not opened twice.
        window.Log.SelectedRun = window.Log.Runs.Single(r => r.Record.Folder == _runs[1]);
        await window.Log.OpenResultsCommand.ExecuteAsync(null);
        Assert.Same(last, results.Current);

        window.Log.SelectedRun = window.Log.Runs.Single(r => r.Record.Folder == _runs[0]);
        await window.Log.OpenResultsCommand.ExecuteAsync(null);
        await RunAsync(window);
        Assert.Equal(ResultsSource.LastRun, results.Current!.Source);
        Assert.Equal(_runs[2], results.ShownRunFolder);

        // Deleting the run that is shown goes back to the last one.
        window.Log.SelectedRun = window.Log.Runs.Single(r => r.Record.Folder == _runs[0]);
        await window.Log.OpenResultsCommand.ExecuteAsync(null);
        await window.Log.DeleteRunCommand.ExecuteAsync(null);
        Assert.Equal(_runs[2], results.ShownRunFolder);
        window.Close();
    });

    [Fact]
    public Task A_result_file_opens_in_the_same_view_with_its_steps() => Headless.RunAsync(async () =>
    {
        _results = _ => Rc(1e-3);
        var window = Window();
        using var services = App.ConfigureServices();
        var simulators = services.GetRequiredService<SimulatorRegistry>();
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        var results = window.Results;
        var last = results.Current;

        results.OpenFile(ResultsService.Open(Fixtures.LTspice("stepped.raw"), simulators)!);
        await results.SelectedPlot!.Loaded;
        window.Settle();

        Assert.Equal("stepped.raw", results.Title);
        Assert.Single(results.Files);
        Assert.True(window.Named<Avalonia.Controls.ListBox>("StepList").IsEffectivelyVisible);
        Assert.Equal(results.SelectedPlot.Steps.Count, window.Named<Avalonia.Controls.ListBox>("StepList").ItemCount);
        Assert.Equal(["V(out)"], window.Editor.Session.PlotLayoutOf("Transient")!.Vectors);

        // The same file again takes the place of the first.
        results.OpenFile(ResultsService.Open(Fixtures.LTspice("stepped.raw"), simulators)!);
        Assert.Single(results.Files);

        // Probing asks for the schematic's own results.
        Assert.Null(results.Probe(r1.Id));
        Assert.Same(last, results.Current);

        results.ShowFile(results.Files[0]);
        results.CloseFile(results.Files[0]);
        Assert.Same(last, results.Current);
        Assert.Empty(results.Files);
        window.Close();
    });

    [Fact]
    public Task Steps_are_compared_with_the_same_steps() => Headless.RunAsync(async () =>
    {
        _results = n => Rc(1e-3 / (n + 1), steps: 3);
        var window = Window();
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        await RunAsync(window);
        var results = window.Results;
        results.Comparison = results.Comparisons.Single(c => c.IsRunBefore);
        results.SelectedPlot!.Steps[1].IsSelected = false;
        await SettleAsync(window);

        var traces = results.SelectedPlot.Traces;
        Assert.Equal([0, 1002, 0, 1002], traces.Select(t => t.Start));
        Assert.Equal([false, false, true, true], traces.Select(t => t.Dashed));
        Assert.Equal(traces[1].Color.B, traces[3].Color.B);
        Assert.StartsWith("V(out) k=3 (", traces[3].Label, StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public Task Another_kind_of_analysis_cannot_be_drawn_over_the_results() => Headless.RunAsync(async () =>
    {
        _results = n => Rc(1e-3, kind: n == 0 ? AnalysisKind.Noise : AnalysisKind.Transient);
        var window = Window();
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        await RunAsync(window);
        Assert.Null(window.Results.CompareWith(window.Log.Runs.Single(r => r.Record.Folder == _runs[0]).Record));
        await SettleAsync(window);

        Assert.Contains("another kind of analysis", window.Results.ComparisonText, StringComparison.Ordinal);
        Assert.Empty(Dashed(window.Results.SelectedPlot!));
        window.Close();
    });
}
