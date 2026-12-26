using System.Text;
using Melange.Netlist;
using Melange.Results.LTspice;
using Melange.Simulation;

namespace Melange.Simulators.LTspice.Tests;

/// <summary>
/// Following a run, with a script in place of LTspice that writes a real result file in two halves. It cannot show how
/// LTspice itself writes the file; the integration tests do.
/// </summary>
public sealed class LiveRunTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public LiveRunTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Fixture(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "tests", "fixtures", "ltspice", name);
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException(name);
    }

    /// <summary>Writes half of the results, waits, and then either finishes or goes on waiting.</summary>
    private SimulationRequest Request(bool finishes, SimulationRunOptions options)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in for LTspice is a shell script.");
        var raw = File.ReadAllBytes(Fixture("tran.raw"));
        var text = Encoding.Unicode.GetString(raw);
        var points = text.IndexOf("No. Points:", StringComparison.Ordinal);
        var line = text[points..text.IndexOf('\n', points)];
        var marker = Encoding.Unicode.GetBytes("Binary:\n");
        var data = raw.AsSpan().IndexOf(marker) + marker.Length;
        byte[] half = [.. raw.AsSpan(0, data + ((raw.Length - data) / 2))];
        Encoding.Unicode.GetBytes("No. Points:" + "0".PadLeft(line.Length - 11)).CopyTo(half, points * 2);
        File.WriteAllBytes(Path.Combine(_folder, "half"), half);
        File.WriteAllBytes(Path.Combine(_folder, "rest"), raw);

        var script = Path.Combine(_folder, "ltspice.sh");
        File.WriteAllText(script, $"""
            #!/bin/sh
            cat '{_folder}/half' > "$PWD/netlist.raw"
            sleep {(finishes ? "1" : "60")}
            cp '{_folder}/rest' "$PWD/netlist.raw"
            cp '{Fixture("tran.log")}' "$PWD/netlist.log"
            """.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new SimulationRequest(
            new SimulatorInstallation(LTspiceBackend.SimulatorId, script, null, "test"),
            new NetlistArtifact("* rc\n.end\n", ".net", SourceMap.Empty, []),
            RunFolder.Create(_folder, "Transient", LTspiceBackend.SimulatorId, DateTimeOffset.Now), "Transient", options);
    }

    private static readonly SimulationRunOptions Live = new(TimeSpan.FromSeconds(30)) { LiveResults = true, Extent = new RunExtent(0, 500e-6) };

    [Fact]
    public async Task Results_and_progress_are_reported_before_the_run_ends()
    {
        var request = Request(finishes: true, Live);
        var events = new List<SimulationEvent>();
        await using (var run = new LTspiceBackend().CreateRun(request))
        {
            await foreach (var item in run.RunAsync(TestContext.Current.CancellationToken))
            {
                events.Add(item);
            }
        }

        var first = events.OfType<SimulationEvent.LiveData>().First();
        Assert.Equal(18, first.Plot.PointCount);
        Assert.Equal((0, 500e-6), first.XRange);
        Assert.Same(request.Netlist, first.Netlist);
        Assert.InRange(events.OfType<SimulationEvent.Progress>().First().Fraction!.Value, 1e-6, 0.99);
        var completed = Assert.IsType<SimulationEvent.Completed>(events[^1]);
        Assert.True(completed.Outcome.Succeeded, completed.Outcome.Message);
        using var results = new LTspiceBackend().OpenResults(completed.Files);
        Assert.Equal(36, results.Plots[0].PointCount);
    }

    [Fact]
    public async Task A_cancelled_run_leaves_what_it_had_written()
    {
        var request = Request(finishes: false, Live);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        SimulationEvent? last = null;
        await using (var run = new LTspiceBackend().CreateRun(request))
        {
            await foreach (var item in run.RunAsync(cancel.Token))
            {
                last = item;
                if (item is SimulationEvent.LiveData)
                {
                    await cancel.CancelAsync();
                }
            }
        }

        var completed = Assert.IsType<SimulationEvent.Completed>(last);
        Assert.Equal(RunStatus.Cancelled, completed.Outcome.Status);
        using var results = LTspiceRawReader.Open(Assert.Single(completed.Files.Raw));
        Assert.Equal(18, results.Plots[0].PointCount);
    }

    [Fact]
    public async Task Nothing_is_reported_unless_asked_for()
    {
        await using var run = new LTspiceBackend().CreateRun(Request(finishes: true, new SimulationRunOptions(TimeSpan.FromSeconds(30))));
        await foreach (var item in run.RunAsync(TestContext.Current.CancellationToken))
        {
            Assert.False(item is SimulationEvent.LiveData or SimulationEvent.Progress);
        }
    }
}
