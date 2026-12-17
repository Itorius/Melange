using System.Text.Json.Nodes;
using Melange.Netlist;

namespace Melange.Simulation.Tests;

public sealed class RunFolderTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_project))
        {
            Directory.Delete(_project, recursive: true);
        }
    }

    [Fact]
    public void Folders_are_named_by_time_profile_and_simulator()
    {
        var now = new DateTimeOffset(2026, 12, 17, 10, 21, 33, TimeSpan.Zero);

        var first = RunFolder.Create(_project, "Tran: Startup!", "ltspice", now);
        var second = RunFolder.Create(_project, "Tran: Startup!", "ltspice", now);

        Assert.Equal(Path.Combine(_project, ".melange", "runs", "2026-12-17T10-21-33_tran-startup_ltspice"), first.Path);
        Assert.EndsWith("_ltspice_2", second.Path, StringComparison.Ordinal);
        Assert.True(Directory.Exists(second.Path));
    }

    [Fact]
    public void Concurrent_runs_get_separate_folders()
    {
        var now = DateTimeOffset.UtcNow;

        var paths = Enumerable.Range(0, 16).AsParallel().Select(_ => RunFolder.Create(_project, "tran", "ltspice", now).Path).ToList();

        Assert.Equal(16, paths.Distinct().Count());
    }

    [Fact]
    public void Run_info_records_simulator_profile_timings_and_outcome()
    {
        var folder = RunFolder.Create(_project, "Bias", "ltspice", DateTimeOffset.UtcNow);
        var installation = new SimulatorInstallation("ltspice", @"C:\LTspice\LTspice.exe", "26.2.1", "known location");
        var netlist = new NetlistArtifact("* t\n.end\n", ".net", SourceMap.Empty, []);
        var request = new SimulationRequest(installation, netlist, folder, "Bias", new SimulationRunOptions(SnapshotHash: "abc123"));
        var files = new ResultFiles(folder.File("netlist.net"), folder.File("netlist.log"), [folder.File("netlist.raw")]);

        folder.WriteRunInfo(request, DateTimeOffset.UtcNow, new RunOutcome(RunStatus.Succeeded, 0, TimeSpan.FromMilliseconds(1234)), files);

        var json = JsonNode.Parse(File.ReadAllText(folder.File(RunFolder.RunInfoFile)))!;
        Assert.Equal("ltspice", (string)json["simulator"]!["id"]!);
        Assert.Equal("26.2.1", (string)json["simulator"]!["version"]!);
        Assert.Equal("Bias", (string)json["profile"]!);
        Assert.Equal("abc123", (string)json["snapshotHash"]!);
        Assert.Equal("succeeded", (string)json["outcome"]!);
        Assert.Equal(1.234, (double)json["durationSeconds"]!);
        Assert.Equal("netlist.raw", (string)json["raw"]![0]!);
    }
}
