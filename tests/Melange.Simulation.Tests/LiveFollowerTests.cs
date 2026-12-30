using System.Diagnostics;
using System.Threading.Channels;
using Melange.Netlist;
using Melange.Results;

namespace Melange.Simulation.Tests;

public sealed class LiveFollowerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("melange-follow-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Results that are full, or run out of memory, at the last of some looks.</summary>
    private sealed class Results(int looks, bool runsOutOfMemory = false) : ILiveResults
    {
        public int Looks { get; private set; }

        public Plot? Plot { get; } = new("Transient Analysis", AnalysisKind.Transient, null, [], [], isComplex: false);

        public bool IsUnsupported => false;

        public bool IsFull => !runsOutOfMemory && Looks >= looks;

        public bool Poll(CancellationToken cancellationToken = default) =>
            ++Looks < looks || !runsOutOfMemory ? true : throw new OutOfMemoryException();
    }

    private async Task<List<SimulationEvent>> FollowAsync(Results results, SimulationRunOptions options)
    {
        var request = new SimulationRequest(new SimulatorInstallation("fake", "fake", null, "test"), new NetlistArtifact("", ".cir", SourceMap.Empty, []),
            RunFolder.Create(_folder, "p", "fake", DateTimeOffset.Now), "p", options);
        var events = Channel.CreateUnbounded<SimulationEvent>();
        await LiveFollower.FollowAsync(results, "x.raw", request, events.Writer, _ => new SimulationEvent.Progress(0.5, null), TestContext.Current.CancellationToken);
        events.Writer.Complete();
        return await events.Reader.ReadAllAsync(TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task It_looks_as_often_as_asked()
    {
        var results = new Results(3);
        var clock = Stopwatch.StartNew();

        var events = await FollowAsync(results, new SimulationRunOptions { LiveInterval = TimeSpan.FromMilliseconds(400) });

        // Three looks take three intervals; with the usual 250 ms they would take 750 ms.
        Assert.InRange(clock.Elapsed, TimeSpan.FromMilliseconds(1100), TimeSpan.FromSeconds(30));
        Assert.Equal(3, events.OfType<SimulationEvent.LiveData>().Count());
    }

    [Theory]
    [InlineData(false, "after 64 MB of results")]
    [InlineData(true, "because the memory is full")]
    public async Task The_log_says_why_the_plot_stops_following(bool runsOutOfMemory, string why)
    {
        var events = await FollowAsync(new Results(2, runsOutOfMemory), new SimulationRunOptions { LiveInterval = TimeSpan.FromMilliseconds(10), LiveMaxBytes = 64 << 20 });

        Assert.Equal(new SimulationEvent.Progress(null, null), events[^2]);
        Assert.Contains(why, Assert.IsType<SimulationEvent.LogLine>(events[^1]).Text, StringComparison.Ordinal);
    }
}
