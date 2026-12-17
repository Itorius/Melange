using Melange.Library;
using Melange.Simulation;

namespace Melange.Application.Tests;

public sealed class SimulationServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));
    private readonly SimulationService _service = new(new NetlistService(ComponentCatalog.Basic));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Successful_run_forwards_events_and_opens_results()
    {
        var (session, _) = RcProject.Create(_folder);
        var backend = new FakeBackend();
        var events = new List<SimulationEvent>();

        var result = await _service.RunAsync(session, "transient", backend, FakeBackend.Installation, onEvent: e =>
        {
            events.Add(e);
            return ValueTask.CompletedTask;
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Outcome.Succeeded);
        Assert.Empty(result.Diagnostics);
        Assert.IsType<SimulationEvent.Started>(events[0]);
        Assert.IsType<SimulationEvent.Completed>(events[^1]);
        Assert.StartsWith(Path.Combine(_folder, ".melange", "runs"), result.Folder!.Path, StringComparison.Ordinal);
        Assert.Contains("R1 N001 out 1k", backend.LastRequest!.Netlist.Text, StringComparison.Ordinal);
        Assert.NotNull(backend.LastRequest.Options.SnapshotHash);

        using var dataset = result.Dataset!;
        Assert.Equal(0.75, dataset.Plots[0].Find("V(out)")![2]);
    }

    [Fact]
    public async Task Simulator_error_is_mapped_to_the_component()
    {
        var (session, r1) = RcProject.Create(_folder);

        // R1 is the second element after the title and C1 (elements are in designator order).
        var result = await _service.RunAsync(session, "Transient", new FakeBackend { ErrorLine = 3 }, FakeBackend.Installation, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "fake.error");
        Assert.Equal([r1.Id], diagnostic.Objects);
        Assert.Null(result.Dataset);
    }

    [Fact]
    public async Task Cancellation_stops_the_run()
    {
        var (session, _) = RcProject.Create(_folder);
        using var cancel = new CancellationTokenSource();

        var run = _service.RunAsync(session, "Transient", new FakeBackend { Hang = true }, FakeBackend.Installation, onEvent: e =>
        {
            if (e is SimulationEvent.Started)
            {
                cancel.Cancel();
            }

            return ValueTask.CompletedTask;
        }, cancellationToken: cancel.Token);

        var result = await run;
        Assert.Equal(RunStatus.Cancelled, result.Outcome.Status);
        Assert.Null(result.Dataset);
    }

    [Fact]
    public async Task Netlist_errors_stop_before_running()
    {
        var (session, r1) = RcProject.Create(_folder);
        session.Execute(new Melange.Schematic.Editing.SetProperty(session.Schematic.Sheets[0].Id, r1.Id, "value", null));
        var backend = new FakeBackend();

        var result = await _service.RunAsync(session, "Transient", backend, FakeBackend.Installation, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        Assert.Null(result.Folder);
        Assert.Null(backend.LastRequest);
        Assert.Contains(result.Diagnostics, d => d.Code == LibraryCodes.MissingParameter && d.Objects.Contains(r1.Id));
    }

    [Fact]
    public async Task Unknown_profile_is_an_argument_error()
    {
        var (session, _) = RcProject.Create(_folder);

        await Assert.ThrowsAsync<ArgumentException>(() => _service.RunAsync(session, "nope", new FakeBackend(), FakeBackend.Installation, cancellationToken: TestContext.Current.CancellationToken));
    }
}
