using Melange.Library;
using Melange.Schematic.Editing;
using Melange.Simulation;

namespace Melange.Application.Tests;

public sealed class RunHistoryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));
    private readonly RunController _runs = new(new SimulationService(new NetlistService(ComponentCatalog.Basic)));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private async Task Run(DocumentSession session, DateTimeOffset started)
    {
        var result = await _runs.RunAsync(session, "Transient", new FakeBackend { Started = started }, FakeBackend.Installation, cancellationToken: TestContext.Current.CancellationToken);
        result.Dataset?.Dispose();
        Assert.True(result.Outcome.Succeeded);
    }

    [Fact]
    public async Task Every_run_is_kept_listed_newest_first_with_its_size()
    {
        var (session, _) = RcProject.Create(_folder);
        var t0 = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 12; i++)
        {
            await Run(session, t0.AddMinutes(i));
        }

        var history = RunHistory.List(_folder);

        Assert.Equal(12, history.Count);
        Assert.Equal(t0.AddMinutes(11), history[0].Info.Started);
        Assert.All(history, r => Assert.Equal("Transient", r.Profile));
        Assert.All(history, r => Assert.Equal(r.SizeInBytes, Directory.EnumerateFiles(r.Folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)));
        Assert.All(history, r => Assert.True(r.SizeInBytes > 0));
        Assert.Equal(history.Sum(r => r.SizeInBytes), RunHistory.TotalSizeInBytes(_folder));
    }

    [Fact]
    public async Task A_run_is_compared_with_the_previous_run_of_its_profile()
    {
        var (session, r1) = RcProject.Create(_folder);
        var t0 = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        await Run(session, t0);
        await Run(session, t0.AddMinutes(1));
        session.Execute(new SetProperty(session.Schematic.Sheets[0].Id, r1.Id, "value", "2k"));
        await Run(session, t0.AddMinutes(2));

        var history = RunHistory.List(_folder);
        var newest = history[0];
        var previous = RunHistory.Previous(history, newest)!;
        Assert.Equal(t0.AddMinutes(1), previous.Info.Started);
        Assert.Null(RunHistory.Previous(history, history[^1]));

        var changes = RunHistory.Compare(previous, newest)!;
        Assert.Equal([("R1", ElementChange.Changed)], changes.Elements);
        Assert.Empty(changes.Settings);
        Assert.Contains(new DiffLine('+', "R1 N001 out 2k"), changes.Diff);
        Assert.Contains(new DiffLine('-', "R1 N001 out 1k"), changes.Diff);

        Assert.True(RunHistory.Compare(history[2], history[1])!.IsUnchanged);
    }

    [Fact]
    public void Netlist_comparison_finds_added_removed_and_changed_parts_and_settings()
    {
        var older = "* rc\nC1 out 0 1u\nR1 in out 1k\nV1 in 0 1\n.tran 5m\n.end\n";
        var newer = "* rc renamed\nC1 out 0 1u\nR1 in out 2k\nL1 out 0 1m\n.tran 10m\n.step param R list 1 2\n.end\n";

        var changes = RunHistory.Compare(older, newer);

        Assert.Equal([("R1", ElementChange.Changed), ("L1", ElementChange.Added), ("V1", ElementChange.Removed)], changes.Elements);
        Assert.Equal([new DiffLine('-', ".tran 5m"), new DiffLine('+', ".step param R list 1 2"), new DiffLine('+', ".tran 10m")], changes.Settings.OrderBy(d => d.Kind == '+').ThenBy(d => d.Text, StringComparer.Ordinal));
        Assert.DoesNotContain(changes.Diff, d => d.Text.StartsWith("* rc", StringComparison.Ordinal));
        Assert.False(changes.IsUnchanged);
    }

    [Fact]
    public async Task Delete_removes_only_a_run_folder_of_the_project()
    {
        var (session, _) = RcProject.Create(_folder);
        await Run(session, DateTimeOffset.Now);
        var run = Assert.Single(RunHistory.List(_folder));

        Assert.Throws<ArgumentException>(() => RunHistory.Delete(_folder, run with { Info = run.Info with { Folder = _folder } }));
        Assert.Throws<ArgumentException>(() => RunHistory.Delete(_folder, run with { Info = run.Info with { Folder = Path.Combine(run.Folder, "..", "..") } }));

        RunHistory.Delete(_folder, run);

        Assert.Empty(RunHistory.List(_folder));
        Assert.True(File.Exists(Path.Combine(_folder, "rc.mproj")));
    }

    [Fact]
    public void Folders_without_a_readable_run_json_are_left_out()
    {
        var runs = RunHistory.RunsFolder(_folder);
        Directory.CreateDirectory(Path.Combine(runs, "unfinished"));
        Directory.CreateDirectory(Path.Combine(runs, "broken"));
        File.WriteAllText(Path.Combine(runs, "broken", RunFolder.RunInfoFile), "{ not json");

        Assert.Empty(RunHistory.List(_folder));
    }

    [Fact]
    public void Parts_of_a_blocks_sheet_are_compared_under_its_name()
    {
        const string older = "* t\nR1 a 0 1k\nX1 a F\n.subckt F in\nR1 in 0 1k\n.ends F\n.end\n";

        var changes = RunHistory.Compare(older, older.Replace("R1 in 0 1k", "R1 in 0 2k", StringComparison.Ordinal));

        Assert.Equal([("F:R1", ElementChange.Changed)], changes.Elements);
    }
}
