using Melange.Analysis;
using Melange.Core.Units;
using Melange.Library;
using Melange.Schematic.Editing;
using Melange.Simulation;

namespace Melange.Application.Tests;

public sealed class RunControllerTests : IDisposable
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

    [Fact]
    public async Task A_run_reports_its_progress_and_ends_idle()
    {
        var (session, _) = RcProject.Create(_folder);
        var states = new List<RunProgress?>();
        var events = new List<SimulationEvent>();
        _runs.StateChanged += (_, _) => states.Add(_runs.Current);
        _runs.EventRaised += (_, e) => events.Add(e);

        var result = await _runs.RunAsync(session, "Transient", new FakeBackend(), FakeBackend.Installation, cancellationToken: TestContext.Current.CancellationToken);
        result.Dataset?.Dispose();

        Assert.True(result.Outcome.Succeeded);
        Assert.False(_runs.IsRunning);
        Assert.Equal("Transient", states[0]!.Profile);
        Assert.Contains(states, s => s is { Fraction: 0.5, Stage: "halfway" });
        Assert.Null(states[^1]);
        Assert.IsType<SimulationEvent.Completed>(events[^1]);
    }

    [Fact]
    public async Task Only_one_run_at_a_time_and_cancel_stops_it()
    {
        var (session, _) = RcProject.Create(_folder);
        var started = new TaskCompletionSource();
        _runs.EventRaised += (_, e) =>
        {
            if (e is SimulationEvent.Started)
            {
                started.TrySetResult();
            }
        };

        var run = _runs.RunAsync(session, "Transient", new FakeBackend { Hang = true }, FakeBackend.Installation, cancellationToken: TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(_runs.IsRunning);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _runs.RunAsync(session, "Transient", new FakeBackend(), FakeBackend.Installation, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(_runs.Cancel());

        var result = await run;
        Assert.Equal(RunStatus.Cancelled, result.Outcome.Status);
        Assert.False(_runs.IsRunning);
        Assert.False(_runs.Cancel());
    }

    [Fact]
    public async Task Results_go_stale_when_the_schematic_or_profile_changes()
    {
        var (session, r1) = RcProject.Create(_folder);
        Assert.False(_runs.IsStale(session, "Transient"));
        Assert.False(_runs.HasRun("Transient"));

        (await _runs.RunAsync(session, "Transient", new FakeBackend(), FakeBackend.Installation, cancellationToken: TestContext.Current.CancellationToken)).Dataset?.Dispose();
        Assert.True(_runs.HasRun("transient"));
        Assert.False(_runs.IsStale(session, "Transient"));

        session.UpsertProfile(new SimulationProfile("Transient", new Tran(new Time(1e-3))));
        Assert.True(_runs.IsStale(session, "Transient"));

        (await _runs.RunAsync(session, "Transient", new FakeBackend(), FakeBackend.Installation, cancellationToken: TestContext.Current.CancellationToken)).Dataset?.Dispose();
        Assert.False(_runs.IsStale(session, "Transient"));

        session.Execute(new SetProperty(session.Schematic.Sheets[0].Id, r1.Id, "value", "2k"));
        Assert.True(_runs.IsStale(session, "Transient"));
    }
}
