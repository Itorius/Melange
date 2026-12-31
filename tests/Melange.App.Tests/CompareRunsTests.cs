using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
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
        Task opened, compared, loaded;
        do
        {
            // A run is opened in the background, and there is no plot until it is.
            await (opened = window.Results.RunOpened);
            await window.History.RefreshAsync();
            await (compared = window.Results.ComparisonLoaded);
            await (loaded = window.Results.SelectedPlot!.Loaded);
            window.Settle();
        }
        while (opened != window.Results.RunOpened || compared != window.Results.ComparisonLoaded || loaded != window.Results.SelectedPlot!.Loaded);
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
        window.History.ConfirmDelete = null;
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        await RunAsync(window);
        var results = window.Results;

        window.History.Selected = window.History.Runs[0];
        window.History.CompareCommand.Execute(null);
        await SettleAsync(window);
        Assert.False(results.IsComparing);

        window.History.Selected = window.History.Runs.Single(r => r.Record.Folder == _runs[0]);
        window.History.CompareCommand.Execute(null);
        await SettleAsync(window);
        Assert.Equal(_runs[0], results.ComparedRun!.Folder);
        Assert.Equal(["V(out)"], Dashed(results.SelectedPlot!));

        await window.History.DeleteCommand.ExecuteAsync(null);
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
        window.History.ConfirmDelete = null;
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        await RunAsync(window);
        var results = window.Results;
        var last = results.Current;
        results.SelectedPlot!.Find("I(R1)")!.IsPlotted = true;
        await SettleAsync(window); // what is plotted is remembered once its data is there

        var first = window.History.Runs.Single(r => r.Record.Folder == _runs[0]);
        window.History.Selected = first;
        await window.History.OpenResultsCommand.ExecuteAsync(null);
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
        window.History.Selected = window.History.Runs.Single(r => r.Record.Folder == _runs[1]);
        await window.History.OpenResultsCommand.ExecuteAsync(null);
        Assert.Same(last, results.Current);

        window.History.Selected = window.History.Runs.Single(r => r.Record.Folder == _runs[0]);
        await window.History.OpenResultsCommand.ExecuteAsync(null);
        await RunAsync(window);
        Assert.Equal(ResultsSource.LastRun, results.Current!.Source);
        Assert.Equal(_runs[2], results.ShownRunFolder);

        // Deleting the run that is shown goes back to the last one.
        window.History.Selected = window.History.Runs.Single(r => r.Record.Folder == _runs[0]);
        await window.History.OpenResultsCommand.ExecuteAsync(null);
        await window.History.DeleteCommand.ExecuteAsync(null);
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

    private static ProjectNode Group(MainWindow window, ProjectNodeKind kind) => window.Project.Groups.Single(g => g.Kind == kind);

    private static void Do(MainWindow window, ProjectNode node, string label) => window.Project.ActionsFor(node).Single(a => a.Label == label).Run!();

    [Fact]
    public Task The_project_pane_lists_the_runs_and_opens_them() => Headless.RunAsync(async () =>
    {
        _results = _ => Rc(1e-3);
        var window = Window();
        window.History.ConfirmDelete = null;
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await RunAsync(window);
        window.Editor.Apply(new SetProperty(window.Editor.Sheet!.Id, r1.Id, "value", "500"));
        await RunAsync(window);
        window.Commands.Execute(Commands.AppCommands.ShowProject);
        window.Settle();

        var profile = Assert.Single(Group(window, ProjectNodeKind.Simulations).Children);
        Assert.Equal(("Transient", true), (profile.Title, profile.IsCurrent));
        Assert.Equal([true, false], profile.Children.Select(r => r.IsCurrent));
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "project-pane");
        }

        // A double click on the older run shows it.
        var tree = window.Named<Avalonia.Controls.TreeView>("Tree");
        var row = tree.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Last(t => t.Text == profile.Children[1].Title);
        var at = row.TranslatePoint(new Avalonia.Point(4, 6), window)!.Value;
        for (var i = 0; i < 2; i++)
        {
            window.MouseDown(at, Avalonia.Input.MouseButton.Left);
            window.MouseUp(at, Avalonia.Input.MouseButton.Left);
        }

        await SettleAsync(window);
        Assert.Equal(_runs[0], window.Results.ShownRunFolder);
        Assert.Equal([false, true], profile.Children.Select(r => r.IsCurrent));
        Assert.Equal(_runs[0], window.History.Selected!.Record.Folder);

        // Its simulation goes back to the last results; comparing and what changed are in the menu.
        window.Project.Open(profile);
        Assert.Equal(_runs[1], window.Results.ShownRunFolder);
        Do(window, profile.Children[1], "Compare with the shown results");
        await SettleAsync(window);
        Assert.Equal(_runs[0], window.Results.ComparedRun!.Folder);
        Do(window, profile.Children[0], "What changed in the netlist");
        window.Settle();
        Assert.True(window.Workbench.IsVisible(Workbench.WorkbenchIds.Log));
        Assert.Contains(window.Log.Diff, l => l.Kind == '+' && l.Text.Contains("500", StringComparison.Ordinal));
        Assert.Null(window.Project.ActionsFor(profile.Children[1]).Single(a => a.Label == "What changed in the netlist").Run);

        Do(window, profile.Children[1], "Delete run…");
        await SettleAsync(window);
        Assert.Single(profile.Children);

        // A renamed simulation leaves the runs it had under the old name.
        window.Project.Rename(profile, "Step");
        Assert.Equal(["Step", "Transient"], Group(window, ProjectNodeKind.Simulations).Children.Select(c => c.Title));
        Assert.Equal([0, 1], Group(window, ProjectNodeKind.Simulations).Children.Select(c => c.Children.Count));
        window.ConfirmUnsaved = _ => Task.FromResult(UnsavedChoice.Discard);
        window.Close();
        Assert.False(window.IsVisible);

        // After opening the project again, the simulation shows its newest run from disk.
        window.Editor.Undo();
        window.Editor.Session.Save();
        var reopened = Window();
        Assert.Null(await reopened.OpenProjectAsync(session.Path!));
        await reopened.History.RefreshAsync();
        reopened.Project.Open(Group(reopened, ProjectNodeKind.Simulations).Children[0]);
        await SettleAsync(reopened);
        Assert.Equal(ResultsSource.EarlierRun, reopened.Results.Current!.Source);
        reopened.Close();
    });

    [Fact]
    public Task Several_runs_are_selected_compared_and_deleted() => Headless.RunAsync(async () =>
    {
        _results = n => Rc(1e-3 / (n + 1));
        var window = Window();
        var asked = new List<int>();
        window.History.ConfirmDelete = runs =>
        {
            asked.Add(runs.Count);
            return Task.FromResult(true);
        };
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        for (var i = 0; i < 4; i++)
        {
            await RunAsync(window);
        }

        window.Commands.Execute(Commands.AppCommands.ShowProject);
        window.Settle();
        var rows = Assert.Single(Group(window, ProjectNodeKind.Simulations).Children).Children;
        var tree = window.Named<Avalonia.Controls.TreeView>("Tree");
        void Click(int row, Avalonia.Input.RawInputModifiers keys = default, Avalonia.Input.MouseButton button = Avalonia.Input.MouseButton.Left)
        {
            var item = tree.GetVisualDescendants().OfType<Avalonia.Controls.TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, rows[row]));
            var at = item.TranslatePoint(new Avalonia.Point(80, 12), window)!.Value;
            window.MouseDown(at, button, keys);
            window.MouseUp(at, button, keys);
            window.Settle();
        }

        // The newest run is shown; the three before it are selected, so the newest of those is opened.
        Click(1);
        Assert.False(window.Named<Avalonia.Controls.Control>("PickedBar").IsVisible);
        Click(3, Avalonia.Input.RawInputModifiers.Shift);
        Assert.Equal(3, window.Project.PickedRuns.Count);
        Assert.True(window.Named<Avalonia.Controls.Control>("PickedBar").IsVisible);
        Click(2, button: Avalonia.Input.MouseButton.Right);
        Assert.Equal(3, window.Project.PickedRuns.Count);
        Assert.Equal(["Compare 3 runs", "Delete 3 runs…"], window.Project.ActionsFor(rows[2]).Select(a => a.Label));
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape, Avalonia.Input.RawInputModifiers.None);
        window.Settle();

        await window.Project.ComparePickedCommand.ExecuteAsync(null);
        await SettleAsync(window);
        var results = window.Results;
        Assert.Equal(_runs[2], results.ShownRunFolder);
        Assert.Equal([_runs[1], _runs[0]], results.ComparedRuns.Select(r => r.Folder));
        Assert.Equal("2 other runs", results.Comparison!.Label);
        var plot = results.SelectedPlot!;
        Assert.Equal(["V(out)", "V(out)"], Dashed(plot));
        Assert.Equal(3, plot.Traces.Select(t => (t.Color.R, t.Color.G, t.Color.B)).Distinct().Count());
        Assert.Equal(2, plot.ComparedKeys.Count);
        Assert.Equal(1 - Math.Exp(-2), plot.Traces[1].Source.Y(100), 9);
        Assert.Equal(["1.1m", "2m"], Assert.Single(results.Measurements).Others);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "compare-several-runs");
        }

        plot.IsSpectrum = true;
        await SettleAsync(window);
        Assert.Equal(2, Dashed(results.SelectedPlot!).Length);
        results.SelectedPlot!.IsSpectrum = false;
        await SettleAsync(window);

        // Ctrl and a click takes one out and puts it back; the shown run stays when it is among the selected ones.
        Click(3, Avalonia.Input.RawInputModifiers.Control);
        Assert.Equal(2, window.Project.PickedRuns.Count);
        await window.Project.ComparePickedCommand.ExecuteAsync(null);
        await SettleAsync(window);
        Assert.Equal((_runs[2], _runs[1]), (results.ShownRunFolder, results.ComparedRun!.Folder));
        Click(3, Avalonia.Input.RawInputModifiers.Control);
        await window.Project.ComparePickedCommand.ExecuteAsync(null);
        await SettleAsync(window);

        // Deleting a run that is compared leaves the others; Delete asks once for all.
        await window.History.DeleteRunsAsync([window.History.Runs.Single(r => r.Record.Folder == _runs[0])]);
        await SettleAsync(window);
        Assert.Equal(_runs[1], results.ComparedRun!.Folder);
        Assert.Equal(2, window.Project.PickedRuns.Count);
        tree.GetVisualDescendants().OfType<Avalonia.Controls.TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, rows[1])).Focus();
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Delete, Avalonia.Input.RawInputModifiers.None);
        await SettleAsync(window);
        Assert.Equal([1, 2], asked);
        Assert.Equal([_runs[3]], window.History.Runs.Select(r => r.Record.Folder));
        Assert.All(_runs.Take(3), r => Assert.False(Directory.Exists(r)));
        Assert.False(results.IsComparing);
        Assert.False(window.Project.HasSeveralRuns);
        window.Close();
    });

    [Fact]
    public Task All_runs_are_deleted_with_one_button() => Headless.RunAsync(async () =>
    {
        var window = Window();
        var asked = new List<int>();
        var answer = false;
        window.History.ConfirmDelete = runs =>
        {
            asked.Add(runs.Count);
            return Task.FromResult(answer);
        };
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        window.Commands.Execute(Commands.AppCommands.ShowProject);
        window.Settle();
        var button = window.Named<Avalonia.Controls.Button>("DeleteAllButton");
        Assert.False(button.IsEffectivelyVisible);
        for (var i = 0; i < 3; i++)
        {
            await RunAsync(window);
        }

        window.Settle();
        Assert.True(button.IsEffectivelyVisible);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "delete-all-runs");
        }

        async Task ClickAsync()
        {
            var at = button.TranslatePoint(new Avalonia.Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, Avalonia.Input.MouseButton.Left);
            window.MouseUp(at, Avalonia.Input.MouseButton.Left);
            // There is no plot to wait for once all runs are gone.
            await (window.Project.DeleteAllCommand.ExecutionTask ?? Task.CompletedTask);
            window.Settle();
        }

        await ClickAsync();
        Assert.Equal(3, window.History.Runs.Count);
        Assert.All(_runs, r => Assert.True(Directory.Exists(r)));

        answer = true;
        await ClickAsync();
        Assert.Equal([3, 3], asked);
        Assert.Empty(window.History.Runs);
        Assert.All(_runs, r => Assert.False(Directory.Exists(r)));
        Assert.False(button.IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task A_result_file_can_be_kept_in_the_project() => Headless.RunAsync(async () =>
    {
        var window = Window();
        using var services = App.ConfigureServices();
        var simulators = services.GetRequiredService<SimulatorRegistry>();
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        Assert.DoesNotContain(window.Project.Groups, g => g.Kind == ProjectNodeKind.Files);
        var raw = Path.Combine(_folder, "bench.raw");
        File.Copy(Fixtures.LTspice("tran.raw"), raw);

        window.Results.OpenFile(ResultsService.Open(raw, simulators)!);
        var file = Assert.Single(Group(window, ProjectNodeKind.Files).Children);
        Assert.Equal(("bench.raw", "opened", true), (file.Title, file.Detail, file.IsCurrent));
        Do(window, file, "Keep in project");
        Assert.Equal("", file.Detail);
        window.Editor.Session.Save();
        Do(window, file, "Close");
        Assert.Same(file, Assert.Single(Group(window, ProjectNodeKind.Files).Children));
        window.Close();

        Assert.Contains("\"bench.raw\"", File.ReadAllText(session.Path!), StringComparison.Ordinal);
        File.Delete(raw);
        var reopened = Window();
        Assert.Null(await reopened.OpenProjectAsync(session.Path!));
        file = Assert.Single(Group(reopened, ProjectNodeKind.Files).Children);
        Assert.Equal(("bench.raw", "not found", true), (file.Title, file.Detail, file.HasProblem));
        Do(reopened, file, "Remove from project");
        Assert.DoesNotContain(reopened.Project.Groups, g => g.Kind == ProjectNodeKind.Files);
        reopened.Close();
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
        Assert.Null(window.Results.CompareWith(window.History.Runs.Single(r => r.Record.Folder == _runs[0]).Record));
        await SettleAsync(window);

        Assert.Contains("another kind of analysis", window.Results.ComparisonText, StringComparison.Ordinal);
        Assert.Empty(Dashed(window.Results.SelectedPlot!));
        window.Close();
    });
}
