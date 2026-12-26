using Melange.Core;
using Melange.Netlist;
using Melange.Simulators.LTspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>Runs the installed LTspice. Skipped where LTspice is not installed; never run in CI.</summary>
[Trait("Requires", "ltspice")]
public sealed class LTspiceRunTests : IDisposable
{
    private const string RcNetlist = """
        * RC low-pass
        C1 out 0 1u
        R1 in out 1k
        V1 in 0 PULSE(0 1 0 1n 1n 5m 10m)
        .tran 5m
        .options plotwinsize=0
        .end

        """;

    private readonly string _project = Path.Combine(Path.GetTempPath(), "melange-integration", Guid.NewGuid().ToString("N"));
    private readonly LTspiceBackend _backend = new();

    public void Dispose()
    {
        if (Directory.Exists(_project))
        {
            Directory.Delete(_project, recursive: true);
        }
    }

    private async Task<(List<SimulationEvent> Events, RunFolder Folder)> Run(string netlistText, SourceMap? map = null, TimeSpan? timeout = null)
    {
        var installation = (await _backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "LTspice is not installed.");

        var folder = RunFolder.Create(_project, "test", "ltspice", DateTimeOffset.UtcNow);
        var netlist = new NetlistArtifact(netlistText, ".net", map ?? SourceMap.Empty, []);
        var request = new SimulationRequest(installation!, netlist, folder, "test", new SimulationRunOptions(timeout ?? TimeSpan.FromMinutes(2)));

        var events = new List<SimulationEvent>();
        await using var run = _backend.CreateRun(request);
        await foreach (var item in run.RunAsync(TestContext.Current.CancellationToken))
        {
            events.Add(item);
        }

        return (events, folder);
    }

    [Fact]
    public async Task Rc_netlist_runs_and_writes_raw_and_log()
    {
        var (events, folder) = await Run(RcNetlist);

        Assert.IsType<SimulationEvent.Started>(events[0]);
        var completed = Assert.IsType<SimulationEvent.Completed>(events[^1]);
        Assert.True(completed.Outcome.Succeeded, completed.Outcome.Message);
        Assert.Equal(0, completed.Outcome.ExitCode);
        Assert.Equal(folder.File("netlist.raw"), completed.Files.Raw[0]);
        Assert.True(File.Exists(completed.Files.Log));
        Assert.True(File.Exists(folder.File(RunFolder.RunInfoFile)));
        Assert.DoesNotContain(events, e => e is SimulationEvent.DiagnosticRaised);
    }

    [Fact]
    public async Task Netlist_error_fails_and_points_at_the_component()
    {
        var r1 = ObjectId.NewId();
        var map = SourceMap.Empty.WithLines([null, null, new Origin(r1, ObjectId.NewId())]);

        var (events, _) = await Run(RcNetlist.Replace("R1 in out 1k", "R1 in out", StringComparison.Ordinal), map);

        var completed = Assert.IsType<SimulationEvent.Completed>(events[^1]);
        Assert.Equal(RunStatus.Failed, completed.Outcome.Status);
        Assert.Equal(1, completed.Outcome.ExitCode);
        var diagnostic = Assert.Single(events.OfType<SimulationEvent.DiagnosticRaised>()).Diagnostic;
        Assert.Equal([r1], diagnostic.Objects);
    }

    [Fact]
    public async Task Missing_executable_still_completes_as_failed()
    {
        var folder = RunFolder.Create(_project, "test", "ltspice", DateTimeOffset.UtcNow);
        var installation = new SimulatorInstallation("ltspice", Path.Combine(_project, "nope", "LTspice.exe"), null, "user setting");
        var request = new SimulationRequest(installation, new NetlistArtifact(RcNetlist, ".net", SourceMap.Empty, []), folder, "test", new SimulationRunOptions());

        var events = new List<SimulationEvent>();
        await using (var run = _backend.CreateRun(request))
        {
            await foreach (var item in run.RunAsync(TestContext.Current.CancellationToken))
            {
                events.Add(item);
            }
        }

        var completed = Assert.IsType<SimulationEvent.Completed>(Assert.Single(events));
        Assert.Equal(RunStatus.Failed, completed.Outcome.Status);
        Assert.True(File.Exists(folder.File(RunFolder.RunInfoFile)));
    }

    [Fact]
    public async Task Leaving_the_loop_early_stops_LTspice()
    {
        var installation = (await _backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "LTspice is not installed.");
        var slow = RcNetlist.Replace(".tran 5m", ".tran 0 100 0 1n", StringComparison.Ordinal);
        var folder = RunFolder.Create(_project, "test", "ltspice", DateTimeOffset.UtcNow);
        var request = new SimulationRequest(installation!, new NetlistArtifact(slow, ".net", SourceMap.Empty, []), folder, "test", new SimulationRunOptions());

        var pid = 0;
        await using (var run = _backend.CreateRun(request))
        {
            await foreach (var item in run.RunAsync(TestContext.Current.CancellationToken))
            {
                if (item is SimulationEvent.Started started)
                {
                    pid = started.ProcessId;
                    break;
                }
            }
        }

        Assert.NotEqual(0, pid);
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(pid));
    }

    /// <summary>Whether LTspice writes its raw file as it goes is only known from the real program; the numbers go to the test output.</summary>
    [Fact]
    public async Task Results_can_be_followed_while_LTspice_works()
    {
        var installation = (await _backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "LTspice is not installed.");
        var slow = RcNetlist.Replace(".tran 5m", ".tran 0 100 0 1n", StringComparison.Ordinal);
        var folder = RunFolder.Create(_project, "test", "ltspice", DateTimeOffset.UtcNow);
        var options = new SimulationRunOptions(TimeSpan.FromSeconds(10)) { LiveResults = true, Extent = new RunExtent(0, 100) };
        var request = new SimulationRequest(installation!, new NetlistArtifact(slow, ".net", SourceMap.Empty, []), folder, "test", options);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var points = new List<int>();
        var raw = "";
        await using (var run = _backend.CreateRun(request))
        {
            await foreach (var item in run.RunAsync(TestContext.Current.CancellationToken))
            {
                if (item is SimulationEvent.LiveData live)
                {
                    points.Add(live.Plot.PointCount);
                    raw = live.Path;
                    TestContext.Current.TestOutputHelper?.WriteLine($"{clock.Elapsed.TotalSeconds:0.00} s: {live.Plot.PointCount} points");
                }
            }
        }

        Assert.True(points.Count > 1, $"Live results arrived {points.Count} times in 10 s.");
        Assert.True(points[^1] > points[0]);
        using var partial = Melange.Results.LTspice.LTspiceRawReader.Open(raw);
        // LTspice counts the points in the header in blocks of 4 KB, so the count of a stopped run can miss the last ones.
        var left = partial.Plots[0];
        Assert.True(left.PointCount + (4096 / (8 + (4 * left.Vectors.Count))) >= points[^1], $"{points[^1]} live points, {left.PointCount} left.");
    }

    [Fact]
    public async Task Compressed_results_can_be_followed()
    {
        var installation = (await _backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "LTspice is not installed.");
        const string netlist = "* compressed\nV1 in 0 SINE(0 1 1k)\nR1 in out 1k\nC1 out 0 100n\n.tran 0 1.5 0 1u\n.end\n";
        var folder = RunFolder.Create(_project, "test", "ltspice", DateTimeOffset.UtcNow);
        var options = new SimulationRunOptions(TimeSpan.FromSeconds(60)) { LiveResults = true, Extent = new RunExtent(0, 1.5) };
        var request = new SimulationRequest(installation!, new NetlistArtifact(netlist, ".net", SourceMap.Empty, []), folder, "test", options);

        var plots = new List<Melange.Results.Plot>();
        var raw = "";
        await using (var run = _backend.CreateRun(request))
        {
            await foreach (var item in run.RunAsync(TestContext.Current.CancellationToken))
            {
                if (item is SimulationEvent.LiveData live)
                {
                    plots.Add(live.Plot);
                    raw = live.Path;
                }
            }
        }

        Assert.True(plots.Count > 1, $"Live results arrived {plots.Count} times.");
        using var final = Melange.Results.LTspice.LTspiceRawReader.Open(raw);
        var (time, v) = (final.Plots[0].Scale!, final.Plots[0].Find("V(in)")!);
        Assert.True(plots[^1].SettledCount > 1000);
        foreach (var plot in plots)
        {
            Assert.Equal(time.ToArray(0, plot.SettledCount), plot.Scale!.ToArray(0, plot.SettledCount));
            Assert.Equal(v.ToArray(0, plot.SettledCount), plot.Find("V(in)")!.ToArray(0, plot.SettledCount));

            // The points after those are true ones too, in order.
            var times = plot.Scale!.ToArray();
            Assert.All(times.Zip(times.Skip(1)), t => Assert.True(t.First <= t.Second));
            Assert.All(times.Zip(plot.Find("V(in)")!.ToArray()), p => Assert.Equal(Math.Sin(2000 * Math.PI * p.First), p.Second, 0.02));
        }
    }

    [Fact]
    public async Task Timeout_stops_a_long_run()
    {
        var slow = RcNetlist.Replace(".tran 5m", ".tran 0 100 0 1n", StringComparison.Ordinal);

        var (events, _) = await Run(slow, timeout: TimeSpan.FromSeconds(2));

        var completed = Assert.IsType<SimulationEvent.Completed>(events[^1]);
        Assert.Equal(RunStatus.TimedOut, completed.Outcome.Status);
    }
}
