using System.Numerics;
using System.Runtime.CompilerServices;
using Melange.Core.Diagnostics;
using Melange.Netlist;
using Melange.Results;
using Melange.Simulation;
using Melange.Simulators.LTspice;

namespace Melange.Testing;

/// <summary>A simulator that does not run anything: it replays what the test asks for.</summary>
internal sealed class FakeBackend : ISimulatorBackend
{
    public static readonly SimulatorInstallation Installation = new("fake", "fake.exe", "1.0", "test");

    /// <summary>Netlist line to report an error on, or null for a clean run.</summary>
    public int? ErrorLine { get; init; }

    /// <summary>
    /// Results to report while the run goes on, one each time <see cref="Release"/> is called; after the last one the run ends
    /// with the next call.
    /// </summary>
    public IReadOnlyList<Plot> Live { get; init; } = [];

    private readonly SemaphoreSlim _released = new(0);

    public void Release() => _released.Release();

    /// <summary>End the run as failed, with its result file.</summary>
    public bool FailsWithResults { get; init; }

    /// <summary>Wait for cancellation instead of finishing.</summary>
    public bool Hang { get; set; }

    /// <summary>Also return R1's current, I(R1), so there is more than one trace to plot.</summary>
    public bool WithCurrent { get; init; }

    /// <summary>The name of that current: the netlist's name for R1.</summary>
    public string CurrentName { get; init; } = "I(R1)";

    /// <summary>More vectors of the results, by name, such as those inside blocks.</summary>
    public IReadOnlyList<string> MoreVectors { get; init; } = [];

    /// <summary>The measurements the results carry.</summary>
    public IReadOnlyList<MeasuredValue> Measurements { get; init; } = [];

    /// <summary>The measurements of a run, given its result files; <see cref="Measurements"/> when null.</summary>
    public Func<ResultFiles, IReadOnlyList<MeasuredValue>>? Measured { get; set; }

    /// <summary>Whether it opens result files of past runs.</summary>
    public bool ReadsResults { get; init; }

    /// <summary>The results of a run, given its result files; the built-in RC transient when null.</summary>
    public Func<ResultFiles, Plot>? Results { get; set; }

    public SimulationRequest? LastRequest { get; private set; }

    /// <summary>The start time written to run.json; now when not set.</summary>
    public DateTimeOffset? Started { get; set; }

    public string Id => "fake";

    public string DisplayName => "Fake";

    public INetlistDialect Dialect { get; init; } = new LTspiceDialect();

    public Task<IReadOnlyList<SimulatorInstallation>> DetectAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SimulatorInstallation>>([Installation]);

    public ISimulationRun CreateRun(SimulationRequest request)
    {
        LastRequest = request;
        return new Run(this, request);
    }

    public bool CanReadResults(string path) => ReadsResults;

    public Dataset OpenResults(ResultFiles files)
    {
        if (Results is { } results)
        {
            return new Dataset(files.Raw[0], "fake", [results(files)]) { Measurements = Measured?.Invoke(files) ?? Measurements };
        }

        var time = new ResultVector("time", VectorKind.Time, new Storage([0, 1e-3, 2e-3]));
        var vout = new ResultVector("V(out)", VectorKind.Voltage, new Storage([0, 0.5, 0.75]));
        var current = new ResultVector(CurrentName, VectorKind.Current, new Storage([0, 1e-3, 0.5e-3]));
        var more = MoreVectors.Select(n => new ResultVector(n, n.StartsWith('V') ? VectorKind.Voltage : VectorKind.Current, new Storage([0, 0.1, 0.2])));
        var plot = new Plot("Transient Analysis", AnalysisKind.Transient, time, [vout, .. WithCurrent ? [current] : (ResultVector[])[], .. more], [new StepRange(0, 0, 3, new Dictionary<string, double>())], false);
        return new Dataset(files.Raw[0], "fake", [plot]) { Measurements = Measurements };
    }

    private sealed class Run(FakeBackend backend, SimulationRequest request) : ISimulationRun
    {
        public RunFolder Folder => request.Folder;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public async IAsyncEnumerable<SimulationEvent> RunAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var netlist = Folder.File("netlist.net");
            await File.WriteAllTextAsync(netlist, request.Netlist.Text, CancellationToken.None);
            yield return new SimulationEvent.Started(DateTimeOffset.Now, 42);
            yield return new SimulationEvent.LogLine("fake simulator running", LogLevel.Info);

            if (backend.Live.Count > 0)
            {
                foreach (var plot in backend.Live)
                {
                    await backend._released.WaitAsync(CancellationToken.None);
                    if (request.Options.LiveResults)
                    {
                        yield return new SimulationEvent.LiveData(Folder.File("netlist.raw"), plot, request.Netlist, request.Options.Extent?.RangeOf(plot));
                        yield return new SimulationEvent.Progress(request.Options.Extent?.FractionOf(plot), null);
                    }
                }

                await backend._released.WaitAsync(CancellationToken.None);
            }

            if (backend.Hang)
            {
                var cancelled = false;
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                }

                if (cancelled)
                {
                    yield return new SimulationEvent.Completed(new RunOutcome(RunStatus.Cancelled, null, TimeSpan.Zero), new ResultFiles(netlist, null, []));
                    yield break;
                }
            }

            if (backend.ErrorLine is { } line)
            {
                // Like a simulator: it knows the netlist line, not the schematic object.
                yield return new SimulationEvent.DiagnosticRaised(Diagnostic.Error("fake.error", "Unknown parameter").At(new SourceLocation("netlist.net", line, 1)));
                yield return new SimulationEvent.Completed(new RunOutcome(RunStatus.Failed, 1, TimeSpan.Zero, "Unknown parameter"), new ResultFiles(netlist, null, []));
                yield break;
            }

            yield return new SimulationEvent.Progress(0.5, "halfway");
            var raw = Folder.File("netlist.raw");
            await File.WriteAllTextAsync(raw, "fake", CancellationToken.None);
            var files = new ResultFiles(netlist, null, [raw]);
            var outcome = backend.FailsWithResults ? new RunOutcome(RunStatus.Failed, 1, TimeSpan.FromMilliseconds(5), "Time step too small") : new RunOutcome(RunStatus.Succeeded, 0, TimeSpan.FromMilliseconds(5));
            Folder.WriteRunInfo(request, backend.Started ?? DateTimeOffset.Now, outcome, files);
            yield return new SimulationEvent.Completed(outcome, files);
        }
    }

    internal sealed class Storage(double[] values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => false;

        public double GetReal(int index) => values[index];

        public Complex GetComplex(int index) => values[index];
    }
}
